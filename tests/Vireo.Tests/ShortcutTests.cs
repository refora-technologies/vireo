using System.Windows.Input;
using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

public class ShortcutTests
{
    private static readonly Dictionary<string, string[]> None = [];

    [Theory]
    [InlineData("Ctrl+T", Key.T, ModifierKeys.Control)]
    [InlineData("Ctrl+Shift+T", Key.T, ModifierKeys.Control | ModifierKeys.Shift)]
    [InlineData("Alt+Left", Key.Left, ModifierKeys.Alt)]
    [InlineData("F5", Key.F5, ModifierKeys.None)]
    [InlineData("Ctrl++", Key.OemPlus, ModifierKeys.Control)]
    [InlineData("Ctrl+Num +", Key.Add, ModifierKeys.Control)]
    [InlineData("Ctrl+-", Key.OemMinus, ModifierKeys.Control)]
    [InlineData("Ctrl+,", Key.OemComma, ModifierKeys.Control)]
    [InlineData("Ctrl+Shift+Del", Key.Delete, ModifierKeys.Control | ModifierKeys.Shift)]
    [InlineData("Ctrl+PgDn", Key.PageDown, ModifierKeys.Control)]
    [InlineData("Ctrl+1", Key.D1, ModifierKeys.Control)]
    public void Keys_are_written_and_read_back(string text, Key key, ModifierKeys mods)
    {
        Assert.Equal(text, Shortcuts.Format(key, mods));
        Assert.True(Shortcuts.TryParse(text, out var k, out var m));
        Assert.Equal(key, k);
        Assert.Equal(mods, m);
    }

    [Fact]
    public void Keys_are_kept_one_way_whatever_the_order_or_case()
    {
        Assert.Equal("Ctrl+Shift+T", Shortcuts.Normalize("shift+ctrl+t"));
        Assert.Equal("Ctrl+Alt+K", Shortcuts.Normalize("Alt+Ctrl+K"));
        Assert.Null(Shortcuts.Normalize("Ctrl+"));
        Assert.Null(Shortcuts.Normalize("Hyper+T"));
        Assert.Null(Shortcuts.Format(Key.LeftCtrl, ModifierKeys.Control)); // a modifier alone is not a shortcut
    }

    [Fact]
    public void Every_default_is_real_keys_and_used_once()
    {
        var all = Shortcuts.All.SelectMany(c => c.Defaults.Select(k => (c.Id, Keys: Shortcuts.Normalize(k)))).ToList();
        Assert.All(all, x => Assert.NotNull(x.Keys));
        var twice = all.GroupBy(x => x.Keys).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Assert.Empty(twice);
        Assert.Equal(Shortcuts.All.Count, Shortcuts.All.Select(c => c.Id).Distinct().Count());
        // Every default can be given again (none is refused by the rules people meet when they change them).
        foreach (var c in Shortcuts.All)
            foreach (var k in c.Defaults)
            {
                Shortcuts.TryParse(k, out var key, out var mods);
                Assert.Null(Shortcuts.WhyNot(key, mods, c.Global));
            }
    }

    [Fact]
    public void Giving_a_command_new_keys_replaces_the_one_clicked()
    {
        var mine = Shortcuts.Assign(None, "newtab", "Ctrl+Alt+N", "Ctrl+T");
        Assert.Equal(["Ctrl+Alt+N"], mine["newtab"]);
        var more = Shortcuts.Assign(None, "reload", "Ctrl+Alt+R", null);
        Assert.Equal(["Ctrl+R", "F5", "Ctrl+Alt+R"], more["reload"]);
        // Replacing the second of two keys keeps the first in its place.
        var second = Shortcuts.Assign(None, "reload", "F7", "F5");
        Assert.Equal(["Ctrl+R", "F7"], second["reload"]);
    }

    [Fact]
    public void Keys_taken_from_another_command_leave_it()
    {
        var mine = Shortcuts.Assign(None, "history", "Ctrl+J", "Ctrl+H");
        Assert.Equal(["Ctrl+J"], mine["history"]);
        Assert.Empty(mine["downloads"]); // Ctrl+J was Downloads'
        var map = Shortcuts.MapFor(mine);
        Assert.Equal("history", map["Ctrl+J"]);
        Assert.False(map.ContainsKey("Ctrl+H"));
    }

    [Fact]
    public void Back_to_its_defaults_a_command_is_no_longer_changed()
    {
        var changed = Shortcuts.Assign(None, "newtab", "Ctrl+Alt+N", "Ctrl+T");
        var back = Shortcuts.Assign(changed, "newtab", "Ctrl+T", "Ctrl+Alt+N");
        Assert.False(back.ContainsKey("newtab"));
        // Reset gives a command its defaults again, and takes them from whoever had them meanwhile.
        var stolen = Shortcuts.Assign(None, "history", "Ctrl+T", "Ctrl+H");
        var reset = Shortcuts.Reset(stolen, "newtab");
        Assert.False(reset.ContainsKey("newtab"));
        Assert.Empty(reset["history"]);
        Assert.Equal("newtab", Shortcuts.MapFor(reset)["Ctrl+T"]);
    }

    [Fact]
    public void Removing_keys_leaves_the_others()
    {
        var mine = Shortcuts.Remove(None, "reload", "F5");
        Assert.Equal(["Ctrl+R"], mine["reload"]);
        Assert.False(Shortcuts.MapFor(mine).ContainsKey("F5"));
    }

    [Fact]
    public void Saved_changes_are_tidied()
    {
        var saved = new Dictionary<string, string[]>
        {
            ["newtab"] = ["ctrl+t"],            // the default again: not a change
            ["nothing"] = ["Ctrl+Q"],           // not a command
            ["reload"] = ["Ctrl+R", "Bogus+1"], // keys that are not keys go
        };
        var tidy = Shortcuts.Tidy(saved);
        Assert.False(tidy.ContainsKey("newtab"));
        Assert.False(tidy.ContainsKey("nothing"));
        Assert.Equal(["Ctrl+R"], tidy["reload"]);
    }

    [Theory]
    [InlineData(Key.K, ModifierKeys.None, false)]                // typing
    [InlineData(Key.K, ModifierKeys.Shift, false)]               // typing
    [InlineData(Key.C, ModifierKeys.Control, false)]             // copy
    [InlineData(Key.V, ModifierKeys.Control, false)]             // paste
    [InlineData(Key.Left, ModifierKeys.Control, false)]          // moving through text
    [InlineData(Key.F4, ModifierKeys.Alt, false)]                // Windows closes the window
    [InlineData(Key.T, ModifierKeys.Windows | ModifierKeys.Control, false)]
    [InlineData(Key.K, ModifierKeys.Control, true)]
    [InlineData(Key.K, ModifierKeys.Control | ModifierKeys.Alt, true)]
    [InlineData(Key.F7, ModifierKeys.None, true)]
    [InlineData(Key.C, ModifierKeys.Control | ModifierKeys.Shift, true)]
    public void Some_keys_are_refused(Key key, ModifierKeys mods, bool allowed)
    {
        Assert.Equal(allowed, Shortcuts.WhyNot(key, mods) is null);
    }

    [Fact]
    public void Keys_for_anywhere_in_Windows_need_Ctrl_or_Alt()
    {
        Assert.NotNull(Shortcuts.WhyNot(Key.F7, ModifierKeys.None, global: true));
        Assert.Null(Shortcuts.WhyNot(Key.G, ModifierKeys.Alt, global: true));
    }
}
