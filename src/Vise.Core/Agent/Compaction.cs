using System.Text.RegularExpressions;
using Vise.Abstractions.Conversation;

namespace Vise.Core.Agent;

/// <summary>
/// Context compaction near the model's window: the model writes its working notes once, and the conversation starts
/// again with the task, a state block the harness computes from the calls, the notes, and the last few steps verbatim.
/// The notes hold only what exists in the model's head (plan, facts with sources, dead ends, decisions); what the harness
/// can know itself (changed files, test verdicts, what was read) comes from the state block, so notes cannot lose it.
/// </summary>
public static partial class Compaction
{
    public static IReadOnlyList<string> Sections { get; } = ["Plan", "Facts", "Cause", "Dead ends", "Decisions", "Open questions", "Next step"];

    public const int MaxWords = 2500;

    /// <summary>The start of the text a compacted conversation's first message carries after the task.</summary>
    public const string Mark = "[context compacted]";

    public const string Instruction = """
        Context compaction. Stop working for one turn and write your working notes; do not call any tool.

        After this turn you go on in a fresh context that holds: your task exactly as it was given; a state block the
        harness computes from your calls (the files you changed, the tests you ran and their verdicts, the files and line
        ranges you read); these notes; and your last few steps verbatim. Everything else in this conversation - old tool
        results and your reasoning - will be gone. Write down what exists only in your head, as if you were handing the
        work to yourself tomorrow:

        ## Plan
        The steps of the task, each marked done, in progress or not started.
        ## Facts
        What you established, each with its source (`path:line`, or the tool call that showed it); mark anything you did
        not verify "unverified". Keep the exact names, signatures, ids and numbers you will need again, so you do not have
        to look them up a second time.
        ## Cause
        The cause of the problem you work on, or your answer so far, with sources (or what you know of it yet).
        ## Dead ends
        Every approach you tried that failed or that you rejected, and why, so you do not try it again.
        ## Decisions
        The choices you made and why.
        ## Open questions
        What you still need to find out, and where you plan to look.
        ## Next step
        The exact next action: the tool and its target.

        Do not restate the task or the state block. Do not report test verdicts (the state block has them); you may note
        why a test fails. At most 2,500 words. Answer with the notes only, starting with "## Plan".
        """;

    /// <summary>What is wrong with notes: empty, a section missing, or far over the word limit (a soft problem).</summary>
    public static IReadOnlyList<string> Problems(string notes)
    {
        if (string.IsNullOrWhiteSpace(notes))
        {
            return ["empty"];
        }

        var problems = new List<string>();
        foreach (var section in Sections)
        {
            if (!Heading(section).IsMatch(notes))
            {
                problems.Add($"no section {section}");
            }
        }

        var words = Words(notes);
        if (words > MaxWords * 6 / 5)
        {
            problems.Add($"{words} words (limit {MaxWords})");
        }

        return problems;
    }

    /// <summary>
    /// Whether a problem leaves the notes usable: they are long, or the reply also called a tool (which is not run). A
    /// call alone, with notes missing sections, is still no answer: their own problems say so.
    /// </summary>
    public static bool Soft(string problem) =>
        problem.EndsWith($"(limit {MaxWords})", StringComparison.Ordinal) || problem.StartsWith(CalledPrefix, StringComparison.Ordinal);

    /// <summary>The problem a reply that called tools has: <c>called read, grep</c>.</summary>
    public const string CalledPrefix = "called ";

    public static int Words(string text) => WordPattern().Count(text);

    /// <summary>
    /// The notes of an answer: its text, or, when the text is empty and the reasoning holds every section, the reasoning
    /// from its Plan heading (a model may write the whole notes while thinking and answer with nothing). Source says which:
    /// "text", "reasoning" or "none".
    /// </summary>
    public static (string Notes, string Source) PickNotes(string text, string reasoning)
    {
        if (!string.IsNullOrWhiteSpace(text))
        {
            return (text.Trim(), "text");
        }

        if (!string.IsNullOrWhiteSpace(reasoning) && !Problems(reasoning).Any(p => p.StartsWith("no section", StringComparison.Ordinal)))
        {
            var start = Heading(Sections[0]).Match(reasoning);
            return ((start.Success ? reasoning[start.Index..] : reasoning).Trim(), "reasoning");
        }

        return ("", "none");
    }

    /// <summary>The conversation up to the end of step <paramref name="step"/>: its assistant turn and the results after it.</summary>
    public static List<ChatMessage> CutAtStep(IReadOnlyList<ChatMessage> messages, int step)
    {
        var cut = new List<ChatMessage>();
        var assistants = 0;
        foreach (var message in messages)
        {
            if (message.Role == ChatRole.Assistant && ++assistants > step)
            {
                break;
            }

            cut.Add(message);
        }

        return cut;
    }

    /// <summary>
    /// The request for notes: the conversation with the instruction added to its last user turn (the results of the last
    /// step), so the roles still alternate; a conversation that ends with the model's turn gets a turn of its own.
    /// </summary>
    public static List<ChatMessage> WithInstruction(IReadOnlyList<ChatMessage> messages)
    {
        var request = new List<ChatMessage>(messages);
        if (request.Count > 0 && request[^1].Role == ChatRole.User)
        {
            request[^1] = request[^1] with { Content = [.. request[^1].Content, new TextBlock(Instruction)] };
        }
        else
        {
            request.Add(ChatMessage.UserText(Instruction));
        }

        return request;
    }

    /// <summary>
    /// Where the verbatim tail starts: the assistant message that opens the last <paramref name="turns"/> model turns,
    /// fewer while the tail is over <paramref name="maxChars"/>, at least one. Starting at a model turn keeps every call
    /// with its results and the roles alternating after the new first message. -1 when there is no model turn to keep.
    /// </summary>
    public static int TailStart(IReadOnlyList<ChatMessage> messages, int turns, long maxChars)
    {
        var starts = new List<int>();
        for (var i = 1; i < messages.Count; i++)
        {
            if (messages[i].Role == ChatRole.Assistant)
            {
                starts.Add(i);
            }
        }

        for (var k = Math.Min(turns, starts.Count); k >= 1; k--)
        {
            var from = starts[^k];
            if (k == 1 || ContextTrimmer.Chars(messages.Skip(from)) <= maxChars)
            {
                return from;
            }
        }

        return -1;
    }

    /// <summary>The task texts of a conversation: its first message, without the compaction text an earlier compaction added.</summary>
    public static IReadOnlyList<string> Tasks(IReadOnlyList<ChatMessage> messages) =>
        messages.Count == 0 || messages[0].Role != ChatRole.User
            ? []
            : [.. messages[0].Content.OfType<TextBlock>().Select(t => t.Text).Where(t => !t.TrimStart().StartsWith(Mark, StringComparison.Ordinal))];

    /// <summary>The text that follows the task in a compacted conversation's first message.</summary>
    public static string Package(int step, int compaction, string state, string notes, int tailTurns) =>
        $"{Mark} at step {step} (compaction {compaction} of this run): the old tool results and your reasoning are gone. Below "
        + $"are the state the harness computed and the notes you wrote at that moment; your last {tailTurns} step(s) follow "
        + "verbatim. Read a file again when you need its exact text, and check line numbers from the notes before relying on "
        + $"them.\n\n{state}\n\nYOUR NOTES (written at step {step}):\n{notes.Trim()}";

    /// <summary>
    /// The compacted conversation: one user message with the task texts and the package, then the tail from
    /// <paramref name="tailStart"/> verbatim; without <paramref name="keepReasoning"/> the tail's reasoning and the
    /// provider data of its calls are dropped (a turn left with nothing says so, since APIs refuse empty turns).
    /// </summary>
    public static List<ChatMessage> Rebuild(IReadOnlyList<string> tasks, string package, IReadOnlyList<ChatMessage> messages, int tailStart, bool keepReasoning)
    {
        if (tailStart < 1 || tailStart >= messages.Count || messages[tailStart].Role != ChatRole.Assistant)
        {
            throw new ArgumentOutOfRangeException(nameof(tailStart), tailStart, "the tail must start at a model turn after the first message");
        }

        List<ContentBlock> first = [.. tasks.Select(t => new TextBlock(t)), new TextBlock(package)];
        var rebuilt = new List<ChatMessage> { new(ChatRole.User, first) };
        for (var i = tailStart; i < messages.Count; i++)
        {
            var message = messages[i];
            if (keepReasoning || message.Role != ChatRole.Assistant)
            {
                rebuilt.Add(message);
                continue;
            }

            List<ContentBlock> kept = [.. message.Content.Where(b => b is not ThinkingBlock).Select(b => b is ToolUseBlock u ? u with { ProviderData = null } : b)];
            rebuilt.Add(message with { Content = kept.Count > 0 ? kept : [new TextBlock(ReasoningDropped)] });
        }

        return rebuilt;
    }

    public const string ReasoningDropped = "(a step of reasoning, not carried over)";

    private static Regex Heading(string section) =>
        new($@"^#{{1,3}}\s*{Regex.Escape(section)}\b", RegexOptions.Multiline | RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    [GeneratedRegex(@"\S+")]
    private static partial Regex WordPattern();
}
