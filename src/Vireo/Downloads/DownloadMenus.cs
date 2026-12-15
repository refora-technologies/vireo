namespace Vireo.Downloads;

/// <summary>One line of a downloads menu: a choice (its glyph in Vireo's icon font), or a line between groups.</summary>
public sealed record DownloadMenuItem(string Id, string Label = "", string Glyph = "", string? Key = null, bool Danger = false, bool Disabled = false)
{
    public bool IsLine => Id == "-";
    public static DownloadMenuItem Line => new("-");
}

/// <summary>
/// The downloads menus, the same in the browser's panel (drawn by the interface) and in the tray window (drawn by WPF), and
/// what each choice does.
/// </summary>
public static class DownloadMenus
{
    /// <summary>A row's own menu (right-click, its More button, or the menu key): everything for that download.</summary>
    public static IReadOnlyList<DownloadMenuItem> ForRow(string kind) => kind switch
    {
        "done" =>
        [
            new("open", "Open", "", "Enter"), new("folder", "Show in folder", ""), new("copy", "Copy download link", ""),
            new("checksum", "Check the file (checksum)...", ""), new("again", "Download again", ""),
            DownloadMenuItem.Line,
            new("remove", "Remove from the list", "", "Del"), new("delete", "Delete the file...", "", Danger: true),
        ],
        "live" or "waiting" =>
        [
            new("pause", "Pause", ""), new("copy", "Copy download link", ""), new("folder", "Show in folder", ""),
            DownloadMenuItem.Line, new("cancel", "Cancel", ""),
        ],
        "paused" =>
        [
            new("resume", "Resume", ""), new("copy", "Copy download link", ""), new("folder", "Show in folder", ""),
            DownloadMenuItem.Line, new("cancel", "Cancel", ""),
        ],
        "failed" =>
        [
            new("retry", "Try again", ""), new("copy", "Copy download link", ""),
            DownloadMenuItem.Line, new("remove", "Remove from the list", "", "Del"),
        ],
        _ => // moved or deleted, cancelled
        [
            new("again", "Download again", ""), new("copy", "Copy download link", ""),
            DownloadMenuItem.Line, new("remove", "Remove from the list", "", "Del"),
        ],
    };

    /// <summary>
    /// Does a row's choice. <paramref name="checksum"/> opens the checksum box under the row (each list draws its own).
    /// </summary>
    public static void Do(string id, DownloadEngine engine, DownloadItem item, System.Windows.Window? owner, Action checksum)
    {
        switch (id)
        {
            case "open": DownloadActions.Open(item); break;
            case "folder": DownloadActions.ShowInFolder(item); break;
            case "copy": DownloadActions.CopyLink(item); break;
            case "checksum": checksum(); break;
            case "again":
                if (item.Torrent is not null) { DownloadActions.Again(engine, item); if (item.State != DownloadState.Completed) engine.Remove(item); break; }
                if (item.State != DownloadState.Completed) engine.Remove(item);
                DownloadActions.Again(engine, item);
                break;
            case "remove": engine.Remove(item); break;
            case "delete": DownloadActions.DeleteFile(owner, engine, item); break;
            case "pause": engine.Pause(item); break;
            case "resume": engine.Resume(item); break;
            case "retry": DownloadActions.Retry(engine, item); break;
            case "cancel": engine.Cancel(item); break;
        }
    }

    /// <summary>The list's own menu (its ⋯ button): when paused ones start, what happens after, the folder, clearing, settings.</summary>
    public static IReadOnlyList<DownloadMenuItem> ForList(bool anyFinished) =>
    [
        new("start", "Start paused downloads", ""),
        new("then", "When downloads finish", ""),
        DownloadMenuItem.Line,
        new("folder", "Open the downloads folder", ""),
        new("clear", "Clear finished from the list", "", Disabled: !anyFinished),
        new("settings", "Download settings", ""),
    ];

    /// <summary>The choices under "Start paused downloads" and "When downloads finish" (ids start:… and done:…).</summary>
    public static IReadOnlyList<(string Id, string Label, bool On)> StartChoices() =>
    [
        ("start:none", "Not scheduled", Services.Schedule.At is null),
        ("start:hour", "In an hour", false),
        ("start:night", "Tonight at 1:00", false),
        ("start:morning", "Tomorrow at 8:00", false),
    ];

    public static IReadOnlyList<(string Id, string Label, bool On)> DoneChoices() =>
    [
        ("done:nothing", "Do nothing", Services.WhenDone.Choice == Services.AfterDownloads.Nothing),
        ("done:sleep", "Sleep", Services.WhenDone.Choice == Services.AfterDownloads.Sleep),
        ("done:off", "Shut down", Services.WhenDone.Choice == Services.AfterDownloads.ShutDown),
    ];

    /// <summary>What the start choice says beside its name when one is set ("01:00", "Fri 08:00").</summary>
    public static string? StartValue() => Services.Schedule.At is { } at ? (at.Date == DateTime.Today ? at.ToString("HH:mm") : at.ToString("ddd HH:mm")) : null;
    public static string? DoneValue() => Services.WhenDone.Choice switch { Services.AfterDownloads.Sleep => "Sleep", Services.AfterDownloads.ShutDown => "Shut down", _ => null };

    /// <summary>A pick from the start or finish choices (true if it was one).</summary>
    public static bool PickWhen(string id, DownloadEngine engine)
    {
        switch (id)
        {
            case "start:none": Services.Schedule.Set(null); return true;
            case "start:hour": Services.Schedule.Set(DateTime.Now.AddHours(1)); return true;
            case "start:night": Services.Schedule.Set(Services.Schedule.Next(1)); return true;
            case "start:morning": Services.Schedule.Set(DateTime.Today.AddDays(1).AddHours(8)); return true;
            case "done:nothing": Services.WhenDone.Choose(Services.AfterDownloads.Nothing, engine); return true;
            case "done:sleep": Services.WhenDone.Choose(Services.AfterDownloads.Sleep, engine); return true;
            case "done:off": Services.WhenDone.Choose(Services.AfterDownloads.ShutDown, engine); return true;
        }
        return false;
    }
}
