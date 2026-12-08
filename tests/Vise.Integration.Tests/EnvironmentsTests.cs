using Vise.Cli.Running;
using Vise.Config;
using Vise.Config.Paths;
using Vise.Config.Project;
using Vise.Env.Local;
using Vise.TestSupport;
using Vise.Vcs.Git;

namespace Vise.Integration.Tests;

public sealed class EnvironmentsTests : IDisposable
{
    private readonly TempWorkspace dir = new TempWorkspace().With("b1/keep", "").With("b2/keep", "");

    public void Dispose() => dir.Dispose();

    private ProjectPaths Project => new(dir.Root);

    [Fact]
    public void The_command_line_chooses_another_environment_and_names_the_known_ones_when_it_has_none()
    {
        var config = new ProjectConfig { Environments = { ["ci"] = new() { BuildArea = "b1" } } };

        Environments.Choose(config, null);
        Assert.Equal("local", config.Environment);
        Environments.Choose(config, "ci");
        Assert.Equal("ci", config.Environment);
        var refused = Assert.Throws<ConfigException>(() => Environments.Choose(config, "nightly"));
        Assert.Contains("known: local, ci", refused.Message);
    }

    [Fact]
    public void Readers_of_the_project_folder_use_the_journal_of_whichever_area_is_that_folder()
    {
        var pooled = new ProjectConfig
        {
            Environment = "ci",
            Environments = { ["local"] = new() { BuildArea = "b1" }, ["ci"] = new() { BuildArea = "b2" }, ["pool"] = new() { BuildAreas = ["b1", "."] } },
        };
        var elsewhere = new ProjectConfig { Environments = { ["local"] = new() { BuildAreas = ["b1", "b2"] } } };

        Assert.NotNull(Environments.ReaderJournal(Project, pooled));
        Assert.NotNull(Environments.ReaderJournal(Project, new ProjectConfig()));
        Assert.Null(Environments.ReaderJournal(Project, elsewhere));
    }

    [Fact]
    public void An_environment_with_both_one_area_and_a_pool_or_an_area_twice_is_refused()
    {
        var both = new ProjectConfig { Environments = { ["local"] = new() { BuildArea = "b1", BuildAreas = ["b2"] } } };
        var twice = new ProjectConfig { Environments = { ["local"] = new() { BuildAreas = ["b1", "./b1/"] } } };

        Assert.Contains("both buildArea and buildAreas", Assert.Throws<ConfigException>(() => Environments.ReaderJournal(Project, both)).Message);
        Assert.Contains("twice", Assert.Throws<ConfigException>(() => Environments.ReaderJournal(Project, twice)).Message);
    }

    [Fact]
    public void Every_environment_listing_a_folder_shares_its_lock_and_journal()
    {
        var alone = new ProjectConfig { Environments = { ["local"] = new() { BuildArea = "." } } };
        var pooled = new ProjectConfig { Environments = { ["local"] = new() { BuildArea = "b1" }, ["pool"] = new() { BuildAreas = ["b2", "."] } } };

        var expected = Path.Combine(Environments.AreaState(Project, dir.Root), "journal.json");
        Assert.Equal(expected, Environments.ReaderJournal(Project, alone)!.JournalPath);
        Assert.Equal(expected, Environments.ReaderJournal(Project, pooled)!.JournalPath);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void A_journal_an_earlier_version_kept_by_environment_moves_to_the_folder_unless_a_run_holds_it(bool held)
    {
        var earlier = Path.Combine(Project.ViseDir, "cache", "build-areas", "local");
        Directory.CreateDirectory(earlier);
        File.WriteAllText(Path.Combine(earlier, "journal.json"), "[]");
        var moved = Path.Combine(Environments.AreaState(Project, Path.Combine(dir.Root, "b1")), "journal.json");
        var config = new ProjectConfig { Environments = { ["local"] = new() { BuildArea = "b1" } } };

        using (held ? new FileLock(Path.Combine(earlier, "lock")).TryAcquire() : null)
        {
            Environments.Create(Project, config, new GitVcs(dir.Root), Path.Combine(dir.Root, "session"), _ => { });
        }

        Assert.Equal(!held, File.Exists(moved));
        Assert.Equal(held, File.Exists(Path.Combine(earlier, "journal.json")));
    }

    [Fact]
    public void Readers_of_the_project_folder_take_over_a_journal_an_earlier_version_left_there()
    {
        var earlier = Path.Combine(Project.ViseDir, "cache", "build-areas", "local");
        Directory.CreateDirectory(earlier);
        File.WriteAllText(Path.Combine(earlier, "journal.json"), "[]");

        var readers = Environments.ReaderJournal(Project, new ProjectConfig());

        Assert.True(readers!.Active);
        Assert.False(File.Exists(Path.Combine(earlier, "journal.json")));
    }
}
