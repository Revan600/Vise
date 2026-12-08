namespace Vise.Contracts.Extensions;

/// <summary>
/// A project's own tool: <c>.vise/tools/&lt;name&gt;.json</c> names a program the agent calls like a built-in tool.
/// The program gets the model's input as one JSON object on standard input; its standard output is the answer (cut at
/// <see cref="MaxAnswerChars"/>); a non-zero exit is an error the model sees with the end of standard error. It runs in
/// the project root without a shell, with the variables below set.
/// </summary>
/// <remarks>
/// The file: <c>description</c> (what the model reads), <c>inputSchema</c> (JSON Schema of the input), <c>command</c>
/// (program and arguments; <c>{dir}</c> is <c>.vise/tools</c>, <c>{project}</c> the project root),
/// <c>timeoutSeconds</c> (120), <c>modes</c> (<c>implement</c>, <c>research</c>, <c>review</c>; default all).
/// The tool reads the project as committed and data outside it; it changes nothing.
/// </remarks>
public static class ProjectToolProtocol
{
    public const int Version = 1;

    public const int MaxAnswerChars = 40_000;

    /// <summary>The project root.</summary>
    public const string Workspace = "VISE_WORKSPACE";

    /// <summary>The tool's name.</summary>
    public const string Tool = "VISE_TOOL";

    /// <summary><c>implement</c>, <c>research</c> or <c>review</c>.</summary>
    public const string Mode = "VISE_MODE";

    /// <summary>The project's reference trees: <c>mount=path</c>, separated by <c>;</c>.</summary>
    public const string Trees = "VISE_TREES";

    /// <summary>The protocol's version, <see cref="Version"/>.</summary>
    public const string Protocol = "VISE_TOOL_PROTOCOL";
}
