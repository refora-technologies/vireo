using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;

namespace Vireo;

/// <summary>
/// Shortcuts pressed for real: keys go through Windows (SendInput) to the window in front, once with the page holding the
/// keyboard and once with the address field holding it, as a person presses them. Earlier steps call the shortcut code
/// directly, which cannot show a key that never arrives.
/// </summary>
internal sealed partial class SelfTest
{
    // INPUT for a key on 64-bit Windows: the type, then the key's fields from byte 8 (40 bytes in all).
    [StructLayout(LayoutKind.Explicit, Size = 40)]
    private struct KeyInput
    {
        [FieldOffset(0)] public uint Type;
        [FieldOffset(8)] public ushort Vk;
        [FieldOffset(10)] public ushort Scan;
        [FieldOffset(12)] public uint Flags;
        [FieldOffset(16)] public uint Time;
        [FieldOffset(24)] public IntPtr Extra;
    }

    [DllImport("user32.dll", SetLastError = true)]
    private static extern uint SendInput(uint count, KeyInput[] inputs, int size);

    [DllImport("user32.dll")]
    private static extern bool SetForegroundWindow(IntPtr hwnd);

    [DllImport("user32.dll")]
    private static extern IntPtr GetForegroundWindow();

    private int _keysSent, _keysAsked;

    private void Press(params Key[] keys)
    {
        var list = new List<KeyInput>();
        foreach (var k in keys) list.Add(new KeyInput { Type = 1, Vk = (ushort)KeyInterop.VirtualKeyFromKey(k) });
        foreach (var k in keys.Reverse()) list.Add(new KeyInput { Type = 1, Vk = (ushort)KeyInterop.VirtualKeyFromKey(k), Flags = 2 });
        _keysAsked += list.Count;
        _keysSent += (int)SendInput((uint)list.Count, [.. list], Marshal.SizeOf<KeyInput>());
    }

    private async Task Front()
    {
        var hwnd = w.Handle;
        // Windows lets a window come to the front when the last input came from this process: a lone Alt tap does it.
        if (GetForegroundWindow() != hwnd) Press(Key.LeftAlt);
        w.Activate();
        SetForegroundWindow(hwnd);
        await Task.Delay(250);
    }

    private async Task FocusPage()
    {
        await Front();
        w.Active?.View?.Focus();
        if (w.Active?.View?.CoreWebView2 is { } core) await core.ExecuteScriptAsync("document.body && document.body.focus()");
        await Task.Delay(300);
    }

    private async Task RunKeyStepsAsync()
    {
        var page = await w.OpenTabAsync(baseUrl + "/pages/long.html");
        await WaitFor(() => !page.IsLoading, 8000);
        await Front();
        Check("the test can send keys to Vireo (it is the window in front)", GetForegroundWindow() == w.Handle && _keysSent == _keysAsked, $"{_keysSent}/{_keysAsked} key events sent");

        foreach (var where in new[] { "page", "address field" })
        {
            async Task Ready()
            {
                if (where == "page") await FocusPage();
                else { await Front(); w.FocusAddressForTest(); await Task.Delay(250); }
            }

            await Ready();
            Press(Key.LeftCtrl, Key.LeftShift, Key.A);
            await WaitFor(() => w.OverviewShowing, 2500);
            Check($"Ctrl+Shift+A opens All tabs (keyboard in the {where})", w.OverviewShowing);
            if (w.OverviewShowing) { Press(Key.Escape); await WaitFor(() => !w.OverviewShowing, 2500); }
            Check($"and Esc goes back (keyboard in the {where})", !w.OverviewShowing);
            if (w.OverviewShowing) w.CloseOverview();

            await Ready();
            var tabs = w.AllTabs.Count;
            Press(Key.LeftCtrl, Key.T);
            await WaitFor(() => w.AllTabs.Count == tabs + 1, 2500);
            Check($"Ctrl+T opens a tab (keyboard in the {where})", w.AllTabs.Count == tabs + 1, $"{tabs} -> {w.AllTabs.Count}");
            await w.ActivateAsync(page);
            await Ready();
            tabs = w.AllTabs.Count;
            var fresh = w.AllTabs[^1];
            await w.ActivateAsync(fresh);
            if (where == "page") await FocusPage(); else await Ready();
            Press(Key.LeftCtrl, Key.W);
            await WaitFor(() => w.AllTabs.Count == tabs - 1, 2500);
            Check($"Ctrl+W closes the tab (keyboard in the {where})", w.AllTabs.Count == tabs - 1, $"{tabs} -> {w.AllTabs.Count}");
            await w.ActivateAsync(page);

            await Ready();
            Press(Key.LeftCtrl, Key.K);
            await WaitFor(() => w.PaletteShowing, 2500);
            Check($"Ctrl+K opens the box (keyboard in the {where})", w.PaletteShowing);
            Press(Key.Escape);
            await WaitFor(() => !w.PaletteShowing, 2500);

            await Ready();
            var beforeJ = w.DrawerContent?.ToString() ?? "closed";
            Press(Key.LeftCtrl, Key.J);
            await WaitFor(() => w.DrawerContent is not null, 2500);
            Check($"Ctrl+J opens Downloads (keyboard in the {where})", w.DrawerContent is not null, $"before: {beforeJ}; after: {w.DrawerContent?.ToString() ?? "closed"}");
            Press(Key.LeftCtrl, Key.J);
            await WaitFor(() => w.DrawerContent is null, 2500);
            if (w.DrawerContent is not null) w.CloseDrawerForTest();

            await Ready();
            Press(Key.LeftCtrl, Key.H);
            await WaitFor(() => w.DrawerContent is not null, 2500);
            Check($"Ctrl+H opens History (keyboard in the {where})", w.DrawerContent is not null);
            if (w.DrawerContent is not null) w.CloseDrawerForTest();
            await Task.Delay(300);

            await Ready();
            Press(Key.LeftCtrl, Key.OemComma);
            await WaitFor(() => w.SettingsShowing, 3000);
            Check($"Ctrl+, opens Settings (keyboard in the {where})", w.SettingsShowing);
            if (w.Active is { } s && w.SettingsShowing && s != page) await w.CloseTabAsync(s);
            await w.ActivateAsync(page);

            await Ready();
            Press(Key.LeftCtrl, Key.F);
            await WaitFor(() => w.FindShowing, 2500);
            Check($"Ctrl+F opens Find (keyboard in the {where})", w.FindShowing);
            Press(Key.Escape);
            await WaitFor(() => !w.FindShowing, 2500);
            if (w.FindShowing) w.CloseFindForTest();

            await Ready();
            Press(Key.LeftCtrl, Key.L);
            await WaitFor(() => w.AddressFocused, 2500);
            Check($"Ctrl+L puts the keyboard in the address field (from the {where})", w.AddressFocused);

            await Ready();
            var other = await w.OpenTabAsync(baseUrl + "/pages/news.html", activate: false);
            await w.ActivateAsync(page);
            await Ready();
            Press(Key.LeftCtrl, Key.Tab);
            await WaitFor(() => w.Active != page, 2500);
            Check($"Ctrl+Tab goes to the next tab (keyboard in the {where})", w.Active != page);
            await w.CloseTabAsync(other);
            await w.ActivateAsync(page);
        }
    }
}
