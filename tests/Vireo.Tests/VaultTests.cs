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
            var bytes = File.ReadAllBytes(Path.Combine(lib, "history.json"));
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
            var path = Path.Combine(folder, "visits.log");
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
