using System.IO;
using System.Net;
using MonoTorrent;
using MonoTorrent.Client;

namespace Vireo.Downloads;

/// <summary>How a torrent's file is wanted: first, as usual, or not at all.</summary>
public enum TorrentPriority { Skip, Normal, High }

/// <summary>How long a finished torrent keeps sharing: until it has given back as much as it took, for an hour, or not at all.</summary>
/// <summary>How long a finished torrent shares. (The numbers are kept in saved downloads: new rules go at the end.)</summary>
public enum ShareRule { UntilEven, TwoHours, None, UntilTwo }

/// <summary>One file of a torrent, as the lists show it.</summary>
public sealed record TorrentFileView(string Path, long Size, TorrentPriority Priority, double Fraction);

/// <summary>What was read from a torrent before it is added: its name, size and files (the Add torrent sheet shows them).</summary>
public sealed record TorrentPreview(string Name, long Size, IReadOnlyList<(string Path, long Size)> Files, string InfoHash);

/// <summary>
/// A torrent's side of a download: where it came from, its live figures (peers, seeds, sharing) and its files. The download
/// itself is a <see cref="DownloadItem"/> like any other, so every list shows it the same way.
/// </summary>
public sealed class TorrentInfo
{
    internal TorrentManager? Manager;
    /// <summary>The magnet link, or the .torrent file Vireo keeps a copy of.</summary>
    public string Source { get; set; } = "";
    public string InfoHash { get; set; } = "";
    public Dictionary<string, TorrentPriority> Priorities { get; set; } = new(StringComparer.Ordinal);
    public ShareRule Share { get; set; } = ShareRule.UntilEven;
    /// <summary>Bytes given to others, across runs.</summary>
    public long Uploaded { get; set; }
    internal long UploadedBefore;
    public DateTime? SharingSince { get; set; }
    public bool Sharing { get; internal set; }
    /// <summary>Finished and being stopped (not shared): it reads as finished once its files are closed.</summary>
    internal bool Finishing;
    public bool IsFolder { get; internal set; }
    public int Peers { get; internal set; }
    public int Seeds { get; internal set; }
    public double UploadSpeed { get; internal set; }
    internal long Size;

    /// <summary>Given back / taken: 1.0 means as much was shared as was downloaded.</summary>
    public double Ratio => Size > 0 ? (double)Uploaded / Size : 0;

    /// <summary>The ratio sharing stops at (0 when sharing is not stopped by a ratio).</summary>
    public double Limit => Share switch { ShareRule.UntilEven => 1.0, ShareRule.UntilTwo => 2.0, _ => 0 };

    /// <summary>Each piece: 2 have it, 0 still needed (empty until the file list is known).</summary>
    public byte[] Pieces()
    {
        if (Manager is not { Torrent: not null } m) return [];
        var bits = m.Bitfield;
        var out_ = new byte[bits.Length];
        for (var i = 0; i < bits.Length; i++) out_[i] = bits[i] ? (byte)2 : (byte)0;
        return out_;
    }

    public List<TorrentFileView> Files()
    {
        if (Manager is not { Torrent: not null } m) return Priorities.Select(p => new TorrentFileView(p.Key, 0, p.Value, 0)).ToList();
        return m.Files.Select(f => new TorrentFileView(f.Path, f.Length,
            Priorities.TryGetValue(f.Path, out var p) ? p : TorrentPriority.Normal,
            f.BitField.Length > 0 ? f.BitField.PercentComplete / 100.0 : 0)).ToList();
    }
}

public sealed partial class DownloadEngine
{
    /// <summary>What a torrent that cannot be read says.</summary>
    public const string NotATorrent = "This is not a torrent Vireo can read.";

    /// <summary>
    /// Reads a torrent before adding it: a .torrent file at once, a magnet link by asking the people who have it for its file
    /// list (null when nobody answers in time, or it cannot be read).
    /// </summary>
    public async Task<TorrentPreview?> PreviewTorrentAsync(string source, CancellationToken ct)
    {
        try
        {
            Torrent torrent;
            if (MagnetLink.TryParse(source.Trim(), out var magnet))
            {
                var engine = TorrentHost.Engine(this);
                var data = await engine.DownloadMetadataAsync(magnet, ct);
                torrent = Torrent.Load(data.Span);
                // Kept where the torrent engine looks first (AutoSaveLoadMagnetLinkMetadata): adding the magnet link next
                // starts with its files known, without asking everyone for them again.
                try
                {
                    // The engine's own place for it: <cache>\metadata\<info hash>.torrent.
                    var path = Path.Combine(engine.Settings.CacheDirectory, "metadata", magnet.InfoHashes.V1OrV2.ToHex() + ".torrent");
                    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                    await File.WriteAllBytesAsync(path, data.ToArray(), CancellationToken.None);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* asked again when it starts */ }
            }
            else torrent = await Torrent.LoadAsync(source);
            return new TorrentPreview(torrent.Name, torrent.Files.Sum(f => f.Length), torrent.Files.Select(f => (f.Path, f.Length)).ToList(), torrent.InfoHashes.V1OrV2.ToHex());
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception e) when (e is not OutOfMemoryException) { return null; }
    }

    /// <summary>
    /// Adds a torrent (a magnet link or a .torrent file): it starts at once and shares while it downloads. A torrent already on
    /// the list carries on instead. <paramref name="priorities"/> chooses files (by their path in the torrent).
    /// </summary>
    public DownloadItem? AddTorrent(string source, string? folder = null, IReadOnlyDictionary<string, TorrentPriority>? priorities = null, ShareRule? share = null)
    {
        source = source.Trim();
        string name, hash, url;
        Torrent? torrent = null;
        if (MagnetLink.TryParse(source, out var magnet))
        {
            hash = magnet.InfoHashes.V1OrV2.ToHex();
            name = FileNaming.Sanitize(string.IsNullOrWhiteSpace(magnet.Name) ? "Torrent " + hash[..8] : magnet.Name);
            url = source;
        }
        else
        {
            try { torrent = Torrent.Load(source); }
            catch (Exception e) when (e is not OutOfMemoryException) { return null; }
            hash = torrent.InfoHashes.V1OrV2.ToHex();
            name = FileNaming.Sanitize(torrent.Name);
            url = $"magnet:?xt=urn:btih:{hash}&dn={Uri.EscapeDataString(torrent.Name)}";
        }
        DownloadItem? same;
        lock (_gate) same = _items.FirstOrDefault(i => i.Torrent is { } t && string.Equals(t.InfoHash, hash, StringComparison.OrdinalIgnoreCase) && i.State != DownloadState.Cancelled);
        if (same is not null)
        {
            if (same.State is DownloadState.Paused or DownloadState.Failed) Resume(same);
            return same;
        }
        var item = new DownloadItem { Url = url, Folder = string.IsNullOrWhiteSpace(folder) ? ChooseFolder?.Invoke() ?? Options.Folder : folder, CanResume = true, Connections = 0 };
        Directory.CreateDirectory(item.Folder);
        item.FileName = name;
        var info = new TorrentInfo { InfoHash = hash, Share = share ?? Options.TorrentShare };
        if (priorities is not null) foreach (var (path, p) in priorities) info.Priorities[path] = p;
        item.Torrent = info;
        if (torrent is not null)
        {
            info.IsFolder = torrent.Files.Count > 1;
            info.Size = torrent.Files.Sum(f => f.Length); // the files themselves (Size counts alignment padding too)
            item.Total = Chosen(torrent.Files.Select(f => (f.Path, f.Length)), info);
            // Vireo keeps its own copy of the .torrent: the one picked may be deleted from Downloads afterwards.
            info.Source = KeepTorrentFile(item.Id, source) ?? source;
        }
        else info.Source = url;
        lock (_gate) _items.Insert(0, item);
        Save(item);
        ItemAdded?.Invoke(item);
        StartTorrent(item);
        return item;
    }

    private static long Chosen(IEnumerable<(string Path, long Size)> files, TorrentInfo info) =>
        files.Where(f => !info.Priorities.TryGetValue(f.Path, out var p) || p != TorrentPriority.Skip).Sum(f => f.Size);

    private string? KeepTorrentFile(string id, string path)
    {
        try
        {
            var folder = Path.Combine(_stateFolder ?? Path.Combine(Path.GetTempPath(), "vireo-private-torrents"), "torrents");
            Directory.CreateDirectory(folder);
            var copy = Path.Combine(folder, id + ".torrent");
            if (!string.Equals(Path.GetFullPath(path), copy, StringComparison.OrdinalIgnoreCase)) File.Copy(path, copy, overwrite: true);
            return copy;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    private void StartTorrent(DownloadItem item)
    {
        if (item.Torrent is not { } t || _disposed) return;
        lock (item.Lock)
        {
            item.State = DownloadState.Downloading;
            item.Error = null;
            item.Note = t.Manager?.Torrent is null ? "Finding the file list" : null;
        }
        Changed(item, save: true);
        item.Run = Task.Run(async () =>
        {
            try
            {
                var engine = TorrentHost.Engine(this);
                var settings = new TorrentSettingsBuilder { CreateContainingDirectory = true, AllowDht = TorrentHost.Network, AllowPeerExchange = TorrentHost.Network }.ToSettings();
                if (t.Manager is null)
                {
                    var existing = engine.Torrents.FirstOrDefault(m => string.Equals(m.InfoHashes.V1OrV2.ToHex(), t.InfoHash, StringComparison.OrdinalIgnoreCase));
                    if (existing is not null) t.Manager = existing;
                    else t.Manager = await AddWhenFreeAsync(engine, t.Source, item.Folder, settings, item.Cts?.Token ?? CancellationToken.None);
                }
                var m = t.Manager;
                t.UploadedBefore = t.Uploaded - m.Monitor.DataBytesSent;
                await m.StartAsync();
                if (m.Torrent is null)
                {
                    await m.WaitForMetadataAsync(item.Cts?.Token ?? CancellationToken.None);
                    if (m.MetadataPath is { Length: > 0 } meta && File.Exists(meta) && KeepTorrentFile(item.Id, meta) is { } kept) t.Source = kept;
                }
                await ApplyPriorities(item);
                lock (item.Lock) item.Note = null;
                Changed(item, save: true);
            }
            catch (OperationCanceledException) { }
            catch (Exception e) when (e is not OutOfMemoryException)
            {
                lock (item.Lock) { item.State = DownloadState.Failed; item.Error = "The torrent could not start: " + e.Message; item.Note = null; }
                item.Speed = 0;
                Changed(item, save: true);
            }
        });
    }

    /// <summary>
    /// Adds the torrent to the torrent engine. While the Add torrent sheet is still asking for the file list, the engine holds
    /// that torrent for the question and refuses to take it twice ("A manager for this torrent has already been registered"):
    /// the question is let go of as the sheet closes, so the add waits for it (up to 15 seconds) instead of failing.
    /// </summary>
    private static async Task<TorrentManager> AddWhenFreeAsync(ClientEngine engine, string source, string folder, TorrentSettings settings, CancellationToken ct)
    {
        for (var tries = 0; ; tries++)
        {
            try
            {
                return MagnetLink.TryParse(source, out var magnet) ? await engine.AddAsync(magnet, folder, settings) : await engine.AddAsync(source, folder, settings);
            }
            catch (Exception e) when (tries < 30 && e is not OutOfMemoryException && e.Message.Contains("already been registered", StringComparison.OrdinalIgnoreCase))
            {
                await Task.Delay(500, ct);
            }
        }
    }

    /// <summary>The chosen files: the others are not downloaded at all (their pieces at the edges may still come).</summary>
    private static async Task ApplyPriorities(DownloadItem item)
    {
        if (item.Torrent is not { Manager: { Torrent: { } torrent } m } t) return;
        t.IsFolder = torrent.Files.Count > 1;
        t.Size = torrent.Files.Sum(f => f.Length);
        if (item.FileName.Length == 0 || item.FileName.StartsWith("Torrent ", StringComparison.Ordinal)) item.FileName = FileNaming.Sanitize(torrent.Name);
        foreach (var f in m.Files)
        {
            var want = t.Priorities.TryGetValue(f.Path, out var p) ? p : TorrentPriority.Normal;
            var priority = want switch { TorrentPriority.Skip => Priority.DoNotDownload, TorrentPriority.High => Priority.High, _ => Priority.Normal };
            if (f.Priority != priority) await m.SetFilePriorityAsync(f, priority);
        }
        item.Total = Chosen(m.Files.Select(f => (f.Path, f.Length)), t);
    }

    /// <summary>A file of a torrent chosen, skipped or put first.</summary>
    public void SetTorrentFilePriority(DownloadItem item, string path, TorrentPriority priority)
    {
        if (item.Torrent is not { } t) return;
        t.Priorities[path] = priority;
        if (t.Manager is { Torrent: not null } m) item.Total = Chosen(m.Files.Select(f => (f.Path, f.Length)), t);
        Changed(item, save: true);
        _ = ApplyPriorities(item);
    }

    /// <summary>A finished torrent stops giving to others now (instead of when its rule says).</summary>
    public void StopSharing(DownloadItem item)
    {
        if (item.Torrent is not { Sharing: true } t) return;
        t.Sharing = false;
        t.UploadSpeed = 0;
        if (t.Manager is { } m) _ = m.StopAsync();
        Changed(item, save: true);
    }

    private bool PauseTorrent(DownloadItem item)
    {
        if (item.Torrent is not { } t) return false;
        lock (item.Lock)
        {
            if (item.State is DownloadState.Downloading or DownloadState.Queued) item.State = DownloadState.Paused;
            item.Note = null;
        }
        item.Speed = 0;
        t.UploadSpeed = 0;
        t.Peers = 0;
        if (t.Manager is { } m) _ = m.StopAsync();
        Changed(item, save: true);
        return true;
    }

    private bool ResumeTorrent(DownloadItem item)
    {
        if (item.Torrent is null) return false;
        if (item.State is not (DownloadState.Paused or DownloadState.Failed)) return true;
        StartTorrent(item);
        return true;
    }

    private bool CancelTorrent(DownloadItem item)
    {
        if (item.Torrent is not { } t) return false;
        lock (item.Lock) { item.State = DownloadState.Cancelled; item.Note = null; }
        item.Speed = 0;
        t.Sharing = false;
        if (t.Manager is { } m) { t.Manager = null; _ = Forget(m, RemoveMode.CacheDataAndDownloadedData); }
        Changed(item, save: true);
        return true;
    }

    private void RemoveTorrent(DownloadItem item, bool deleteFiles)
    {
        if (item.Torrent is not { } t) return;
        if (t.Manager is { } m) { t.Manager = null; _ = Forget(m, deleteFiles || item.State != DownloadState.Completed ? RemoveMode.CacheDataAndDownloadedData : RemoveMode.CacheDataOnly); }
        if (t.Source.EndsWith(".torrent", StringComparison.OrdinalIgnoreCase) && t.Source.Contains(Path.DirectorySeparatorChar + "torrents" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            try { File.Delete(t.Source); } catch (IOException) { }
    }

    private static async Task Forget(TorrentManager m, RemoveMode mode)
    {
        try
        {
            await m.StopAsync();
            await m.Engine!.RemoveAsync(m, mode);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { /* already gone */ }
    }

    /// <summary>Twice a second: a running torrent's figures, its end, and the end of its sharing.</summary>
    private void SampleTorrent(DownloadItem item)
    {
        if (item.Torrent is not { Manager: { } m } t) return;
        t.Peers = m.OpenConnections;
        t.Seeds = m.Peers.Seeds;
        t.UploadSpeed = m.Monitor.UploadRate;
        t.Uploaded = Math.Max(t.Uploaded, t.UploadedBefore + m.Monitor.DataBytesSent);
        if (m.State == TorrentState.Error)
        {
            lock (item.Lock) { item.State = DownloadState.Failed; item.Error = m.Error?.Exception?.Message ?? "The torrent stopped with an error."; }
            item.Speed = 0;
            Changed(item, save: true);
            return;
        }
        if (item.State == DownloadState.Downloading)
        {
            item.Speed = m.Monitor.DownloadRate;
            if (m.Torrent is { } torrent)
            {
                // What has arrived of the chosen files.
                long have = 0;
                foreach (var f in m.Files)
                    if (!t.Priorities.TryGetValue(f.Path, out var p) || p != TorrentPriority.Skip)
                        have += f.BitField.Length == 0 ? 0 : (long)(f.Length * (f.BitField.PercentComplete / 100.0));
                Interlocked.Exchange(ref item.StreamBytes, have);
                if (item.Total <= 0) item.Total = Chosen(m.Files.Select(f => (f.Path, f.Length)), t);
                var done = m.Files.Where(f => !t.Priorities.TryGetValue(f.Path, out var p) || p != TorrentPriority.Skip).All(f => f.BitField.Length > 0 && f.BitField.AllTrue);
                if (done && m.State is TorrentState.Seeding or TorrentState.Downloading)
                {
                    // Everything about the finished torrent is in place BEFORE it reads as finished: whoever sees "Completed"
                    // (a list, a test) also sees whether it shares, its size and its note.
                    item.Speed = 0;
                    Interlocked.Exchange(ref item.StreamBytes, item.Total);
                    t.Size = torrent.Files.Sum(f => f.Length);
                    var metered = t.Share != ShareRule.None && TorrentHost.NotOnMetered && TorrentHost.Metered();
                    if (t.Share == ShareRule.None || metered)
                    {
                        // Not shared: it reads as finished only once the torrent has stopped and closed its files. Marked at
                        // once, the files were still open for writing for a moment, and opening or moving one right away
                        // (Open on the notice, say) could fail with "in use".
                        if (t.Finishing) return;
                        t.Finishing = true;
                        var note = metered ? "Not shared: the connection is metered" : null;
                        _ = m.StopAsync().ContinueWith(_ =>
                        {
                            lock (item.Lock) { item.Note = note; item.CompletedAt = DateTime.Now; item.State = DownloadState.Completed; }
                            Changed(item, save: true);
                        }, TaskScheduler.Default);
                        return;
                    }
                    t.SharingSince = DateTime.Now;
                    t.Sharing = true;
                    lock (item.Lock) { item.Note = null; item.CompletedAt = DateTime.Now; item.State = DownloadState.Completed; }
                    Changed(item, save: true);
                    return;
                }
            }
            Changed(item, save: (DateTime.UtcNow - item.LastSaved).TotalSeconds >= 2);
            if ((DateTime.UtcNow - item.LastSaved).TotalSeconds >= 2) item.LastSaved = DateTime.UtcNow;
        }
        else if (t.Sharing)
        {
            // Sharing ends by its rule: given back as much as taken, or an hour.
            var over = t.Share switch
            {
                ShareRule.UntilEven or ShareRule.UntilTwo => t.Ratio >= t.Limit,
                ShareRule.TwoHours => t.SharingSince is { } s && DateTime.Now - s >= TimeSpan.FromHours(2),
                _ => true,
            };
            // Not on a metered connection (phone hotspots, capped Wi-Fi) when that is chosen: it stops, and says why.
            if (!over && TorrentHost.NotOnMetered && TorrentHost.Metered()) { StopSharing(item); item.Note = "Stopped sharing: the connection is metered"; Changed(item, save: true); }
            else if (over) StopSharing(item);
            else Changed(item, save: false);
        }
    }

    private void DisposeTorrents()
    {
        foreach (var item in Items.Where(i => i.Torrent?.Manager is not null))
        {
            var t = item.Torrent!;
            if (item.State == DownloadState.Downloading) { item.State = DownloadState.Paused; item.StoppedByClose = true; }
            t.Sharing = false;
            try { t.Manager!.StopAsync().Wait(TimeSpan.FromSeconds(2)); } catch (Exception e) when (e is not OutOfMemoryException) { }
            Save(item);
        }
        TorrentHost.Release(this);
    }
}

/// <summary>
/// The one torrent engine of the process (one listening port, one DHT table), shared by every profile's downloads, made the
/// first time a torrent is added and closed when the last download engine is.
/// </summary>
internal static class TorrentHost
{
    private static ClientEngine? s_engine;
    private static readonly HashSet<DownloadEngine> s_users = [];
    private static readonly object s_gate = new();

    /// <summary>
    /// Torrents may find people through the internet (DHT, peer exchange, port forwarding on the router). Off in tests: they
    /// only talk to peers on this computer.
    /// </summary>
    internal static bool Network { get; set; } = true;
    /// <summary>The port torrents listen on (0: one Windows picks).</summary>
    internal static int Port { get; set; }
    /// <summary>For tests: where the engine keeps its working files (otherwise beside the first profile's downloads).</summary>
    internal static string? Cache { get; set; }
    /// <summary>Magnet links and .torrent files open in Vireo (Settings > Downloads > Torrents).</summary>
    internal static bool Enabled { get; set; } = true;
    /// <summary>No sharing while the connection is metered.</summary>
    internal static bool NotOnMetered { get; set; } = true;
    /// <summary>For tests: the connection as metered or not (null: as Windows says).</summary>
    internal static bool? MeteredForTest { get; set; }
    private static (DateTime At, bool Metered) s_metered;

    /// <summary>Whether Windows calls the connection metered (asked at most every 30 seconds).</summary>
    internal static bool Metered()
    {
        if (MeteredForTest is { } forced) return forced;
        if ((DateTime.UtcNow - s_metered.At).TotalSeconds < 30) return s_metered.Metered;
        var metered = false;
        try
        {
            var cost = Windows.Networking.Connectivity.NetworkInformation.GetInternetConnectionProfile()?.GetConnectionCost();
            metered = cost is not null && (cost.NetworkCostType is Windows.Networking.Connectivity.NetworkCostType.Fixed or Windows.Networking.Connectivity.NetworkCostType.Variable || cost.Roaming || cost.OverDataLimit);
        }
        catch (Exception e) when (e is not OutOfMemoryException) { /* no answer: not metered */ }
        s_metered = (DateTime.UtcNow, metered);
        return metered;
    }

    private static int s_uploadKBps;
    /// <summary>The most all torrents upload together, in kilobytes per second (0: no limit). Applies at once.</summary>
    internal static int UploadKBps
    {
        get => s_uploadKBps;
        set
        {
            if (s_uploadKBps == value) return;
            s_uploadKBps = value;
            ClientEngine? engine;
            lock (s_gate) engine = s_engine;
            if (engine is null) return;
            try { _ = engine.UpdateSettingsAsync(new EngineSettingsBuilder(engine.Settings) { MaximumUploadRate = value * 1024 }.ToSettings()); }
            catch (Exception e) when (e is not OutOfMemoryException) { App.Log("Torrent upload limit", e); }
        }
    }

    internal static ClientEngine Engine(DownloadEngine user)
    {
        lock (s_gate)
        {
            s_users.Add(user);
            if (s_engine is not null) return s_engine;
            var cache = Cache ?? Path.Combine(user.StateFolderOrTemp, "torrent-engine");
            Directory.CreateDirectory(cache);
            var listen = new IPEndPoint(IPAddress.Any, Port);
            var builder = new EngineSettingsBuilder
            {
                CacheDirectory = cache,
                AllowPortForwarding = Network,
                AutoSaveLoadDhtCache = Network,
                AutoSaveLoadFastResume = true,
                AutoSaveLoadMagnetLinkMetadata = true,
                // Pieces go straight to the disk: "Saved" means the file is whole on the disk, ready to open (no memory cache).
                DiskCacheBytes = 0,
                MaximumUploadRate = s_uploadKBps * 1024,
                AllowLocalPeerDiscovery = Network,
                ListenEndPoints = new Dictionary<string, IPEndPoint> { ["ipv4"] = listen },
            };
            if (Network) builder.DhtEndPoint = listen;
            else builder.DhtEndPoint = null;
            s_engine = new ClientEngine(builder.ToSettings());
            return s_engine;
        }
    }

    internal static void Release(DownloadEngine user)
    {
        ClientEngine? gone = null;
        lock (s_gate)
        {
            s_users.Remove(user);
            if (s_users.Count == 0 && s_engine is not null) { gone = s_engine; s_engine = null; }
        }
        if (gone is null) return;
        try { gone.StopAllAsync().Wait(TimeSpan.FromSeconds(3)); } catch (Exception e) when (e is not OutOfMemoryException) { }
        try { gone.Dispose(); } catch (Exception e) when (e is not OutOfMemoryException) { }
    }
}
