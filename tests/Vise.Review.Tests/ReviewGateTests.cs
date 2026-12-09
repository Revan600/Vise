using System.Text.RegularExpressions;
using Vise.CodeIntel;
using Vise.CodeIntel.Index;
using Vise.CodeIntel.Languages;
using Vise.CodeIntel.Text;
using Vise.TestSupport;

namespace Vise.Review.Tests;

public sealed class ReviewGateTests
{
    private const string Diff = """
        diff --git a/shop/discount.py b/shop/discount.py
        --- a/shop/discount.py
        +++ b/shop/discount.py
        @@ -6,2 +6,2 @@
         def bulk_discount(quantity):
        -    return BULK_RATE if quantity > BULK_QUANTITY else 0.0
        +    return BULK_RATE if quantity >= BULK_QUANTITY else 0.0
        """;

    private const string Finding = """
        REVIEW: findings
        FINDING 1
        CLASS: d
        WHERE: shop/discount.py:7
        WHAT: the order total still uses the old rule.
        SCENARIO: quantity 10 -> total charges full price
        EVIDENCE: shop/order.py:4 - calls the old helper
        VERDICT: CONFIRMED
        SCENARIOS:
        S1: an order of 10 | base: full | work: full | WRONG - FINDING 1
        PACK:
        P1: ok - read shop/discount.py:6, nothing else calls it
        """;

    private const string StillOpen = """
        REVIEW: findings
        RULING 1: OPEN - shop/order.py:4 still calls the old helper
        SCENARIOS:
        S1: an order of 10 | base: full | work: full | WRONG - FINDING 1
        PACK:
        P1: ok - read shop/discount.py:6
        """;

    private const string Green = """
        REVIEW: green
        RULING 1: FIXED - shop/order.py:4 now calls bulk_discount
        SCENARIOS:
        S1: an order of 10 | base: full | work: discount | right (shop/discount.py:1)
        PACK:
        P1: ok - read shop/discount.py:6
        """;

    /// <summary>Answers in order; checks each answer the way the real reviewer's gate would, with the files it says it opened.</summary>
    private sealed class ScriptedReviewer(IReadOnlySet<string> opened, params string[] replies) : IReviewer
    {
        public List<string> Tasks { get; } = [];

        public Task<ReviewReply> ReviewAsync(string task, ReviewCheck check, CancellationToken cancellationToken)
        {
            Tasks.Add(task);
            var reply = replies[Tasks.Count - 1];
            return Task.FromResult(new ReviewReply(reply, check(reply, opened), 0.01, 3));
        }
    }

    private static readonly IReadOnlySet<string> OpenedAll = new HashSet<string> { "shop/discount.py" };

    private static ReviewGate Gate(IReviewer reviewer, int rounds = 3, bool pack = true)
    {
        var builder = new IndexBuilder(LanguageCatalog.BuiltIn(), SourceText.Utf8Only);
        var code = new CodeIndex(() => TreeIndex.Empty, () => new Dictionary<string, byte[]?>(), _ => null, builder);
        var facts = pack ? new FactPack(code, [new Regex("^tests/")], new Regex("assert")) : null;
        return new ReviewGate(reviewer, new FakeWorkChanges { DiffText = Diff }, facts, [new Regex("^tests/")], p => p.StartsWith("shop/", StringComparison.Ordinal) ? 20 : null, rounds);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Without_the_pack_the_task_carries_no_facts_and_the_reply_needs_no_pack_answers()
    {
        var reviewer = new ScriptedReviewer(OpenedAll, """
            REVIEW: green
            SCENARIOS:
            S1: an order of 10 | base: full | work: discount | right (shop/discount.py:1)
            """);
        var gate = Gate(reviewer, pack: false);

        await gate.CheckAsync("", Token);

        Assert.Equal(ReviewState.Green, gate.State);
        Assert.Equal(0, gate.Facts);
        Assert.DoesNotContain("PACK", reviewer.Tasks[0], StringComparison.Ordinal);
    }

    [Fact]
    public async Task Findings_go_back_to_the_author_and_the_next_round_rules_on_them()
    {
        var reviewer = new ScriptedReviewer(OpenedAll, Finding, Green);
        var gate = Gate(reviewer);

        var first = await gate.CheckAsync("STATUS: done", Token);
        var second = await gate.CheckAsync("STATUS: done", Token);

        Assert.False(first.Passed, string.Join(" | ", gate.Lines));
        Assert.False(first.Stops);
        Assert.Contains("WHAT: the order total still uses the old rule.", first.Feedback);
        Assert.Contains("The comparison changed: > -> >=", reviewer.Tasks[0]);
        Assert.DoesNotContain("STATUS: done", reviewer.Tasks[0]);
        Assert.Contains("# Findings of the round before", reviewer.Tasks[1]);
        Assert.True(second.Passed);
        Assert.Equal(ReviewState.Green, gate.State);
        Assert.Equal("REVIEW: green (round 2)", gate.Lines[0]);
    }

    [Fact]
    public async Task A_finding_open_after_the_last_round_stops_the_run()
    {
        var gate = Gate(new ScriptedReviewer(OpenedAll, Finding, StillOpen), rounds: 2);

        await gate.CheckAsync("STATUS: done", Token);
        var last = await gate.CheckAsync("STATUS: done", Token);

        Assert.True(last.Stops);
        Assert.Contains("OPEN FINDING 1: shop/discount.py:7 - the order total still uses the old rule.", last.Feedback);
        Assert.Equal(ReviewState.Open, gate.State);
    }

    [Fact]
    public async Task A_reviewer_that_never_opened_the_changed_file_gives_no_usable_review()
    {
        var gate = Gate(new ScriptedReviewer(new HashSet<string>(), Finding));

        var verdict = await gate.CheckAsync("STATUS: done", Token);

        Assert.False(verdict.Passed);
        Assert.True(verdict.Stops);
        Assert.Equal(ReviewState.Unusable, gate.State);
        Assert.Contains(gate.Lines, l => l.Contains("you never opened shop/discount.py", StringComparison.Ordinal));
    }

    [Fact]
    public async Task An_unusable_round_after_findings_stops_the_run_with_the_findings_still_open()
    {
        var gate = Gate(new ScriptedReviewer(OpenedAll, Finding, "I could not finish the review."));

        var first = await gate.CheckAsync("STATUS: done", Token);
        var second = await gate.CheckAsync("STATUS: done", Token);

        Assert.False(first.Stops);
        Assert.True(second.Stops);
        Assert.Equal(ReviewState.Unusable, gate.State);
        Assert.Contains("OPEN FINDING 1: shop/discount.py:7 - the order total still uses the old rule.", second.Feedback);
    }

    [Fact]
    public void A_diff_with_its_own_fences_stays_inside_the_task_fence()
    {
        const string diff = "diff --git a/README.md b/README.md\n+```bash\n+make\n+```\n";

        var task = ReviewTask.Build(diff, [], [], []);

        Assert.Contains("````diff\n" + diff.TrimEnd() + "\n````\n", task);
    }

    [Fact]
    public void What_the_pack_left_out_is_said_even_when_it_shows_nothing()
    {
        var task = ReviewTask.Build("diff", [], [], [], ["12 more removed or changed conditions were left out"]);

        Assert.Contains("Note: 12 more removed or changed conditions were left out\n", task);
    }

    private sealed class Echo(string name) : Vise.Abstractions.Tools.ITool
    {
        public Vise.Abstractions.Tools.ToolSchema Schema { get; } = new(name, name, []);

        public Vise.Abstractions.Tools.ToolAccess Access => Vise.Abstractions.Tools.ToolAccess.Read;

        // Shows the text of the files it names, the way a read does; "changes" names them and shows none.
        public Task<Vise.Abstractions.Tools.ToolOutcome> InvokeAsync(System.Text.Json.Nodes.JsonObject input, CancellationToken cancellationToken) =>
            Task.FromResult(input["path"]?.ToString() == "missing.py"
                ? Vise.Abstractions.Tools.ToolOutcome.Error("no file missing.py") with { Shown = ["missing.py"] }
                : Vise.Abstractions.Tools.ToolOutcome.Ok("text") with { Shown = name == "changes" ? [] : [input["path"]!.ToString()] });
    }

    private sealed class Tools(params Vise.Abstractions.Tools.ITool[] tools) : Vise.Abstractions.Tools.IToolSet
    {
        public IReadOnlyList<Vise.Abstractions.Tools.ToolSchema> Schemas => [.. tools.Select(t => t.Schema)];

        public Vise.Abstractions.Tools.ITool? Find(string name) => tools.FirstOrDefault(t => t.Schema.Name == name);
    }

    [Fact]
    public async Task Only_text_a_call_that_worked_showed_counts_as_opened_in_any_path_form()
    {
        var tracker = new ReadTracker(new Tools(new Echo("read"), new Echo("changes")));
        var read = tracker.Find("read")!;

        await read.InvokeAsync(new System.Text.Json.Nodes.JsonObject { ["path"] = "missing.py" }, Token);
        await tracker.Find("changes")!.InvokeAsync(new System.Text.Json.Nodes.JsonObject { ["path"] = "shop/order.py" }, Token);
        await read.InvokeAsync(new System.Text.Json.Nodes.JsonObject { ["path"] = @".\shop\discount.py" }, Token);
        await read.InvokeAsync(new System.Text.Json.Nodes.JsonObject { ["path"] = "./shop/cart.py" }, Token);

        Assert.Equal(["shop/cart.py", "shop/discount.py"], tracker.Opened.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void The_diff_reader_numbers_base_and_work_lines()
    {
        var file = Assert.Single(UnifiedDiffReader.Read(Diff));

        Assert.Equal("shop/discount.py", file.Path);
        Assert.Equal([(' ', 6, 6), ('-', 7, 0), ('+', 0, 7)], file.Lines.Select(l => (l.Kind, l.OldLine, l.NewLine)));
    }

    [Fact]
    public void The_diff_reader_knows_new_and_deleted_binaries_empty_files_renames_and_quoted_paths()
    {
        const string diff = """
            diff --git a/img/logo.png b/img/logo.png
            Binary files /dev/null and b/img/logo.png differ
            diff --git a/old.bin b/old.bin
            Binary files a/old.bin and /dev/null differ
            diff --git a/empty.txt b/empty.txt
            new file mode 100644
            diff --git a/src/a.py b/src/b.py
            rename from src/a.py
            rename to src/b.py
            diff --git "a/docs/my notes.md" "b/docs/my notes.md"
            --- "a/docs/my notes.md"
            +++ "b/docs/my notes.md"
            @@ -1 +1 @@
            -old
            +new
            """;

        var files = UnifiedDiffReader.Read(diff);

        Assert.Equal(
            [("img/logo.png", true, false), ("old.bin", false, true), ("empty.txt", true, false), ("src/b.py", false, false), ("docs/my notes.md", false, false)],
            files.Select(f => (f.Path, f.Added, f.Deleted)));
        Assert.Equal(2, files[^1].Lines.Count);
        Assert.Equal("src/a.py", files[3].OldPath);
    }

    [Fact]
    public void The_diff_reader_reads_this_tools_own_binary_lines_and_bad_escapes()
    {
        // As this tool's binary handler writes them: the paths as they are, the sizes after.
        var diff = "diff --git a/img/my logo.png b/img/my logo.png\nBinary files /dev/null and b/img/my logo.png differ (0 -> 2 bytes)\n"
            + "diff --git a/old.bin b/old.bin\nBinary files a/old.bin and /dev/null differ (1 -> 0 bytes)\n"
            + "diff --git \"a/x\\9y\" \"b/x\\9y\"\n--- \"a/x\\9y\"\n+++ \"b/x\\9y\"\n@@ -1 +1 @@\n-a\n+b\n";

        var files = UnifiedDiffReader.Read(diff);

        Assert.Equal(
            [("img/my logo.png", true, false, true), ("old.bin", false, true, true), ("x\\9y", false, false, false)],
            files.Select(f => (f.Path, f.Added, f.Deleted, f.Binary)));
    }

    [Fact]
    public async Task A_changed_binary_file_is_not_one_the_reviewer_must_open()
    {
        var diff = "diff --git a/img/logo.png b/img/logo.png\nBinary files a/img/logo.png and b/img/logo.png differ (1 -> 1 bytes)\n" + Diff;
        const string firstRoundGreen = "REVIEW: green\n\nSCENARIOS:\nS1: an order of 11 | base: discount | work: discount | right (shop/discount.py:7)\n";
        var gate = new ReviewGate(new ScriptedReviewer(OpenedAll, firstRoundGreen), new FakeWorkChanges { DiffText = diff }, null, [new Regex("^tests/")],
            p => p.StartsWith("shop/", StringComparison.Ordinal) ? 20 : null, 3);

        var verdict = await gate.CheckAsync("STATUS: done", Token);

        Assert.True(verdict.Passed, string.Join("; ", gate.Lines));
    }

    [Fact]
    public async Task Out_of_scope_boundaries_are_forwarded_to_the_reviewer_task()
    {
        const string firstRoundGreen = "REVIEW: green\n\nSCENARIOS:\nS1: an order of 11 | base: discount | work: discount | right (shop/discount.py:7)\n";
        var reviewer = new ScriptedReviewer(OpenedAll, firstRoundGreen);
        var gate = new ReviewGate(reviewer, new FakeWorkChanges { DiffText = Diff }, null, [new Regex("^tests/")],
            p => p.StartsWith("shop/", StringComparison.Ordinal) ? 20 : null, 3, outOfScope: "- Legacy checkout path");

        var verdict = await gate.CheckAsync("STATUS: done", Token);

        Assert.True(verdict.Passed);
        var task = Assert.Single(reviewer.Tasks);
        Assert.Contains("# Out of scope for this slice", task, StringComparison.Ordinal);
        Assert.Contains("- Legacy checkout path", task, StringComparison.Ordinal);
    }

    private sealed class CapturingReviewer(IReadOnlySet<string> opened, params string[] replies) : IReviewer
    {
        public List<(string Task, ReviewRunOptions Options)> Calls { get; } = [];

        public Task<ReviewReply> ReviewAsync(string task, ReviewCheck check, CancellationToken cancellationToken) =>
            ReviewAsync(task, check, new ReviewRunOptions(), cancellationToken);

        public Task<ReviewReply> ReviewAsync(string task, ReviewCheck check, ReviewRunOptions options, CancellationToken cancellationToken)
        {
            Calls.Add((task, options));
            var reply = replies[Calls.Count - 1];
            var allOpened = new HashSet<string>(opened, StringComparer.Ordinal);
            if (options.OpenedFiles is not null)
            {
                allOpened.UnionWith(options.OpenedFiles);
            }

            return Task.FromResult(new ReviewReply(reply, check(reply, allOpened), 0.01, 2));
        }
    }

    [Fact]
    public async Task Continue_session_sends_delta_diff_new_pack_items_and_delta_must_open_on_round_two()
    {
        var work = new FakeWorkChanges { DiffText = Diff };
        work.Change("shop/discount.py", "def bulk_discount(quantity):\n    return BULK_RATE if quantity > BULK_QUANTITY else 0.0\n",
            "def bulk_discount(quantity):\n    return BULK_RATE if quantity >= BULK_QUANTITY else 0.0\n");

        const string round2Green = """
            REVIEW: green
            RULING 1: FIXED - shop/order.py:4 now calls bulk_discount
            SCENARIOS:
            S1: an order of 10 | base: full | work: discount | right (shop/order.py:4)
            """;
        var reviewer = new CapturingReviewer(OpenedAll, Finding, round2Green);
        var builder = new IndexBuilder(LanguageCatalog.BuiltIn(), SourceText.Utf8Only);
        var code = new CodeIndex(() => TreeIndex.Empty, () => new Dictionary<string, byte[]?>(), _ => null, builder);
        var facts = new FactPack(code, [new Regex("^tests/")], new Regex("assert"));
        var preloaded = new List<IReadOnlyList<string>>();

        const string deltaDiff = """
            diff --git a/shop/order.py b/shop/order.py
            --- a/shop/order.py
            +++ b/shop/order.py
            @@ -4,1 +4,1 @@
            -    return full_price(q)
            +    return bulk_discount(q)
            """;

        var gate = new ReviewGate(
            reviewer, work, facts, [new Regex("^tests/")],
            p => p.StartsWith("shop/", StringComparison.Ordinal) ? 20 : null,
            rounds: 3,
            continueSession: true,
            diffBetween: (_, _) => deltaDiff,
            preload: (files, _, _) =>
            {
                var paths = files.Select(f => f.Path).ToList();
                preloaded.Add(paths);
                return Task.FromResult(new ReviewPreloadResult($"PRELOADED:{string.Join(',', paths)}", [], paths, $"preloaded {paths.Count}"));
            });

        var first = await gate.CheckAsync("STATUS: done", Token);
        Assert.False(first.Passed);
        Assert.False(reviewer.Calls[0].Options.Continue);
        Assert.Empty(preloaded);
        Assert.DoesNotContain("PRELOADED:", reviewer.Calls[0].Task, StringComparison.Ordinal);

        // Round 2: author edits only shop/order.py; shop/discount.py stays unchanged from round 1.
        work.Change("shop/order.py", "def total(q):\n    return full_price(q)\n", "def total(q):\n    return bulk_discount(q)\n");
        work.DiffText = Diff + "\n" + deltaDiff;

        var second = await gate.CheckAsync("STATUS: done", Token);
        Assert.True(second.Passed, string.Join(" | ", gate.Lines));
        Assert.Equal(ReviewState.Green, gate.State);
        Assert.True(reviewer.Calls[1].Options.Continue);
        Assert.Equal(["shop/order.py"], Assert.Single(preloaded));
        Assert.Contains("PRELOADED:shop/order.py", reviewer.Calls[1].Task, StringComparison.Ordinal);
        Assert.Contains("# Round 2: delta since your previous review", reviewer.Calls[1].Task, StringComparison.Ordinal);
        Assert.Contains("+    return bulk_discount(q)", reviewer.Calls[1].Task, StringComparison.Ordinal);
        Assert.DoesNotContain("BULK_RATE", reviewer.Calls[1].Task, StringComparison.Ordinal);
        Assert.Contains("None (no PACK section required).", reviewer.Calls[1].Task, StringComparison.Ordinal);
        Assert.Equal(0, gate.Facts);
    }

    [Fact]
    public async Task Continue_session_handles_empty_delta_cleanly()
    {
        var work = new FakeWorkChanges { DiffText = Diff };
        work.Change("shop/discount.py", "a", "b");

        const string round2Green = """
            REVIEW: green
            RULING 1: WITHDRAWN - shop/discount.py:7 already covers the case
            SCENARIOS:
            S1: an order of 10 | base: full | work: discount | right (shop/discount.py:7)
            """;
        var reviewer = new CapturingReviewer(OpenedAll, Finding, round2Green);
        var gate = new ReviewGate(
            reviewer, work, null, [new Regex("^tests/")],
            p => p.StartsWith("shop/", StringComparison.Ordinal) ? 20 : null,
            rounds: 3,
            continueSession: true,
            diffBetween: (_, _) => "");

        var first = await gate.CheckAsync("STATUS: done", Token);
        Assert.False(first.Passed);

        var second = await gate.CheckAsync("STATUS: done", Token);
        Assert.True(second.Passed, string.Join(" | ", gate.Lines));
        Assert.Contains("The author made no file changes since your previous review.", reviewer.Calls[1].Task, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadTracker_seed_marks_preloaded_files_as_opened_in_normalized_form()
    {
        var tracker = new ReadTracker(new Tools(new Echo("read")));

        tracker.Seed([@".\shop\discount.py", "./shop/order.py"]);

        Assert.Equal(["shop/discount.py", "shop/order.py"], tracker.Opened.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void BuildFollowUp_keeps_nested_fences_and_notes_empty_pack()
    {
        const string delta = "diff --git a/README.md b/README.md\n+```bash\n+make\n+```\n";
        var task = ReviewTask.BuildFollowUp(2, delta, ["tests/test_a.py"], [], []);

        Assert.Contains("````diff\n" + delta.TrimEnd() + "\n````\n", task, StringComparison.Ordinal);
        Assert.Contains("# Existing tests changed in this delta\n\n- tests/test_a.py\n", task, StringComparison.Ordinal);
        Assert.Contains("None (no PACK section required).", task, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Continue_session_starts_fresh_round_when_recorded_base_moves_between_rounds()
    {
        var work = new FakeWorkChanges { DiffText = Diff };
        work.Change("shop/discount.py", "base-v1\n", "work-v1\n");

        const string round2Green = """
            REVIEW: green
            RULING 1: FIXED - shop/discount.py:7 fixed after rebase
            SCENARIOS:
            S1: an order of 10 | base: full | work: discount | right (shop/discount.py:7)
            """;
        var reviewer = new CapturingReviewer(OpenedAll, Finding, round2Green);
        var gate = new ReviewGate(
            reviewer, work, null, [new Regex("^tests/")],
            p => p.StartsWith("shop/", StringComparison.Ordinal) ? 20 : null,
            rounds: 3,
            continueSession: true,
            diffBetween: (_, _) => throw new InvalidOperationException("should not diff across a moved base"));

        var first = await gate.CheckAsync("STATUS: done", Token);
        Assert.False(first.Passed);

        // Simulate overlay rebasing onto a newer workspace version between round 1 and round 2.
        work.Change("shop/discount.py", "base-v2\n", "work-v2\n");
        var second = await gate.CheckAsync("STATUS: done", Token);

        Assert.True(second.Passed, string.Join(" | ", gate.Lines));
        Assert.False(reviewer.Calls[1].Options.Continue);
        Assert.Contains("# The work", reviewer.Calls[1].Task, StringComparison.Ordinal);
    }
}
