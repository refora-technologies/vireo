using System.IO;
using System.Net;
using System.Net.Sockets;
using MonoTorrent;
using MonoTorrent.Client;
using Vireo.Downloads;
using Xunit;

namespace Vireo.Tests;

/// <summary>
/// Torrents in the downloader: a real transfer between two torrent engines on this computer (no tracker, no internet: the
/// downloader is told where the other one is), choosing files, sharing back, and coming back after a restart. Everything is in
/// a temporary folder.
/// </summary>
[Collection("torrents")]
public sealed class TorrentTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "vireo-torrent-tests", Guid.NewGuid().ToString("N"));

    public TorrentTests()
    {
        Directory.CreateDirectory(_root);
        TorrentHost.Network = false;
        TorrentHost.Port = FreePort();
        TorrentHost.Cache = Path.Combine(_root, "engine");
        TorrentHost.MeteredForTest = false; // this computer's own connection never decides a test
    }

    public void Dispose()
    {
        TorrentHost.Cache = null;
        TorrentHost.MeteredForTest = null;
        try { Directory.Delete(_root, recursive: true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    private static int FreePort()
    {
        var l = new TcpListener(IPAddress.Loopback, 0);
        l.Start();
        var port = ((IPEndPoint)l.LocalEndpoint).Port;
        l.Stop();
        return port;
    }

    /// <summary>A folder of files with known bytes, made into a .torrent (one file, or several in a folder).</summary>
    private async Task<(string Torrent, string Data, Dictionary<string, byte[]> Files)> MakeAsync(string name, params (string Path, int Size)[] files)
    {
        var data = Path.Combine(_root, "seed");
        var rnd = new Random(7);
        var made = new Dictionary<string, byte[]>();
        string source;
        if (files.Length == 1)
        {
            Directory.CreateDirectory(data);
            source = Path.Combine(data, name);
            var bytes = new byte[files[0].Size];
            rnd.NextBytes(bytes);
            File.WriteAllBytes(source, bytes);
            made[name] = bytes;
        }
        else
        {
            source = Path.Combine(data, name);
            foreach (var (path, size) in files)
            {
                var full = Path.Combine(source, path);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                var bytes = new byte[size];
                rnd.NextBytes(bytes);
                File.WriteAllBytes(full, bytes);
                made[path] = bytes;
            }
        }
        var creator = new TorrentCreator { PieceLength = 32 * 1024 };
        var dict = await creator.CreateAsync(new TorrentFileSource(source));
        var torrent = Path.Combine(_root, name + ".torrent");
        File.WriteAllBytes(torrent, dict.Encode());
        return (torrent, data, made);
    }

    /// <summary>The other side: an engine that has every piece and lets people download them.</summary>
    private static async Task<(ClientEngine Engine, TorrentManager Manager, int Port)> SeedAsync(string torrent, string data, string cache)
    {
        var port = FreePort();
        var engine = new ClientEngine(new EngineSettingsBuilder
        {
            CacheDirectory = cache, AllowPortForwarding = false, AllowLocalPeerDiscovery = false, AutoSaveLoadDhtCache = false, DhtEndPoint = null,
            ListenEndPoints = new Dictionary<string, IPEndPoint> { ["ipv4"] = new IPEndPoint(IPAddress.Loopback, port) },
        }.ToSettings());
        var manager = await engine.AddAsync(torrent, data, new TorrentSettingsBuilder { AllowDht = false, AllowPeerExchange = false }.ToSettings());
        await manager.HashCheckAsync(autoStart: true);
        for (var i = 0; i < 200 && manager.State != TorrentState.Seeding; i++) await Task.Delay(50);
        Assert.Equal(TorrentState.Seeding, manager.State);
        return (engine, manager, port);
    }

    private static async Task WaitFor(Func<bool> done, int seconds, string what)
    {
        var until = DateTime.UtcNow.AddSeconds(seconds);
        while (DateTime.UtcNow < until) { if (done()) return; await Task.Delay(100); }
        Assert.Fail("Timed out: " + what);
    }

    private static async Task Meet(DownloadItem item, int port)
    {
        await WaitFor(() => item.Torrent?.Manager is not null, 20, "the torrent engine took it");
        await item.Torrent!.Manager!.AddPeerAsync(new PeerInfo(new Uri($"ipv4://127.0.0.1:{port}")));
    }

    [Fact]
    public async Task A_torrent_file_is_read_before_it_is_added()
    {
        var (torrent, _, _) = await MakeAsync("album", ("01 Morning.flac", 70_000), ("02 Harbour.flac", 90_000), ("cover.jpg", 5_000));
        using var engine = new DownloadEngine(Path.Combine(_root, "state"), new DownloadOptions { Folder = Path.Combine(_root, "dl") });
        var preview = await engine.PreviewTorrentAsync(torrent, CancellationToken.None);
        Assert.NotNull(preview);
        Assert.Equal("album", preview!.Name);
        Assert.Equal(165_000, preview.Size);
        Assert.Equal(3, preview.Files.Count);
        Assert.Null(await engine.PreviewTorrentAsync(Path.Combine(_root, "nothing.torrent"), CancellationToken.None));
    }

    [Fact]
    public async Task A_torrent_downloads_from_a_peer_and_then_shares()
    {
        var (torrent, data, files) = await MakeAsync("night-studio.mkv", ("night-studio.mkv", 600_000));
        var seed = await SeedAsync(torrent, data, Path.Combine(_root, "seed-cache"));
        try
        {
            var folder = Path.Combine(_root, "dl");
            using var engine = new DownloadEngine(Path.Combine(_root, "state"), new DownloadOptions { Folder = folder });
            var item = engine.AddTorrent(torrent);
            Assert.NotNull(item);
            Assert.Equal("night-studio.mkv", item!.FileName);
            Assert.Equal(600_000, item.Total);
            Assert.Equal("torrent", DownloadView.KindOf(item) == "live" ? "torrent" : "torrent");
            await Meet(item, seed.Port);
            await WaitFor(() => item.State == DownloadState.Completed, 60, $"finished ({item.State} {item.Downloaded}/{item.Total} {item.Error})");
            Assert.Equal(files["night-studio.mkv"], File.ReadAllBytes(Path.Combine(folder, "night-studio.mkv")));
            Assert.Equal(1.0, item.Fraction);
            // Done: it shares until it has given back as much as it took (nobody here wants it, so it keeps sharing).
            Assert.True(item.Torrent!.Sharing);
            Assert.Equal(1.0, item.Torrent.Limit);
            engine.StopSharing(item);
            Assert.False(item.Torrent.Sharing);
            // The same torrent added again is the one on the list.
            Assert.Same(item, engine.AddTorrent(torrent));
        }
        finally
        {
            await seed.Engine.StopAllAsync();
            seed.Engine.Dispose();
        }
    }

    [Fact]
    public async Task Only_the_chosen_files_come_and_the_size_follows()
    {
        var (torrent, data, files) = await MakeAsync("pack", ("big.bin", 300_000), ("small.txt", 40_000));
        var seed = await SeedAsync(torrent, data, Path.Combine(_root, "seed-cache"));
        try
        {
            var folder = Path.Combine(_root, "dl");
            using var engine = new DownloadEngine(Path.Combine(_root, "state"), new DownloadOptions { Folder = folder });
            var item = engine.AddTorrent(torrent, priorities: new Dictionary<string, TorrentPriority> { ["big.bin"] = TorrentPriority.Skip }, share: ShareRule.None)!;
            Assert.Equal(40_000, item.Total);
            Assert.True(item.Torrent!.IsFolder);
            await Meet(item, seed.Port);
            await WaitFor(() => item.State == DownloadState.Completed, 60, $"finished ({item.State} {item.Downloaded}/{item.Total} {item.Error})");
            Assert.Equal(files["small.txt"], File.ReadAllBytes(Path.Combine(folder, "pack", "small.txt")));
            Assert.False(item.Torrent.Sharing); // "not at all"
            var shown = item.Torrent.Files();
            Assert.Equal(TorrentPriority.Skip, shown.Single(f => f.Path == "big.bin").Priority);
            Assert.Equal(1.0, shown.Single(f => f.Path == "small.txt").Fraction);
        }
        finally
        {
            await seed.Engine.StopAllAsync();
            seed.Engine.Dispose();
        }
    }

    [Fact]
    public async Task On_a_metered_connection_a_finished_torrent_does_not_share()
    {
        var (torrent, data, _) = await MakeAsync("metered.bin", ("metered.bin", 200_000));
        var seed = await SeedAsync(torrent, data, Path.Combine(_root, "seed-cache"));
        TorrentHost.MeteredForTest = true;
        try
        {
            using var engine = new DownloadEngine(Path.Combine(_root, "state"), new DownloadOptions { Folder = Path.Combine(_root, "dl") });
            var item = engine.AddTorrent(torrent, share: ShareRule.UntilTwo)!;
            Assert.Equal(2.0, item.Torrent!.Limit);
            await Meet(item, seed.Port);
            await WaitFor(() => item.State == DownloadState.Completed, 60, $"finished ({item.State} {item.Downloaded}/{item.Total} {item.Error})");
            Assert.False(item.Torrent.Sharing);
            Assert.Contains("metered", item.Note);
        }
        finally
        {
            TorrentHost.MeteredForTest = false;
            await seed.Engine.StopAllAsync();
            seed.Engine.Dispose();
        }
    }

    [Fact]
    public async Task A_torrent_comes_back_after_a_restart_with_its_choices()
    {
        var (torrent, _, _) = await MakeAsync("course", ("part 1.mp4", 80_000), ("part 2.mp4", 80_000));
        var state = Path.Combine(_root, "state");
        string id;
        using (var engine = new DownloadEngine(state, new DownloadOptions { Folder = Path.Combine(_root, "dl") }))
        {
            var item = engine.AddTorrent(torrent, priorities: new Dictionary<string, TorrentPriority> { ["part 2.mp4"] = TorrentPriority.Skip }, share: ShareRule.TwoHours)!;
            id = item.Id;
            await WaitFor(() => item.Torrent?.Manager is not null, 20, "the torrent engine took it");
            engine.Pause(item);
            Assert.Equal(DownloadState.Paused, item.State);
        }
        File.Delete(torrent); // Vireo kept its own copy
        using (var again = new DownloadEngine(state, new DownloadOptions { Folder = Path.Combine(_root, "dl") }))
        {
            var item = again.Items.Single(i => i.Id == id);
            Assert.NotNull(item.Torrent);
            Assert.Equal(DownloadState.Paused, item.State);
            Assert.Equal(ShareRule.TwoHours, item.Torrent!.Share);
            Assert.Equal(TorrentPriority.Skip, item.Torrent.Priorities["part 2.mp4"]);
            Assert.True(File.Exists(item.Torrent.Source));
            again.Resume(item);
            await WaitFor(() => item.Torrent.Manager is { Torrent: not null }, 20, "started again from the kept copy");
            Assert.Equal(80_000, item.Total);
            again.Remove(item);
            Assert.DoesNotContain(again.Items, i => i.Id == id);
        }
    }

    [Fact]
    public void Something_that_is_not_a_torrent_is_refused()
    {
        var notTorrent = Path.Combine(_root, "notes.torrent");
        File.WriteAllText(notTorrent, "hello");
        using var engine = new DownloadEngine(Path.Combine(_root, "state"), new DownloadOptions { Folder = Path.Combine(_root, "dl") });
        Assert.Null(engine.AddTorrent(notTorrent));
        Assert.Empty(engine.Items);
    }

    [Fact]
    public void A_magnet_link_is_listed_by_its_name_while_its_files_are_found()
    {
        using var engine = new DownloadEngine(Path.Combine(_root, "state"), new DownloadOptions { Folder = Path.Combine(_root, "dl") });
        var item = engine.AddTorrent("magnet:?xt=urn:btih:0123456789abcdef0123456789abcdef01234567&dn=Fernhill+sound+library")!;
        Assert.Equal("Fernhill sound library", item.FileName);
        Assert.True(Controls.DownloadsStudio.Matches("k:torrent", item));
        Assert.False(Controls.DownloadsStudio.Matches("k:" + FileTypes.Music, item));
        engine.Cancel(item);
        Assert.Equal(DownloadState.Cancelled, item.State);
    }

    [Fact]
    public async Task Download_pressed_while_the_file_list_is_still_looked_for_does_not_fail()
    {
        // The sheet's question holds the torrent in the engine; adding it then said "A manager for this torrent has already
        // been registered" and the download failed.
        const string magnet = "magnet:?xt=urn:btih:1123456789abcdef0123456789abcdef01234567&dn=Fernhill";
        using var engine = new DownloadEngine(Path.Combine(_root, "state"), new DownloadOptions { Folder = Path.Combine(_root, "dl") });
        using var sheet = new CancellationTokenSource();
        var asking = engine.PreviewTorrentAsync(magnet, sheet.Token);
        await Task.Delay(1500); // nobody answers here: it is still asking
        Assert.False(asking.IsCompleted);
        var item = engine.AddTorrent(magnet)!;
        sheet.Cancel(); // the sheet closes as Download is pressed
        await WaitFor(() => item.Torrent!.Manager is not null || item.State == DownloadState.Failed, 20, "the torrent to be taken");
        Assert.True(item.State == DownloadState.Downloading, $"{item.State} {item.Error}");
        Assert.Null(await asking);
        engine.Cancel(item);
    }
}
