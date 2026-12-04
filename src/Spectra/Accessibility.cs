using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;

namespace Spectra;

/// <summary>
/// Names for screen readers. Most of Spectra's buttons show an icon (a character a reader cannot speak) or a row of icon,
/// words and a shortcut: each button is given a name as it appears, from its tooltip or else its words, unless it was
/// named already. One place for the whole app, so a new button is never left nameless.
/// </summary>
internal static class Accessibility
{
    public static void NameButtonsEverywhere() =>
        EventManager.RegisterClassHandler(typeof(ButtonBase), FrameworkElement.LoadedEvent, new RoutedEventHandler((s, _) => Name((ButtonBase)s)));

    public static void Name(ButtonBase b)
    {
        if (!string.IsNullOrWhiteSpace(AutomationProperties.GetName(b))) return;
        var name = b.ToolTip is string tip && tip.Length > 0 ? tip : Words(b.Content);
        if (!string.IsNullOrWhiteSpace(name)) AutomationProperties.SetName(b, name.Trim());
    }

    /// <summary>The name a reader would say for a button (for the self-test).</summary>
    public static string NameOf(ButtonBase b)
    {
        Name(b);
        return AutomationProperties.GetName(b);
    }

    /// <summary>The words in a button's content: its text, without icon characters or shortcut keys.</summary>
    private static string Words(object? content)
    {
        switch (content)
        {
            case string s: return IsGlyph(s) ? "" : s;
            case TextBlock t:
                if (IsGlyph(t.Text)) return "";
                var family = t.FontFamily?.Source ?? "";
                if (family.Contains("Mono", StringComparison.OrdinalIgnoreCase)) return ""; // a shortcut such as Ctrl+T
                return t.Text;
            case DependencyObject d:
                var parts = new List<string>();
                foreach (var child in LogicalTreeHelper.GetChildren(d))
                {
                    var w = Words(child);
                    if (!string.IsNullOrWhiteSpace(w)) parts.Add(w.Trim());
                }
                return string.Join(" ", parts);
            default: return "";
        }
    }

    /// <summary>Icon characters live in the private-use area of the font.</summary>
    private static bool IsGlyph(string s) => s.Length > 0 && s.All(c => c is >= '' and <= '' || char.IsWhiteSpace(c));

    /// <summary>Every button now on screen in <paramref name="root"/> that a reader could not name (for the self-test).</summary>
    public static List<ButtonBase> Nameless(DependencyObject root)
    {
        var found = new List<ButtonBase>();
        void Walk(DependencyObject d)
        {
            if (d is UIElement { IsVisible: false }) return;
            if (d is ButtonBase b && string.IsNullOrWhiteSpace(NameOf(b))) found.Add(b);
            var n = d is Visual or System.Windows.Media.Media3D.Visual3D ? VisualTreeHelper.GetChildrenCount(d) : 0;
            for (var i = 0; i < n; i++) Walk(VisualTreeHelper.GetChild(d, i));
        }
        Walk(root);
        return found;
    }
}
