using System.Text.Json.Nodes;
using Vise.Config.Init;
using Vise.Config.Paths;
using Vise.Config.Project;
using Vise.Config.Validation;
using Vise.TestSupport;

namespace Vise.Config.Tests;

public sealed class InitSchemasAndPresetsTests
{
    [Theory]
    [InlineData("project")]
    [InlineData("providers")]
    [InlineData("all")]
    public void Built_in_schemas_are_valid_json_objects(string target)
    {
        var json = InitSchemas.Format(target);
        var parsed = Assert.IsType<JsonObject>(JsonNode.Parse(json));
        Assert.NotEmpty(parsed);
        Assert.DoesNotContain("\r\n", json);
    }

    [Fact]
    public void Unknown_schema_target_throws_config_exception() =>
        Assert.Throws<ConfigException>(() => InitSchemas.Format("bogus"));

    [Theory]
    [InlineData("dotnet")]
    [InlineData("node")]
    [InlineData("python")]
    [InlineData("rust")]
    [InlineData("go")]
    public void Every_preset_writes_and_validates_with_no_errors(string preset)
    {
        using var dir = new TempWorkspace();
        var project = new ProjectPaths(dir.Root);
        Directory.CreateDirectory(project.ViseDir);

        ProjectConfigWriter.Apply(project.ViseDir, ProjectPresets.Get(preset));
        var (config, issues) = ConfigValidator.ValidateProject(project);

        Assert.NotNull(config);
        Assert.DoesNotContain(issues, i => i.Severity == ConfigValidator.Error);
    }

    [Fact]
    public void Detector_recognizes_common_project_markers()
    {
        using var dotnet = new TempWorkspace().With("App.slnx", "");
        using var polyglot = new TempWorkspace().With("package.json", "{}").With("pyproject.toml", "");
        using var rustGo = new TempWorkspace().With("Cargo.toml", "").With("go.mod", "");
        using var empty = new TempWorkspace();

        Assert.Equal(["dotnet"], ProjectPresets.Detect(dotnet.Root));
        Assert.Equal(["node", "python"], ProjectPresets.Detect(polyglot.Root));
        Assert.Equal(["rust", "go"], ProjectPresets.Detect(rustGo.Root));
        Assert.Empty(ProjectPresets.Detect(empty.Root));
    }
}
