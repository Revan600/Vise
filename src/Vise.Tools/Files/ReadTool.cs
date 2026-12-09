using System.Text;
using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.CodeIntel;
using Vise.CodeIntel.Engine;
using Vise.CodeIntel.Text;
using Vise.Workspace;

namespace Vise.Tools.Files;

/// <summary>
/// Reads files with line numbers, several in one call; a large file read whole answers with its outline. Parts are added
/// while the answer stays within one result; the ones left out are named, never cut midway.
/// </summary>
public sealed class ReadTool(IWorkspaceFiles files, SourceText? decoder = null, CodeIndex? code = null, ReadOptions? options = null, IWorkspaceFiles? workspace = null) : ITool
{
    public const int MaxLines = 400;
    public const int MaxTargets = 8;

    public const string Name = "read";

    /// <summary>What one target of a read may give: the top-level call and each item of <c>more</c>.</summary>
    public static readonly IReadOnlyList<string> TargetKeys = ["path", "start_line", "end_line", "symbol", "section", "outline", "depth", "from"];
    private const int MaxOutlineEntries = 300;
    private const int YamlOutlineDepth = 2;
    private const int MaxValueChars = 80;
    private const int SampleEvery = 40;
    private const int SampleChars = 140;
    private const int MaxClosestNames = 10;
    // Names this many characters longer or shorter than the one asked are no slip of it.
    private const int MaxNameDistance = 3;
    private const int MaxHeadingsNamed = 40;
    private readonly SourceText text = decoder ?? SourceText.Utf8Only;
    private readonly int outlineOver = (options ?? new ReadOptions()).OutlineOverChars;
    private readonly int outlineLine = (options ?? new ReadOptions()).OutlineLineChars;
    private Dictionary<string, List<string>>? byName;

    public ToolSchema Schema { get; } = new(
        Name,
        $"Read a text file of the workspace with line numbers. Give start_line/end_line (1-based, inclusive) for a range; at most {MaxLines} "
        + "lines per file."
        + ((options ?? new ReadOptions()).OutlineOverChars is > 0 and var over
            ? $" A file over {over / 1000} KB read without a range returns its outline (definitions, YAML keys, Markdown headings) with line numbers instead of its text."
            : "")
        + " Instead of a range, symbol reads one definition whole with its doc comment (its name, or Type.Member when several share "
        + "the name; without a path, wherever the code defines it), section the part of a Markdown file under one heading, and outline true what a file holds: definitions with "
        + "signatures (a line range keeps those that reach into it), Markdown headings with section sizes, YAML keys with short values "
        + $"down to depth (default {YamlOutlineDepth})."
        + (workspace is not null
            ? " Give from \"workspace\" to read the live workspace underneath your working copy (useful when another change landed on the workspace)."
            : "")
        + $" Several independent reads go in ONE call: list the further files and ranges in more (up to {MaxTargets} in all).",
        (JsonObject)JsonNode.Parse("""
            {"type":"object","properties":{
              "path":{"type":"string","description":"Path relative to the workspace root."},
              "start_line":{"type":"integer"},
              "end_line":{"type":"integer"},
              "symbol":{"type":"string","description":"A definition to read whole: its name, or a qualified name such as Cart.Total; without a path, searched in all the code."},
              "section":{"type":"string","description":"A Markdown heading of the file, without the # marks: the text under it."},
              "outline":{"type":"boolean","description":"The file's outline instead of its text, whatever its size."},
              "depth":{"type":"integer","description":"For a YAML outline: how deep its keys go."},
              "from":{"type":"string","enum":["work","workspace"],"description":"Read your working copy (default) or the live workspace underneath it."},
              "more":{"type":"array","description":"Further reads in the same call, each {path, start_line, end_line} or {path, symbol} or {path, section} or {path, outline}.","items":{"type":"object","properties":{
                "path":{"type":"string"},"start_line":{"type":"integer"},"end_line":{"type":"integer"},"symbol":{"type":"string"},"section":{"type":"string"},"outline":{"type":"boolean"},"depth":{"type":"integer"},"from":{"type":"string","enum":["work","workspace"]}}}}}}
            """)!);

    public ToolAccess Access => ToolAccess.Read;

    public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var targets = new List<JsonObject>();
        if (ToolInput.String(input, "path") is { Length: > 0 } || ToolInput.String(input, "symbol") is { Length: > 0 })
        {
            targets.Add(input);
        }

        foreach (var key in (string[])["more", "targets"])
        {
            if (input[key] is JsonArray list)
            {
                targets.AddRange(list.OfType<JsonObject>());
            }
        }

        if (targets.Count == 0)
        {
            throw new ToolInputException("path is required (or a symbol, to find a definition anywhere)");
        }

        var output = new StringBuilder();
        var left = new List<string>();
        int shown = 0, failed = 0;
        var texts = new List<ShownLines>();
        var wholeFiles = new List<string>();
        var plain = true;
        byName = null;
        foreach (var (target, i) in targets.Select((t, i) => (t, i)))
        {
            if (i >= MaxTargets)
            {
                left.Add(Label(target));
                continue;
            }

            var part = new StringBuilder();
            var partLines = new List<ShownLines>();
            var read = ReadOne(target, part, partLines, out var onlyLines, out var said);
            if (output.Length > 0 && output.Length + part.Length > ToolOutcome.MaxChars)
            {
                left.Add(Label(target));
                continue;
            }

            output.Append(output.Length > 0 ? "\n" : "").Append(part);
            shown++;
            failed += read ? 0 : 1;
            texts.AddRange(partLines);
            if (said is not null)
            {
                wholeFiles.Add(said);
            }

            plain &= onlyLines;
        }

        if (left.Count > 0)
        {
            output.Append($"\n[not done in this call (at most {MaxTargets} files and one answer's size): {string.Join("; ", left)}; ask for them in another call]\n");
        }

        // Every file this call answered for failed: that is an error, whatever was left for another call.
        return Task.FromResult(failed == shown ? ToolOutcome.Error(output.ToString())
            : ToolOutcome.Ok(output.ToString()) with
            {
                Shown = [.. texts.Select(t => t.Path).Concat(wholeFiles).Distinct(StringComparer.Ordinal)], Lines = texts, LinesOnly = plain && left.Count == 0,
            });
    }

    /// <param name="shown">Receives the lines the output shows; none for an outline or a failure.</param>
    /// <param name="onlyLines">The output is its lines and their header, nothing else to say (no failure, outline, other file, stop or hint).</param>
    /// <param name="said">A file the output says most of without numbered lines (the keys and values of a YAML outline).</param>
    private bool ReadOne(JsonObject target, StringBuilder output, List<ShownLines> shown, out bool onlyLines, out string? said)
    {
        onlyLines = false;
        said = null;
        var from = ToolInput.String(target, "from");
        var fromWorkspace = false;
        if (from is { Length: > 0 })
        {
            if (string.Equals(from, "workspace", StringComparison.OrdinalIgnoreCase))
            {
                if (workspace is null)
                {
                    output.Append("from: \"workspace\" is only available inside an overlay session; omit from\n");
                    return false;
                }

                fromWorkspace = true;
            }
            else if (!string.Equals(from, "work", StringComparison.OrdinalIgnoreCase))
            {
                output.Append($"unknown from '{from}'; expected 'work' or 'workspace'\n");
                return false;
            }
        }

        var source = fromWorkspace ? workspace! : files;
        var targetShown = fromWorkspace ? [] : shown;
        var symbol = ToolInput.String(target, "symbol") is { Length: > 0 } s ? s.Trim() : null;
        if (fromWorkspace && symbol is not null)
        {
            output.Append("symbol lookup reads your working copy; give path with start_line/end_line (or omit symbol) to read from the workspace\n");
            return false;
        }

        if (ToolInput.String(target, "path") is not { Length: > 0 } given)
        {
            if (symbol is null)
            {
                output.Append("a read needs a path, or a symbol to find anywhere in the code\n");
                return false;
            }

            var found = TreeSymbol(symbol, output, shown, out var single);
            onlyLines = found && single;
            return found;
        }

        var asked = source.Normalize(given);
        var section = ToolInput.String(target, "section") is { Length: > 0 } h ? h.TrimStart('#', ' ').Trim() : null;
        var outlined = ToolInput.Bool(target, "outline");
        var ranged = target["start_line"] is not null || target["end_line"] is not null;
        // A code outline takes a line range: the definitions that reach into it.
        if ((symbol is null ? 0 : 1) + (section is null ? 0 : 1) + (outlined ? 1 : 0) + (ranged && !outlined ? 1 : 0) > 1)
        {
            output.Append($"{asked}: give one of symbol, section, outline or start_line/end_line (an outline of code may take start_line/end_line)\n");
            return false;
        }

        if (source.DirectoryExists(asked) && !source.FileExists(asked))
        {
            output.Append($"{(asked.Length == 0 ? "the root" : asked)} is a folder; files lists what is in it\n");
            return false;
        }

        var path = asked;
        if (!source.FileExists(path))
        {
            // A wrong folder with one file of that name in the workspace: read that file and say so.
            if (fromWorkspace || SameNameInstead(path) is not { } other)
            {
                output.Append(fromWorkspace ? $"no file {path} in the workspace\n" : $"no file {path}\n");
                return false;
            }

            output.Append($"[{path} does not exist; this is {other}]\n");
            path = other;
        }

        var content = source.Read(path);
        if (BinaryContent.Is(content))
        {
            output.Append($"{path} is binary\n");
            return false;
        }

        var decoded = text.DecodeText(content);
        var lines = TextFiles.Lines(decoded.Text);
        output.Append($"{path}{(fromWorkspace ? " [workspace]" : "")} ({lines.Length} lines, {content.Length} bytes{(decoded.IsUtf8 ? "" : $", {decoded.EncodingName}; edits keep it so")})\n");
        if (symbol is not null)
        {
            var found = Symbol(path, symbol, lines, output, targetShown, out var whole);
            onlyLines = found && whole && path == asked && !fromWorkspace;
            return found;
        }

        if (section is not null)
        {
            var found = Section(path, section, decoded.Text, lines, output, targetShown, out var whole);
            onlyLines = found && whole && path == asked && !fromWorkspace;
            return found;
        }

        if (outlined || (!ranged && outlineOver > 0 && decoded.Text.Length > outlineOver))
        {
            var depth = Math.Max(1, ToolInput.Int(target, "depth") ?? YamlOutlineDepth);
            var (fromLine, toLine) = outlined && ranged ? (ToolInput.Int(target, "start_line") ?? 1, ToolInput.Int(target, "end_line") ?? int.MaxValue) : (1, int.MaxValue);
            var (outline, how, values) = Outline(path, decoded.Text, lines, fromLine, toLine, depth, useCode: !fromWorkspace);
            said = values && !fromWorkspace ? path : null;
            output.Append(outlined
                ? $"[its outline with line numbers; {how}]\n"
                : $"[too big to read whole: its outline with line numbers follows; {how}, at most {MaxLines} lines a file]\n");
            foreach (var entry in outline.Take(MaxOutlineEntries))
            {
                output.Append(entry).Append('\n');
            }

            if (outline.Count > MaxOutlineEntries)
            {
                output.Append($"[{outline.Count - MaxOutlineEntries} more entries]\n");
            }

            return true;
        }

        var start = Math.Max(1, ToolInput.Int(target, "start_line") ?? 1);
        if (start > lines.Length)
        {
            output.Append($"{path} has {lines.Length} lines; start_line {start} is past its end\n");
            return false;
        }

        var askedEnd = Math.Min(lines.Length, ToolInput.Int(target, "end_line") ?? lines.Length);
        if (askedEnd < start)
        {
            output.Append($"{path}: end_line {ToolInput.Int(target, "end_line")} is before start_line {start}\n");
            return false;
        }

        var end = Write(path, lines, start, askedEnd, output, targetShown);
        if (end < askedEnd)
        {
            output.Append($"[stopped at line {end}; read on with start_line {end + 1}]\n");
        }

        // A read that stops inside a function, where the range ends or at the line limit, leaves its rest unread: say where it ends.
        var cut = !fromWorkspace && end < lines.Length ? Continuing(path, end) : null;
        if (cut is not null)
        {
            var last = Math.Min(cut.EndLine, lines.Length);
            output.Append($"[{cut.Kind} {cut.Qualified} continues to line {last} ({last - end} more lines); read on with start_line {end + 1}, end_line {last}]\n");
        }

        onlyLines = !fromWorkspace && path == asked && end == askedEnd && cut is null;
        return true;
    }

    /// <returns>The last line written: <paramref name="last"/>, or less when it is more than one read shows.</returns>
    private static int Write(string path, string[] lines, int first, int last, StringBuilder output, List<ShownLines> shown)
    {
        var end = Math.Min(last, first + MaxLines - 1);
        for (var n = first; n <= end; n++)
        {
            output.Append(n).Append('\t').Append(lines[n - 1]).Append('\n');
        }

        shown.Add(new ShownLines(path, first, lines[(first - 1)..end]));
        return end;
    }

    /// <param name="whole">The answer is the definition's lines and nothing else.</param>
    private bool Symbol(string path, string symbol, string[] lines, StringBuilder output, List<ShownLines> shown, out bool whole)
    {
        whole = false;
        if (code?.File(path) is not { Definitions.Count: > 0 } file)
        {
            output.Append($"{path}: no definitions are known in this file; read a range with start_line and end_line\n");
            return false;
        }

        // A qualified name written out whole wins over the names it ends with.
        var exact = file.Definitions.Where(d => string.Equals(d.Qualified, symbol, StringComparison.Ordinal)).ToList();
        var matches = exact.Count > 0 ? exact : [.. file.Definitions.Where(d => d.Name == symbol || EndsWithName(d.Qualified, symbol))];
        if (matches.Count == 0)
        {
            output.Append($"no definition {symbol} in {path}; the closest it has: {string.Join(", ", Closest(file.Definitions, symbol))}\n");
            return false;
        }

        var total = matches.Sum(d => Math.Min(d.EndLine, lines.Length) - Math.Min(d.FirstLine, lines.Length) + 1);
        if (matches.Count > 1 && total > MaxLines)
        {
            output.Append($"[{matches.Count} definitions match {symbol}, {total} lines in all: read one by its qualified name or its lines]\n");
            foreach (var line in Outlines.Code(matches, outlineLine))
            {
                output.Append(line).Append('\n');
            }

            return true;
        }

        whole = matches.Count == 1;
        foreach (var d in matches)
        {
            if (matches.Count > 1)
            {
                output.Append($"[{d.Kind} {d.Qualified}]\n");
            }

            var last = Math.Min(d.EndLine, lines.Length);
            var end = Write(path, lines, Math.Min(d.FirstLine, lines.Length), last, output, shown);
            if (end < last)
            {
                output.Append($"[stopped at line {end}; read on with start_line {end + 1}, end_line {last}]\n");
                whole = false;
            }
        }

        return true;
    }

    /// <summary>A symbol without a path: its definitions wherever the work's code has them; only when it has none, in reference trees.</summary>
    /// <param name="whole">The answer is one definition's lines and its file's header, nothing else.</param>
    private bool TreeSymbol(string symbol, StringBuilder output, List<ShownLines> shown, out bool whole)
    {
        whole = false;
        if (code is null)
        {
            output.Append($"symbol {symbol}: no definitions are known without a code index; give a path and read a range\n");
            return false;
        }

        // The index may know files the tools may not read (a brief hidden from a reviewer) or that left the disk.
        var all = code.Find(symbol).Where(at => files.FileExists(at.File.Path)).ToList();
        var found = all.Where(at => !code.IsExternal(at.File.Path)).ToList();
        if (found.Count == 0)
        {
            found = [.. all];
        }

        // A qualified name written out whole wins over the names it ends with.
        if (found.Where(at => at.Definition.Qualified == symbol).ToList() is { Count: > 0 } exact)
        {
            found = exact;
        }

        if (found.Count == 0)
        {
            var name = symbol[(symbol.LastIndexOfAny(['.', ':']) + 1)..];
            var closest = code.Names()
                .Where(n => Math.Abs(n.Length - name.Length) <= MaxNameDistance || n.Contains(name, StringComparison.OrdinalIgnoreCase))
                .OrderBy(n => n.Contains(name, StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(n => Distance(n, name)).ThenBy(n => n, StringComparer.Ordinal)
                .Take(MaxClosestNames).ToList();
            output.Append($"no definition {symbol} in the code{(closest.Count == 0 ? "" : $"; the closest names: {string.Join(", ", closest)}")}; grep finds text "
                + "the definitions miss\n");
            return false;
        }

        // Whether they fit in one answer the index says; only the files shown are read.
        var total = found.Sum(at => at.Definition.EndLine - at.Definition.FirstLine + 1);
        if (found.Count > 1 && total > MaxLines)
        {
            output.Append($"[{found.Count} definitions match {symbol}, {total} lines in all: read one with its path, or by a qualified name]\n");
            foreach (var file in found.GroupBy(at => at.File.Path, StringComparer.Ordinal))
            {
                output.Append(file.Key).Append('\n');
                foreach (var line in Outlines.Code([.. file.Select(at => at.Definition)], outlineLine))
                {
                    output.Append(line).Append('\n');
                }
            }

            return true;
        }

        var texts = found.Select(at => at.File.Path).Distinct(StringComparer.Ordinal)
            .ToDictionary(path => path, path => TextFiles.Lines(text.DecodeText(files.Read(path)).Text), StringComparer.Ordinal);
        whole = found.Count == 1;
        foreach (var at in found)
        {
            var lines = texts[at.File.Path];
            output.Append($"{at.File.Path} ({lines.Length} lines)  {at.Definition.Kind} {at.Definition.Qualified}\n");
            var last = Math.Min(at.Definition.EndLine, lines.Length);
            var end = Write(at.File.Path, lines, Math.Min(at.Definition.FirstLine, lines.Length), last, output, shown);
            if (end < last)
            {
                output.Append($"[stopped at line {end}; read on with path {at.File.Path}, start_line {end + 1}, end_line {last}]\n");
                whole = false;
            }
        }

        return true;
    }

    /// <param name="whole">The answer is the section's lines and nothing else.</param>
    private static bool Section(string path, string title, string content, string[] lines, StringBuilder output, List<ShownLines> shown, out bool whole)
    {
        whole = false;
        var headings = MarkdownSections.Outline(content);
        var found = headings.Where(h => string.Equals(h.Title, title, StringComparison.OrdinalIgnoreCase)).ToList();
        if (found.Count == 0)
        {
            output.Append(headings.Count == 0
                ? $"{path} has no Markdown headings; read a range with start_line and end_line\n"
                : $"no section {title} in {path}; its headings: {string.Join(" | ", headings.Take(MaxHeadingsNamed).Select(h => h.Title))}\n");
            return false;
        }

        var heading = found[0];
        var last = Math.Min(heading.EndLine, lines.Length);
        var end = Write(path, lines, Math.Min(heading.Line, lines.Length), last, output, shown);
        if (end < last)
        {
            output.Append($"[stopped at line {end}; read on with start_line {end + 1}, end_line {last}]\n");
        }

        if (found.Count > 1)
        {
            output.Append($"[{found.Count - 1} more sections titled {title}, at lines {string.Join(", ", found.Skip(1).Select(h => h.Line))}]\n");
        }

        whole = end == last && found.Count == 1;
        return true;
    }

    // Cart.Total ends Shop.Cart.Total, and Player::Attack ends game::Player::Attack; Total does not end Subtotal.
    private static bool EndsWithName(string qualified, string symbol) =>
        qualified.Length > symbol.Length && qualified.EndsWith(symbol, StringComparison.Ordinal)
        && !char.IsLetterOrDigit(qualified[^(symbol.Length + 1)]) && qualified[^(symbol.Length + 1)] != '_';

    // Names that hold what was asked first, then the nearest by edit distance.
    private static IEnumerable<string> Closest(IReadOnlyList<Definition> definitions, string symbol)
    {
        var name = symbol[(symbol.LastIndexOfAny(['.', ':']) + 1)..];
        return definitions.Select(d => d.Qualified).Distinct(StringComparer.Ordinal)
            .OrderBy(q => q.Contains(name, StringComparison.OrdinalIgnoreCase) ? 0 : 1)
            .ThenBy(q => Distance(q[(q.LastIndexOfAny(['.', ':']) + 1)..], name))
            .ThenBy(q => q, StringComparer.Ordinal)
            .Take(MaxClosestNames);
    }

    private static int Distance(string a, string b)
    {
        var row = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++)
        {
            row[j] = j;
        }

        for (var i = 1; i <= a.Length; i++)
        {
            var diagonal = row[0];
            row[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var above = row[j];
                row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), diagonal + (char.ToLowerInvariant(a[i - 1]) == char.ToLowerInvariant(b[j - 1]) ? 0 : 1));
                diagonal = above;
            }
        }

        return row[b.Length];
    }

    // The innermost definition the line falls inside, if it holds no other: a function, not the class between its methods.
    private Definition? Continuing(string path, int line)
    {
        if (code?.File(path) is not { Definitions.Count: > 0 } file)
        {
            return null;
        }

        Definition? inner = null;
        foreach (var d in file.Definitions)
        {
            if (d.Line <= line && line < d.EndLine && (inner is null || d.EndLine - d.Line < inner.EndLine - inner.Line))
            {
                inner = d;
            }
        }

        return inner is not null && !file.Definitions.Any(d => d != inner && d.Line >= inner.Line && d.EndLine <= inner.EndLine && (d.Line > inner.Line || d.EndLine < inner.EndLine))
            ? inner
            : null;
    }

    private string? SameNameInstead(string path)
    {
        byName ??= files.Files("").GroupBy(f => f[(f.LastIndexOf('/') + 1)..], StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.ToList(), StringComparer.Ordinal);
        return byName.TryGetValue(path[(path.LastIndexOf('/') + 1)..], out var same) && same.Count == 1 ? same[0] : null;
    }

    /// <summary>Lines with the file's definitions, keys or headings; else every 40th line.</summary>
    /// <param name="from">For code: only definitions that reach into lines <paramref name="from"/> to <paramref name="to"/>.</param>
    /// <param name="depth">For YAML: how deep its keys go.</param>
    /// <returns>The outline, how to read what it names, and whether it gives the file's values too (a YAML outline).</returns>
    private (List<string> Entries, string How, bool Values) Outline(string path, string content, string[] lines, int from, int to, int depth, bool useCode = true)
    {
        const string ByLines = "read the lines you need with start_line and end_line";
        if (useCode && code?.File(path) is { Definitions.Count: > 0 } file)
        {
            // An outline stands in for a file over the size it is shown for: it is no longer than that.
            return (Outlines.Code(file.Definitions, outlineLine, from, to, budgetChars: outlineOver),
                $"read a definition whole with its doc comment by symbol ({Outlines.ReadCall(path, "symbol", Outlines.Leaf(file.Definitions).Qualified)}), other lines by start_line and end_line",
                false);
        }

        if (path.EndsWith(".md", StringComparison.OrdinalIgnoreCase) && MarkdownSections.Outline(content) is { Count: > 0 } headings)
        {
            return ([.. headings.Select(h => Outlines.Heading(h, outlineLine))],
                $"read a part whole by section ({Outlines.ReadCall(path, "section", headings[Math.Min(1, headings.Count - 1)].Title)}), other lines by start_line and end_line",
                false);
        }

        var broken = "";
        if (path.EndsWith(".yaml", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".yml", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                // Keys with their values are most of what a YAML file says.
                if (YamlOutline.Of(content, depth) is { Count: > 0 } keys)
                {
                    return ([.. keys.Select(e => $"{e.Line}\t{new string(' ', e.Depth * 2)}{e.Key}"
                        + (e.Value is { } value ? ": " + (value.Length <= MaxValueChars ? value : value[..MaxValueChars] + "...") : ""))],
                        $"keys down to depth {depth} with short values; {ByLines}", true);
                }
            }
            catch (YamlDotNet.Core.YamlException e)
            {
                // Lines sampled below say where things are all the same.
                broken = $"not valid YAML at line {e.Start.Line}, so every {SampleEvery}th line; ";
            }
        }

        var sample = new List<string>();
        for (var i = 0; i < lines.Length; i += SampleEvery)
        {
            sample.Add($"{i + 1}\t{(lines[i].Length > SampleChars ? lines[i][..SampleChars] + "..." : lines[i])}");
        }

        return (sample, broken + ByLines, false);
    }

    // What a target left for another call asked for: a.cs:10-20, a.cs symbol Cart.Total, guide.md section Prices.
    private static string Label(JsonObject target) =>
        (ToolInput.String(target, "path") is { Length: > 0 } path ? path : "anywhere")
        + (ToolInput.Int(target, "start_line") is { } s ? $":{s}-{ToolInput.Int(target, "end_line")}" : "")
        + (ToolInput.String(target, "symbol") is { Length: > 0 } symbol ? $" symbol {symbol}" : "")
        + (ToolInput.String(target, "section") is { Length: > 0 } section ? $" section {section}" : "");
}
