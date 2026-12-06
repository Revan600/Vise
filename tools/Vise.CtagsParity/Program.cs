using System.Diagnostics;
using System.Globalization;
using System.Text;
using Vise.CodeIntel;
using Vise.CodeIntel.Languages;
using Vise.CodeIntel.Text;

// Compares the engine's definitions with a ctags index of the same tree.
// usage: Vise.CtagsParity <tree> <tags file> <report.md> [fallback encoding ...]
if (args.Length < 3)
{
    Console.Error.WriteLine("usage: Vise.CtagsParity <tree> <tags file> <report.md> [fallback encoding ...]");
    return 2;
}

var tree = Path.GetFullPath(args[0]).Replace('\\', '/').TrimEnd('/');
var catalog = LanguageCatalog.BuiltIn();
var decoder = new SourceText(args[3..]);
var ctags = ReadTags(args[1], tree);
var ours = new HashSet<Entry>();
var files = 0;
long bytes = 0;
var clock = Stopwatch.StartNew();
var parsers = new Dictionary<string, CodeParser>();
foreach (var file in Directory.EnumerateFiles(tree, "*", SearchOption.AllDirectories))
{
    var language = catalog.ForFile(file);
    if (language is null)
    {
        continue;
    }

    if (!parsers.TryGetValue(language.Name, out var parser))
    {
        parsers[language.Name] = parser = new CodeParser(language);
    }

    var content = File.ReadAllBytes(file);
    files++;
    bytes += content.Length;
    var relative = Path.GetRelativePath(tree, file).Replace('\\', '/');
    foreach (var definition in parser.Definitions(decoder.Decode(content).Text))
    {
        ours.Add(new Entry(relative, definition.Line, definition.Name, definition.Kind));
    }
}

clock.Stop();
var report = new StringBuilder();
report.AppendLine(CultureInfo.InvariantCulture, $"# Engine against ctags: {tree}");
report.AppendLine();
report.AppendLine(CultureInfo.InvariantCulture, $"- Files parsed: {files}, {bytes / 1024.0 / 1024.0:0.0} MB in {clock.Elapsed.TotalSeconds:0.0} s ({bytes / 1024.0 / 1024.0 / clock.Elapsed.TotalSeconds:0.0} MB/s, one thread).");
report.AppendLine(CultureInfo.InvariantCulture, $"- ctags entries (plain names): {ctags.Count}; engine entries: {ours.Count}.");
var byPlace = ours.GroupBy(e => (e.File, e.Line, e.Name)).ToDictionary(g => g.Key, g => g.Select(e => e.Kind).ToList());
var foundAnyKind = ctags.Count(c => byPlace.ContainsKey((c.File, c.Line, c.Name)));
report.AppendLine(CultureInfo.InvariantCulture, $"- ctags definitions the engine finds at the same file, line and name: {foundAnyKind} ({Percent(foundAnyKind, ctags.Count)}), whatever the kind.");
report.AppendLine();
report.AppendLine("| Kind | ctags | engine | same kind found | recall | engine only |");
report.AppendLine("|---|---|---|---|---|---|");
var kinds = ctags.Select(c => c.Kind).Concat(ours.Select(o => o.Kind)).Distinct().Order(StringComparer.Ordinal);
var samples = new StringBuilder();
foreach (var kind in kinds)
{
    var theirs = ctags.Where(c => c.Kind == kind).ToHashSet();
    var mine = ours.Where(o => o.Kind == kind).ToHashSet();
    var both = theirs.Count(mine.Contains);
    var only = mine.Where(m => !theirs.Contains(m)).ToList();
    report.AppendLine(CultureInfo.InvariantCulture, $"| {kind} | {theirs.Count} | {mine.Count} | {both} | {Percent(both, theirs.Count)} | {only.Count} |");
    var missed = theirs.Where(t => !mine.Contains(t)).OrderBy(t => t.File, StringComparer.Ordinal).ThenBy(t => t.Line).ToList();
    if (missed.Count > 0)
    {
        samples.AppendLine(CultureInfo.InvariantCulture, $"### {kind}: missed {missed.Count}");
        foreach (var m in missed.Where((_, i) => i % Math.Max(1, missed.Count / 25) == 0).Take(25))
        {
            samples.AppendLine(CultureInfo.InvariantCulture, $"- {m.File}:{m.Line} {m.Name}{(byPlace.TryGetValue((m.File, m.Line, m.Name), out var k) ? $" (engine: {string.Join('/', k)})" : "")}");
        }
    }

    if (only.Count > 0)
    {
        samples.AppendLine(CultureInfo.InvariantCulture, $"### {kind}: engine only {only.Count}");
        foreach (var o in only.OrderBy(t => t.File, StringComparer.Ordinal).ThenBy(t => t.Line).Where((_, i) => i % Math.Max(1, only.Count / 25) == 0).Take(25))
        {
            samples.AppendLine(CultureInfo.InvariantCulture, $"- {o.File}:{o.Line} {o.Name}");
        }
    }
}

report.AppendLine();
report.AppendLine("## Samples");
report.AppendLine();
report.Append(samples);
File.WriteAllText(args[2], report.ToString());
Console.WriteLine(report.ToString().Split("## Samples")[0]);
return 0;

static string Percent(int part, int whole) => whole == 0 ? "-" : (100.0 * part / whole).ToString("0.0", CultureInfo.InvariantCulture) + " %";

// ctags u-ctags format: name, file, pattern ending ;", then kind and fields; only plain names (no --extras=+q copies).
static HashSet<Entry> ReadTags(string path, string tree)
{
    var entries = new HashSet<Entry>();
    foreach (var line in File.ReadLines(path))
    {
        if (line.StartsWith("!_", StringComparison.Ordinal))
        {
            continue;
        }

        var first = line.IndexOf('\t', StringComparison.Ordinal);
        var second = line.IndexOf('\t', first + 1);
        var tail = line.IndexOf(";\"\t", second + 1, StringComparison.Ordinal);
        if (first < 0 || second < 0 || tail < 0)
        {
            continue;
        }

        var name = line[..first];
        if (name.Contains("::", StringComparison.Ordinal) || name.StartsWith("__anon", StringComparison.Ordinal))
        {
            continue;
        }

        var file = line[(first + 1)..second].Replace('\\', '/');
        if (!file.StartsWith(tree + "/", StringComparison.OrdinalIgnoreCase))
        {
            continue;
        }

        var fields = line[(tail + 3)..].Split('\t');
        var lineField = fields.FirstOrDefault(f => f.StartsWith("line:", StringComparison.Ordinal));
        if (lineField is null)
        {
            continue;
        }

        entries.Add(new Entry(file[(tree.Length + 1)..], int.Parse(lineField[5..], CultureInfo.InvariantCulture), name, fields[0]));
    }

    return entries;
}

internal readonly record struct Entry(string File, int Line, string Name, string Kind);
