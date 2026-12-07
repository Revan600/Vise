using Vise.Cli.Running;
using Vise.Config;
using Vise.Config.Paths;
using Vise.Config.Project;
using Vise.TestSupport;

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
}
