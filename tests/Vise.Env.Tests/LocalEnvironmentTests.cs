using System.Text;
using Vise.Abstractions.Env;
using Vise.Env.Areas;
using Vise.Env.Commands;
using Vise.Env.Local;
using Vise.TestSupport;
using Vise.Workspace;

namespace Vise.Env.Tests;

public sealed class LocalEnvironmentTests : IDisposable
{
    private readonly TempWorkspace area = new();
    private readonly string state = Directory.CreateTempSubdirectory("vise-local-env-").FullName;

    public void Dispose()
    {
        area.Dispose();
        Directory.Delete(state, recursive: true);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private LocalEnvironment Environment(List<string> notes, bool watch = true)
    {
        var objects = new ObjectStore(Path.Combine(state, "objects"));
        var buildArea = new BuildArea(new LocalAreaFiles(area.Root), new FileLock(Path.Combine(state, "lock")), new AppliedChanges(Path.Combine(state, "journal.json"), objects), objects);
        var sources = watch ? new WorkingCopyTracker(area.Root, WorkspacePaths.DefaultHidden, Path.Combine(state, "sources.bin")) : null;
        return new LocalEnvironment("local", buildArea, new CommandRunner(TimeProvider.System), Path.Combine(state, "logs"), notes.Add, sources);
    }

    private static CommandSpec Python(string code) => new($"python -c \"{code}\"", TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(1));

    [Fact]
    public async Task Source_files_a_build_writes_come_back_and_new_ones_leave_the_area()
    {
        area.With("proto.def", "v1").With("gen/messages.cs", "old").With("obj/cache.bin", "x");
        var notes = new List<string>();
        var changes = new Dictionary<string, byte[]?> { ["proto.def"] = "v2"u8.ToArray() };

        var run = await Environment(notes).RunAsync(changes,
            [Python("open('gen/messages.cs','w').write('new'); open('gen/extra.cs','w').write('added'); open('obj/cache.bin','w').write('y')")],
            Path.Combine(state, "results"), Token);

        Assert.True(Assert.Single(run.Commands).Succeeded, run.Commands[0].Tail);
        Assert.Equal(["gen/extra.cs", "gen/messages.cs"], run.Written.Keys.Order(StringComparer.Ordinal));
        Assert.Equal("new", Encoding.UTF8.GetString(run.Written["gen/messages.cs"]!));
        Assert.False(File.Exists(Path.Combine(area.Root, "gen/extra.cs")));
        Assert.Equal("v1", File.ReadAllText(Path.Combine(area.Root, "proto.def")));
        Assert.Contains(notes, n => n.Contains("gen/messages.cs", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Without_watching_nothing_is_reported()
    {
        var run = await Environment([], watch: false).RunAsync(new Dictionary<string, byte[]?>(),
            [Python("open('made.cs','w').write('x')")], Path.Combine(state, "results"), Token);

        Assert.Empty(run.Written);
    }
}
