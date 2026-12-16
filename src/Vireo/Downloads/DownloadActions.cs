using System.Diagnostics;
using System.IO;
using Vireo.Services;

namespace Vireo.Downloads;

/// <summary>What a downloads row can do, the same from the browser's panel and from the tray window.</summary>
public static class DownloadActions
{
    /// <summary>Opens a finished file with its program (or its folder, if it has none).</summary>
    public static void Open(DownloadItem item)
    {
        try
        {
            if (File.Exists(item.FinalPath)) Process.Start(new ProcessStartInfo(item.FinalPath) { UseShellExecute = true });
            else if (Directory.Exists(item.FinalPath)) Process.Start(new ProcessStartInfo("explorer.exe", $"\"{item.FinalPath}\"") { UseShellExecute = true }); // a torrent's folder
            else if (Directory.Exists(item.Folder)) Process.Start(new ProcessStartInfo("explorer.exe", item.Folder) { UseShellExecute = true });
        }
        catch { /* no program for this type */ }
    }

    public static void ShowInFolder(DownloadItem item)
    {
        if (File.Exists(item.FinalPath) || Directory.Exists(item.FinalPath)) Format.ShowInFolder(item.FinalPath);
        else if (Directory.Exists(item.Folder)) try { Process.Start(new ProcessStartInfo("explorer.exe", item.Folder) { UseShellExecute = true }); } catch { }
    }

    public static void CopyLink(DownloadItem item)
    {
        try { System.Windows.Clipboard.SetText(item.Url); } catch { /* the clipboard is busy */ }
    }

    /// <summary>The same address again, as a new download (with what the page sent the first time).</summary>
    public static DownloadItem Again(DownloadEngine engine, DownloadItem item) =>
        item.Torrent is { } t
            ? engine.AddTorrent(File.Exists(t.Source) ? t.Source : item.Url, item.Folder, t.Priorities, t.Share) ?? item
            : engine.Add(new DownloadRequest(item.Url, item.FileName, item.Referer, item.UserAgent, item.Cookie, Stream: item.Stream, Pair: item.Pair));

    /// <summary>Tries a failed or cancelled download again: from where it stopped when it can, else from the start.</summary>
    public static void Retry(DownloadEngine engine, DownloadItem item)
    {
        if (item.State is DownloadState.Failed or DownloadState.Paused) engine.Resume(item);
        else if (item.State == DownloadState.Cancelled && item.Torrent is not null) { Again(engine, item); engine.Remove(item); } // its kept .torrent is read before it goes
        else if (item.State == DownloadState.Cancelled) { engine.Remove(item); Again(engine, item); }
    }

    /// <summary>Starts again everything that was stopped when Vireo closed.</summary>
    public static void ResumeAll(IEnumerable<DownloadEngine> engines)
    {
        foreach (var engine in engines)
            foreach (var item in engine.Items.Where(i => i.StoppedByClose && i.State == DownloadState.Paused)) engine.Resume(item);
    }

    /// <summary>Takes the finished, cancelled and failed ones off the list (their files stay).</summary>
    public static void ClearFinished(DownloadEngine engine)
    {
        foreach (var done in engine.Items.Where(i => i.State is DownloadState.Completed or DownloadState.Cancelled or DownloadState.Failed).ToList()) engine.Remove(done);
    }

    /// <summary>Deletes a finished file (after asking) and takes it off the list.</summary>
    public static void DeleteFile(System.Windows.Window? owner, DownloadEngine engine, DownloadItem item)
    {
        if (owner is not null && !Controls.AskDialog.Ask(owner, "Delete the file?", $"\"{item.FileName}\" goes to the Recycle Bin and leaves the list.", "Delete")) return;
        try
        {
            if ((File.Exists(item.FinalPath) || Directory.Exists(item.FinalPath)) && !ToRecycleBin(item.FinalPath)) return; // in use: it stays, and so does the row
        }
        catch { return; }
        engine.Remove(item);
    }

    private static bool ToRecycleBin(string path)
    {
        var op = new SHFILEOPSTRUCT { wFunc = 3 /* FO_DELETE */, pFrom = path + "\0\0", fFlags = 0x40 | 0x10 | 0x400 | 0x4 /* undo, no confirm, no error UI, silent */ };
        return SHFileOperation(ref op) == 0 && !op.fAnyOperationsAborted && !File.Exists(path) && !Directory.Exists(path);
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private struct SHFILEOPSTRUCT
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string? pTo;
        public ushort fFlags;
        [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.Bool)] public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string? lpszProgressTitle;
    }

    [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern int SHFileOperation(ref SHFILEOPSTRUCT op);

    private static readonly bool s_selfTest = Environment.GetCommandLineArgs().Contains("--selftest");

    /// <summary>A link on the clipboard, if it looks like something to download (offered in the paste field).</summary>
    public static string? LinkOnClipboard()
    {
        if (s_selfTest) return null; // a test never shows what is on this computer's clipboard
        try
        {
            if (!System.Windows.Clipboard.ContainsText()) return null;
            var text = System.Windows.Clipboard.GetText().Trim();
            if (TorrentOpener is not null && text.StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase) && !text.Contains('\n')) return text;
            if (Uri.TryCreate(text, UriKind.Absolute, out var u) && u.Scheme is "http" or "https") return u.ToString();
        }
        catch { /* the clipboard can be busy */ }
        return null;
    }

    /// <summary>Adds a pasted link (a file host's share page becomes its direct address). False if it is not a web address.</summary>
    /// <summary>Opens a magnet link in the Downloads window's Add torrent sheet (set by the app; null in tests without it).</summary>
    public static Func<string, bool>? TorrentOpener { get; set; }

    public static bool AddLink(DownloadEngine engine, string text)
    {
        // A magnet link pasted where links go: its own sheet (files, folder, sharing).
        if (text.Trim().StartsWith("magnet:?", StringComparison.OrdinalIgnoreCase) && TorrentOpener is { } open) return open(text.Trim());
        if (!Uri.TryCreate(text.Trim(), UriKind.Absolute, out var u) || u.Scheme is not ("http" or "https")) return false;
        engine.Add(new DownloadRequest(FileHosts.DirectAddress(u) ?? u.ToString()));
        return true;
    }
}
