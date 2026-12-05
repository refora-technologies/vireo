using System.IO;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace Vireo.Services;

/// <summary>
/// Release notes as GitHub keeps them (Markdown), read into a few kinds of block Vireo draws itself: headings, points and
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

    /// <summary>Which app reads the notes: each shows only its own parts (GitHub's release page shows them all).</summary>
    public enum Platform { Any, Desktop, Phone }

    /// <summary>The section that is the phone's alone, whatever the marks say.</summary>
    public const string PhoneSection = "On the phone";

    /// <summary>
    /// Reads the notes. One release's notes cover the desktop and the phone together, and a line
    /// <c>&lt;!-- for: desktop --&gt;</c>, <c>&lt;!-- for: phone --&gt;</c> or <c>&lt;!-- for: both --&gt;</c> (hidden on
    /// GitHub) says whose the text after it is, up to the next such line; before any, it is both. A section headed
    /// "On the phone" is the phone's whatever the marks say (on the phone it shows without that heading). A heading shows
    /// only when something under it does. <paramref name="platform"/> Any keeps everything.
    /// </summary>
    public static List<Block> Parse(string? markdown, Platform platform = Platform.Any)
    {
        var blocks = new List<Block>();
        if (string.IsNullOrWhiteSpace(markdown)) return blocks;
        var lines = markdown.Replace("\r\n", "\n").Split('\n');
        var paragraph = new StringBuilder();
        Kind? open = null;
        var mode = Platform.Any; // both
        var phoneSection = false;
        Block? heading = null; // shown with the first thing under it that shows
        bool Wanted()
        {
            var whose = phoneSection ? Platform.Phone : mode;
            return platform == Platform.Any || whose == Platform.Any || whose == platform;
        }
        void Add(Block b)
        {
            if (!Wanted()) return;
            if (heading is not null) { blocks.Add(heading); heading = null; }
            blocks.Add(b);
        }
        void Flush()
        {
            if (paragraph.Length > 0 && open is { } k) Add(new Block(k, Inline(paragraph.ToString().Trim())));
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
            if (trimmed.StartsWith("<!--", StringComparison.Ordinal))
            {
                // A comment: never shown. "for: ..." says whose the text after it is.
                Flush();
                if (ForLine().Match(trimmed) is { Success: true } f)
                    mode = f.Groups[1].Value.ToLowerInvariant() switch { "desktop" => Platform.Desktop, "phone" => Platform.Phone, _ => Platform.Any };
                continue;
            }
            if (HeadingLine().Match(trimmed) is { Success: true } h)
            {
                Flush();
                var text = h.Groups[1].Value.Trim();
                if (text.StartsWith("Installation", StringComparison.OrdinalIgnoreCase) || text.StartsWith("Install", StringComparison.OrdinalIgnoreCase)) break;
                phoneSection = text.Equals(PhoneSection, StringComparison.OrdinalIgnoreCase);
                // On the phone, "On the phone" says nothing: its points show without it.
                heading = platform == Platform.Phone && phoneSection ? null : new Block(Kind.Heading, Inline(text));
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
    /// The first point of each section first (so they cover different things), then the rest in order. Give it the notes
    /// as one app reads them (<see cref="Parse"/> with its platform), so each shows only its own.
    public static List<string> Highlights(IEnumerable<Block> blocks, int count)
    {
        var firsts = new List<string>();
        var others = new List<string>();
        var fresh = true;
        foreach (var b in blocks)
        {
            if (b.Kind == Kind.Heading) { fresh = true; continue; }
            if (b.Kind != Kind.Point) continue;
            (fresh ? firsts : others).Add(b.Text);
            fresh = false;
        }
        return firsts.Concat(others).Take(count).ToList();
    }

    /// <summary>The notes as plain, safe HTML (h4, ul/li, p, b, code) for Vireo's own pages.</summary>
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

    [GeneratedRegex(@"^<!--\s*for:\s*(desktop|phone|both)\s*-->$", RegexOptions.IgnoreCase)]
    private static partial Regex ForLine();

    [GeneratedRegex(@"^#{1,4}\s+(.+)$")]
    private static partial Regex HeadingLine();

    [GeneratedRegex(@"^(\s*)[-*]\s+(.+)$")]
    private static partial Regex PointLine();

    [GeneratedRegex(@"\[([^\]]+)\]\([^)]+\)")]
    private static partial Regex LinkText();
}
