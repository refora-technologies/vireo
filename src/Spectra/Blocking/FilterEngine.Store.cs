using System.IO;
using System.Runtime.InteropServices;

namespace Spectra.Blocking;

/// <summary>
/// A built engine saved to a file and read back. Building from the lists means reading about 250,000 lines; a phone does
/// that once, in a process of its own, and every start after that only reads the result: the hosts as one block of
/// numbers, the rules and hiding rules as short records. A file from another version is refused (null), so it is rebuilt.
/// </summary>
public sealed partial class FilterEngine
{
    private const string Magic = "SPECTRA-FILTERS";
    private const int FormatVersion = 1;

    /// <summary>Writes the engine (frozen first). Checks on the loaded engine give the same answers as on this one.</summary>
    public void Save(Stream stream)
    {
        Freeze();
        using var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true);
        w.Write(Magic);
        w.Write(FormatVersion);
        w.Write(RuleCount);
        w.Write(GenericCosmeticLimit);
        w.Write(KeepRuleText);

        w.Write(_hostKeys.Length);
        w.Write(MemoryMarshal.AsBytes(_hostKeys.AsSpan()));
        w.Write(_hostCats);

        WriteTable(w, _block);
        WriteTable(w, _allow);
        WriteRules(w, _blockLoose);
        WriteRules(w, _allowLoose);

        WriteStrings(w, _genericHide);
        WriteMap(w, _specificHide);
        w.Write(_unhide.Count);
        foreach (var (key, set) in _unhide) { w.Write(key); WriteStrings(w, set.ToList()); }
        WriteMap(w, _byClass);
        WriteMap(w, _byId);
        WriteStrings(w, _genericCss);
    }

    /// <summary>Reads an engine saved by <see cref="Save"/>; null when the file is from another version or damaged.</summary>
    public static FilterEngine? Load(Stream stream)
    {
        try
        {
            using var r = new BinaryReader(stream, System.Text.Encoding.UTF8, leaveOpen: true);
            if (r.ReadString() != Magic || r.ReadInt32() != FormatVersion) return null;
            var e = new FilterEngine();
            e.RuleCount = r.ReadInt32();
            e.GenericCosmeticLimit = r.ReadInt32();
            e.KeepRuleText = r.ReadBoolean();

            var hosts = r.ReadInt32();
            e._hostKeys = new ulong[hosts];
            if (r.Read(MemoryMarshal.AsBytes(e._hostKeys.AsSpan())) != hosts * sizeof(ulong)) return null;
            e._hostCats = r.ReadBytes(hosts);
            if (e._hostCats.Length != hosts) return null;

            ReadTable(r, e._block);
            ReadTable(r, e._allow);
            e._blockLoose.AddRange(ReadRules(r));
            e._allowLoose.AddRange(ReadRules(r));

            e._genericHide.AddRange(ReadStrings(r));
            ReadMap(r, e._specificHide);
            var unhide = r.ReadInt32();
            for (var i = 0; i < unhide; i++) e._unhide[r.ReadString()] = new HashSet<string>(ReadStrings(r), StringComparer.Ordinal);
            ReadMap(r, e._byClass);
            ReadMap(r, e._byId);
            e._genericCss = [.. ReadStrings(r)];
            return e;
        }
        catch (Exception x) when (x is EndOfStreamException or IOException or FormatException or OverflowException or ArgumentException) { return null; }
    }

    // ---- Records ----

    private static void WriteTable(BinaryWriter w, Dictionary<string, List<Rule>> table)
    {
        w.Write(table.Count);
        foreach (var (token, rules) in table) { w.Write(token); WriteRules(w, rules); }
    }

    private static void ReadTable(BinaryReader r, Dictionary<string, List<Rule>> table)
    {
        var count = r.ReadInt32();
        table.EnsureCapacity(count);
        for (var i = 0; i < count; i++) table[r.ReadString()] = ReadRules(r);
    }

    private static void WriteRules(BinaryWriter w, List<Rule> rules)
    {
        w.Write(rules.Count);
        foreach (var x in rules)
        {
            w.Write((byte)((x.AnchorHost ? 1 : 0) | (x.AnchorStart ? 2 : 0) | (x.AnchorEnd ? 4 : 0) | (x.Exception ? 8 : 0) | (x.MatchCase ? 16 : 0)));
            w.Write((int)x.Types);
            w.Write((byte)x.Party);
            w.Write(x.Category);
            WriteStrings(w, x.Parts);
            WriteOptional(w, x.Include);
            WriteOptional(w, x.Exclude);
            w.Write(x.Pattern ?? "");
            w.Write(x.Text);
        }
    }

    private static List<Rule> ReadRules(BinaryReader r)
    {
        var count = r.ReadInt32();
        var list = new List<Rule>(count);
        for (var i = 0; i < count; i++)
        {
            var flags = r.ReadByte();
            var rule = new Rule
            {
                AnchorHost = (flags & 1) != 0, AnchorStart = (flags & 2) != 0, AnchorEnd = (flags & 4) != 0,
                Exception = (flags & 8) != 0, MatchCase = (flags & 16) != 0,
                Types = (ResourceType)r.ReadInt32(),
                Party = (Party)r.ReadByte(),
                Category = r.ReadInt32(),
                Parts = [.. ReadStrings(r)],
                Include = ReadOptional(r),
                Exclude = ReadOptional(r),
            };
            var pattern = r.ReadString();
            rule.Pattern = pattern.Length > 0 ? pattern : null;
            rule.Prepare(); // what the expression needs is worked out again (cheap): the file holds only the expression
            rule.Text = r.ReadString();
            list.Add(rule);
        }
        return list;
    }

    private static void WriteStrings(BinaryWriter w, IReadOnlyCollection<string> items)
    {
        w.Write(items.Count);
        foreach (var s in items) w.Write(s);
    }

    private static List<string> ReadStrings(BinaryReader r)
    {
        var count = r.ReadInt32();
        var list = new List<string>(count);
        for (var i = 0; i < count; i++) list.Add(r.ReadString());
        return list;
    }

    private static void WriteOptional(BinaryWriter w, string[]? items)
    {
        if (items is null) { w.Write(-1); return; }
        WriteStrings(w, items);
    }

    private static string[]? ReadOptional(BinaryReader r)
    {
        var count = r.ReadInt32();
        if (count < 0) return null;
        var items = new string[count];
        for (var i = 0; i < count; i++) items[i] = r.ReadString();
        return items;
    }

    private static void WriteMap(BinaryWriter w, Dictionary<string, List<string>> map)
    {
        w.Write(map.Count);
        foreach (var (key, list) in map) { w.Write(key); WriteStrings(w, list); }
    }

    private static void ReadMap(BinaryReader r, Dictionary<string, List<string>> map)
    {
        var count = r.ReadInt32();
        map.EnsureCapacity(count);
        for (var i = 0; i < count; i++) map[r.ReadString()] = ReadStrings(r);
    }
}
