using Vise.Abstractions.Tools;

namespace Vise.Config.Project;

/// <summary><c>.vise/vise.json</c>: how the project builds and tests, and where.</summary>
public sealed record ProjectConfig
{
    /// <summary>The environment used when a command names none.</summary>
    public string Environment { get; set; } = "local";

    public Dictionary<string, EnvironmentConfig> Environments { get; set; } = new() { ["local"] = new() };

    public CommandConfig? Build { get; init; }

    public TestConfig? Tests { get; init; }

    /// <summary>Order of the checks a "done" report must pass; names of built-in or configured gates.</summary>
    public List<string> Gates { get; set; } = ["red-tests", "full-run", "test-changes", "do-not-touch", "review"];

    public ReviewConfig Review { get; set; } = new();

    public CodeConfig Code { get; set; } = new();

    /// <summary>Read-only reference trees overlaid into the workspace: workspace-relative mount path to external folder.</summary>
    public Dictionary<string, string> Trees { get; set; } = [];

    public PromptsConfig Prompts { get; set; } = new();

    public HistoryConfig History { get; set; } = new();

    public ToolsConfig Tools { get; set; } = new();
}

/// <summary>The built-in tools as the project wants them.</summary>
public sealed record ToolsConfig
{
    public GrepOptions Grep { get; set; } = new();

    public ReadOptions Read { get; set; } = new();

    /// <summary>Built-in tool name to its description replaced or extended.</summary>
    public Dictionary<string, ToolText> Describe { get; set; } = [];

    /// <summary>Built-in tools left out of every mode.</summary>
    public List<string> Disable { get; set; } = [];
}

/// <summary>How a long run keeps its prompt within the model's window: compaction, and old results of read-only calls made stubs.</summary>
public sealed record HistoryConfig
{
    /// <summary>When old tool results become stubs: only to fit the model's window (the default), or off.</summary>
    public HistoryTrim Trim { get; set; } = HistoryTrim.Window;

    /// <summary>No longer used (trimming at a prompt size was removed); read so that older files still load.</summary>
    public long? TriggerTokens { get; set; }

    public long KeepTokens { get; set; } = 40_000;

    /// <summary>No longer used (trimming at a prompt size was removed); read so that older files still load.</summary>
    public long? MinTokens { get; set; }

    /// <summary>The model's context window in tokens: within <see cref="KeepTokens"/> of it a trim is made whatever it costs; 0 unknown.</summary>
    public long WindowTokens { get; set; }

    /// <summary>Compaction near the window: the model's notes replace the conversation instead of cut results.</summary>
    public CompactConfig Compact { get; set; } = new();
}

/// <summary>
/// The last measure before the model's window, when trims leave too much: the model writes working notes once, and the
/// conversation goes on from the task, a state block of its calls, the notes and its last turns.
/// </summary>
public sealed record CompactConfig
{
    public bool Enabled { get; set; } = true;

    /// <summary>The model turns kept verbatim after the notes.</summary>
    public int TailTurns { get; set; } = 4;

    /// <summary>The most the kept turns may take, in tokens; fewer turns are kept past it (at least one).</summary>
    public long TailTokens { get; set; } = 30_000;

    /// <summary>The share of the window the prompt and an answer's room fill when a compaction starts (after trims).</summary>
    public double WindowShare { get; set; } = 0.95;

    /// <summary>Carry the kept turns' reasoning; without it they go on as text and calls.</summary>
    public bool KeepReasoning { get; set; }
}

/// <summary>The blind review before "done" is accepted.</summary>
public sealed record ReviewConfig
{
    /// <summary>The reviewer's provider, from providers.json; without one the work ends unreviewed.</summary>
    public string? Provider { get; init; }

    /// <summary>Review rounds before findings still open end the run blocked.</summary>
    public int Rounds { get; set; } = 3;

    /// <summary>Give the reviewer the pack of facts (removed conditions, twins, untouched users, changed expectations) to answer item by item.</summary>
    public bool Pack { get; set; } = true;

    /// <summary>Keep the reviewer's conversation across rounds of one session, sending only the delta between rounds.</summary>
    public bool ContinueSession { get; set; } = true;

    /// <summary>Budget for preloading changed definitions of the round 2+ delta diff when continuing a session (0 disables).</summary>
    public int DeltaPreloadChars { get; set; } = 20_000;
}

/// <summary>How prompt Markdown is assembled (<c>@path</c> includes).</summary>
public sealed record PromptsConfig
{
    /// <summary>Folders includes may read besides the project and <c>~/.vise</c>; relative to the project root.</summary>
    public List<string> IncludeRoots { get; set; } = [];

    public int MaxDepth { get; set; } = 8;

    /// <summary>The most characters one expanded prompt part may have.</summary>
    public int MaxChars { get; set; } = 400_000;

    /// <summary>
    /// What a new implementer's task may carry of the files, ranges and test classes its brief names, read before the
    /// first step; 0 reads nothing. About 15k tokens, paid once, then read from the provider's cache.
    /// </summary>
    public int PreloadChars { get; set; } = 60_000;

    /// <summary>
    /// The most characters of the code map that follows what was read in advance: the definitions those lines use from
    /// other files, with signatures and line ranges, the most telling first; 0 for none.
    /// </summary>
    public int PreloadMapChars { get; set; } = 4_000;

    /// <summary>A name defined in more places than this is too common for the code map to follow (Count, Item); 0 follows every name.</summary>
    public int PreloadMapCommonNames { get; set; } = 3;

    /// <summary>Ask the model to keep its private reasoning short (a part of the core prompt).</summary>
    public bool Terse { get; set; }

    /// <summary>After steps of one read, grep or edit each, remind the model, with its own calls, that one call takes several.</summary>
    public bool BatchNudge { get; set; }
}

/// <summary>The code index behind read's symbols and outlines and grep's symbol cards.</summary>
public sealed record CodeConfig
{
    /// <summary>Encodings tried, in order, for files that are not UTF-8, such as <c>gb18030</c>.</summary>
    public List<string> FallbackEncodings { get; set; } = [];

    /// <summary>Stored indexes beyond this size go, least recently used first.</summary>
    public int CacheLimitMegabytes { get; set; } = 1024;
}

public sealed record EnvironmentConfig
{
    public string Kind { get; set; } = "local";

    /// <summary>Folder where the work is applied to build and test, relative to the project root; default the project itself.</summary>
    public string BuildArea { get; set; } = ".";

    /// <summary>
    /// For <c>local</c>, instead of <see cref="BuildArea"/>: several such folders, each a copy of the project with its own
    /// build output (a worktree each). Every build takes a free one - the one the run built in last when it is free - so
    /// runs build side by side and wait in line only when all are busy.
    /// </summary>
    public List<string> BuildAreas { get; set; } = [];

    /// <summary>
    /// For <c>local</c>: compare the area's files before and after each run, so source files a build writes (code
    /// generators) go into the work; costs a walk over the area's files per run.
    /// </summary>
    public bool WatchSources { get; set; } = true;

    /// <summary>
    /// For <c>local</c>: globs of files a build writes that the work never takes, besides those the version control
    /// ignores and new binary files (caches and build output without an ignore rule).
    /// </summary>
    public List<string> IgnoreWritten { get; set; } = [];

    /// <summary>
    /// For <c>script</c>: how to start the environment script, run from the project root; <c>{session}</c>,
    /// <c>{environment}</c>, <c>{project}</c>, <c>{run}</c>, <c>{changes}</c> and <c>{results}</c> become this run's values.
    /// </summary>
    public string? Script { get; init; }

    /// <summary>For <c>ssh</c>: the machine; <see cref="BuildArea"/> is then a folder there.</summary>
    public string? Host { get; init; }

    public int Port { get; set; } = 22;

    public string? User { get; init; }

    /// <summary>For <c>ssh</c>: the private key; default the first of <c>~/.ssh/id_ed25519</c>, <c>id_ecdsa</c>, <c>id_rsa</c>.</summary>
    public string? KeyFile { get; init; }

    /// <summary>For <c>ssh</c>: the pinned host key, <c>SHA256:...</c>; a run without it fails and names the key the host presents.</summary>
    public string? HostKey { get; init; }

    /// <summary>
    /// For <c>ssh</c>: <c>none</c> when the remote area is kept at the project's base by other means; <c>manifest</c> to
    /// bring it there before each run, uploading what changed since the last sync.
    /// </summary>
    public string Sync { get; set; } = "none";
}

public sealed record CommandConfig
{
    public required string Command { get; init; }

    public double TimeoutMinutes { get; set; } = 30;

    /// <summary>Stop the command when it prints nothing for this long.</summary>
    public double SilenceMinutes { get; set; } = 10;
}

public sealed record TestConfig
{
    /// <summary>Runs the tests; <c>{selection}</c> becomes the selection, <c>{results}</c> a fresh folder for result files.</summary>
    public required string Command { get; init; }

    public SelectionConfig? Selection { get; init; }

    /// <summary>What <c>run_tests</c> runs when the agent names nothing; empty for the whole suite. Gates always run the whole suite.</summary>
    public List<string> DefaultSelection { get; set; } = [];

    public ResultsConfig Results { get; set; } = new();

    public double TimeoutMinutes { get; set; } = 30;

    public double SilenceMinutes { get; set; } = 10;

    /// <summary>Before the agent starts, run on the base the tests the brief names in inline code, and tell the agent how they did.</summary>
    public bool BaseCheck { get; set; } = true;

    /// <summary>Globs of test files: changes to their assertions are checked against the base.</summary>
    public List<string> Files { get; set; } = [];

    /// <summary>What an assertion line looks like in the project's tests.</summary>
    public string AssertionPattern { get; set; } = @"\b(Assert|assert|expect|Expect|require|Require|Should|should|EXPECT|ASSERT)\w*\b";

    /// <summary>A line that turns a test off; one the work adds to an existing test file needs the same explanation as a changed assertion.</summary>
    public string SkipPattern { get; set; } =
        @"\bSkip\s*=|\bExplicit\b|@(Disabled|Ignore)\b|\bpytest\.mark\.(skip|xfail)|\b(it|describe|test)\.skip\(|\bx(it|describe)\(|\bt\.Skip\(|#\[ignore\]";

    /// <summary>
    /// Pairs of regular expressions that say opposite things in an assertion: a changed assertion that trades one for the
    /// other (with mostly the same names) expects the opposite of what it did, and is sent back once even when explained.
    /// </summary>
    public List<List<string>> OppositePairs { get; set; } =
    [
        [" > ", " < "], [" > ", " <= "], [" >= ", " < "], [" >= ", " <= "], [" == ", " != "], [@"\btrue\b", @"\bfalse\b"],
        [@"\bTrue\b", @"\bFalse\b"], [@"\bEqual\b", @"\bNotEqual\b"], [@"\bEmpty\b", @"\bNotEmpty\b"], [@"\bNull\b", @"\bNotNull\b"],
        [@"\bContains\b", @"\bDoesNotContain\b"], [@"\bSame\b", @"\bNotSame\b"], [@"\bInRange\b", @"\bNotInRange\b"],
        [@"\bBe\(", @"\bNotBe\("], [@"\bBeGreaterThan\b", @"\bBeLessThan\b"], [@"\bassertTrue\b", @"\bassertFalse\b"],
        [@"\bassertEqual\b", @"\bassertNotEqual\b"], [@"\bassertIn\b", @"\bassertNotIn\b"], [@"(?<!\.not)\.toBe\(", @"\.not\.toBe\("],
        [@"(?<!\.not)\.toEqual\(", @"\.not\.toEqual\("], [@"\bassert_eq!", @"\bassert_ne!"], [@"\bassert\s+(?!not\b)", @"\bassert\s+not\b"],
    ];
}

/// <summary>How a set of test names becomes a command-line selection.</summary>
public sealed record SelectionConfig
{
    /// <summary>The whole selection, <c>{items}</c> being the joined items.</summary>
    public string Format { get; set; } = "{items}";

    /// <summary>One item, <c>{name}</c> being a test or class name.</summary>
    public string Item { get; set; } = "{name}";

    public string Separator { get; set; } = " ";

    /// <summary>
    /// What a test name may look like: names the agent gives go into a shell command, so anything else (spaces, quotes,
    /// $, ;, |, &amp;, redirections) is refused. The default allows letters, digits and _ . : / - [ ] = , * + @ # ~.
    /// </summary>
    public string NamePattern { get; set; } = SafeName;

    // \A and \z: $ would also match before a final line feed, and "A\n" would end one command and start another.
    public const string SafeName = @"\A[\p{L}\p{N}_][\p{L}\p{N}_.:/\-\[\]=,*+@#~]{0,299}\z";

    /// <summary>
    /// What the runner selects by: <see cref="AnyNames"/> (tests or classes, as the agent writes them) or
    /// <see cref="ClassNames"/> (whole classes only, so one test runs by naming its class).
    /// </summary>
    public string Names { get; set; } = AnyNames;

    public const string AnyNames = "any";

    public const string ClassNames = "classes";

    public static readonly IReadOnlyList<string> NameKinds = [AnyNames, ClassNames];
}

public sealed record ResultsConfig
{
    /// <summary><c>trx</c>, <c>junit</c>, <c>xunit</c>, <c>lines</c> (pass and fail lines in the output) or <c>exit-code</c>.</summary>
    public string Format { get; set; } = "exit-code";

    /// <summary>Glob of result files under <c>{results}</c>, for file formats.</summary>
    public string? Files { get; init; }

    /// <summary>For <c>lines</c>: regular expressions with a <c>name</c> group, and an optional <c>message</c> group for failures.</summary>
    public string PassPattern { get; set; } = "^PASS (?<name>.+)$";

    public string FailPattern { get; set; } = "^FAIL (?<name>[^:]+)(?:: (?<message>.*))?$";
}
