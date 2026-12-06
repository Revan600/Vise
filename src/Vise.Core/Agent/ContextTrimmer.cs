using System.Globalization;
using Vise.Abstractions.Conversation;

namespace Vise.Core.Agent;

/// <param name="TriggerTokens">The prompt size at which old results are trimmed.</param>
/// <param name="KeepTokens">The newest tool results kept whole, in tokens.</param>
/// <param name="MinTokens">A trim that frees less is not made (the provider's cache breaks for little); 0 is half the trigger.</param>
public sealed record TrimSettings(long TriggerTokens = 180_000, long KeepTokens = 40_000, long MinTokens = 0);

/// <summary>What one look at the prompt did: results trimmed (0: none) and, when it backed off, why.</summary>
public sealed record TrimOutcome(int Results, long PromptTokens, long FreedTokens, string? Raised)
{
    public string Text => Results == 0 ? Raised ?? ""
        : string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{(Raised is null ? "" : Raised + "; ")}trimmed {Results} old tool result(s) at {PromptTokens} prompt tokens, about {FreedTokens} tokens freed");
}

/// <summary>
/// Keeps a long run's prompt in bounds. When it reaches the trigger, the results of old calls that give the same answer
/// again (read-only tools) become a one-line stub naming the call, an old test run keeps only its verdict lines, and
/// everything newer than the kept tokens stays whole; what changed the work (edits, snapshots) always stays. A result the
/// model fetches again after a trim is never trimmed again; when much of one trim comes back, the trigger doubles, so
/// trimming backs off instead of capping the context.
/// </summary>
public sealed class ContextTrimmer(TrimSettings settings, Func<string, bool> reproducible)
{
    private const int ShortResult = 300;
    private const int MaxInputChars = 160;
    private const int VerdictLines = 15;
    private const string Stub = "[result elided ";
    private const string Verdict = "[run_tests output shortened ";

    // Characters a token holds, about, for a conversation the provider has not measured yet.
    private const int CharsPerToken = 4;

    private readonly HashSet<string> everElided = new(StringComparer.Ordinal);
    private readonly HashSet<string> lastCycle = new(StringComparer.Ordinal);
    private readonly HashSet<string> cameBack = new(StringComparer.Ordinal);
    private readonly HashSet<string> hot = new(StringComparer.Ordinal);
    private long trigger = settings.TriggerTokens;
    private long min = settings.MinTokens > 0 ? settings.MinTokens : settings.TriggerTokens / 2;
    private long lastCheck;

    /// <summary>A call the model makes: one that asks again for an elided result keeps its new result whole.</summary>
    public void Called(ToolUseBlock call)
    {
        var key = Key(call);
        if (everElided.Contains(key))
        {
            hot.Add(call.Id);
            if (lastCycle.Contains(key))
            {
                cameBack.Add(key);
            }
        }
    }

    /// <summary>The prompt size of a conversation the provider has not measured (a saved one taken up again).</summary>
    public static long Estimate(IReadOnlyList<ChatMessage> messages, long fixedChars) => (Chars(messages) + fixedChars) / CharsPerToken;

    /// <summary>Trims before a request when the last prompt reached the trigger; returns what it did, or null.</summary>
    /// <param name="promptTokens">The tokens of the last prompt (new, cached and cache-written).</param>
    /// <param name="fixedChars">The system prompt and tool schemas, which the prompt carries besides the messages.</param>
    public TrimOutcome? Trim(List<ChatMessage> messages, long promptTokens, long fixedChars)
    {
        if (promptTokens < trigger || promptTokens - lastCheck < min)
        {
            return null;
        }

        string? raised = null;
        if (lastCycle.Count > 0 && cameBack.Count * 5 > lastCycle.Count * 2)
        {
            raised = $"trim trigger raised from {trigger} to {trigger * 2} tokens: {cameBack.Count} of {lastCycle.Count} trimmed results were fetched again";
            trigger *= 2;
            min = settings.MinTokens > 0 ? settings.MinTokens : trigger / 2;
            lastCycle.Clear();
            cameBack.Clear();
            if (promptTokens < trigger)
            {
                return new TrimOutcome(0, promptTokens, 0, raised);
            }
        }

        var before = Chars(messages);
        var perChar = (double)promptTokens / Math.Max(1, before + fixedChars);
        var keepFrom = KeepFrom(messages, settings.KeepTokens, perChar);
        var names = new Dictionary<string, ToolUseBlock>(StringComparer.Ordinal);
        foreach (var call in messages.Where(m => m.Role == ChatRole.Assistant).SelectMany(m => m.Content.OfType<ToolUseBlock>()))
        {
            names[call.Id] = call;
        }

        var trial = new List<ChatMessage>(messages);
        var keys = new List<string>();
        var elided = 0;
        for (var i = 0; i < keepFrom; i++)
        {
            if (trial[i].Role != ChatRole.User || !trial[i].Content.OfType<ToolResultBlock>().Any())
            {
                continue;
            }

            var changed = false;
            var blocks = trial[i].Content.Select(block =>
            {
                if (block is not ToolResultBlock result || result.Content.Length <= ShortResult || result.Content.StartsWith(Stub, StringComparison.Ordinal)
                    || result.Content.StartsWith(Verdict, StringComparison.Ordinal) || hot.Contains(result.ToolUseId)
                    || !names.TryGetValue(result.ToolUseId, out var call))
                {
                    return block;
                }

                string? content = call.Name == "run_tests" ? VerdictOf(result.Content)
                    : reproducible(call.Name) ? $"{Stub}to save context: {Label(call)}; it was {result.Content.Length} chars. Call it again if you need it.]"
                    : null;
                if (content is null)
                {
                    return block;
                }

                if (call.Name != "run_tests")
                {
                    keys.Add(Key(call));
                }

                changed = true;
                elided++;
                return result with { Content = content };
            }).ToList();
            if (changed)
            {
                trial[i] = trial[i] with { Content = blocks };
            }
        }

        var freed = (long)((before - Chars(trial)) * perChar);
        if (elided == 0 || freed < min)
        {
            lastCheck = promptTokens;
            return raised is null ? null : new TrimOutcome(0, promptTokens, 0, raised);
        }

        messages.Clear();
        messages.AddRange(trial);
        lastCheck = 0;
        lastCycle.Clear();
        cameBack.Clear();
        foreach (var key in keys)
        {
            lastCycle.Add(key);
            everElided.Add(key);
        }

        return new TrimOutcome(elided, promptTokens, freed, raised);
    }

    // The newest results message is always kept, then older ones while their results stay within the kept tokens.
    private static int KeepFrom(List<ChatMessage> messages, long keepTokens, double perChar)
    {
        long chars = 0;
        var newest = true;
        for (var i = messages.Count - 1; i >= 0; i--)
        {
            var results = messages[i].Content.OfType<ToolResultBlock>().ToList();
            if (messages[i].Role != ChatRole.User || results.Count == 0)
            {
                continue;
            }

            chars += results.Sum(r => r.Content.Length);
            if (!newest && chars * perChar > keepTokens)
            {
                return i + 1;
            }

            newest = false;
        }

        return 0;
    }

    // A later run supersedes an old one, but what failed when is history the model may need.
    private static string VerdictOf(string output)
    {
        var lines = output.Split('\n').Select(l => l.TrimEnd('\r'))
            .Where(l => l.StartsWith("RESULT:", StringComparison.Ordinal) || l.StartsWith("[FAIL]", StringComparison.Ordinal) || l.EndsWith("more failures]", StringComparison.Ordinal))
            .Take(VerdictLines);
        return $"{Verdict}to save context; it was {output.Length} chars; its verdict lines:]\n{string.Join('\n', lines)}";
    }

    private static string Label(ToolUseBlock call)
    {
        var input = call.Input.ToJsonString();
        return $"{call.Name} {(input.Length > MaxInputChars ? input[..MaxInputChars] + "..." : input)}";
    }

    private static string Key(ToolUseBlock call) => call.Name + "|" + call.Input.ToJsonString();

    private static long Chars(IReadOnlyList<ChatMessage> messages) => messages.Sum(m => m.Content.Sum(b => (long)(b switch
    {
        TextBlock t => t.Text.Length,
        ThinkingBlock t => t.Text.Length,
        ToolUseBlock t => t.Input.ToJsonString().Length,
        ToolResultBlock t => t.Content.Length,
        _ => 0,
    })));
}
