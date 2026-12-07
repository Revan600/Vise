using System.Text;
using System.Text.Json.Nodes;
using Vise.Abstractions.Conversation;

namespace Vise.Core.Agent;

/// <summary>What a call is to the state block of a compaction.</summary>
public enum CallKind
{
    /// <summary>Not listed.</summary>
    Other,

    /// <summary>Reads files: listed with the ranges it asked for.</summary>
    Read,

    /// <summary>Changes the work: listed by the paths it names, or by its result when it names none.</summary>
    Change,

    /// <summary>Runs tests: listed with the verdict and failures of its result.</summary>
    Test,
}

/// <summary>
/// What the harness knows of a run without the model, over the whole run: every call that changed, tested or read
/// something. It is kept apart from the conversation because a compaction drops the old turns, and the next compaction's
/// state block must still list what happened before the first one.
/// </summary>
public sealed class CompactionLedger(Func<string, CallKind> kind)
{
    private const int ShownTests = 12;
    private const int ShownFailures = 5;
    private const int MaxLine = 160;

    private readonly List<(int Step, CallKind Kind, ToolUseBlock Call, string Result)> calls = [];
    private readonly Dictionary<string, (int Step, ToolUseBlock Call)> pending = new(StringComparer.Ordinal);

    /// <summary>Model turns seen.</summary>
    public int Steps { get; private set; }

    /// <summary>A message of the conversation: a model turn's calls wait for the results that answer them.</summary>
    public void Add(ChatMessage message)
    {
        if (message.Role == ChatRole.Assistant)
        {
            Steps++;
            foreach (var call in message.Content.OfType<ToolUseBlock>())
            {
                pending[call.Id] = (Steps, call);
            }

            return;
        }

        foreach (var result in message.Content.OfType<ToolResultBlock>())
        {
            // A failed call changed, read or ran nothing worth listing.
            if (pending.Remove(result.ToolUseId, out var asked) && !result.IsError && kind(asked.Call.Name) is not CallKind.Other and var k)
            {
                calls.Add((asked.Step, k, asked.Call, k is CallKind.Change or CallKind.Test ? result.Content : ""));
            }
        }
    }

    public void AddRange(IEnumerable<ChatMessage> messages)
    {
        foreach (var message in messages)
        {
            Add(message);
        }
    }

    /// <summary>The block: files changed and other changes, test runs with verdicts, files read with their ranges.</summary>
    public string Block()
    {
        var changed = new SortedDictionary<string, int>(StringComparer.Ordinal);
        var other = new List<string>();
        var tests = new List<string>();
        var reads = new SortedDictionary<string, List<string>>(StringComparer.Ordinal);
        foreach (var (step, k, call, result) in calls)
        {
            switch (k)
            {
                case CallKind.Change:
                    var paths = Changed(call.Input).ToList();
                    foreach (var path in paths)
                    {
                        changed[path] = changed.GetValueOrDefault(path) + 1;
                    }

                    if (paths.Count == 0)
                    {
                        other.Add($"step {step} {call.Name}: {Line(result.Split('\n', 2)[0])}");
                    }

                    break;
                case CallKind.Test:
                    tests.Add(TestLine(step, call, result));
                    break;
                case CallKind.Read:
                    foreach (var (path, span) in Reads(call.Input))
                    {
                        if (!reads.TryGetValue(path, out var spans))
                        {
                            reads[path] = spans = [];
                        }

                        spans.Add(span);
                    }

                    break;
            }
        }

        var text = new StringBuilder();
        text.Append($"STATE (computed by the harness from your calls) after step {Steps}\n");
        text.Append($"files changed ({changed.Count}): ")
            .Append(changed.Count == 0 ? "none" : string.Join(", ", changed.Select(c => c.Value > 1 ? $"{c.Key} ({c.Value}x)" : c.Key))).Append('\n');
        if (other.Count > 0)
        {
            text.Append($"other changes ({other.Count}):\n  ").Append(string.Join("\n  ", other)).Append('\n');
        }

        text.Append($"test runs ({tests.Count}{(tests.Count > ShownTests ? $", last {ShownTests}" : "")}):")
            .Append(tests.Count == 0 ? " none" : "\n  " + string.Join("\n  ", tests.TakeLast(ShownTests))).Append('\n');
        text.Append($"files read ({reads.Count}): ")
            .Append(reads.Count == 0 ? "none" : string.Join(", ", reads.Select(r => $"{r.Key} {Spans(r.Value)}")));
        return text.ToString();
    }

    private static string TestLine(int step, ToolUseBlock call, string result)
    {
        var lines = result.Replace("\r\n", "\n", StringComparison.Ordinal).Split('\n');
        var verdict = lines.FirstOrDefault(l => l.StartsWith("RESULT:", StringComparison.Ordinal)) ?? lines[0];
        // A failure by its name: the message may be long and is the model's to read again.
        var failures = lines.Where(l => l.StartsWith("[FAIL]", StringComparison.Ordinal) || l.StartsWith("[PROBLEM]", StringComparison.Ordinal))
            .Select(l => Line(l.Split(": ", 2)[0])).Distinct(StringComparer.Ordinal).Take(ShownFailures).ToList();
        return $"step {step}: {Line(call.Input.ToJsonString())} -> {Line(verdict)}" + (failures.Count > 0 ? "\n    " + string.Join("\n    ", failures) : "");
    }

    // The paths a change names: its own and those of its parts ("more"), a rename's both ends, a glob with where it applies.
    private static IEnumerable<string> Changed(JsonObject input)
    {
        foreach (var part in Parts(input))
        {
            if (String(part, "glob") is { } glob)
            {
                yield return String(part, "path") is { } under ? $"glob {glob} under {under}" : $"glob {glob}";
                continue;
            }

            foreach (var key in (string[])["path", "from", "to"])
            {
                if (String(part, key) is { } path)
                {
                    yield return Normal(path);
                }
            }
        }
    }

    // Every target of a read: a line range, a symbol, a section or an outline; a part without a path reads the call's file.
    private static IEnumerable<(string Path, string Span)> Reads(JsonObject input)
    {
        foreach (var part in Parts(input))
        {
            var path = String(part, "path") ?? String(input, "path");
            var symbol = String(part, "symbol");
            if (path is null && symbol is null)
            {
                continue;
            }

            yield return (path is null ? "(anywhere)" : Normal(path), symbol is not null ? $"symbol {symbol}"
                : String(part, "section") is { } section ? $"section \"{section}\""
                : part["outline"] is JsonValue o && o.TryGetValue<bool>(out var outline) && outline ? "outline"
                : Range(Int(part, "start_line"), Int(part, "end_line")));
        }
    }

    private static IEnumerable<JsonObject> Parts(JsonObject input)
    {
        yield return input;
        foreach (var key in (string[])["more", "targets"])
        {
            if (input[key] is JsonArray more)
            {
                foreach (var part in more.OfType<JsonObject>())
                {
                    yield return part;
                }
            }
        }
    }

    private static string Range(int? start, int? end) => (start, end) switch
    {
        (null or <= 1, null) => "whole",
        (_, null) => $"{start}-end",
        _ => $"{start ?? 1}-{end}",
    };

    // Line ranges merged where they meet or overlap ("1-120,300-end"); other targets follow once each.
    private static string Spans(List<string> spans)
    {
        var ranges = new List<(long Start, long End)>();
        var named = new List<string>();
        foreach (var span in spans.Distinct(StringComparer.Ordinal))
        {
            if (span == "whole")
            {
                ranges.Add((1, long.MaxValue));
            }
            else if (span.Split('-') is [var a, var b] && long.TryParse(a, out var start) && (b == "end" || long.TryParse(b, out _)))
            {
                ranges.Add((start, b == "end" ? long.MaxValue : long.Parse(b)));
            }
            else
            {
                named.Add(span);
            }
        }

        var merged = new List<(long Start, long End)>();
        foreach (var (start, end) in ranges.OrderBy(r => r.Start))
        {
            // start - 1, not End + 1: an open end is long.MaxValue, and + 1 would wrap.
            if (merged.Count > 0 && start - 1 <= merged[^1].End)
            {
                merged[^1] = (merged[^1].Start, Math.Max(merged[^1].End, end));
            }
            else
            {
                merged.Add((start, end));
            }
        }

        return string.Join(",", merged.Select(m => m is (1, long.MaxValue) ? "whole" : m.End == long.MaxValue ? $"{m.Start}-end" : $"{m.Start}-{m.End}")
            .Concat(named));
    }

    private static string? String(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<string>(out var s) && s.Length > 0 ? s : null;

    private static int? Int(JsonObject o, string key) =>
        o[key] is JsonValue v && v.TryGetValue<int>(out var n) ? n : o[key] is JsonValue d && d.TryGetValue<double>(out var x) ? (int)x : null;

    private static string Normal(string path)
    {
        var normal = path.Replace('\\', '/');
        while (normal.StartsWith("./", StringComparison.Ordinal))
        {
            normal = normal[2..];
        }

        return normal;
    }

    private static string Line(string text)
    {
        var line = text.Trim();
        return line.Length > MaxLine ? line[..MaxLine] + "..." : line;
    }
}
