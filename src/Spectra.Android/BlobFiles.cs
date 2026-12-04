using System.Text.Json;

namespace Spectra.Mobile;

/// <summary>
/// Files a page makes itself (a "blob:" address: a converter's result, a generated report, an image editor's export).
/// Only the page can read them, so the page is asked to: it reads the file in pieces and hands each to Spectra, which
/// writes them into Download/Spectra. Up to 300 MB.
/// </summary>
public static class BlobFiles
{
    private const int Piece = 512 * 1024;
    private const long MaxBytes = 300L * 1024 * 1024;
    private static readonly Dictionary<string, (FileStream File, string Path, Tab Tab, long Size)> s_open = [];

    public static void Fetch(BrowserActivity owner, Tab tab, string blobUrl, string name, string? mime)
    {
        if (tab.View is not { } view) return;
        var id = Guid.NewGuid().ToString("N")[..12];
        var url = JsonSerializer.Serialize(blobUrl);
        var script = $$"""
            (async () => {
              const wv = window.chrome && window.chrome.webview; if (!wv) return;
              try {
                const blob = await (await fetch({{url}})).blob();
                if (blob.size > {{MaxBytes}}) { wv.postMessage({ t: 'blob-dl', id: '{{id}}', error: 'too big' }); return; }
                wv.postMessage({ t: 'blob-dl', id: '{{id}}', start: true, size: blob.size, type: blob.type });
                for (let at = 0, i = 0; at < blob.size || (at === 0 && i === 0); at += {{Piece}}, i++) {
                  const part = blob.slice(at, at + {{Piece}});
                  const data = await new Promise((ok, no) => { const r = new FileReader(); r.onload = () => ok(String(r.result).split(',')[1] || ''); r.onerror = no; r.readAsDataURL(part); });
                  wv.postMessage({ t: 'blob-dl', id: '{{id}}', i, data });
                  if (blob.size === 0) break;
                }
                wv.postMessage({ t: 'blob-dl', id: '{{id}}', end: true });
              } catch (e) { wv.postMessage({ t: 'blob-dl', id: '{{id}}', error: String(e) }); }
            })();
            """;
        lock (s_open) s_open[id] = (null!, name, tab, 0);
        owner.Say($"Saving {name}…");
        view.EvaluateJavascript(script, null);
    }

    /// <summary>The page's pieces arrive here (only for files Spectra asked for: an unknown id is ignored).</summary>
    public static void OnMessage(BrowserActivity owner, Tab tab, JsonElement root)
    {
        var id = root.TryGetProperty("id", out var i) ? i.GetString() ?? "" : "";
        lock (s_open)
        {
            if (!s_open.TryGetValue(id, out var job) || job.Tab != tab) return;
            try
            {
                if (root.TryGetProperty("error", out var err))
                {
                    Drop(id, job);
                    owner.Say(err.GetString() == "too big" ? "That file is too big to save from the page (over 300 MB)" : "The page did not hand over its file");
                    return;
                }
                if (root.TryGetProperty("start", out _))
                {
                    var path = FreePath(SpectraApp.Instance.Settings.DownloadFolder, job.Path);
                    s_open[id] = (File.Create(path), path, tab, root.GetProperty("size").GetInt64());
                    return;
                }
                if (root.TryGetProperty("data", out var data) && job.File is { } f)
                {
                    var bytes = Convert.FromBase64String(data.GetString() ?? "");
                    f.Write(bytes);
                    return;
                }
                if (root.TryGetProperty("end", out _) && job.File is { } done)
                {
                    done.Dispose();
                    s_open.Remove(id);
                    Media.Scan(owner, job.Path);
                    owner.Say($"Saved {Path.GetFileName(job.Path)}", "Open", () =>
                    {
                        try { owner.StartActivity(Files.OpenIntent(owner, job.Path, null)); } catch { owner.Say("No app here opens this kind of file"); }
                    });
                }
            }
            catch (Exception e) { Crash.Log("saving a page's file", e); Drop(id, job); owner.Say("That file could not be saved"); }
        }
    }

    private static void Drop(string id, (FileStream File, string Path, Tab Tab, long Size) job)
    {
        try { job.File?.Dispose(); if (job.File is not null) File.Delete(job.Path); } catch { }
        s_open.Remove(id);
    }

    /// <summary>A path in the folder that is not taken: "name.ext", else "name (1).ext", "name (2).ext"...</summary>
    public static string FreePath(string folder, string name)
    {
        Directory.CreateDirectory(folder);
        var clean = Spectra.Downloads.FileNaming.Sanitize(name);
        var path = Path.Combine(folder, clean);
        var stem = Path.GetFileNameWithoutExtension(clean);
        var ext = Path.GetExtension(clean);
        for (var n = 1; File.Exists(path); n++) path = Path.Combine(folder, $"{stem} ({n}){ext}");
        return path;
    }
}
