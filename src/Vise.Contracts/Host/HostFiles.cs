using System.Text.Json.Serialization;

namespace Vise.Contracts.Host;

/// <summary>
/// What a program outside Vise (the dashboard) may read in the user's Vise home (<c>VISE_HOME</c>, or <c>~/.vise</c>).
/// Each file says its format and version first; a reader that meets a newer version says so instead of guessing.
/// </summary>
public static class HostFiles
{
    /// <summary><c>projects.json</c>: the projects Vise ran in, as <see cref="ProjectsFile"/>; their runs are under <c>&lt;root&gt;/.vise/sessions</c>.</summary>
    public const string Projects = "projects.json";

    /// <summary>
    /// <c>runs/&lt;id&gt;.run</c>, one per live run, UTF-8 lines: <see cref="RunHeader"/>, the run's id, process id, start
    /// (ISO 8601), zone, workspace, then one event journal a line. Next to it <c>&lt;id&gt;.lock</c>, held open without
    /// sharing while the run lives: a reader that can open it knows the run is gone.
    /// </summary>
    public const string Runs = "runs";

    public const string RunHeader = "vise-run 1";

    /// <summary>
    /// <c>seats/&lt;provider&gt;-&lt;n&gt;.holder</c>, one per taken seat, UTF-8 lines: <see cref="SeatHeader"/>, process id,
    /// since (ISO 8601), provider, run. The seat is held while <c>&lt;provider&gt;-&lt;n&gt;.lock</c> is open.
    /// </summary>
    public const string Seats = "seats";

    public const string SeatHeader = "vise-seat 1";

    /// <summary>
    /// <c>health.bin</c>, providers cooling down: little-endian <c>uint32</c> <see cref="HealthMagic"/>, byte
    /// <see cref="HealthVersion"/>, <c>int32</c> count, then per provider: name, <c>int64</c> until (Unix seconds),
    /// reason; strings are a 7-bit encoded byte length and UTF-8 bytes.
    /// </summary>
    public const string Health = "health.bin";

    public const uint HealthMagic = 0x544C4856;

    public const byte HealthVersion = 1;

    /// <summary>
    /// <c>rate/&lt;provider&gt;.bin</c>, the requests of a provider with limits, shared by every run: little-endian
    /// <c>uint32</c> <see cref="RateMagic"/>, byte <see cref="RateVersion"/>, <c>int32</c> day (yyyyMMdd, UTC),
    /// <c>int32</c> requests that day, <c>int32</c> count, then per request of the last minute: <c>int64</c> id,
    /// <c>int64</c> at (Unix milliseconds), <c>int64</c> input tokens. Held open without sharing for a moment at a time.
    /// </summary>
    public const string Rate = "rate";

    public const uint RateMagic = 0x54415256;

    public const byte RateVersion = 1;
}

/// <summary>What a reader may find in a session folder (<c>&lt;root&gt;/.vise/sessions/&lt;zone&gt;</c>) besides the journals.</summary>
public static class SessionFiles
{
    /// <summary>The work's diff against its base as of the last snapshot, in unified format; replaced at each snapshot.</summary>
    public const string ChangesDiff = "changes.diff";

    /// <summary>
    /// <c>&lt;stamp&gt;.transcript.jsonl</c> next to a run's journal <c>&lt;stamp&gt;.jsonl</c>: the run's conversation, one
    /// message a line as it grows - <c>{"role": "user"|"assistant", "content": [block, ...]}</c>, a block one of
    /// <c>{"type": "text", "text"}</c>, <c>{"type": "thinking", "text"}</c>, <c>{"type": "tool_use", "id", "name", "input"}</c>,
    /// <c>{"type": "tool_result", "id", "content", "error"}</c>; other fields are the provider's and may be ignored.
    /// </summary>
    public const string TranscriptSuffix = ".transcript.jsonl";
}

/// <summary>The projects Vise ran in, most recent first.</summary>
public sealed record ProjectsFile(int Version, List<string> Projects)
{
    public const int CurrentVersion = 1;
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true, NewLine = "\n")]
[JsonSerializable(typeof(ProjectsFile))]
public sealed partial class HostJsonContext : JsonSerializerContext;
