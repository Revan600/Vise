using System.Globalization;
using Vise.Abstractions.Conversation;

namespace Vise.Core.Agent;

/// <param name="KeepTokens">The newest tool results kept whole, in tokens.</param>
/// <param name="WindowTokens">A limit on the context window the project sets; 0 none.</param>
public sealed record TrimSettings(long KeepTokens = 40_000, long WindowTokens = 0);

/// <summary>What one look at the prompt did: results trimmed (0: none) and a note on why it trimmed or did not.</summary>
public sealed record TrimOutcome(int Results, long PromptTokens, long FreedTokens, string? Note)
{
    public string Text => Results == 0 ? Note ?? ""
        : string.Create(System.Globalization.CultureInfo.InvariantCulture,
            $"{(Note is null ? "" : Note + "; ")}trimmed {Results} old tool result(s) at {PromptTokens} prompt tokens, about {FreedTokens} tokens freed");
}

/// <summary>
/// Keeps a prompt within the model's window when nothing better does. A trim turns the results of old calls that give
/// the same answer again (read-only tools) into a one-line stub naming the call, keeps only the verdict lines of an old
/// test run, and leaves whole everything newer than the kept tokens and what changed the work (edits, snapshots). A
/// result the model fetches again after a trim is never trimmed again.
/// <para>
/// A trim is made only near the window: each one breaks the provider's cache at the first changed message, and trimming
/// to save money did not pay (at a 50x cache discount keeping old results cached is cheaper than resending what follows
/// them). Compaction is what keeps a long run small; trims are its fallback, and what fits a prompt a provider refused.
/// </para>
/// </summary>
/// <param name="modelWindow">The window of the model in use now, asked at every look (a pool may move to another); 0 unknown.</param>
public sealed class ContextTrimmer(TrimSettings settings, Func<string, bool> reproducible, Func<long>? modelWindow = null)
{
    private const int ShortResult = 300;
    private const int MaxInputChars = 160;
    private const int VerdictLines = 15;
    private const string Stub = "[result elided ";
    private const string Verdict = "[run_tests output shortened ";

    // Characters a token holds, about, for a conversation the provider has not measured yet.
    public const int CharsPerToken = 4;

    private readonly HashSet<string> everElided = new(StringComparer.Ordinal);
    private readonly HashSet<string> hot = new(StringComparer.Ordinal);

    // A window a provider named when it refused a prompt as too long; 0 none.
    private long learned;

    // Near the window the old results free too little to be worth a broken cache: said once until a trim is made again.
    private bool floored;

    /// <summary>A call the model makes: one that asks again for an elided result keeps its new result whole.</summary>
    public void Called(ToolUseBlock call)
    {
        if (everElided.Contains(Key(call)))
        {
            hot.Add(call.Id);
        }
    }

    /// <summary>The prompt size of a conversation the provider has not measured (a saved one taken up again).</summary>
    public static long Estimate(IReadOnlyList<ChatMessage> messages, long fixedChars) => (Chars(messages) + fixedChars) / CharsPerToken;

    /// <summary>Trims before a request when the prompt is within the kept tokens of the window; returns what it did, or null.</summary>
    /// <param name="promptTokens">The tokens of the last prompt (new, cached and cache-written).</param>
    /// <param name="fixedChars">The system prompt and tool schemas, which the prompt carries besides the messages.</param>
    public TrimOutcome? Trim(List<ChatMessage> messages, long promptTokens, long fixedChars)
    {
        var window = Window();
        if (window <= 0 || promptTokens < Start())
        {
            return null;
        }

        // A trim is made to last, since each breaks the provider's cache: it frees at least half the kept tokens and lands
        // that far below where the next one starts, taking the kept results too (all but the last step's) when the older
        // ones are not enough. One that cannot is not made: the prompt is then mostly what a trim cannot touch, and
        // trimming a little at every step only paid for broken caches (two runs of 2026-12-07 at a 160k window: 18 and 20
        // trims, the later ones freeing 1 to 4k tokens each).
        var least = settings.KeepTokens / 2;
        var cut = Cut(messages, promptTokens, fixedChars, settings.KeepTokens);
        if (promptTokens - cut.Freed > window - settings.KeepTokens - least && Cut(messages, promptTokens, fixedChars, 0) is { } deeper
            && deeper.Freed > cut.Freed)
        {
            cut = deeper;
        }

        if (cut.Elided == 0 || cut.Freed < least)
        {
            if (floored)
            {
                return null;
            }

            floored = true;
            return new TrimOutcome(0, promptTokens, 0, $"not trimmed near the window: {promptTokens} of {window} tokens, and old results would free only "
                + $"{Math.Max(0, cut.Freed)}; the rest is what trims leave (history.compact can shrink it)");
        }

        floored = false;
        Apply(messages, cut);
        return new TrimOutcome(cut.Elided, promptTokens, cut.Freed, $"trimmed near the window: {promptTokens} of {window} tokens");
    }

    /// <summary>
    /// The provider refused the prompt as over its window: old results go whatever it costs, the kept ones too when that
    /// is not enough, and the newest result is cut last, until the prompt is within <paramref name="limit"/>. A window
    /// the provider named holds for the rest of the run. Null when nothing could go.
    /// </summary>
    /// <param name="promptTokens">The refused prompt's tokens, as well as they are known.</param>
    /// <param name="window">The window the provider named, if it named one.</param>
    public TrimOutcome? Fit(List<ChatMessage> messages, long promptTokens, long fixedChars, long limit, long? window)
    {
        if (window is > 0 and var named)
        {
            learned = learned > 0 ? Math.Min(learned, named) : named;
        }

        var elided = 0;
        var freed = 0L;
        foreach (var keep in (ReadOnlySpan<long>)[settings.KeepTokens, 0])
        {
            if (promptTokens - freed <= limit)
            {
                break;
            }

            var cut = Cut(messages, promptTokens - freed, fixedChars, keep);
            if (cut.Elided > 0 && cut.Freed > 0)
            {
                Apply(messages, cut);
                elided += cut.Elided;
                freed += cut.Freed;
            }
        }

        if (promptTokens - freed > limit && CutNewest(messages, promptTokens - freed, fixedChars, promptTokens - freed - limit) is > 0 and var cutNewest)
        {
            elided++;
            freed += cutNewest;
        }

        return freed <= 0 ? null : new TrimOutcome(elided, promptTokens, freed, string.Create(CultureInfo.InvariantCulture,
            $"the prompt was over the context window{(window is { } w ? $" of {w} tokens" : "")}: cut to about {promptTokens - freed} tokens to fit {limit}"));
    }

    // The newest results lose the end of their largest result, enough to free about `tokens`; the tokens it freed.
    private static long CutNewest(List<ChatMessage> messages, long promptTokens, long fixedChars, long tokens)
    {
        var perChar = (double)promptTokens / Math.Max(1, Chars(messages) + fixedChars);
        var index = messages.FindLastIndex(m => m.Role == ChatRole.User && m.Content.OfType<ToolResultBlock>().Any());
        if (index < 0)
        {
            return 0;
        }

        var largest = messages[index].Content.OfType<ToolResultBlock>().MaxBy(r => r.Content.Length)!;
        var drop = Math.Min(largest.Content.Length, (int)Math.Ceiling(tokens / Math.Max(perChar, double.Epsilon)) + CutNote.Length);
        if (drop <= CutNote.Length)
        {
            return 0;
        }

        var kept = largest with { Content = largest.Content[..(largest.Content.Length - drop)] + CutNote };
        messages[index] = messages[index] with { Content = [.. messages[index].Content.Select(b => ReferenceEquals(b, largest) ? kept : b)] };
        return (long)((drop - CutNote.Length) * perChar);
    }

    private const string CutNote = "\n[the rest of this result was cut to fit the model's context window]";

    private void Apply(List<ChatMessage> messages, Trimmed cut)
    {
        messages.Clear();
        messages.AddRange(cut.Trial);
        foreach (var key in cut.Keys)
        {
            everElided.Add(key);
        }
    }

    /// <summary>Why a run cannot start with this window: the kept results alone would fill it, and every step would trim.</summary>
    public string? WindowProblem(string provider) => Window() is > 0 and var window && window <= settings.KeepTokens
        ? $"the context window of {provider} ({window} tokens) is not larger than history.keepTokens ({settings.KeepTokens}); lower keepTokens for this model"
        : null;

    /// <summary>The prompt at which trims start: the kept tokens below the window; 0 when no window is known.</summary>
    public long Start() => Window() is > 0 and var window ? window - settings.KeepTokens : 0;

    /// <summary>The window a trim must keep the prompt within: the smallest of the model's, the project's limit and one a provider named; 0 when none is known.</summary>
    public long Window()
    {
        long smallest = 0;
        foreach (var known in (ReadOnlySpan<long>)[modelWindow?.Invoke() ?? 0, settings.WindowTokens, learned])
        {
            smallest = known > 0 && (smallest == 0 || known < smallest) ? known : smallest;
        }

        return smallest;
    }

    // The trimmed copy of the conversation and about how many tokens it frees.
    private sealed record Trimmed(List<ChatMessage> Trial, List<string> Keys, int Elided, long Freed);

    private Trimmed Cut(List<ChatMessage> messages, long promptTokens, long fixedChars, long keepTokens)
    {
        var before = Chars(messages);
        var perChar = (double)promptTokens / Math.Max(1, before + fixedChars);
        var keepFrom = KeepFrom(messages, keepTokens, perChar);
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
        return new Trimmed(trial, keys, elided, freed);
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

    /// <summary>The characters of messages that count toward the prompt: text, reasoning, call inputs and results.</summary>
    public static long Chars(IEnumerable<ChatMessage> messages) => messages.Sum(m => m.Content.Sum(b => (long)(b switch
    {
        TextBlock t => t.Text.Length,
        ThinkingBlock t => t.Text.Length,
        ToolUseBlock t => t.Input.ToJsonString().Length,
        ToolResultBlock t => t.Content.Length,
        _ => 0,
    })));
}
