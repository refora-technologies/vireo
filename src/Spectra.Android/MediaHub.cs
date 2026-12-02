using System.Collections.Concurrent;
using System.Net.Http;
using System.Text.Json;
using Android.Webkit;
using AndroidX.WebKit;
using Spectra.Downloads;
using Spectra.Media;
using Spectra.Services;

namespace Spectra.Mobile;

/// <summary>
/// The video and audio a tab's page offers, found the ways Android allows: the addresses it requests, the players the page
/// script sees (overlay.js, desktop's own), the page's own network calls (netwatch.js), playlists a player makes in script,
/// links written in the page, and YouTube from the address. Each find is read with the shared core (MediaProbe) for its
/// qualities, and saved by the shared download engine. The same rules as desktop decide what is offered (MainWindow.Media.cs).
/// </summary>
public sealed class MediaHub(BrowserActivity owner, Tab tab)
{
    private static readonly HttpClient Http = new(new InlinePlaylists.Handler(new SocketsHttpHandler
    {
        AutomaticDecompression = System.Net.DecompressionMethods.None, UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(10),
    })) { Timeout = TimeSpan.FromSeconds(25) };

    private readonly object _gate = new();
    private readonly List<DetectedMedia> _media = [];
    private readonly HashSet<string> _childKeys = [];
    private readonly ConcurrentDictionary<string, string> _referers = new();
    private readonly List<JavaScriptReplyProxy> _waiting = [];
    private string _waitingSrc = "";
    public string UserAgent { get; set; } = "";

    public List<DetectedMedia> Snapshot() { lock (_gate) return [.. _media]; }
    public int ReadyCount { get { lock (_gate) return _media.Count(m => m.Status == MediaStatus.Ready && m.Choices.Count > 0); } }
    public event Action? Changed;

    /// <summary>A new page: what the old one offered goes.</summary>
    public void Clear()
    {
        lock (_gate) { _media.Clear(); _childKeys.Clear(); _waiting.Clear(); }
        _referers.Clear();
        Changed?.Invoke();
    }

    // ---- Finding ----

    /// <summary>Every address the page asks for (off the main thread): stream playlists and media files by their address.</summary>
    public void OnRequest(string url, string top, IWebResourceRequest request)
    {
        if (MediaClassifier.ClearlyNotMedia(url) || MediaClassifier.IsStreamPiece(url)) return;
        if (request.RequestHeaders?.TryGetValue("Referer", out var r) == true && r.Length > 0) _referers[url] = r;
        if (MediaClassifier.NamesAPlaylist(url))
        {
            Add(new DetectedMedia { Url = url, Kind = url.Contains(".mpd", StringComparison.OrdinalIgnoreCase) ? MediaKind.Dash : MediaKind.Hls, Container = "mp4", Title = tab.Title, Referer = Referer(url, top), Quiet = true });
            return;
        }
        var ext = MediaClassifier.Extension(url);
        var media = ext is "mp4" or "webm" or "m4v" or "mov" or "mkv" or "mp3" or "m4a" or "aac" or "ogg" or "opus" or "flac" or "wav";
        // A <video> or <audio> element asks for its file in ranges: that is a media request whatever its address says.
        var ranged = request.RequestHeaders?.ContainsKey("Range") == true && !request.IsForMainFrame;
        if (!media && !ranged) return;
        if (!media && !MediaClassifier.LooksLikeMediaUrl(url)) return;
        Add(new DetectedMedia
        {
            Url = url, Kind = MediaKind.File, Container = ext is "webm" or "mkv" or "mov" or "mp3" or "m4a" or "ogg" or "opus" or "flac" or "wav" ? ext : "mp4",
            IsAudio = ext is "mp3" or "m4a" or "aac" or "ogg" or "opus" or "flac" or "wav", Title = tab.Title, Referer = Referer(url, top), Quiet = true,
        });
    }

    private string? Referer(string url, string top) => _referers.TryGetValue(url, out var r) ? r : top.StartsWith("http") ? top : null;

    /// <summary>The page is on YouTube: its video is known from the address alone.</summary>
    public void CheckYouTube(string url)
    {
        var id = YouTube.VideoId(url);
        bool changed;
        lock (_gate) changed = _media.RemoveAll(m => m.Kind == MediaKind.YouTube && m.VideoKey != id) > 0;
        if (changed) Changed?.Invoke();
        if (id is null) return;
        lock (_gate) if (_media.Any(m => m.Kind == MediaKind.YouTube && m.VideoKey == id)) return;
        Add(new DetectedMedia { Url = $"https://www.youtube.com/watch?v={id}", Kind = MediaKind.YouTube, VideoKey = id, Title = tab.Title });
    }

    /// <summary>Messages from the page scripts about media (desktop's, and netwatch.js).</summary>
    public bool OnMessage(string type, JsonElement root, bool isMainFrame, JavaScriptReplyProxy reply)
    {
        switch (type)
        {
            case "dl-hello":
                var s = SpectraApp.Instance.Settings;
                Send(reply, new { t = "dl-config", mode = s.ShowDownloadButtons ? s.DownloadButtonMode : "off" });
                return true;
            case "els":
                foreach (var el in root.GetProperty("items").EnumerateArray())
                {
                    var src = el.GetProperty("src").GetString() ?? "";
                    if (!src.StartsWith("http", StringComparison.OrdinalIgnoreCase)) continue;
                    var key = MediaClassifier.Key(src);
                    DetectedMedia? known;
                    lock (_gate) known = _media.FirstOrDefault(x => MediaClassifier.Key(x.Url) == key);
                    var audio = el.GetProperty("audio").GetBoolean();
                    if (known is null)
                    {
                        var ext = MediaClassifier.Extension(src);
                        var isHls = ext == "m3u8" || src.Contains(".m3u8", StringComparison.OrdinalIgnoreCase);
                        var isDash = ext == "mpd" || src.Contains(".mpd", StringComparison.OrdinalIgnoreCase);
                        var page = root.TryGetProperty("page", out var p) ? p.GetString() : null;
                        known = Add(new DetectedMedia { Url = src, Kind = isHls ? MediaKind.Hls : isDash ? MediaKind.Dash : MediaKind.File, Container = ext is "" or "m3u8" or "mpd" ? "mp4" : ext, IsAudio = audio, Title = tab.Title,
                            Referer = !isMainFrame && page is not null && page.StartsWith("http") ? page : null });
                    }
                    if (known is null) continue;
                    if (el.GetProperty("poster").GetString() is { Length: > 0 } poster) known.Poster = poster;
                    var duration = el.GetProperty("duration").GetDouble();
                    if (duration > 0 && known.Kind == MediaKind.File) known.DurationSec = duration;
                    if (el.GetProperty("h").GetInt32() is > 0 and var h) { known.Height = h; known.Width = el.GetProperty("w").GetInt32(); }
                }
                Changed?.Invoke();
                return true;
            case "net-media":
                var url = root.GetProperty("url").GetString() ?? "";
                var from = root.TryGetProperty("page", out var pg) ? pg.GetString() ?? "" : "";
                if (root.TryGetProperty("text", out var tx) && tx.GetString() is { Length: > 0 } text) InlinePlaylists.Remember(url, text);
                if (Uri.TryCreate(url, UriKind.Absolute, out var u) && u.Scheme is "http" or "https")
                    Add(new DetectedMedia { Url = url, Kind = root.GetProperty("kind").GetString() == "dash" ? MediaKind.Dash : MediaKind.Hls, Container = "mp4", Title = tab.Title, Referer = from.StartsWith("http") ? from : null, Quiet = true });
                return true;
            case "page-links":
                var linkPage = root.TryGetProperty("page", out var lp) ? lp.GetString() ?? "" : "";
                if (!linkPage.StartsWith("http", StringComparison.OrdinalIgnoreCase)) linkPage = tab.Url;
                foreach (var l in root.GetProperty("links").EnumerateArray().Take(30))
                {
                    var link = l.GetProperty("url").GetString() ?? "";
                    if (!Uri.TryCreate(link, UriKind.Absolute, out var lu) || lu.Scheme is not ("http" or "https") || MediaClassifier.IsStreamPiece(link)) continue;
                    var playlist = MediaClassifier.NamesAPlaylist(link);
                    var linkExt = MediaClassifier.Extension(link);
                    Add(new DetectedMedia
                    {
                        Url = link, Kind = playlist ? (lu.AbsolutePath.Contains(".mpd", StringComparison.OrdinalIgnoreCase) ? MediaKind.Dash : MediaKind.Hls) : MediaKind.File,
                        Container = playlist ? "mp4" : linkExt is "webm" or "mkv" or "mov" ? linkExt : "mp4", Title = tab.Title, Referer = linkPage, Quiet = true, FromPage = true,
                    });
                }
                return true;
            case "blob-playlist":
                var plText = root.TryGetProperty("text", out var t2) ? t2.GetString() ?? "" : "";
                var plFrom = root.TryGetProperty("page", out var p2) ? p2.GetString() ?? "" : "";
                var plBlob = root.TryGetProperty("blob", out var bl) ? bl.GetString() : null;
                if (!plFrom.StartsWith("http", StringComparison.OrdinalIgnoreCase)) plFrom = tab.Url;
                if (InlinePlaylists.Add(plText, plFrom, plBlob) is { } address)
                    Add(new DetectedMedia { Url = address, Kind = address.EndsWith(".mpd") ? MediaKind.Dash : MediaKind.Hls, Container = "mp4", Title = tab.Title, Referer = plFrom });
                return true;
            case "dl-open":
                var openedSrc = root.GetProperty("src").GetString() ?? "";
                Send(reply, Menu(openedSrc));
                lock (_gate)
                {
                    // Streams are still being read when the button is first pressed: answer again when they are ready.
                    if (_media.Any(m => m.Status == MediaStatus.Probing)) { _waiting.Add(reply); _waitingSrc = openedSrc; }
                }
                return true;
            case "dl-pick":
                var itemId = root.GetProperty("item").GetString();
                var choiceId = root.GetProperty("choice").GetString();
                DetectedMedia? item;
                lock (_gate) item = _media.FirstOrDefault(m => m.Id == itemId);
                var choice = item?.Choices.FirstOrDefault(c => c.Id == choiceId);
                if (item is not null && choice is not null) Start(item, choice);
                return true;
        }
        return false;
    }

    /// <summary>
    /// Reads a link on its own (a video page, a stream) for its qualities, as desktop's "download from a link" does: the
    /// find, once read (up to 30 seconds), or the one already here for the same address.
    /// </summary>
    public async Task<DetectedMedia> ReadAsync(DetectedMedia m)
    {
        var key = MediaClassifier.Key(m.Url);
        var found = Add(m) ?? Snapshot().FirstOrDefault(x => MediaClassifier.Key(x.Url) == key) ?? m;
        for (var i = 0; i < 300 && found.Status == MediaStatus.Probing; i++) await Task.Delay(100);
        return found;
    }

    private DetectedMedia? Add(DetectedMedia m)
    {
        var key = MediaClassifier.Key(m.Url);
        lock (_gate)
        {
            if (_childKeys.Contains(key) || _media.Any(x => MediaClassifier.Key(x.Url) == key)) return null;
            _media.Add(m);
        }
        Changed?.Invoke();
        if (!(m.Status == MediaStatus.Ready && m.Choices.Count > 0)) _ = ProbeAsync(m);
        return m;
    }

    /// <summary>Reads a find for its qualities (the shared MediaProbe), then applies desktop's rules about what is offered.</summary>
    private async Task ProbeAsync(DetectedMedia m)
    {
        if (_referers.TryGetValue(m.Url, out var captured) && !m.CandidateReferers.Contains(captured, StringComparer.OrdinalIgnoreCase)) m.CandidateReferers.Insert(0, captured);
        var cookie = m.Kind == MediaKind.YouTube ? null : CookieManager.Instance?.GetCookie(m.Url);
        var referer = m.Referer ?? (tab.Url.StartsWith("http") ? tab.Url : null);
        var agent = UserAgent.Length > 0 ? UserAgent : "Mozilla/5.0 (Linux; Android 13) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/130.0 Mobile Safari/537.36";
        HttpRequestMessage Request(string url, string? overrideReferer = null)
        {
            var r = new HttpRequestMessage(HttpMethod.Get, url);
            RequestHeaders.Apply(r, url, agent, overrideReferer ?? referer, cookie, script: true);
            return r;
        }
        try { await Task.Run(() => MediaProbe.ProbeAsync(m, Http, Request, CancellationToken.None)); }
        catch (Exception e) { m.Status = MediaStatus.Failed; m.Error = e.Message; }

        List<JavaScriptReplyProxy> answer = [];
        lock (_gate)
        {
            if (m.Download is null && _media.FirstOrDefault(o => o != m && o.Download is null && MediaProbe.SameVideoOtherCodec(o, m)) is { } twin)
            {
                MediaProbe.MergeChoices(twin, m);
                _media.Remove(m);
            }
            else if (m.Status == MediaStatus.Ready && m.Download is null && _media.Any(o => o != m && SameVideo(o, m))) _media.Remove(m);
            if (m.Quiet && m.Status is MediaStatus.Failed or MediaStatus.Protected && m.Download is null) _media.Remove(m);
            if (m.Kind == MediaKind.File && m.Download is null && m.SizeBytes is { } size
                && size < (m.FromPage ? 2_000_000 : m.IsAudio ? MediaClassifier.MinFileBytes : MediaClassifier.MinVideoBytes)) _media.Remove(m);
            if (m.FromPage && m.Kind == MediaKind.File && m.SizeBytes is null && m.Download is null) _media.Remove(m);
            if (_media.Any(IsMainVideo)) _media.RemoveAll(x => x.Download is null && x.Kind == MediaKind.File && MediaClassifier.LooksLikePreviewClip(x.Url));
            foreach (var c in m.Choices) _childKeys.Add(MediaClassifier.Key(c.Url));
            foreach (var c in m.Choices.Where(c => c.AudioUrl is not null)) _childKeys.Add(MediaClassifier.Key(c.AudioUrl!));
            _media.RemoveAll(x => x != m && _childKeys.Contains(MediaClassifier.Key(x.Url)));
            if (_waiting.Count > 0 && _media.All(x => x.Status != MediaStatus.Probing)) { answer = [.. _waiting]; _waiting.Clear(); }
        }
        Changed?.Invoke();
        if (answer.Count > 0)
        {
            var menu = Menu(_waitingSrc);
            owner.RunOnUiThread(() => { foreach (var r in answer) Send(r, menu); });
        }
    }

    private static bool IsMainVideo(DetectedMedia m) =>
        m.Status == MediaStatus.Ready && !m.IsAudio &&
        (m.Kind is MediaKind.Hls or MediaKind.Dash or MediaKind.YouTube || (m.Kind == MediaKind.File && !MediaClassifier.LooksLikePreviewClip(m.Url)));

    private static bool SameVideo(DetectedMedia a, DetectedMedia b)
    {
        if (a.Status != MediaStatus.Ready || a.Kind is not (MediaKind.Hls or MediaKind.Dash) || b.Kind is not (MediaKind.Hls or MediaKind.Dash)) return false;
        if (!string.Equals(a.Title, b.Title, StringComparison.Ordinal) || a.Live != b.Live) return false;
        if (!a.Live && (a.DurationSec is not { } da || b.DurationSec is not { } db || Math.Abs(da - db) > 2)) return false;
        static string? Best(DetectedMedia m) => m.Choices.FirstOrDefault(c => !c.AudioOnly)?.Label;
        var labelsA = a.Choices.Select(c => c.Label).ToHashSet();
        return Best(a) == Best(b) || b.Choices.All(c => labelsA.Contains(c.Label) || c.Label == "Best available");
    }

    // ---- The menu on the player's Download button ----

    private static string Sz(MediaChoice c, DetectedMedia m) => c.SizeBytes is { } b ? (m.Kind == MediaKind.File ? "" : "~") + Format.Bytes(b) : "";

    public object Menu(string src)
    {
        var key = src.Length > 0 ? MediaClassifier.Key(src) : "";
        var items = Snapshot().OrderByDescending(m => key.Length > 0 && MediaClassifier.Key(m.Url) == key).ThenBy(m => m.Kind == MediaKind.File ? 1 : 0).ToList();
        var ready = items.Where(m => m.Status == MediaStatus.Ready && m.Choices.Count > 0).Take(3).ToList();
        var title = tab.Title.Length > 0 ? tab.Title : Sites.Short(tab.Url);
        if (ready.Count > 0)
            return new
            {
                t = "dl-menu",
                sections = ready.Select(m => new
                {
                    id = m.Id,
                    head = m.Live ? "Live stream" : m.IsAudio ? "Audio" : "Video",
                    title = m.DurationSec is { } d && d > 0 ? $"{title} · {Format.Duration(d)}" : title,
                    choices = m.Choices.Take(10).Select(c => new { id = c.Id, label = c.Label, detail = c.Detail, size = Sz(c, m), audio = c.AudioOnly }),
                }).ToArray(),
            };
        if (items.Any(m => m.Status == MediaStatus.Probing)) return new { t = "dl-menu", note = "Reading the stream…" };
        if (items.Any(m => m.Status == MediaStatus.Protected)) return new { t = "dl-menu", note = "This video is protected (DRM). Spectra does not download protected content.", warn = true };
        if (items.FirstOrDefault(m => m.Status == MediaStatus.Failed) is { } failed) return new { t = "dl-menu", note = Explain(failed), warn = true };
        return new { t = "dl-menu", note = "Nothing to save yet. Press play for a moment: Spectra sees a video when the page asks for it." };
    }

    /// <summary>Why a video cannot be saved, in plain words. YouTube refuses some videos to every app but its own (videos made for kids, and some channels' videos): that is said as it is.</summary>
    public static string Explain(DetectedMedia m) => m.Kind == MediaKind.YouTube && (m.Error ?? "").Contains("not available", StringComparison.OrdinalIgnoreCase)
        ? "YouTube does not allow this video to be saved. Videos made for kids, and some channels' videos, can only be watched on YouTube."
        : m.Error ?? "Could not read this video.";

    private static void Send(JavaScriptReplyProxy reply, object message)
    {
        try { reply.PostMessage(JsonSerializer.Serialize(message, new JsonSerializerOptions(JsonSerializerDefaults.Web))); } catch { /* the page went away */ }
    }

    // ---- Saving ----

    /// <summary>A quality picked (on the player, or in the Videos sheet): the shared engine downloads it (streams joined into one MP4).</summary>
    public void Start(DetectedMedia item, MediaChoice choice)
    {
        var referer = choice.Referer ?? item.Referer ?? (tab.Url.StartsWith("http") ? tab.Url : null);
        var cookie = item.Kind == MediaKind.YouTube ? null : CookieManager.Instance?.GetCookie(choice.Url);
        var agent = UserAgent.Length > 0 ? UserAgent : null;
        var title = NiceTitle(string.IsNullOrWhiteSpace(item.Title) ? tab.Title : item.Title, choice.Url);
        var stem = FileNaming.Sanitize(title);
        var quality = choice.AudioOnly ? "" : item.Kind == MediaKind.File ? "" : $" ({choice.Label})";
        DownloadRequest request;
        if (item.Kind == MediaKind.YouTube)
            request = choice.AudioOnly
                ? new DownloadRequest(choice.Url, $"{stem}.m4a")
                : new DownloadRequest(choice.Url, $"{stem}{quality}.mp4", Pair: new PairSpec(choice.Url, choice.VideoSize ?? 0, choice.AudioUrl!, choice.AudioSize ?? 0));
        else if (item.Kind == MediaKind.Dash && choice.Files)
            request = choice.AudioUrl is null || choice.AudioOnly
                ? new DownloadRequest(choice.Url, $"{stem}{quality}.{(choice.AudioOnly ? "m4a" : "mp4")}", referer, agent, cookie)
                : new DownloadRequest(choice.Url, $"{stem}{quality}.mp4", referer, agent, cookie, Pair: new PairSpec(choice.Url, choice.VideoSize ?? 0, choice.AudioUrl, choice.AudioSize ?? 0));
        else if (item.Kind == MediaKind.File)
            request = new DownloadRequest(choice.Url, $"{stem}.{item.Container}", referer, agent, cookie);
        else
        {
            var estimate = (choice.SizeBytes ?? 0) + (choice.AudioUrl is not null && item.DurationSec is { } d ? (long)(d * 128_000 / 8) : 0);
            request = new DownloadRequest(choice.Url, $"{stem}{quality}.mp4", referer, agent, cookie, Stream: new StreamSpec(choice.Url, choice.AudioUrl, item.Live, estimate));
        }
        var engine = tab.Private ? SpectraApp.Instance.PrivateEngine : SpectraApp.Instance.Downloads;
        var added = engine.Add(request);
        item.Download = added;
        Changed?.Invoke();
        owner.RunOnUiThread(() =>
        {
            BackgroundDownloads.Kick(owner);
            owner.Say((item.Live ? "Recording " : "Downloading ") + (added.FileName.Length > 0 ? added.FileName : stem), "View", () => owner.Open(PageAssets.DownloadsPage));
        });
    }

    /// <summary>A name to save under (desktop's NiceTitle): a page title that is really an address gives way to the file's own name.</summary>
    private static string NiceTitle(string title, string mediaUrl)
    {
        var looksLikeAddress = title.Length == 0 || title.Contains("://") || System.Net.IPAddress.TryParse(title, out _) || (!title.Contains(' ') && title.Contains('.') && Uri.CheckHostName(title) != UriHostNameType.Unknown);
        if (!looksLikeAddress) return title;
        if (!Uri.TryCreate(mediaUrl.Split('#')[0], UriKind.Absolute, out var u)) return title;
        var parts = u.AbsolutePath.Split('/', StringSplitOptions.RemoveEmptyEntries).Select(Uri.UnescapeDataString).ToList();
        for (var i = parts.Count - 1; i >= 0; i--)
        {
            var name = Path.GetFileNameWithoutExtension(parts[i]);
            if (name.Length > 1 && name.ToLowerInvariant() is not ("index" or "master" or "playlist" or "manifest" or "prog_index" or "chunklist" or "video" or "hls" or "dash" or "stream" or "720" or "1080" or "480" or "360"))
                return name;
        }
        return u.Host + " video " + DateTime.Now.ToString("yyyy-MM-dd HH.mm");
    }
}
