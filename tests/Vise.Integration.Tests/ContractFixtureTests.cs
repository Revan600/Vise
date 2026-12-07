using System.Text.Json;
using Vise.Contracts.Events;
using Vise.Contracts.Host;
using Vise.Events;
using Vise.Events.Runs;
using Vise.Providers.Pool;

namespace Vise.Integration.Tests;

/// <summary>
/// The files Vise writes for other readers (the panel), written here by Vise's own writers and kept in
/// tests/fixtures/contract. A change to a writer shows as a difference here; the panel's tests read the same files, so
/// a change the panel does not follow fails there. Set VISE_UPDATE_CONTRACT=1 to write the fixtures anew after a
/// deliberate change.
/// </summary>
public sealed class ContractFixtureTests : IDisposable
{
    private const string UpdateVariable = "VISE_UPDATE_CONTRACT";
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 10, 0, 0, TimeSpan.Zero);
    private readonly string written = Directory.CreateTempSubdirectory("vise-contract-").FullName;

    public void Dispose() => Directory.Delete(written, recursive: true);

    private sealed class FixedTime : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public void The_files_for_other_readers_are_written_as_the_fixtures_show()
    {
        Write(written);
        var fixtures = Fixtures();
        if (Environment.GetEnvironmentVariable(UpdateVariable) is { Length: > 0 })
        {
            Write(fixtures);
        }

        foreach (var file in Directory.GetFiles(written, "*", SearchOption.AllDirectories))
        {
            var name = Path.GetRelativePath(written, file);
            // The same bytes on every system: a line end of Windows in a text file would differ on the others.
            Assert.True(name.EndsWith(".bin", StringComparison.Ordinal) || !File.ReadAllBytes(file).Contains((byte)'\r'), $"{name} has a Windows line end");
            var kept = Path.Combine(fixtures, name);
            Assert.True(File.Exists(kept), $"{name} is not among the fixtures; run with {UpdateVariable}=1");
            Assert.True(File.ReadAllBytes(file).AsSpan().SequenceEqual(File.ReadAllBytes(kept)), $"{name} differs from its fixture: the panel reads that; run with {UpdateVariable}=1 and update the panel");
        }
    }

    private static void Write(string folder)
    {
        Directory.CreateDirectory(Path.Combine(folder, "runs"));
        var health = new ProviderHealth(Path.Combine(folder, "health.bin"), new FixedTime());
        health.Cool("p1", Now.AddHours(1), "HTTP 502 bad gateway");
        health.Cool("pü", Now.AddDays(1), "account: no balance");

        File.WriteAllText(Path.Combine(folder, "projects.json"), JsonSerializer.Serialize(
            new ProjectsFile(ProjectsFile.CurrentVersion, ["C:/work/shop", "/home/dev/api"]), HostJsonContext.Default.ProjectsFile));

        File.WriteAllText(Path.Combine(folder, "runs", "r1.run"), RunRegistry.Format(
            new RunRecord("r1", 4242, Now, "pricing", "C:/work/shop", ["C:/work/shop/.vise/sessions/pricing/20261206-100000.jsonl"])));

        var journal = Path.Combine(folder, "journal.jsonl");
        File.Delete(journal);
        using var sink = new JsonlEventSink(journal);
        sink.Write(new SessionStarted(Now, RunEvent.SchemaVersion, "pricing", "implement", "p1", "m1"));
        sink.Write(new ModelResponded(Now.AddSeconds(5), 1, 1000, 800, 10, 50, 20, 0.0123, "Upstream", "gen-1", 900));
        sink.Write(new SeatTaken(Now.AddSeconds(1), "p1", 0, 0));
        sink.Write(new ToolCalled(Now.AddSeconds(6), 1, "read", """{"path":"a.cs"}"""));
        sink.Write(new ProviderSwitched(Now.AddSeconds(7), 2, "p1", "p2", "m2", "HTTP 502"));
        sink.Write(new ModelResponded(Now.AddSeconds(9), 2, 500, 0, 0, 20, 0, 0.002, null, null, 400, PlanUsedUsd: 0.0015));
        sink.Write(new ContextCompacted(Now.AddSeconds(9), 3, 120_000, 30_000, 2, 1800, "text", 1, 4000, 0.0007, "## Plan\n1. done",
            "STATE (computed by the harness from your calls) after step 2"));
        sink.Write(new SeatReleased(Now.AddSeconds(9), "p2", 1));
        sink.Write(new GateChecked(Now.AddSeconds(10), "full-run", true, ""));
        sink.Write(new RunnerEnd(Now.AddSeconds(11), "ok", 11_000, 0.015));
    }

    private static string Fixtures()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Vise.slnx")))
        {
            dir = dir.Parent;
        }

        return Path.Combine(dir?.FullName ?? throw new InvalidOperationException("Vise.slnx not found"), "tests", "fixtures", "contract");
    }
}
