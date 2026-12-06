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
}

/// <summary>The projects Vise ran in, most recent first.</summary>
public sealed record ProjectsFile(int Version, List<string> Projects)
{
    public const int CurrentVersion = 1;
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(ProjectsFile))]
public sealed partial class HostJsonContext : JsonSerializerContext;
