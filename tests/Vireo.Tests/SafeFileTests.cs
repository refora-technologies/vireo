using System.IO;
using Vireo.Services;
using Xunit;

namespace Vireo.Tests;

public class SafeFileTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "vireo-safefile-" + Guid.NewGuid().ToString("N"));

    public SafeFileTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void A_file_locked_for_a_moment_is_still_read()
    {
        var path = Path.Combine(_dir, "bookmarks.json");
        File.WriteAllText(path, "[1,2,3]");
        var held = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        // Let go from a thread of its own: a pool task can start late on a busy computer (past the reader's 600 ms wait).
        new Thread(() => { Thread.Sleep(150); held.Dispose(); }) { IsBackground = true }.Start();

        Assert.Equal("[1,2,3]", SafeFile.ReadText(path));
    }

    [Fact]
    public void A_missing_file_is_the_fallback_and_nothing_is_kept()
    {
        var path = Path.Combine(_dir, "none.json");
        Assert.Equal(7, SafeFile.Read(path, int.Parse, () => 7));
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public void A_damaged_library_starts_empty_but_its_bookmarks_are_kept_aside_before_any_save()
    {
        var bookmarks = Path.Combine(_dir, "bookmarks.json");
        File.WriteAllText(bookmarks, "[{\"Url\":\"https://keep.test/\",\"Title\":\"Keep me\" ... damaged");
        using (var lib = new Library(_dir))
        {
            Assert.Empty(lib.Bookmarks);
            lib.ToggleBookmark("https://new.test/", "New");
            lib.Flush();
        }
        var kept = Directory.GetFiles(_dir, "bookmarks.json.damaged-*");
        Assert.Single(kept);
        Assert.Contains("keep.test", File.ReadAllText(kept[0]));
    }

    [Fact]
    public void A_copy_kept_aside_is_never_written_over()
    {
        var path = Path.Combine(_dir, "apps.json");
        File.WriteAllText(path, "one");
        var first = SafeFile.KeepDamaged(path);
        File.WriteAllText(path, "two");
        var second = SafeFile.KeepDamaged(path);
        Assert.NotNull(first);
        Assert.NotEqual(first, second);
        Assert.Equal("one", File.ReadAllText(first!));
        Assert.Equal("two", File.ReadAllText(second!));
    }
}
