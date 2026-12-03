using System.Text.Json;

namespace Spectra.Services;

/// <summary>
/// Ctrl+click and middle click on a link open it in a background tab, as in every browser. The page tells Spectra the
/// moment such a click starts (mouse down, before the page can change the link); the new window the engine then asks for
/// within a short time opens behind. Ctrl+Shift+click opens in front.
/// </summary>
public sealed class BackgroundClicks
{
    public const long WindowMs = 1500;
    private long _at = long.MinValue / 2;
    private bool _front;

    /// <summary>A Ctrl or middle click on a link started (shift: open it in front instead).</summary>
    public void Note(long now, bool shift) { _at = now; _front = shift; }

    /// <summary>Whether the new window being asked for now opens behind. Used once: the click is forgotten after.</summary>
    public bool TakeBackground(long now, bool userInitiated)
    {
        var recent = now - _at is >= 0 and <= WindowMs;
        _at = long.MinValue / 2;
        return recent && userInitiated && !_front;
    }
}

/// <summary>One page of a tab's back or forward list, from the engine's navigation history.</summary>
public sealed record HistoryStep(int Id, string Title, string Url);

public static class NavigationHistory
{
    /// <summary>
    /// The pages behind (<paramref name="back"/>) or ahead of the current one, nearest first, at most <paramref name="max"/>,
    /// read from the answer to the DevTools "Page.getNavigationHistory" call.
    /// </summary>
    public static List<HistoryStep> Steps(string json, bool back, int max = 12)
    {
        var steps = new List<HistoryStep>();
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var current = root.GetProperty("currentIndex").GetInt32();
            var entries = root.GetProperty("entries");
            var count = entries.GetArrayLength();
            for (var i = back ? current - 1 : current + 1; back ? i >= 0 : i < count; i += back ? -1 : 1)
            {
                if (steps.Count >= max) break;
                var e = entries[i];
                var url = e.TryGetProperty("url", out var u) ? u.GetString() ?? "" : "";
                var title = e.TryGetProperty("title", out var t) ? (t.GetString() ?? "").Trim() : "";
                steps.Add(new HistoryStep(e.GetProperty("id").GetInt32(), title.Length > 0 ? title : url, url));
            }
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException) { /* an answer we do not understand: no list */ }
        return steps;
    }
}

public static class BookmarksBarMode
{
    /// <summary>Ctrl+Shift+B: the bookmarks bar on all the time, or off (from "on the start page" it turns on).</summary>
    public static string ToggledBookmarksBar(string mode) => mode == "always" ? "off" : "always";
}
