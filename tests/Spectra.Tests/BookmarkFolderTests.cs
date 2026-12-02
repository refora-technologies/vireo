using System.IO;
using Spectra.Services;
using Xunit;

namespace Spectra.Tests;

public class BookmarkFolderTests
{
    private static string Folder() => Path.Combine(AppContext.BaseDirectory, "tmp", Guid.NewGuid().ToString("N"));

    [Fact]
    public void A_file_from_before_folders_loads_with_everything_at_the_top_level()
    {
        var dir = Folder();
        Directory.CreateDirectory(dir);
        try
        {
            // Written by Spectra 1.1: no folders anywhere.
            File.WriteAllText(Path.Combine(dir, "bookmarks.json"), """[{"Url":"https://a.test/","Title":"A","AddedAt":"2025-01-02T10:00:00"},{"Url":"https://b.test/","Title":"B","AddedAt":"2025-01-03T10:00:00"}]""");
            using (var lib = new Library(dir))
            {
                Assert.Equal(["https://a.test/", "https://b.test/"], lib.BookmarksIn("").Select(b => b.Url));
                Assert.Empty(lib.Folders);
                var f = lib.AddFolder("Reading");
                lib.MoveBookmark("https://b.test/", f.Id);
            }
            using var again = new Library(dir);
            var reading = again.Folders.Single();
            Assert.Equal("Reading", reading.Title);
            Assert.Equal("https://b.test/", again.BookmarksIn(reading.Id).Single().Url);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public void Bookmarks_are_edited_moved_and_kept_in_order()
    {
        using var lib = new Library(null);
        lib.AddBookmark("https://a.test/", "A");
        lib.AddBookmark("https://b.test/", "B");
        lib.AddBookmark("https://c.test/", "C");
        lib.MoveBookmark("https://c.test/", "", 0);
        Assert.Equal(["C", "A", "B"], lib.BookmarksIn("").Select(b => b.Title));
        Assert.True(lib.EditBookmark("https://a.test/", "  Apple ", "https://apple.test/", ""));
        Assert.Equal("Apple", lib.Find("https://apple.test/")!.Title);
        Assert.False(lib.IsBookmarked("https://a.test/"));
        Assert.False(lib.EditBookmark("https://apple.test/", "x", "https://b.test/", ""), "an address saved already is not doubled");
        Assert.False(lib.EditBookmark("https://apple.test/", "x", "javascript:alert(1)", ""), "only web addresses");
        lib.AddBookmark("https://b.test/", "B", "no-such-folder");
        Assert.Equal("", lib.Find("https://b.test/")!.Folder);
    }

    [Fact]
    public void A_folder_cannot_go_inside_itself_and_removing_it_can_be_undone()
    {
        using var lib = new Library(null);
        var news = lib.AddFolder("News");
        var tech = lib.AddFolder("Tech", news.Id);
        lib.AddBookmark("https://n.test/", "N", news.Id);
        lib.AddBookmark("https://t.test/", "T", tech.Id);
        lib.AddBookmark("https://top.test/", "Top");
        Assert.False(lib.MoveFolder(news.Id, tech.Id));
        Assert.False(lib.MoveFolder(news.Id, news.Id));
        var removed = lib.RemoveFolder(news.Id)!;
        Assert.Empty(lib.Folders);
        Assert.Equal(["https://top.test/"], lib.Bookmarks.Select(b => b.Url));
        Assert.Equal(2, removed.Folders.Count);
        lib.Restore(removed);
        Assert.Equal(2, lib.Folders.Count);
        Assert.Equal("https://t.test/", lib.BookmarksIn(tech.Id).Single().Url);
        Assert.Equal("News / Tech", lib.FolderPath(tech.Id));
    }

    [Fact]
    public void Exported_bookmarks_come_back_with_their_folders()
    {
        using var lib = new Library(null);
        var news = lib.AddFolder("News & views");
        var tech = lib.AddFolder("Tech", news.Id);
        lib.AddBookmark("https://top.test/?a=1&b=2", "Top \"quoted\"");
        lib.AddBookmark("https://t.test/", "T", tech.Id);
        var html = lib.ExportBookmarks();
        Assert.StartsWith("<!DOCTYPE NETSCAPE-Bookmark-file-1>", html);
        var back = BookmarksFile.Read(html);
        var top = back.Single(b => b.Url == "https://top.test/?a=1&b=2");
        Assert.Equal("Top \"quoted\"", top.Title);
        Assert.Empty(top.Path!);
        Assert.Equal(["News & views", "Tech"], back.Single(b => b.Url == "https://t.test/").Path!);
    }

    [Fact]
    public void A_file_from_another_browser_reads_its_bar_as_the_top_level()
    {
        const string html = """
            <!DOCTYPE NETSCAPE-Bookmark-file-1>
            <DL><p>
                <DT><H3 ADD_DATE="1700000000" PERSONAL_TOOLBAR_FOLDER="true">Bookmarks bar</H3>
                <DL><p>
                    <DT><A HREF="https://bar.test/" ADD_DATE="1700000000">On the bar</A>
                    <DT><H3>Work</H3>
                    <DL><p>
                        <DT><A HREF="https://work.test/">Work page</A>
                    </DL><p>
                </DL><p>
                <DT><H3>Other bookmarks</H3>
                <DL><p>
                    <DT><A HREF="https://other.test/">Other</A>
                    <DT><A HREF="javascript:void(0)">Script</A>
                </DL><p>
            </DL><p>
            """;
        var marks = BookmarksFile.Read(html);
        Assert.Equal(3, marks.Count);
        Assert.Empty(marks[0].Path!);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1700000000).LocalDateTime, marks[0].AddedAt);
        Assert.Equal(["Work"], marks[1].Path!);
        Assert.Equal(["Other bookmarks"], marks[2].Path!);
    }

    [Fact]
    public void History_can_be_cleared_for_a_time_range_or_one_site()
    {
        using var lib = new Library(null);
        var now = DateTime.Now;
        lib.Visit("https://old.test/", "Old", now.AddDays(-3));
        lib.Visit("https://recent.test/", "Recent", now.AddMinutes(-10));
        lib.Visit("https://www.shop.test/a", "Shop A", now.AddDays(-2));
        lib.Visit("https://m.shop.test/b", "Shop B", now.AddDays(-2));
        lib.Visit("https://notshop.test/", "Not shop", now.AddDays(-2.5));
        Assert.Equal(1, lib.RemoveHistorySince(Library.RangeStart("hour", now)!.Value));
        Assert.Equal(2, lib.RemoveHistoryOfSite("shop.test"));
        Assert.Equal(["https://notshop.test/", "https://old.test/"], lib.History.Select(h => h.Url));
        Assert.Null(Library.RangeStart("all", now));
        Assert.Equal(now.Date, Library.RangeStart("today", now));
    }
}
