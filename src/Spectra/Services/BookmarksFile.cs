using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Spectra.Services;

/// <summary>
/// The bookmarks file every browser can export and import (the "Netscape" bookmarks.html format), with its folders.
/// Used on both the computer and the phone.
/// </summary>
public static partial class BookmarksFile
{
    // In document order: a folder's name, the start or end of a list, or a link.
    [GeneratedRegex("""<H3([^>]*)>(.*?)</H3>|<DL\b[^>]*>|</DL\s*>|<A\s+([^>]*?)>(.*?)</A>""", RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex Token();
    [GeneratedRegex("""HREF\s*=\s*"([^"]+)"|HREF\s*=\s*'([^']+)'""", RegexOptions.IgnoreCase)]
    private static partial Regex Href();
    [GeneratedRegex("""ADD_DATE\s*=\s*"?(\d+)""", RegexOptions.IgnoreCase)]
    private static partial Regex AddDate();
    [GeneratedRegex("<[^>]+>")]
    private static partial Regex Tags();

    /// <summary>
    /// The bookmarks in a file, each with the names of the folders it was in (<see cref="Bookmark.Path"/>). The other
    /// browser's bookmarks bar is the top level here (Spectra's top level is its bar).
    /// </summary>
    public static List<Bookmark> Read(string html)
    {
        var list = new List<Bookmark>();
        var stack = new List<string?>(); // the folders the reader is in; null for a list with no name (the file's outer list, the bar)
        string? pending = null;
        var pendingIsBar = false;
        foreach (Match m in Token().Matches(html))
        {
            var t = m.Value;
            if (m.Groups[2].Success && t.StartsWith("<H3", StringComparison.OrdinalIgnoreCase))
            {
                pending = Text(m.Groups[2].Value);
                pendingIsBar = m.Groups[1].Value.Contains("PERSONAL_TOOLBAR_FOLDER", StringComparison.OrdinalIgnoreCase);
            }
            else if (t.StartsWith("</DL", StringComparison.OrdinalIgnoreCase)) { if (stack.Count > 0) stack.RemoveAt(stack.Count - 1); }
            else if (t.StartsWith("<DL", StringComparison.OrdinalIgnoreCase))
            {
                stack.Add(pendingIsBar ? null : pending);
                pending = null; pendingIsBar = false;
            }
            else if (m.Groups[3].Success)
            {
                var attrs = m.Groups[3].Value;
                var href = Href().Match(attrs);
                if (!href.Success) continue;
                var url = WebUtility.HtmlDecode(href.Groups[1].Success ? href.Groups[1].Value : href.Groups[2].Value).Trim();
                if (!url.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)) continue;
                var title = Text(m.Groups[4].Value);
                var when = AddDate().Match(attrs) is { Success: true } d && long.TryParse(d.Groups[1].Value, out var s) && s > 0 && s < 253402300799
                    ? DateTimeOffset.FromUnixTimeSeconds(s).LocalDateTime : DateTime.Now;
                list.Add(new Bookmark(url, title.Length == 0 ? url : title, when) { Path = [.. stack.OfType<string>()] });
            }
        }
        return list;
    }

    /// <summary>A bookmarks.html with every folder and bookmark, the top level first.</summary>
    public static string Write(IReadOnlyList<BookmarkFolder> folders, IReadOnlyList<Bookmark> bookmarks)
    {
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE NETSCAPE-Bookmark-file-1>\n<!-- This is an automatically generated file.\n     It will be read and overwritten.\n     DO NOT EDIT! -->\n");
        sb.Append("<META HTTP-EQUIV=\"Content-Type\" CONTENT=\"text/html; charset=UTF-8\">\n<TITLE>Bookmarks</TITLE>\n<H1>Bookmarks</H1>\n<DL><p>\n");
        var seen = new HashSet<string>();
        void Folder(string id, int depth)
        {
            if (!seen.Add(id) || depth > 32) return; // a broken file can never loop
            var pad = new string(' ', depth * 4);
            foreach (var b in bookmarks.Where(b => b.Folder == id))
                sb.Append(pad).Append("<DT><A HREF=\"").Append(WebUtility.HtmlEncode(b.Url)).Append("\" ADD_DATE=\"")
                  .Append(new DateTimeOffset(b.AddedAt).ToUnixTimeSeconds()).Append("\">").Append(WebUtility.HtmlEncode(b.Title)).Append("</A>\n");
            foreach (var f in folders.Where(f => f.Parent == id))
            {
                sb.Append(pad).Append("<DT><H3 ADD_DATE=\"").Append(new DateTimeOffset(f.AddedAt).ToUnixTimeSeconds()).Append("\">")
                  .Append(WebUtility.HtmlEncode(f.Title)).Append("</H3>\n").Append(pad).Append("<DL><p>\n");
                Folder(f.Id, depth + 1);
                sb.Append(pad).Append("</DL><p>\n");
            }
        }
        Folder("", 1);
        sb.Append("</DL><p>\n");
        return sb.ToString();
    }

    private static string Text(string html) => WebUtility.HtmlDecode(Tags().Replace(html, "")).Trim();
}
