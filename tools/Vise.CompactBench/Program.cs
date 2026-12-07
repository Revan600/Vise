using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using Vise.Abstractions.Conversation;
using Vise.Abstractions.Models;
using Vise.Abstractions.Tools;
using Vise.Config.Paths;
using Vise.Config.Providers;
using Vise.Core.Agent;
using Vise.Prompts;
using Vise.Providers;
using Vise.Providers.Http;
using Vise.Providers.Pool;

// The offline bench of context compaction: a recorded conversation is cut at a step, the model writes its notes there,
// the conversation is rebuilt as a compaction would, and the model takes one step on it. The notes and that step are
// measured against what the recorded run did after the cut. Nothing is executed: the step's calls are only recorded.
// usage: Vise.CompactBench --session <dir> --provider <name> --out <dir> (--steps 40,60 | --at-tokens 100000,150000)
//   [--workspace <dir>: its .vise/rules.md joins the system prompt, its tracked files check the notes' references]
//   [--label <name>] [--tail 2,4,8] [--tail-tokens 30000] [--reasoning keep,drop] [--no-follow]
//   [--notes-effort off: the effort of the notes request only; the step after keeps the provider's]
var options = Options.Parse(args);
if (options.Get("session") is not { } sessionDir || options.Get("provider") is not { } providerName || options.Get("out") is not { } outDir)
{
    Console.Error.WriteLine("usage: Vise.CompactBench --session <dir> --provider <name> --out <dir> (--steps 40,60 | --at-tokens 100000,150000) "
        + "[--workspace <dir>] [--label name] [--tail 2,4,8] [--tail-tokens 30000] [--reasoning keep,drop] [--no-follow] [--notes-effort off]");
    return 2;
}

var conversation = new ConversationLog(Path.Combine(sessionDir, "conversation.jsonl")).Load();
var label = options.Get("label") ?? Path.GetFileName(Path.GetFullPath(sessionDir).TrimEnd('\\', '/'));
var workspace = options.Get("workspace");
List<int> tails = [.. (options.Get("tail") ?? "4").Split(',', StringSplitOptions.RemoveEmptyEntries).Select(t => int.Parse(t, CultureInfo.InvariantCulture))];
var tailTokens = long.Parse(options.Get("tail-tokens") ?? "30000", CultureInfo.InvariantCulture);
var reasoningModes = (options.Get("reasoning") ?? "drop").Split(',', StringSplitOptions.RemoveEmptyEntries);
var follow = !options.Has("no-follow");
Directory.CreateDirectory(outDir);

var system = PromptLibrary.Implement;
if (workspace is not null && Path.Combine(workspace, ".vise", "rules.md") is var rules && File.Exists(rules))
{
    system = $"{system}\n\n# Project rules\n\n{File.ReadAllText(rules).Trim()}";
}

// The recorded run's tools by name only: their schemas are not recorded, and no call is executed here.
List<ToolSchema> schemas = [.. conversation.SelectMany(m => m.Content).OfType<ToolUseBlock>().Select(u => u.Name).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)
    .Select(name => new ToolSchema(name, $"The {name} tool of the run.", new JsonObject { ["type"] = "object" }))];
var touched = Touched(conversation);
var tracked = workspace is null ? null : Tracked(workspace);

var paths = UserPaths.FromEnvironment();
var settings = ProviderCatalog.Load(paths.ProvidersFile).Get(providerName);
var key = new ApiKeyResolver(paths, Environment.GetEnvironmentVariable).Resolve(settings);
using var http = new HttpClient { Timeout = TimeSpan.FromMinutes(15) };
void Note(string text) => Console.Error.WriteLine("note: " + text);
var ordered = await new OpenRouterOrder(http, Path.Combine(paths.Home, "cache"), TimeProvider.System, Note).ApplyAsync(settings, CancellationToken.None, key);
var factory = new ModelClientFactory(http, new RetryPolicy(), w => Console.Error.WriteLine("warning: " + w), Path.Combine(paths.Home, "rate"), TimeProvider.System, null, Note);
var model = factory.Create(ordered, key);
var notesEffort = options.Get("notes-effort");
var notesModel = notesEffort is null ? model : factory.Create(ordered with { Effort = notesEffort }, key);

var steps = options.Get("steps") is { } given
    ? given.Split(',').Select(s => int.Parse(s, CultureInfo.InvariantCulture)).ToList()
    : (options.Get("at-tokens") ?? "100000,150000").Split(',').Select(t => StepAt(conversation, long.Parse(t, CultureInfo.InvariantCulture))).Where(s => s > 0).Distinct().ToList();
foreach (var step in steps)
{
    var cut = Compaction.CutAtStep(conversation, step);
    var record = new JsonObject
    {
        ["label"] = label, ["step"] = step, ["provider"] = settings.Name, ["model"] = settings.Model, ["notesEffort"] = notesEffort ?? settings.Effort,
        ["cutTokensEstimate"] = ContextTrimmer.Estimate(cut, system.Length),
    };

    // The notes: one request with the instruction, no tool calls allowed.
    var clock = Stopwatch.StartNew();
    ModelResponse reply;
    try
    {
        reply = await notesModel.SendAsync(new ModelRequest(system, schemas, Compaction.WithInstruction(cut), NoToolCalls: true), CancellationToken.None);
    }
    catch (ProviderException e)
    {
        record["error"] = e.Message;
        Write(record);
        continue;
    }

    var text = string.Concat(reply.Content.OfType<TextBlock>().Select(t => t.Text));
    var reasoning = string.Concat(reply.Content.OfType<ThinkingBlock>().Select(t => t.Text));
    var (notes, source) = Compaction.PickNotes(text, reasoning);
    var problems = Compaction.Problems(notes).ToList();
    if (reply.Content.OfType<ToolUseBlock>().Select(u => u.Name).ToList() is { Count: > 0 } called)
    {
        problems.Add("called " + string.Join(", ", called));
    }

    record["notesPrompt"] = reply.Usage.Input + reply.Usage.CacheRead + reply.Usage.CacheWrite;
    record["notesOutput"] = reply.Usage.Output;
    record["notesReasoning"] = reply.Usage.Reasoning;
    record["notesCost"] = reply.CostUsd;
    record["notesMs"] = clock.ElapsedMilliseconds;
    record["notesFrom"] = source;
    record["notesWords"] = Compaction.Words(notes);
    record["servedBy"] = reply.ServedBy;
    record["problems"] = new JsonArray([.. problems.Select(p => (JsonNode)p)]);
    Measure(record, notes, step);

    var ledger = new CompactionLedger(Kind);
    ledger.AddRange(cut);
    var state = ledger.Block();
    var stem = Path.Combine(outDir, $"{label}-s{step}");
    File.WriteAllText(stem + ".notes.md", notes);
    File.WriteAllText(stem + ".state.txt", state);
    if (reasoning.Length > 0)
    {
        File.WriteAllText(stem + ".reasoning.txt", reasoning);
    }

    if (!follow || problems.Any(p => !Compaction.Soft(p)))
    {
        Write(record);
        continue;
    }

    record["stateChars"] = state.Length;
    foreach (var (tailTurns, mode) in tails.SelectMany(t => reasoningModes.Select(m => (t, m))))
    {
        var tail = Compaction.TailStart(cut, tailTurns, tailTokens * 4);
        if (tail < 0)
        {
            continue;
        }

        // One step on the compacted conversation: does the provider take it, how big is it, and where does the model go.
        var turns = cut.Skip(tail).Count(m => m.Role == ChatRole.Assistant);
        var package = Compaction.Package(step, 1, state, notes, turns);
        var rebuilt = Compaction.Rebuild(Compaction.Tasks(cut), package, cut, tail, keepReasoning: mode == "keep");
        var after = new JsonObject { ["tailTurns"] = turns, ["estimate"] = ContextTrimmer.Estimate(rebuilt, system.Length) };
        try
        {
            var next = await model.SendAsync(new ModelRequest(system, schemas, rebuilt), CancellationToken.None);
            var calls = next.Content.OfType<ToolUseBlock>().ToList();
            after["prompt"] = next.Usage.Input + next.Usage.CacheRead + next.Usage.CacheWrite;
            after["cost"] = next.CostUsd;
            after["calls"] = new JsonArray([.. calls.Select(c => (JsonNode)$"{c.Name} {Clip(c.Input.ToJsonString(), 200)}")]);
            var soon = Soon(step);
            after["hit"] = soon.Count == 0 ? null : calls.Any(c => Kind(c.Name) is CallKind.Read or CallKind.Change && Paths(c.Input).Any(soon.Contains));
            after["text"] = Clip(string.Concat(next.Content.OfType<TextBlock>().Select(t => t.Text)), 400);
        }
        catch (ProviderException e)
        {
            after["error"] = e.Message;
        }

        record[$"follow-t{tailTurns}-{mode}"] = after;
    }

    Write(record);
}

return 0;

void Write(JsonObject record)
{
    var line = record.ToJsonString();
    File.AppendAllText(Path.Combine(outDir, "bench.jsonl"), line + "\n");
    Console.WriteLine(line);
}

// The metrics of notes against the recorded run: whether the next step names a file the run touched in its next five
// steps, the share of files touched both before and after the cut that the notes name, the path:line references and the
// share whose file exists, and the dead ends listed.
void Measure(JsonObject record, string notes, int step)
{
    var before = touched.Where(t => t.Key <= step).SelectMany(t => t.Value).ToHashSet(StringComparer.Ordinal);
    var needed = touched.Where(t => t.Key > step).SelectMany(t => t.Value).Where(before.Contains).ToHashSet(StringComparer.Ordinal);
    var soon = Soon(step);
    var next = Section(notes, "Next step");
    record["nextHit"] = soon.Count == 0 ? null : soon.Any(p => Mentions(next, p));
    record["needed"] = needed.Count;
    record["fwdRecall"] = needed.Count == 0 ? null : Math.Round((double)needed.Count(p => Mentions(notes, p)) / needed.Count, 2);
    var refs = Regex.Matches(notes, @"([\w./\\-]+\.[A-Za-z]{1,5}):(\d+)").Select(m => Relative(m.Groups[1].Value.Replace('\\', '/'))).ToList();
    record["refs"] = refs.Count;
    record["refsOk"] = refs.Count == 0 || tracked is null ? null
        : Math.Round((double)refs.Count(r => tracked.Any(t => t == r || t.EndsWith("/" + r, StringComparison.Ordinal))) / refs.Count, 2);
    record["deadEnds"] = Section(notes, "Dead ends").Split('\n').Count(l => Regex.IsMatch(l, @"^\s*([-*]|\d+\.)\s"));
}

HashSet<string> Soon(int step) =>
    touched.Where(t => t.Key > step && t.Key <= step + 5).SelectMany(t => t.Value).ToHashSet(StringComparer.Ordinal);

static bool Mentions(string text, string path) => text.Contains(path, StringComparison.Ordinal) || text.Contains(Path.GetFileName(path), StringComparison.Ordinal);

static string Section(string notes, string name)
{
    var match = Regex.Match(notes, $@"^#{{1,3}}\s*{Regex.Escape(name)}\b.*?$(.*?)(?=^#{{1,3}}\s|\z)", RegexOptions.Multiline | RegexOptions.Singleline | RegexOptions.IgnoreCase);
    return match.Success ? match.Groups[1].Value : "";
}

// Step -> the files its calls read or changed (a search's directory is not a file the work needs).
static Dictionary<int, HashSet<string>> Touched(IReadOnlyList<ChatMessage> messages)
{
    var touched = new Dictionary<int, HashSet<string>>();
    var step = 0;
    foreach (var message in messages.Where(m => m.Role == ChatRole.Assistant))
    {
        touched[++step] = [.. message.Content.OfType<ToolUseBlock>().Where(c => Kind(c.Name) is CallKind.Read or CallKind.Change).SelectMany(c => Paths(c.Input))];
    }

    return touched;
}

static IEnumerable<string> Paths(JsonObject input)
{
    IEnumerable<JsonObject> parts = [input, .. (input["more"] as JsonArray ?? []).OfType<JsonObject>()];
    foreach (var part in parts)
    {
        foreach (var key in (string[])["path", "from", "to"])
        {
            if (part[key] is JsonValue v && v.TryGetValue<string>(out var path) && path.Replace('\\', '/') is var p && p.Contains('/', StringComparison.Ordinal))
            {
                yield return Relative(p);
            }
        }
    }
}

// The first step whose conversation reaches about the given prompt tokens.
static int StepAt(IReadOnlyList<ChatMessage> messages, long tokens)
{
    var step = 0;
    for (var i = 0; i < messages.Count; i++)
    {
        if (messages[i].Role == ChatRole.Assistant)
        {
            step++;
        }

        if (ContextTrimmer.Chars(messages.Take(i + 1)) / 4 >= tokens)
        {
            return step;
        }
    }

    return 0;
}

static List<string> Tracked(string workspace)
{
    using var git = Process.Start(new ProcessStartInfo("git", ["-C", workspace, "ls-files"]) { RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8 })!;
    var files = git.StandardOutput.ReadToEnd().Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();
    git.WaitForExit();
    return files;
}

static CallKind Kind(string name) => name switch
{
    "read" => CallKind.Read,
    "edit" or "write" or "delete" or "rename" or "replace_in_files" or "restore" or "snapshot" => CallKind.Change,
    "run_tests" => CallKind.Test,
    _ => CallKind.Other,
};

static string Relative(string path) => path.StartsWith("./", StringComparison.Ordinal) ? Relative(path[2..]) : path;

static string Clip(string text, int max) => text.Length > max ? text[..max] + "..." : text;

internal sealed class Options
{
    private readonly Dictionary<string, string?> values = new(StringComparer.Ordinal);

    public static Options Parse(string[] args)
    {
        var options = new Options();
        for (var i = 0; i < args.Length; i++)
        {
            if (args[i].StartsWith("--", StringComparison.Ordinal))
            {
                var name = args[i][2..];
                options.values[name] = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[++i] : null;
            }
        }

        return options;
    }

    public string? Get(string name) => values.GetValueOrDefault(name);

    public bool Has(string name) => values.ContainsKey(name);
}
