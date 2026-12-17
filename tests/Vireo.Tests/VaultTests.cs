using System.IO;
using System.Security.Cryptography;
using System.Text;
using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

public class VaultTests
{
    private static string NewFolder()
    {
        var folder = Path.Combine(Path.GetTempPath(), "vireo-vault-" + Guid.NewGuid().ToString("N")[..8]);
        Directory.CreateDirectory(folder);
        return folder;
    }

    [Fact]
    public void Locked_files_have_names_older_versions_never_open()
    {
        var vault = Vault.ForTests(RandomNumberGenerator.GetBytes(32));
        Assert.Equal("session.vault.json", Vault.NameFor("session.json", vault));
        Assert.Equal("visits.vault.log", Vault.NameFor("visits.log", vault));
        Assert.Equal("session.json", Vault.NameFor("session.json", null)); // no vault: the plain name stays
    }

    [Fact]
    public void Private_files_move_to_their_vault_names_once_with_their_step_back()
    {
        var folder = NewFolder();
        Directory.CreateDirectory(Path.Combine(folder, "library"));
        File.WriteAllText(Path.Combine(folder, "session.json"), "now");
        File.WriteAllText(Path.Combine(folder, "session.json.bak"), "before");
        File.WriteAllText(Path.Combine(folder, "habits.json"), "h");
        File.WriteAllText(Path.Combine(folder, "library", "history.json"), "hist");
        File.WriteAllText(Path.Combine(folder, "library", "visits.log"), "v");
        File.WriteAllText(Path.Combine(folder, "settings.json"), "s"); // not private: stays

        Vault.MoveToVaultNames(folder);

        Assert.Equal("now", File.ReadAllText(Path.Combine(folder, "session.vault.json")));
        Assert.Equal("before", File.ReadAllText(Path.Combine(folder, "session.vault.json.bak")));
        Assert.Equal("h", File.ReadAllText(Path.Combine(folder, "habits.vault.json")));
        Assert.Equal("hist", File.ReadAllText(Path.Combine(folder, "library", "history.vault.json")));
        Assert.Equal("v", File.ReadAllText(Path.Combine(folder, "library", "visits.vault.log")));
        Assert.False(File.Exists(Path.Combine(folder, "session.json")));
        Assert.False(File.Exists(Path.Combine(folder, "library", "history.json")));
        Assert.True(File.Exists(Path.Combine(folder, "settings.json")));

        Vault.MoveToVaultNames(folder); // again: nothing changes
        Assert.Equal("now", File.ReadAllText(Path.Combine(folder, "session.vault.json")));
    }

    [Fact]
    public void After_an_older_version_was_used_in_between_its_newer_session_wins_and_nothing_is_lost()
    {
        var folder = NewFolder();
        var locked = Path.Combine(folder, "session.vault.json");
        var plain = Path.Combine(folder, "session.json");
        File.WriteAllText(locked, "from this version");
        File.SetLastWriteTimeUtc(locked, new DateTime(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc));
        File.WriteAllText(plain, "from the older version, later");
        File.SetLastWriteTimeUtc(plain, new DateTime(2026, 12, 5, 10, 0, 0, DateTimeKind.Utc));

        Vault.MoveToVaultNames(folder);

        Assert.Equal("from the older version, later", File.ReadAllText(locked));
        var earlier = Assert.Single(Directory.GetFiles(Path.Combine(folder, "sessions")));
        Assert.Equal("20261201-100000.json", Path.GetFileName(earlier)); // listed among the earlier sessions
        Assert.Equal("from this version", File.ReadAllText(earlier));
        Assert.False(File.Exists(plain));
    }

    [Fact]
    public void An_older_versions_other_files_are_kept_aside_when_the_vault_has_its_own()
    {
        var folder = NewFolder();
        Directory.CreateDirectory(Path.Combine(folder, "library"));
        File.WriteAllText(Path.Combine(folder, "library", "history.vault.json"), "kept");
        File.WriteAllText(Path.Combine(folder, "library", "history.json"), "older");
        File.WriteAllText(Path.Combine(folder, "session.vault.json"), "newer session");
        File.WriteAllText(Path.Combine(folder, "session.json"), "older session");
        File.SetLastWriteTime(Path.Combine(folder, "session.json"), DateTime.Now.AddDays(-1));

        Vault.MoveToVaultNames(folder);

        Assert.Equal("kept", File.ReadAllText(Path.Combine(folder, "library", "history.vault.json")));
        Assert.Single(Directory.GetFiles(Path.Combine(folder, "library"), "history.json.from-older-vireo-*"));
        Assert.Equal("newer session", File.ReadAllText(Path.Combine(folder, "session.vault.json")));
        Assert.Single(Directory.GetFiles(folder, "session.json.from-older-vireo-*"));
    }

    [Fact]
    public void Text_goes_in_locked_and_comes_back_the_same()
    {
        var vault = Vault.ForTests(RandomNumberGenerator.GetBytes(32));
        const string text = "{\"Sites\":{\"mail.example.com\":1}} Ä ✓";
        var locked = vault.Lock(text);
        Assert.True(Vault.IsLocked(locked));
        Assert.DoesNotContain("mail.example.com", Encoding.UTF8.GetString(locked));
        Assert.Equal(text, vault.Unlock(locked));
        // The same text locked twice looks different (a new nonce each time).
        Assert.NotEqual(locked, vault.Lock(text));
    }

    [Fact]
    public void A_changed_byte_is_noticed_never_read_as_something_else()
    {
        var vault = Vault.ForTests(RandomNumberGenerator.GetBytes(32));
        var locked = vault.Lock("history");
        locked[^1] ^= 1;
        Assert.ThrowsAny<CryptographicException>(() => vault.Unlock(locked));
    }

    [Fact]
    public void Another_key_cannot_read_it()
    {
        var locked = Vault.ForTests(RandomNumberGenerator.GetBytes(32)).Lock("history");
        Assert.ThrowsAny<CryptographicException>(() => Vault.ForTests(RandomNumberGenerator.GetBytes(32)).Unlock(locked));
    }

    [Fact]
    public void An_older_plain_file_is_still_read()
    {
        var vault = Vault.ForTests(RandomNumberGenerator.GetBytes(32));
        Assert.Equal("[1,2]", vault.Unlock(Encoding.UTF8.GetBytes("[1,2]")));
    }

    [Fact]
    public void The_key_is_kept_by_windows_and_opens_again()
    {
        var folder = NewFolder();
        try
        {
            var first = Vault.Open(folder);
            var path = Path.Combine(folder, "x.json");
            first.WriteText(path, "secret page");
            Assert.False(first.KeyWasLost);
            // The key file is not the key itself (Windows locked it for this account).
            var keyFile = File.ReadAllBytes(Path.Combine(folder, "vault.key"));
            Assert.True(keyFile.Length > 32);
            var again = Vault.Open(folder);
            Assert.Equal("secret page", again.ReadText(path));
            Assert.False(File.Exists(path + ".tmp"));
        }
        finally { try { Directory.Delete(folder, true); } catch { } }
    }

    [Fact]
    public void A_key_that_cannot_be_opened_is_kept_aside_and_a_new_one_made()
    {
        var folder = NewFolder();
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "vault.key"), [1, 2, 3, 4]); // from another computer, say
            var vault = Vault.Open(folder);
            Assert.True(vault.KeyWasLost);
            Assert.Single(Directory.GetFiles(folder, "vault.key.lost-*"));
            Assert.False(Vault.Open(folder).KeyWasLost);
        }
        finally { try { Directory.Delete(folder, true); } catch { } }
    }

    [Fact]
    public void History_is_written_locked_and_an_old_plain_history_is_locked_on_the_next_save()
    {
        var folder = NewFolder();
        try
        {
            var lib = Path.Combine(folder, "library");
            Directory.CreateDirectory(lib);
            File.WriteAllText(Path.Combine(lib, "history.json"), """[{"Url":"https://private.example/","Title":"Private","LastVisit":"2026-12-01T10:00:00","Visits":1}]""");
            var vault = Vault.ForTests(RandomNumberGenerator.GetBytes(32));
            using (var library = new Library(lib, vault))
            {
                Assert.Equal(1, library.HistoryCount);
                library.Flush();
            }
            var bytes = File.ReadAllBytes(Path.Combine(lib, "history.vault.json")); // written under its vault name, the plain one read first
            Assert.True(Vault.IsLocked(bytes));
            using var back = new Library(lib, vault);
            Assert.Equal(1, back.HistoryCount);
        }
        finally { try { Directory.Delete(folder, true); } catch { } }
    }

    [Fact]
    public void Visits_are_kept_locked_one_line_each_and_go_with_the_history()
    {
        var folder = NewFolder();
        try
        {
            var vault = Vault.ForTests(RandomNumberGenerator.GetBytes(32));
            using var library = new Library(folder, vault);
            var now = DateTime.Now;
            library.LogVisit("https://a.example/1", "A one", "you", "t1", now.AddHours(-2));
            library.LogVisit("https://b.example/", "B", "link", "t1", now.AddMinutes(-30));
            library.LogVisit("https://a.example/2", "A two", "back", "t2", now.AddMinutes(-5));
            var path = Path.Combine(folder, "visits.vault.log");
            int Lines() { try { return File.Exists(path) ? File.ReadAllLines(path).Length : 0; } catch (IOException) { return 0; } } // it may be being written just then
            for (var i = 0; i < 100 && Lines() < 3; i++) Thread.Sleep(20);
            Assert.DoesNotContain("a.example", File.ReadAllText(path));
            Assert.Equal(["https://a.example/1", "https://b.example/", "https://a.example/2"], library.Visits(now.AddDays(-1)).Select(v => v.Url));
            Assert.Equal("back", library.Visits(now.AddMinutes(-10)).Single().How);
            library.RemoveHistorySince(now.AddMinutes(-10));
            Assert.Equal(2, library.Visits(now.AddDays(-1)).Count);
            library.RemoveHistoryOfSite("a.example");
            Assert.Equal(["https://b.example/"], library.Visits(now.AddDays(-1)).Select(v => v.Url));
            File.AppendAllText(path, "not a line\n"); // a power cut mid-line
            Assert.Single(library.Visits(now.AddDays(-1)));
            library.ClearHistory();
            Assert.Empty(library.Visits(now.AddDays(-1)));
        }
        finally { try { Directory.Delete(folder, true); } catch { } }
    }
}
