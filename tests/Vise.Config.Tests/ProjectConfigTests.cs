using Vise.Config.Project;
using Vise.TestSupport;

namespace Vise.Config.Tests;

public class ProjectConfigTests
{
    [Theory]
    [InlineData("../outside")]
    [InlineData("a/b")]
    [InlineData(@"a\b")]
    [InlineData(".hidden")]
    [InlineData("c:")]
    [InlineData("task\n")]
    [InlineData("task\r")]
    [InlineData("task.")]
    [InlineData("CON")]
    [InlineData("nul.txt")]
    [InlineData("")]
    public void A_zone_that_is_no_plain_name_is_refused(string zone) =>
        Assert.Throws<ConfigException>(() => new Vise.Config.Paths.ProjectPaths("/work").SessionDir(zone));

    [Fact]
    public void A_plain_zone_names_a_folder_under_the_sessions() =>
        Assert.EndsWith(Path.Combine(".vise", "sessions", "zone-8.r1_x"), new Vise.Config.Paths.ProjectPaths("/work").SessionDir("zone-8.r1_x"));

    [Fact]
    public void A_config_without_environments_keeps_the_local_default()
    {
        using var project = new TempWorkspace().With("vise.json", """{ "tests": { "command": "test" } }""");

        var config = ProjectConfigLoader.Load(project.Root);

        Assert.NotNull(config.Environments);
        Assert.Equal("local", config.Environment);
        Assert.Equal(".", config.Environments["local"].BuildArea);
        Assert.Equal(["red-tests", "full-run", "test-changes", "do-not-touch", "review"], config.Gates);
        Assert.Equal("exit-code", config.Tests!.Results.Format);
    }

    [Fact]
    public void No_config_file_means_the_defaults()
    {
        using var project = new TempWorkspace();

        Assert.Null(ProjectConfigLoader.Load(project.Root).Tests);
    }

    [Fact]
    public void The_tools_section_configures_the_built_in_tools()
    {
        using var project = new TempWorkspace().With("vise.json", """
            { "tools": {
                "grep": { "maxPerFile": 5, "annotate": [ { "glob": "trees/*.yaml", "keys": ["label"], "label": "branch", "sections": { "tests": "test" } } ] },
                "read": { "outlineOverChars": 0, "outlineLineChars": 120 },
                "describe": { "why": { "note": "Read the brief first." } },
                "disable": ["writers"] } }
            """);
        using var empty = new TempWorkspace();

        var tools = ProjectConfigLoader.Load(project.Root).Tools;
        var defaults = ProjectConfigLoader.Load(empty.Root).Tools;

        Assert.Equal(5, tools.Grep.MaxPerFile);
        Assert.Equal(8_000, tools.Grep.BudgetChars);
        Assert.Equal("test", Assert.Single(tools.Grep.Annotate).Sections["tests"]);
        Assert.Equal(0, tools.Read.OutlineOverChars);
        Assert.Equal(120, tools.Read.OutlineLineChars);
        Assert.Equal(180, defaults.Read.OutlineLineChars);
        Assert.Equal("Read the brief first.", tools.Describe["why"].Note);
        Assert.Equal(["writers"], tools.Disable);
        Assert.Equal("*.{yaml,yml}", Assert.Single(defaults.Grep.Annotate).Glob);
    }

    [Fact]
    public void A_broken_file_is_a_config_error_naming_it()
    {
        using var project = new TempWorkspace().With("vise.json", "{ broken");

        Assert.Contains("vise.json", Assert.Throws<ConfigException>(() => ProjectConfigLoader.Load(project.Root)).Message);
    }

    [Fact]
    public void Local_settings_go_over_the_shared_ones_key_by_key()
    {
        using var project = new TempWorkspace()
            .With("vise.json", """{ "tests": { "command": "test", "timeoutMinutes": 5 }, "gates": ["full-run", "review"], "review": { "rounds": 2 } }""")
            .With("local.json", """
                {
                  // this machine
                  "Tests": { "command": "py -m pytest" },
                  "gates": ["full-run"],
                  "review": { "provider": "mine" },
                }
                """);

        var config = ProjectConfigLoader.Load(project.Root);

        Assert.Equal("py -m pytest", config.Tests!.Command);
        Assert.Equal(5, config.Tests.TimeoutMinutes);
        Assert.Equal(["full-run"], config.Gates);
        Assert.Equal(("mine", 2), (config.Review.Provider, config.Review.Rounds));
    }

    [Fact]
    public void Local_settings_alone_are_a_configuration_and_a_broken_one_is_named()
    {
        using var alone = new TempWorkspace().With("local.json", """{ "environment": "local" }""");
        using var broken = new TempWorkspace().With("vise.json", "{}").With("local.json", "[1]");

        Assert.Equal("local", ProjectConfigLoader.Load(alone.Root).Environment);
        Assert.Contains("local.json", Assert.Throws<ConfigException>(() => ProjectConfigLoader.Load(broken.Root)).Message);
    }

    [Fact]
    public void Negative_review_delta_preload_budget_is_a_validation_error()
    {
        using var workspace = new TempWorkspace().With(".vise/vise.json",
            """{ "tests": { "command": "test" }, "review": { "deltaPreloadChars": -1 } }""");

        var (_, issues) = Vise.Config.Validation.ConfigValidator.ValidateProject(new Vise.Config.Paths.ProjectPaths(workspace.Root));

        Assert.Contains(issues, i => i.Code == "invalid_review_preload" && i.Severity == Vise.Config.Validation.ConfigValidator.Error);
    }
}
