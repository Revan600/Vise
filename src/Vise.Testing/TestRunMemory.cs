using System.Security.Cryptography;
using System.Text;
using Vise.Abstractions.Agent;
using Vise.Abstractions.Work;

namespace Vise.Testing;

/// <summary>The agent's own test runs: how many, and how the last one ended on which state of the work.</summary>
public sealed class TestRunMemory
{
    /// <summary>Runs after which each result reminds the agent to gather its fixes before running again.</summary>
    public const int ManyRuns = 6;

    private string? lastWork;
    private TestRun? last;

    public int Runs { get; private set; }

    public void Record(IReadOnlyDictionary<string, byte[]?> work, TestRun run)
    {
        Runs++;
        lastWork = Fingerprint(work);
        last = run;
    }

    /// <summary>The last run, when it was red and the work has not changed since; else null.</summary>
    public TestRun? RedOn(IReadOnlyDictionary<string, byte[]?> work) =>
        last is { State: not TestRunState.Passed } && lastWork == Fingerprint(work) ? last : null;

    private static string Fingerprint(IReadOnlyDictionary<string, byte[]?> work)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var (path, content) in work.OrderBy(w => w.Key, StringComparer.Ordinal))
        {
            hash.AppendData(Encoding.UTF8.GetBytes(path + "\0"));
            hash.AppendData(content is null ? "\u0001"u8 : SHA256.HashData(content));
        }

        return Convert.ToHexString(hash.GetHashAndReset());
    }
}

/// <summary>
/// A report of done against the agent's own evidence: its last test run, on the work as it is now, was red. Sent back
/// once; the agent fixes the cause or reports blocked, and is never made to run tests.
/// </summary>
public sealed class RedTestsGate(IWorkChanges work, TestRunMemory memory) : IDoneGate
{
    public const string GateName = "red-tests";

    private bool sentBack;

    public string Name => GateName;

    public Task<GateVerdict> CheckAsync(string report, CancellationToken cancellationToken)
    {
        if (sentBack || memory.RedOn(work.PendingChanges()) is not { } red)
        {
            return Task.FromResult(GateVerdict.Pass("no red test run on the work as it is"));
        }

        sentBack = true;
        return Task.FromResult(GateVerdict.Refuse(
            "Your report says done, but your last test run was red and the work has not changed since:\n"
            + TestRunText.Format(red)
            + "Fix the cause, or report STATUS: blocked and name the failing tests and what you know of why. Tests that fail at the base too do not count against you."));
    }
}
