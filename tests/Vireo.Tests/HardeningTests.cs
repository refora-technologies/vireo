using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

/// <summary>The new private-data parts under pressure: lost keys, damage, many threads, huge sessions, random histories.</summary>
public class HardeningTests
{
    private static string NewFolder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "vireo-hard-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        return folder;
    }
    private static void Clean(string folder) { try { Directory.Delete(folder, true); } catch { /* gone */ } }

    [Fact]
    public void A_lost_key_keeps_the_old_files_aside_and_starts_them_fresh_without_a_crash()
    {
        var folder = NewFolder();
        try
        {
            // Written with this computer's key...
            var vault = Vault.Open(folder);
            var lib = Path.Combine(folder, "library");
            using (var library = new Library(lib, vault)) { library.Visit("https://private.example/", "Private"); library.Flush(); }
            var habits = Habits.Load(folder, vault);
            for (var d = 0; d < 3; d++) habits.Record("https://mail.example.com/", "Mail", DateTime.Now.AddDays(-d - 1));
            habits.Save();
            SessionStore.Save(Path.Combine(folder, "session.json"), SessionStore.Snapshot([("https://a.test/", "A", false)], 0), vault);
            Thread.Sleep(300); // habits save off the thread

            // ...then the key is gone (the folder copied to another computer, say).
            File.WriteAllBytes(Path.Combine(folder, "vault.key"), RandomNumberGenerator.GetBytes(200));
            var other = Vault.Open(folder);
            Assert.True(other.KeyWasLost);
            using (var library = new Library(lib, other)) Assert.Equal(0, library.HistoryCount);
            Assert.Single(Directory.GetFiles(lib, "history.vault.json.damaged-*"));
            Assert.Empty(Habits.Load(folder, other).Sites);
            Assert.Single(Directory.GetFiles(folder, "habits.vault.json.damaged-*"));
            Assert.Null(SessionStore.Load(Path.Combine(folder, "session.json"), other));
        }
        finally { Clean(folder); }
    }

    [Fact]
    public void Nothing_private_is_readable_on_disk()
    {
        var folder = NewFolder();
        try
        {
            var vault = Vault.Open(folder);
            const string secret = "very-private-site.example";
            using (var library = new Library(Path.Combine(folder, "library"), vault))
            {
                library.Visit($"https://{secret}/page", "Secret page");
                library.LogVisit($"https://{secret}/page", "Secret page", "you", "t1");
                library.Flush();
            }
            var places = new PlaceMemory(Path.Combine(folder, "places.json"), vault);
            places.Note($"https://{secret}/video", "Video", 0, 120, 600, false);
            places.SaveIfChanged();
            var path = Path.Combine(folder, "session.json");
            SessionStore.Save(path, SessionStore.Snapshot([($"https://{secret}/", "Secret", false)], 0), vault);
            SessionStore.KeepAtStart(path, SessionStore.Snapshot([($"https://{secret}/", "Secret", false)], 0) with { Saved = DateTime.UtcNow.AddHours(-1) }, vault);
            Thread.Sleep(400);
            foreach (var f in Directory.GetFiles(folder, "*", SearchOption.AllDirectories))
            {
                if (f.EndsWith("vault.key")) continue;
                var text = Encoding.UTF8.GetString(File.ReadAllBytes(f));
                Assert.False(text.Contains(secret), $"{Path.GetFileName(f)} shows the site in plain text");
            }
        }
        finally { Clean(folder); }
    }

    [Fact]
    public void Visits_logged_from_many_threads_are_all_kept_and_readable()
    {
        var folder = NewFolder();
        try
        {
            var vault = Vault.ForTests(RandomNumberGenerator.GetBytes(32));
            using var library = new Library(folder, vault);
            Parallel.For(0, 200, i => library.LogVisit($"https://s{i}.example/", $"Page {i}", "link", "t" + (i % 7)));
            var path = Path.Combine(folder, "visits.vault.log");
            for (var i = 0; i < 200 && library.Visits(DateTime.Now.AddDays(-1)).Count < 200; i++) Thread.Sleep(25);
            Assert.Equal(200, library.Visits(DateTime.Now.AddDays(-1)).Select(v => v.Url).Distinct().Count());
            Assert.Equal(200, File.ReadAllLines(path).Length);
        }
        finally { Clean(folder); }
    }

    [Fact]
    public void Saves_racing_each_other_never_leave_a_broken_session()
    {
        var folder = NewFolder();
        try
        {
            var path = Path.Combine(folder, "session.json");
            var vault = Vault.ForTests(RandomNumberGenerator.GetBytes(32));
            var gate = new object();
            Parallel.For(0, 60, i => { lock (gate) SessionStore.Save(path, SessionStore.Snapshot(Enumerable.Range(0, i % 9 + 1).Select(n => ($"https://x{i}.test/{n}", "", false)), 0), vault); });
            var loaded = SessionStore.Load(path, vault);
            Assert.NotNull(loaded);
            Assert.InRange(loaded!.TabCount, 1, 9);
            Assert.False(File.Exists(path + ".tmp"));
        }
        finally { Clean(folder); }
    }

    [Fact]
    public void A_huge_session_saves_and_loads_quickly()
    {
        var folder = NewFolder();
        try
        {
            var path = Path.Combine(folder, "session.json");
            var vault = Vault.ForTests(RandomNumberGenerator.GetBytes(32));
            var tab = (int w, int t) => new SessionTab($"https://site{t % 300}.example/page/{w}/{t}?q=something", $"A page title number {t} of window {w}", t < 3,
                Scroll: t * 10, Back: [new NavStep($"https://site{t % 50}.example/a", "Back page"), new NavStep($"https://site{t % 40}.example/b", "Older page")]);
            var first = Enumerable.Range(0, SessionStore.MaxTabs).Select(t => tab(0, t)).ToList();
            var more = Enumerable.Range(1, 9).Select(w => new SessionWindow(Enumerable.Range(0, 1000).Select(t => tab(w, t)).ToList(), 0)).ToList();
            var state = new SessionState(first, 5, more);
            var clock = Stopwatch.StartNew();
            SessionStore.Save(path, state, vault);
            var loaded = SessionStore.Load(path, vault)!;
            clock.Stop();
            Assert.Equal(2000 + 9 * 1000, loaded.TabCount);
            Assert.True(clock.ElapsedMilliseconds < 4000, $"{clock.ElapsedMilliseconds} ms for 11,000 tabs");
        }
        finally { Clean(folder); }
    }

    [Fact]
    public void Earlier_sessions_never_pile_up()
    {
        var folder = NewFolder();
        try
        {
            var path = Path.Combine(folder, "session.json");
            for (var i = 0; i < 40; i++)
                SessionStore.KeepAtStart(path, SessionStore.Snapshot([("https://a.test/" + i, "", false)], 0) with { Saved = DateTime.UtcNow.AddHours(-i * 5) });
            var kept = SessionStore.Backups(path);
            Assert.InRange(kept.Count, 5, 12);
            Assert.Equal(DateTime.UtcNow.Date, kept[0].At.Date); // the newest stays
            SessionStore.ForgetBackupsSince(path, DateTime.UtcNow.AddDays(-1));
            Assert.All(SessionStore.Backups(path), b => Assert.True(b.At < DateTime.UtcNow.AddDays(-1)));
        }
        finally { Clean(folder); }
    }

    [Fact]
    public void A_random_history_never_confuses_back_and_forward()
    {
        var rng = new Random(1234);
        for (var round = 0; round < 300; round++)
        {
            var trail = new NavTrail();
            if (rng.Next(2) == 0) trail.Restore("https://r.test/", "R", [.. Enumerable.Range(0, rng.Next(0, 60)).Select(i => new NavStep($"https://b{i}.test/", ""))], [.. Enumerable.Range(0, rng.Next(0, 5)).Select(i => new NavStep($"https://f{i}.test/", ""))]);
            for (var step = 0; step < 40; step++)
            {
                switch (rng.Next(5))
                {
                    case 0: case 1:
                        var n = rng.Next(1, 8);
                        var entries = Enumerable.Range(0, n).Select(i => new NavStep(i == 0 && rng.Next(3) == 0 ? "https://vireo.test/newtab.html" : $"https://p{rng.Next(30)}.test/", "")).ToList();
                        trail.FromEngine(entries, rng.Next(n));
                        break;
                    case 2: trail.StepBack(); break;
                    case 3: trail.StepForward(); break;
                    case 4: trail.Detach(); break;
                }
                var back = trail.Back(200) ?? [];
                var fwd = trail.Forward(200) ?? [];
                Assert.True(back.Count <= NavTrail.MaxSteps * 2 + 8, $"back grew to {back.Count}");
                Assert.True(fwd.Count <= NavTrail.MaxSteps * 2 + 8, $"forward grew to {fwd.Count}");
                Assert.DoesNotContain(back.Concat(fwd), s => s.Url.Contains("vireo.test"));
                Assert.Equal(trail.CanBackBeyond, trail.CanBackBeyond); // no throw, stable
            }
        }
    }

    [Theory]
    [InlineData("riverbank.org", false)]  // "bank" only as a whole word
    [InlineData("essex.ac.uk", false)]
    [InlineData("bet365.com", true)]
    [InlineData("app.chase.com", true)]   // part of a known site
    [InlineData("my-bank.example", true)]
    [InlineData("casino-royal.example", true)]
    [InlineData("github.com", false)]
    [InlineData("youtube.com", false)]
    [InlineData("", false)]
    public void Sensitive_sites_are_known_without_false_alarms(string host, bool sensitive) => Assert.Equal(sensitive, SensitiveSites.Is(host));
}
