using System.Globalization;
using Vireo.Services;

namespace Vireo.Downloads;

/// <summary>The profile a download belongs to, shown on its row when the list holds more than one profile's downloads.</summary>
public sealed record ProfileTag(string Name, string Color);

/// <summary>
/// One row of the downloads list as both lists draw it (the browser's panel, Shell/downloads.js, and the tray window,
/// Controls/DownloadList.cs): the same words, figures and groups in both places.
/// </summary>
/// <param name="Kind">live, waiting, paused, failed, done, missing (finished, the file since moved or deleted), cancelled.</param>
/// <param name="Share">How much has arrived, 0 to 1; -1 when the size is not known.</param>
/// <param name="Word">Words before the figures ("Paused"), in the text font.</param>
/// <param name="Figures">The figures of the second line ("0.65 / 1.78 GB · 8.1 MB/s"), in the figures' font.</param>
/// <param name="Note">Words after the figures ("Reconnecting…"), in the text font.</param>
/// <param name="Right">At the right end of the second line, never cut: the time left.</param>
/// <param name="Reason">Why it failed, short (one line).</param>
/// <param name="Detail">The whole story, for the tooltip (the full error, the path).</param>
public sealed record DownloadRowView(
    string Key, string Kind, string Name, string Group, double Share,
    string Word, string Figures, string Note, string Right, string Reason, string Detail,
    ProfileTag? Profile, string Path, string Url, string Host, string Ext);

/// <summary>The line at the top while something downloads: the total speed, how many, and when all will be done.</summary>
public sealed record DownloadSummary(bool Active, string Num, string Unit, string Count, string Done);

/// <summary>After a restart: how many downloads were stopped when Vireo closed (they came back paused).</summary>
public sealed record RestartNote(int Count, string Title, string Detail);

public static class DownloadView
{
    public const string Now = "Now";

    /// <summary>Running, waiting, paused and failed downloads are Now; finished ones go under the day they finished.</summary>
    public static string GroupOf(DownloadItem i, DateTime now)
    {
        if (KindOf(i) is "live" or "waiting" or "paused" or "failed") return Now;
        return DayName((i.CompletedAt ?? i.CreatedAt).Date, now.Date);
    }

    /// <summary>"Today", "Yesterday", "Monday 7 December", "7 December 2025".</summary>
    public static string DayName(DateTime day, DateTime today)
    {
        var en = CultureInfo.GetCultureInfo("en-GB");
        if (day == today) return "Today";
        if (day == today.AddDays(-1)) return "Yesterday";
        return day.Year == today.Year ? day.ToString("dddd d MMMM", en) : day.ToString("d MMMM yyyy", en);
    }

    public static string KindOf(DownloadItem i) => i.State switch
    {
        DownloadState.Downloading => "live",
        DownloadState.Queued => "waiting",
        DownloadState.Paused => "paused",
        DownloadState.Completed => "done",
        DownloadState.Failed when i.Error == DownloadEngine.MissingFile => "missing",
        DownloadState.Failed => "failed",
        _ => "cancelled",
    };

    /// <summary>The list's order, top first: Now (running, waiting, paused, failed; newest first in each), then the days, newest first.</summary>
    public static List<(DownloadItem Item, ProfileTag? Profile)> Order(IEnumerable<(DownloadItem Item, ProfileTag? Profile)> items, DateTime now)
    {
        static int Rank(DownloadItem i) => KindOf(i) switch { "live" => 0, "waiting" => 1, "paused" => 2, "failed" => 3, _ => 4 };
        return items
            .OrderBy(x => Rank(x.Item))
            .ThenByDescending(x => Rank(x.Item) < 4 ? x.Item.CreatedAt : x.Item.CompletedAt ?? x.Item.CreatedAt)
            .ToList();
    }

    /// <summary>One row's words and figures.</summary>
    public static DownloadRowView Row(DownloadItem i, ProfileTag? profile, DateTime now)
    {
        var kind = KindOf(i);
        var name = string.IsNullOrEmpty(i.FileName) ? i.Url : i.FileName;
        // The site it came from (the page's address), not the server that held the file (a video's server is a string of letters).
        var host = HostOf(i.Referer ?? "") is { Length: > 0 } page ? page : HostOf(i.Url);
        var time = (i.CompletedAt ?? i.CreatedAt).ToString("HH:mm", CultureInfo.InvariantCulture);
        var share = i.State == DownloadState.Completed ? 1 : i.Total > 0 ? Math.Clamp((double)i.Downloaded / i.Total, 0, 1) : -1;
        string word = "", figures = "", note = "", right = "", reason = "", detail = name;
        switch (kind)
        {
            case "live":
                figures = Sizes(i.Downloaded, i.Total);
                if (i.Note is { Length: > 0 } n) note = n.TrimEnd('.');
                else if (i.Speed > 1) figures += " · " + Format.Speed(i.Speed);
                if (i.Eta is { } eta && i.Note is null) right = Left(eta);
                detail = name + "\n" + i.Url;
                break;
            case "waiting":
                word = "Waiting to start";
                if (i.Downloaded > 0) figures = Sizes(i.Downloaded, i.Total);
                break;
            case "paused":
                word = "Paused";
                figures = Sizes(i.Downloaded, i.Total);
                if (!i.CanResume && i.Total > 0 && i.Downloaded > 0) note = "starts again from the beginning";
                detail = name + "\n" + i.Url;
                break;
            case "failed":
                reason = Reason(i.Error);
                detail = name + "\n" + (i.Error ?? "It stopped.");
                share = -1;
                break;
            case "done":
                figures = string.Join(" · ", new[] { i.Total > 0 ? Format.Bytes(i.Total) : "", time, host }.Where(s => s.Length > 0));
                detail = name + "\n" + i.FinalPath + (i.Note is { Length: > 0 } dn ? "\n" + dn : "");
                break;
            case "missing":
                word = "Moved or deleted";
                figures = time;
                detail = name + "\nIt is no longer at " + i.FinalPath;
                share = -1;
                break;
            default:
                word = "Cancelled";
                figures = time;
                share = -1;
                break;
        }
        var ext = System.IO.Path.GetExtension(name).ToLowerInvariant();
        return new DownloadRowView(i.Id, kind, name, GroupOf(i, now), share, word, figures, note, right, reason, detail, profile, i.FinalPath, i.Url, host, ext);
    }

    /// <summary>"0.65 / 1.78 GB", "165 / 248 MB", "9.5 / 24.0 MB"; only what has arrived when the size is not known.</summary>
    public static string Sizes(long done, long total)
    {
        if (total <= 0) return Format.Bytes(Math.Max(0, done));
        const double MB = 1024 * 1024, GB = MB * 1024;
        if (total >= GB) return $"{(done / GB).ToString("0.00", CultureInfo.InvariantCulture)} / {(total / GB).ToString("0.00", CultureInfo.InvariantCulture)} GB";
        if (total >= 100 * MB) return $"{Math.Round(done / MB)} / {Math.Round(total / MB)} MB";
        if (total >= MB) return $"{(done / MB).ToString("0.0", CultureInfo.InvariantCulture)} / {(total / MB).ToString("0.0", CultureInfo.InvariantCulture)} MB";
        return $"{Math.Round(done / 1024.0)} / {Math.Max(1, Math.Round(total / 1024.0))} KB";
    }

    /// <summary>The time left of one download: "20 s left", "4 min left", "1 h 10 min left".</summary>
    public static string Left(TimeSpan t)
    {
        if (t < TimeSpan.Zero) return "";
        if (t.TotalSeconds < 60) return $"{Math.Min(55, Math.Max(5, (int)Math.Round(t.TotalSeconds / 5) * 5))} s left";
        if (t.TotalMinutes < 59.5) return $"{Math.Max(1, (int)Math.Round(t.TotalMinutes))} min left";
        return Hours(t) + " left";
    }

    private static string Hours(TimeSpan t)
    {
        var minutes = (int)Math.Round(t.TotalMinutes);
        var (h, m) = (minutes / 60, minutes % 60);
        return m == 0 ? $"{h} h" : $"{h} h {m} min";
    }

    /// <summary>The total speed, how many are downloading (and waiting), and when all will be done.</summary>
    public static DownloadSummary Summary(IEnumerable<DownloadItem> items)
    {
        var all = items.ToList();
        var live = all.Where(i => i.State == DownloadState.Downloading).ToList();
        var waiting = all.Count(i => i.State == DownloadState.Queued);
        if (live.Count == 0) return new DownloadSummary(false, "", "", waiting > 0 ? $"{waiting} waiting" : "", "");
        var text = Format.Speed(live.Sum(i => i.Speed));
        var space = text.IndexOf(' ');
        var (num, unit) = space > 0 ? (text[..space], text[(space + 1)..]) : ("0", "KB/s");
        var count = $"{live.Count} downloading" + (waiting > 0 ? $", {waiting} waiting" : "");
        var done = "";
        if (waiting == 0 && live.All(i => i.Eta is not null))
        {
            var t = live.Max(i => i.Eta!.Value);
            var who = live.Count == 1 ? "done" : "all done";
            done = t.TotalSeconds < 60 ? $"{who} in under a minute" : t.TotalMinutes < 59.5 ? $"{who} in about {Math.Max(1, (int)Math.Round(t.TotalMinutes))} min" : $"{who} in about {Hours(t)}";
        }
        return new DownloadSummary(true, num, unit, count, done);
    }

    /// <summary>After a restart: the downloads that were running when Vireo closed (null when there are none).</summary>
    public static RestartNote? Restarted(IEnumerable<(DownloadItem Item, ProfileTag? Profile)> items)
    {
        var stopped = items.Where(x => x.Item.StoppedByClose && x.Item.State == DownloadState.Paused).ToList();
        if (stopped.Count == 0) return null;
        var title = stopped.Count == 1 ? "1 download was stopped" : $"{stopped.Count} downloads were stopped";
        var profiles = stopped.Select(x => x.Profile?.Name).Where(n => n is not null).Distinct().ToList();
        var where = profiles.Count > 1 ? $"When Vireo closed, in {string.Join(", ", profiles.SkipLast(1))} and {profiles[^1]}." : "When Vireo closed.";
        return new RestartNote(stopped.Count, title, where + (stopped.Count == 1 ? " It carries on where it stopped." : " They carry on where they stopped."));
    }

    /// <summary>Why a download failed, in a few words for its row (the whole sentence goes in its tooltip).</summary>
    public static string Reason(string? error)
    {
        if (string.IsNullOrWhiteSpace(error)) return "It stopped";
        if (error.Contains("no longer has this file", StringComparison.OrdinalIgnoreCase)) return "The file is gone from the server";
        if (error.Contains("refused the download", StringComparison.OrdinalIgnoreCase)) return "The server refused it: the link may have expired";
        if (error.StartsWith("Could not reach the server", StringComparison.OrdinalIgnoreCase)) return "Could not reach the server";
        if (error.Contains("stopped sending", StringComparison.OrdinalIgnoreCase)) return "The server stopped sending";
        if (error.Contains("kept cutting", StringComparison.OrdinalIgnoreCase)) return "The connection kept dropping";
        if (error.StartsWith("The disk is full", StringComparison.OrdinalIgnoreCase)) return "The disk is full";
        if (error.StartsWith("No permission to write", StringComparison.OrdinalIgnoreCase)) return "No permission to save in the folder";
        var end = error.IndexOf(". ", StringComparison.Ordinal);
        return (end > 0 ? error[..end] : error).TrimEnd('.');
    }

    /// <summary>The site a download came from, without "www.".</summary>
    public static string HostOf(string url) =>
        Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" ? (u.Host.StartsWith("www.", StringComparison.OrdinalIgnoreCase) ? u.Host[4..] : u.Host) : "";
}
