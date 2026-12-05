namespace Vise.Config.Project;

/// <summary><c>.vise/vise.json</c>: how the project builds and tests, and where.</summary>
public sealed record ProjectConfig
{
    /// <summary>The environment used when a command names none.</summary>
    public string Environment { get; init; } = "local";

    public Dictionary<string, EnvironmentConfig> Environments { get; init; } = new() { ["local"] = new() };

    public CommandConfig? Build { get; init; }

    public TestConfig? Tests { get; init; }

    /// <summary>Order of the checks a "done" report must pass; names of built-in or configured gates.</summary>
    public List<string> Gates { get; init; } = ["full-run", "test-changes"];
}

public sealed record EnvironmentConfig
{
    public string Kind { get; init; } = "local";

    /// <summary>Folder where the work is applied to build and test, relative to the project root; default the project itself.</summary>
    public string BuildArea { get; init; } = ".";
}

public sealed record CommandConfig
{
    public required string Command { get; init; }

    public double TimeoutMinutes { get; init; } = 30;

    /// <summary>Stop the command when it prints nothing for this long.</summary>
    public double SilenceMinutes { get; init; } = 10;
}

public sealed record TestConfig
{
    /// <summary>Runs the tests; <c>{selection}</c> becomes the selection, <c>{results}</c> a fresh folder for result files.</summary>
    public required string Command { get; init; }

    public SelectionConfig? Selection { get; init; }

    public ResultsConfig Results { get; init; } = new();

    public double TimeoutMinutes { get; init; } = 30;

    public double SilenceMinutes { get; init; } = 10;

    /// <summary>Globs of test files: changes to their assertions are checked against the base.</summary>
    public List<string> Files { get; init; } = [];

    /// <summary>What an assertion line looks like in the project's tests.</summary>
    public string AssertionPattern { get; init; } = @"\b(Assert|assert|expect|Expect|require|Require|Should|should|EXPECT|ASSERT)\w*\b";
}

/// <summary>How a set of test names becomes a command-line selection.</summary>
public sealed record SelectionConfig
{
    /// <summary>The whole selection, <c>{items}</c> being the joined items.</summary>
    public string Format { get; init; } = "{items}";

    /// <summary>One item, <c>{name}</c> being a test or class name.</summary>
    public string Item { get; init; } = "{name}";

    public string Separator { get; init; } = " ";
}

public sealed record ResultsConfig
{
    /// <summary><c>trx</c>, <c>junit</c>, <c>lines</c> (pass and fail lines in the output) or <c>exit-code</c>.</summary>
    public string Format { get; init; } = "exit-code";

    /// <summary>Glob of result files under <c>{results}</c>, for file formats.</summary>
    public string? Files { get; init; }

    /// <summary>For <c>lines</c>: regular expressions with a <c>name</c> group, and an optional <c>message</c> group for failures.</summary>
    public string PassPattern { get; init; } = "^PASS (?<name>.+)$";

    public string FailPattern { get; init; } = "^FAIL (?<name>[^:]+)(?:: (?<message>.*))?$";
}
