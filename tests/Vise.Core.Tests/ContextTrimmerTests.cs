using System.Text.Json.Nodes;
using Vise.Abstractions.Conversation;
using Vise.Abstractions.Models;
using Vise.Core.Agent;

namespace Vise.Core.Tests;

public sealed class ContextTrimmerTests
{
    private static readonly HashSet<string> ReadOnly = ["read", "grep"];
    private static readonly string Big = new('x', 4000);

    // Trigger 1000 tokens, keep 1000 tokens of results; at about one token per char of the conversation.
    private static ContextTrimmer Trimmer(long min = 1) => new(new TrimSettings(1000, 1000, min, Price: true), ReadOnly.Contains);

    private static ToolUseBlock Call(string id, string tool, string path) => new(id, tool, new JsonObject { ["path"] = path });

    private static List<ChatMessage> Conversation(params (ToolUseBlock Call, string Result)[] steps)
    {
        var messages = new List<ChatMessage> { ChatMessage.UserText("task") };
        foreach (var (call, result) in steps)
        {
            messages.Add(new ChatMessage(ChatRole.Assistant, [call]));
            messages.Add(new ChatMessage(ChatRole.User, [new ToolResultBlock(call.Id, result, false)]));
        }

        return messages;
    }

    private static string Result(List<ChatMessage> messages, string id) =>
        messages.SelectMany(m => m.Content).OfType<ToolResultBlock>().Single(r => r.ToolUseId == id).Content;

    [Fact]
    public void Below_the_trigger_nothing_changes()
    {
        var messages = Conversation((Call("1", "read", "a.cs"), Big), (Call("2", "read", "b.cs"), Big));

        Assert.Null(Trimmer().Trim(messages, 999, 0));
        Assert.Equal(Big, Result(messages, "1"));
    }

    [Fact]
    public void Old_reads_become_stubs_old_tests_keep_their_verdict_and_edits_and_the_newest_results_stay()
    {
        var tests = "RESULT: fail - 1 failed\n[FAIL] DiscountTests.Ten: expected 0.1\n" + Big;
        var messages = Conversation(
            (Call("1", "read", "a.cs"), Big),
            (Call("2", "edit", "a.cs"), Big),
            (Call("3", "run_tests", "x"), tests),
            (Call("4", "read", "short.cs"), "short"),
            (Call("5", "read", "b.cs"), Big));

        var outcome = Trimmer().Trim(messages, 20_000, 0)!;

        Assert.Equal(2, outcome.Results);
        Assert.True(outcome.FreedTokens > 0);
        Assert.StartsWith("trimmed 2 old tool result(s)", outcome.Text, StringComparison.Ordinal);
        Assert.StartsWith("[result elided to save context: read {\"path\":\"a.cs\"}; it was 4000 chars.", Result(messages, "1"), StringComparison.Ordinal);
        Assert.Equal(Big, Result(messages, "2"));
        Assert.Equal("[run_tests output shortened to save context; it was 4063 chars; its verdict lines:]\nRESULT: fail - 1 failed\n[FAIL] DiscountTests.Ten: expected 0.1",
            Result(messages, "3"));
        Assert.Equal("short", Result(messages, "4"));
        Assert.Equal(Big, Result(messages, "5"));
    }

    [Fact]
    public void A_result_fetched_again_after_a_trim_is_never_trimmed_again()
    {
        var trimmer = Trimmer();
        var messages = Conversation((Call("1", "read", "a.cs"), Big), (Call("2", "read", "b.cs"), Big));
        trimmer.Trim(messages, 20_000, 0);

        var again = Call("3", "read", "a.cs");
        trimmer.Called(again);
        messages.Add(new ChatMessage(ChatRole.Assistant, [again]));
        messages.Add(new ChatMessage(ChatRole.User, [new ToolResultBlock("3", Big, false)]));
        messages.AddRange(Conversation((Call("4", "grep", "c"), Big)).Skip(1));
        trimmer.Trim(messages, 20_000, 0);

        Assert.Equal(Big, Result(messages, "3"));
        Assert.StartsWith("[result elided", Result(messages, "2"), StringComparison.Ordinal);
    }

    [Fact]
    public void When_much_of_a_trim_comes_back_the_trigger_doubles()
    {
        var trimmer = Trimmer();
        var messages = Conversation((Call("1", "read", "a.cs"), Big), (Call("2", "read", "b.cs"), Big));
        trimmer.Trim(messages, 20_000, 0);
        trimmer.Called(Call("3", "read", "a.cs"));

        var outcome = trimmer.Trim(messages, 1500, 0)!;

        Assert.Equal(0, outcome.Results);
        Assert.Equal("trim trigger raised from 1000 to 2000 tokens: 1 of 1 trimmed results were fetched again", outcome.Note);
    }

    [Fact]
    public void A_trim_that_frees_less_than_the_least_is_not_made()
    {
        var messages = Conversation((Call("1", "read", "a.cs"), Big), (Call("2", "read", "b.cs"), Big));

        Assert.Null(Trimmer(min: 50_000).Trim(messages, 60_000, 0));
        Assert.Equal(Big, Result(messages, "1"));
    }

    // Like a long run before its first trim: 100k chars of old reads would go, 140k after them (an edit result and the
    // newest read) would be sent anew; at about one token per char.
    private static List<ChatMessage> OldReadsBeforeAnEdit() => Conversation(
        (Call("1", "read", "a.cs"), new string('a', 25_000)),
        (Call("2", "read", "b.cs"), new string('b', 25_000)),
        (Call("3", "read", "c.cs"), new string('c', 25_000)),
        (Call("4", "grep", "d"), new string('d', 25_000)),
        (Call("5", "edit", "a.cs"), new string('e', 35_000)),
        (Call("6", "read", "e.cs"), new string('f', 105_000)));

    // Three replies billed at these USD per million: new input, cache read, output.
    private static ContextTrimmer Priced(double miss, double cache, long window = 0, Func<long>? modelWindow = null)
    {
        var trimmer = new ContextTrimmer(new TrimSettings(1000, 1000, 1, window, Price: true), ReadOnly.Contains, modelWindow);
        foreach (var u in new[] { new TokenUsage(1000, 0, 0, 100, 0), new TokenUsage(100, 20_000, 0, 200, 0), new TokenUsage(300, 50_000, 0, 50, 0) })
        {
            trimmer.Priced(u, (u.Input * miss + u.CacheRead * cache + u.Output * 0.3) / 1e6);
        }

        return trimmer;
    }

    // The step of the first trim over 60 looks at the same prompt, or 0.
    private static int FirstTrim(ContextTrimmer trimmer, List<ChatMessage> messages)
    {
        for (var step = 1; step <= 60; step++)
        {
            if (trimmer.Trim(messages, 240_000, 0) is { Results: > 0 })
            {
                return step;
            }
        }

        return 0;
    }

    [Fact]
    public void With_cache_reads_fifty_times_cheaper_old_results_stay_while_the_cache_carries_them_for_less_than_a_resend()
    {
        var messages = OldReadsBeforeAnEdit();

        Assert.Equal(0, FirstTrim(Priced(0.075, 0.0015), messages));
        Assert.Equal(new string('a', 25_000), Result(messages, "1"));
    }

    [Fact]
    public void With_cache_reads_ten_times_cheaper_old_results_go_once_the_cache_has_cost_more_than_a_resend()
    {
        var messages = OldReadsBeforeAnEdit();

        // Each look the cache carries about 100k trimmable tokens; the resend is 140k tokens at 9 cached prices.
        var step = FirstTrim(Priced(0.015, 0.0015), messages);

        Assert.InRange(step, 15, 25);
        Assert.StartsWith("[result elided", Result(messages, "1"), StringComparison.Ordinal);
        Assert.Equal(new string('e', 35_000), Result(messages, "5"));
    }

    [Fact]
    public void Near_the_window_old_results_go_whatever_the_price()
    {
        var messages = OldReadsBeforeAnEdit();

        var outcome = Priced(0.075, 0.0015, window: 241_000).Trim(messages, 240_000, 0)!;

        Assert.Equal(4, outcome.Results);
        Assert.Contains("trimmed near the window: 240000 of 241000 tokens", outcome.Note, StringComparison.Ordinal);
    }

    [Fact]
    public void Without_price_trimming_only_the_window_trims_whatever_the_prices_and_the_trigger_say()
    {
        var trimmer = new ContextTrimmer(new TrimSettings(1000, 1000, 1), ReadOnly.Contains, () => 300_000);
        foreach (var u in new[] { new TokenUsage(1000, 0, 0, 100, 0), new TokenUsage(100, 20_000, 0, 200, 0), new TokenUsage(300, 50_000, 0, 50, 0) })
        {
            trimmer.Priced(u, (u.Input * 0.015 + u.CacheRead * 0.0015 + u.Output * 0.3) / 1e6);
        }

        var messages = OldReadsBeforeAnEdit();
        for (var look = 0; look < 60; look++)
        {
            Assert.Null(trimmer.Trim(messages, 240_000, 0));
        }

        var outcome = trimmer.Trim(messages, 299_500, 0)!;

        Assert.Equal(4, outcome.Results);
        Assert.Equal("trimmed near the window: 299500 of 300000 tokens", outcome.Note);
    }

    // A window of 95k and 20k kept: trims start at 75k, must free 10k and land at 65k or lower.
    private static ContextTrimmer Windowed() => new(new TrimSettings(KeepTokens: 20_000, WindowTokens: 95_000), ReadOnly.Contains);

    [Fact]
    public void Near_the_window_a_trim_that_would_free_too_little_takes_the_kept_results_too_but_never_the_last_steps()
    {
        // About one token a character: the old read frees 6k, too little; the three kept reads after the edit free 9k more.
        var messages = Conversation(
            (Call("1", "read", "a.cs"), new string('a', 6_000)), (Call("2", "edit", "a.cs"), new string('e', 60_000)),
            (Call("3", "read", "b.cs"), new string('b', 3_000)), (Call("4", "read", "c.cs"), new string('c', 3_000)),
            (Call("5", "read", "d.cs"), new string('d', 3_000)), (Call("6", "read", "f.cs"), new string('f', 3_000)));

        var outcome = Windowed().Trim(messages, 78_000, 0)!;

        Assert.Equal(4, outcome.Results);
        Assert.Equal("trimmed near the window: 78000 of 95000 tokens", outcome.Note);
        Assert.All(["1", "3", "4", "5"], id => Assert.StartsWith("[result elided", Result(messages, id), StringComparison.Ordinal));
        Assert.Equal(new string('f', 3_000), Result(messages, "6"));
        Assert.Equal(new string('e', 60_000), Result(messages, "2"));
    }

    [Fact]
    public void Near_the_window_a_trim_that_cannot_free_enough_is_not_made_and_says_so_once()
    {
        // The prompt is mostly the edit, which trims leave: the one old read would free 3k of the 10k a trim must.
        var messages = Conversation(
            (Call("1", "read", "a.cs"), new string('a', 3_000)), (Call("2", "edit", "a.cs"), new string('e', 70_000)),
            (Call("3", "read", "b.cs"), new string('b', 3_000)));
        var trimmer = Windowed();

        var first = trimmer.Trim(messages, 76_000, 0)!;
        var again = trimmer.Trim(messages, 77_000, 0);

        Assert.Equal(0, first.Results);
        Assert.StartsWith("not trimmed near the window: 76000 of 95000 tokens, and old results would free only 2", first.Note, StringComparison.Ordinal);
        Assert.Null(again);
        Assert.Equal(new string('a', 3_000), Result(messages, "1"));
    }

    [Fact]
    public void Near_the_window_a_trim_that_lands_well_below_the_start_keeps_the_kept_results()
    {
        // The old reads free 60k and land near 18k: the kept reads (the last two, within 20k) stay.
        var messages = Conversation(
            (Call("1", "read", "a.cs"), new string('a', 30_000)), (Call("2", "read", "b.cs"), new string('b', 30_000)),
            (Call("3", "read", "c.cs"), new string('c', 9_000)), (Call("4", "read", "d.cs"), new string('d', 9_000)));

        var outcome = Windowed().Trim(messages, 78_000, 0)!;

        Assert.Equal(2, outcome.Results);
        Assert.Equal(new string('c', 9_000), Result(messages, "3"));
    }

    [Fact]
    public void A_refused_prompt_loses_old_results_then_the_end_of_the_newest_and_the_named_window_stays()
    {
        // 240,000 characters at 60,000 tokens: the old reads free 25,000, the edit stays, the newest read gives the rest.
        var trimmer = Trimmer();
        var messages = OldReadsBeforeAnEdit();

        var outcome = trimmer.Fit(messages, 60_000, 0, 20_000, 30_000)!;

        Assert.Equal(5, outcome.Results);
        Assert.InRange(60_000 - outcome.FreedTokens, 19_000, 20_000);
        Assert.StartsWith("[result elided", Result(messages, "1"), StringComparison.Ordinal);
        Assert.Equal(new string('e', 35_000), Result(messages, "5"));
        Assert.EndsWith("\n[the rest of this result was cut to fit the model's context window]", Result(messages, "6"), StringComparison.Ordinal);
        Assert.StartsWith("the prompt was over the context window of 30000 tokens", outcome.Note, StringComparison.Ordinal);
        Assert.Equal(30_000, trimmer.Window());
    }

    [Fact]
    public void A_prompt_already_within_the_limit_has_nothing_to_fit()
    {
        var messages = OldReadsBeforeAnEdit();

        Assert.Null(Trimmer().Fit(messages, 60_000, 0, 61_000, null));
        Assert.Equal(new string('a', 25_000), Result(messages, "1"));
    }

    [Fact]
    public void The_model_window_is_asked_at_every_look_and_the_smaller_of_it_and_the_project_limit_holds()
    {
        long model = 0;
        var trimmer = Priced(0.075, 0.0015, window: 500_000, modelWindow: () => model);
        Assert.Equal(500_000, trimmer.Window());

        model = 241_000;
        var messages = OldReadsBeforeAnEdit();
        var outcome = trimmer.Trim(messages, 240_000, 0)!;

        Assert.Equal(241_000, trimmer.Window());
        Assert.Contains("trimmed near the window: 240000 of 241000 tokens", outcome.Note, StringComparison.Ordinal);
        Assert.Equal(241_000, Priced(0.075, 0.0015, modelWindow: () => 241_000).Window());
    }

    [Fact]
    public void A_window_the_kept_results_would_fill_is_a_reason_not_to_start()
    {
        var small = new ContextTrimmer(new TrimSettings(KeepTokens: 40_000), ReadOnly.Contains, () => 32_768);
        var enough = new ContextTrimmer(new TrimSettings(KeepTokens: 40_000), ReadOnly.Contains, () => 131_072);
        var unknown = new ContextTrimmer(new TrimSettings(KeepTokens: 40_000), ReadOnly.Contains);

        Assert.Equal("the context window of local (32768 tokens) is not larger than history.keepTokens (40000); lower keepTokens for this model",
            small.WindowProblem("local"));
        Assert.Null(enough.WindowProblem("local"));
        Assert.Null(unknown.WindowProblem("local"));
    }

    [Fact]
    public void The_first_look_with_known_prices_says_what_a_cached_token_costs()
    {
        var outcome = Priced(0.075, 0.0015).Trim(Conversation((Call("1", "read", "a.cs"), "short")), 10, 0)!;

        Assert.Equal(0, outcome.Results);
        Assert.Equal("trimming by price: a cached prompt token costs 1/50 of a new one, fitted from 3 replies", outcome.Note);
    }

    [Fact]
    public void Replies_without_a_cost_leave_trimming_to_the_trigger()
    {
        var trimmer = Trimmer();
        trimmer.Priced(new TokenUsage(100, 20_000, 0, 200, 0), null);
        var messages = OldReadsBeforeAnEdit();

        Assert.Equal(4, trimmer.Trim(messages, 240_000, 0)!.Results);
    }
}
