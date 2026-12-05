using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;
using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

public class WaitChainTests
{
    [DllImport("user32.dll")]
    private static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam);

    /// <summary>
    /// The freeze seen in real use: a thread waiting inside Windows for a window of another thread to handle a message. The
    /// chain must say so, and name the busy thread.
    /// </summary>
    [Fact]
    public void A_thread_waiting_for_a_busy_window_is_described()
    {
        var window = IntPtr.Zero;
        Dispatcher? busy = null;
        using var made = new ManualResetEventSlim();
        var owner = new Thread(() =>
        {
            var source = new HwndSource(new HwndSourceParameters("wait chain test") { Width = 0, Height = 0, WindowStyle = 0 });
            source.AddHook((IntPtr h, int msg, IntPtr wp, IntPtr lp, ref bool handled) => { if (msg == 0x8001) { Thread.Sleep(1500); handled = true; } return IntPtr.Zero; });
            window = source.Handle;
            busy = Dispatcher.CurrentDispatcher;
            made.Set();
            Dispatcher.Run();
        }) { IsBackground = true };
        owner.SetApartmentState(ApartmentState.STA);
        owner.Start();
        made.Wait(5000);

        var id = 0;
        using var sending = new ManualResetEventSlim();
        var sender = new Thread(() => { id = WaitChain.GetCurrentThreadId(); sending.Set(); SendMessage(window, 0x8001, IntPtr.Zero, IntPtr.Zero); }) { IsBackground = true };
        sender.Start();
        sending.Wait();
        Thread.Sleep(400); // it waits now
        var chain = WaitChain.Describe(id);
        sender.Join(3000);
        busy?.InvokeShutdown();
        Assert.True(chain.Contains("a message to a window") && chain.Contains("of Vireo"), "chain: [" + chain + "]");
    }

    [Fact]
    public void A_thread_that_is_not_there_gives_nothing() => Assert.Equal("", WaitChain.Describe(-1));
}
