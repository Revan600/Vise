using Vise.Config.Project;
using Vise.TestSupport;

namespace Vise.Config.Tests;

public class ProjectConfigTests
{
    [Fact]
    public void A_config_without_environments_keeps_the_local_default()
    {
        using var project = new TempWorkspace().With("vise.json", """{ "tests": { "command": "test" } }""");

        var config = ProjectConfigLoader.Load(project.Root);

        Assert.NotNull(config.Environments);
        Assert.Equal("local", config.Environment);
        Assert.Equal(".", config.Environments["local"].BuildArea);
        Assert.Equal(["full-run", "test-changes", "do-not-touch", "review"], config.Gates);
        Assert.Equal("exit-code", config.Tests!.Results.Format);
    }

    [Fact]
    public void No_config_file_means_the_defaults()
    {
        using var project = new TempWorkspace();

        Assert.Null(ProjectConfigLoader.Load(project.Root).Tests);
    }

    [Fact]
    public void A_broken_file_is_a_config_error_naming_it()
    {
        using var project = new TempWorkspace().With("vise.json", "{ broken");

        Assert.Contains("vise.json", Assert.Throws<ConfigException>(() => ProjectConfigLoader.Load(project.Root)).Message);
    }
}
