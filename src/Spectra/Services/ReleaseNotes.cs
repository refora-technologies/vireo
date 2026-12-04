using System.IO;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace Spectra.Services;

/// <summary>
/// Release notes as GitHub keeps them (Markdown), read into a few kinds of block Spectra draws itself: headings, points and
/// paragraphs, with bold, code and link text inside them. No Markdown library, and nothing from the notes ever runs: it is
/// all text. The title line and everything from "## Installation" on are left out (they are for the release page).
/// Shared by the desktop and the phone.
/// </summary>
public static partial class ReleaseNotes
{
    public enum Kind { Heading, Point, Paragraph }

    public sealed record Span(string Text, bool Bold = false, bool Code = false);

    public sealed record Block(Kind Kind, IReadOnlyList<Span> Spans)
    {
        public string Text => string.Concat(Spans.Select(s => s.Text));
    }

    public static List<Block> Parse(string? markdown)
    {
        var blocks = new List<Block>();
        if (string.IsNullOrWhiteSpace(markdown)) return blocks;
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var paragraph = new StringBuilder();
        Kind? open = null;
        void Flush()
        {
            if (paragraph.Length > 0 && open is { } k) blocks.Add(new Block(k, Inline(paragraph.ToString().Trim())));
            paragraph.Clear();
            open = null;
        }
        var first = true;
        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            var trimmed = line.TrimStart();
            if (first && trimmed.Length == 0) continue;
            if (first && trimmed.StartsWith("# ", StringComparison.Ordinal)) { first = false; continue; } // the title
            first = false;
            if (HeadingLine().Match(trimmed) is { Success: true } h)
            {
                Flush();
                var text = h.Groups[1].Value.Trim();
                if (text.StartsWith("Installation", StringComparison.OrdinalIgnoreCase) || text.StartsWith("Install", StringComparison.OrdinalIgnoreCase)) break;
                blocks.Add(new Block(Kind.Heading, Inline(text)));
                continue;
            }
            if (trimmed.Length == 0) { Flush(); continue; }
            if (PointLine().Match(line) is { Success: true } p && p.Groups[1].Value.Length <= 1)
            {
                Flush();
                open = Kind.Point;
                paragraph.Append(p.Groups[2].Value);
                continue;
            }
            // A line under a point (indented) or under a paragraph carries on that block.
            if (open is null) open = Kind.Paragraph;
            paragraph.Append(' ').Append(trimmed);
        }
        Flush();
        return blocks;
    }

    /// <summary>The words of a few points (for "What's new").</summary>
    /// The first point of each section first (so they cover different things), then the rest in order.
    /// <paramref name="first"/>: sections whose points come before all others (the phone's own, on the phone);
    /// <paramref name="skip"/>: sections left out (the phone's, on the desktop).
    public static List<string> Highlights(IEnumerable<Block> blocks, int count, IReadOnlyCollection<string>? first = null, IReadOnlyCollection<string>? skip = null)
    {
        var preferred = new List<string>();
        var firsts = new List<string>();
        var others = new List<string>();
        var fresh = true;
        var section = "";
        foreach (var b in blocks)
        {
            if (b.Kind == Kind.Heading) { fresh = true; section = b.Text.Trim(); continue; }
            if (b.Kind != Kind.Point) continue;
            if (skip?.Contains(section, StringComparer.OrdinalIgnoreCase) == true) continue;
            if (first?.Contains(section, StringComparer.OrdinalIgnoreCase) == true) { preferred.Add(b.Text); continue; }
            (fresh ? firsts : others).Add(b.Text);
            fresh = false;
        }
        return preferred.Concat(firsts).Concat(others).Take(count).ToList();
    }

    /// <summary>The notes as plain, safe HTML (h4, ul/li, p, b, code) for Spectra's own pages.</summary>
    public static string ToHtml(IEnumerable<Block> blocks)
    {
        var sb = new StringBuilder();
        var inList = false;
        foreach (var b in blocks)
        {
            if (b.Kind != Kind.Point && inList) { sb.Append("</ul>"); inList = false; }
            switch (b.Kind)
            {
                case Kind.Heading: sb.Append("<h4>").Append(Spans(b)).Append("</h4>"); break;
                case Kind.Paragraph: sb.Append("<p>").Append(Spans(b)).Append("</p>"); break;
                default:
                    if (!inList) { sb.Append("<ul>"); inList = true; }
                    sb.Append("<li>").Append(Spans(b)).Append("</li>");
                    break;
            }
        }
        if (inList) sb.Append("</ul>");
        return sb.ToString();
    }

    private static string Spans(Block b) => string.Concat(b.Spans.Select(s =>
        s.Code ? $"<code>{WebUtility.HtmlEncode(s.Text)}</code>" : s.Bold ? $"<b>{WebUtility.HtmlEncode(s.Text)}</b>" : WebUtility.HtmlEncode(s.Text)));

    /// <summary>Bold (**…**), code (`…`) and links ([words](address): only the words are kept).</summary>
    internal static List<Span> Inline(string text)
    {
        text = LinkText().Replace(text, "$1");
        var spans = new List<Span>();
        var i = 0;
        var plain = new StringBuilder();
        void Plain() { if (plain.Length > 0) { spans.Add(new Span(plain.ToString())); plain.Clear(); } }
        while (i < text.Length)
        {
            if (text[i] == '`' && text.IndexOf('`', i + 1) is var end && end > i)
            {
                Plain();
                spans.Add(new Span(text[(i + 1)..end], Code: true));
                i = end + 1;
            }
            else if (i + 1 < text.Length && text[i] == '*' && text[i + 1] == '*' && text.IndexOf("**", i + 2, StringComparison.Ordinal) is var close && close > i + 1)
            {
                Plain();
                spans.Add(new Span(text[(i + 2)..close], Bold: true));
                i = close + 2;
            }
            else plain.Append(text[i++]);
        }
        Plain();
        return spans;
    }

    /// <summary>The notes of the version this app is (built into it), or null.</summary>
    public static string? Bundled()
    {
        try
        {
            using var s = typeof(ReleaseNotes).Assembly.GetManifestResourceStream("WhatsNew.md");
            if (s is null) return null;
            using var r = new StreamReader(s);
            return r.ReadToEnd();
        }
        catch { return null; }
    }

    [GeneratedRegex(@"^#{1,4}\s+(.+)$")]
    private static partial Regex HeadingLine();

    [GeneratedRegex(@"^(\s*)[-*]\s+(.+)$")]
    private static partial Regex PointLine();

    [GeneratedRegex(@"\[([^\]]+)\]\([^)]+\)")]
    private static partial Regex LinkText();
}
