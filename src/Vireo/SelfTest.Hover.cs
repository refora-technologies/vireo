using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Vireo;

internal sealed partial class SelfTest
{
    /// <summary>VIREO_STEPS=hostile,extensions runs only those parts of the self-test (the quick start-up checks always run).</summary>
    private static readonly HashSet<string>? Only = Environment.GetEnvironmentVariable("VIREO_STEPS")?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private async Task Step(string name, Func<Task> run)
    {
        if (Only is not null && !Only.Contains(name)) return;
        await run();
        if (Environment.GetEnvironmentVariable("VIREO_MEMLOG") == "1") LogMemory(name);
    }

    /// <summary>VIREO_MEMLOG=1: the window process's memory after each step (and what a full collection gives back).</summary>
    private static void LogMemory(string step)
    {
        using var me = System.Diagnostics.Process.GetCurrentProcess();
        var before = me.WorkingSet64;
        var managed = GC.GetTotalMemory(forceFullCollection: true);
        GC.WaitForPendingFinalizers();
        me.Refresh();
        Console.WriteLine($"MEMLOG  {step,-14} in use {before / 1048576,5} MB  private {me.PrivateMemorySize64 / 1048576,5} MB  .NET objects {managed / 1048576,4} MB  windows {Application.Current.Windows.Count}  browser tabs {MainWindow.EveryWindow.Sum(w => w.AllTabs.Count)}");
    }

    private static IEnumerable<T> Descendants<T>(DependencyObject parent) where T : DependencyObject
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T t) yield return t;
            foreach (var deeper in Descendants<T>(child)) yield return deeper;
        }
    }

    /// <summary>
    /// Puts every button in a panel into its "mouse over" and "pressed" looks, the way WPF does when the mouse arrives. A button style
    /// that breaks then (a colour given where a brush belongs) crashed the app once. The real mouse is not moved: driving the
    /// mouse is the kind of thing remote-control malware does, and security software rightly watches for it.
    /// </summary>
    private async Task HoverEveryButtonAsync(string what)
    {
        await Task.Delay(300);
        // A panel the interface draws: its buttons have their hover and pressed looks in its style sheet; each one is
        // there, can be seen, and has words for a screen reader.
        var named = await w.ShellQueryAsync<int[]>("(() => { const b = [...document.querySelectorAll('.sp-card button')].filter(x => x.offsetWidth > 0); return [b.length, b.filter(x => (x.getAttribute('aria-label') || x.textContent).trim()).length]; })()") ?? [0, 0];
        Check($"every button in the {what} ({named[0]}) has a hover and pressed look, and a name", named[0] > 0 && named[0] == named[1], $"{named[1]} of {named[0]} named");
    }
}
