using Vise.Cli.Running;
using Vise.Config.Project;
using Vise.Config.Providers;
using Vise.TestSupport;
using Vise.Tools.Project;

namespace Vise.Integration.Tests;

/// <summary>The repository's examples load the way Vise loads a project's and a user's files, so none of them goes stale.</summary>
public sealed class ExamplesTests
{
    private static readonly string Root = FindExamples();

    private static string FindExamples()
    {
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "Vise.slnx")))
            {
                return Path.Combine(dir.FullName, "examples");
            }
        }

        throw new DirectoryNotFoundException("no Vise.slnx above the test binaries");
    }

    private static TheoryData<string> Files(string pattern) =>
        [.. Directory.GetFiles(Root, pattern, SearchOption.AllDirectories).Select(f => Path.GetRelativePath(Root, f)).Order(StringComparer.Ordinal)];

    public static TheoryData<string> ProjectExamples => Files("vise.json");

    public static TheoryData<string> ProviderExamples => [.. Directory.GetFiles(Path.Combine(Root, "providers"), "*.json").Select(f => Path.GetRelativePath(Root, f))];

    [Theory]
    [MemberData(nameof(ProjectExamples))]
    public void A_project_example_loads_and_names_only_known_gates(string example)
    {
        using var project = new TempWorkspace();
        var vise = Path.Combine(project.Root, ".vise");
        Directory.CreateDirectory(vise);
        File.Copy(Path.Combine(Root, example), Path.Combine(vise, ProjectConfigLoader.FileName));

        var config = ProjectConfigLoader.Load(vise);

        // A gate whose parts are missing (no runner, reviewer or brief here) is left out; an unknown name throws.
        Assert.InRange(Gates.Create(null!, config, null, null!, "base").Count, 0, config.Gates.Count);
    }

    [Fact]
    public void The_examples_say_what_their_readme_says_they_do()
    {
        static ProjectConfig Load(string example)
        {
            using var project = new TempWorkspace();
            var vise = Path.Combine(project.Root, ".vise");
            Directory.CreateDirectory(vise);
            File.Copy(Path.Combine(Root, example, "vise.json"), Path.Combine(vise, ProjectConfigLoader.FileName));
            return ProjectConfigLoader.Load(vise);
        }

        Assert.Equal(SelectionConfig.ClassNames, Load("tests/run-by-class").Tests!.Selection!.Names);
        Assert.Equal(["red-tests", "test-changes", "do-not-touch", "full-run", "review"], Load("gates").Gates);
        Assert.Equal("script", Load("environments/locked-build-server").Environments["build-server"].Kind);
        Assert.Equal("branch", Load("grep/annotate-yaml").Tools.Grep.Annotate[0].Label);
    }

    [Theory]
    [MemberData(nameof(ProviderExamples))]
    public void A_provider_example_loads_with_an_order_built_from_live_prices(string example)
    {
        var catalog = ProviderCatalog.Load(Path.Combine(Root, example));

        var provider = Assert.Single(catalog.Providers);
        Assert.NotNull(provider.Routing?["autoOrder"]?["profile"]);
        Assert.Equal("OPENROUTER_API_KEY", provider.KeyEnv);
    }

    [Fact]
    public void The_tool_example_is_a_project_tool()
    {
        var dir = Path.Combine(Root, "tools", "data_lookup");

        var spec = ProjectTools.Parse(Path.Combine(dir, "data_lookup.json"), dir, Root);

        Assert.Equal("data_lookup", spec.Name);
        Assert.Contains("batch", spec.Description, StringComparison.Ordinal);
    }
}
