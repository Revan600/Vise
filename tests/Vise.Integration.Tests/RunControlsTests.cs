using Vise.Cli.Running;
using Vise.Config;
using Vise.Config.Project;
using Vise.TestSupport;

namespace Vise.Integration.Tests;

public sealed class RunControlsTests
{
    [Fact]
    public void A_window_larger_than_the_kept_tokens_is_taken_and_one_no_larger_is_refused()
    {
        var config = new ProjectConfig();
        config.History.KeepTokens = 40_000;

        config.History.WindowTokens = 40_001;
        Assert.Equal(40_001, RunControls.Trim(config)!.WindowTokens);

        config.History.WindowTokens = 40_000;
        var refused = Assert.Throws<ConfigException>(() => RunControls.Trim(config));
        Assert.Equal("history.windowTokens (40000) must be larger than history.keepTokens (40000)", refused.Message);

        config.History.WindowTokens = 0;
        Assert.Equal(0, RunControls.Trim(config)!.WindowTokens);
    }

    [Theory]
    [InlineData("\"window\"", false, false)]
    [InlineData("\"Price\"", false, true)]
    [InlineData("\"off\"", true, false)]
    [InlineData("true", false, false)]
    [InlineData("false", true, false)]
    public void Each_trim_mode_reads_from_the_file_and_gives_its_settings(string value, bool none, bool price)
    {
        using var project = new TempWorkspace();
        var vise = Path.Combine(project.Root, ".vise");
        Directory.CreateDirectory(vise);
        File.WriteAllText(Path.Combine(vise, ProjectConfigLoader.FileName), $$"""{ "history": { "trim": {{value}} } }""");

        var trim = RunControls.Trim(ProjectConfigLoader.Load(vise));

        Assert.Equal(none, trim is null);
        Assert.Equal(price, trim?.Price ?? false);
    }

    [Fact]
    public void Compaction_is_off_unless_the_file_turns_it_on_and_then_takes_the_file_settings()
    {
        using var project = new TempWorkspace();
        var vise = Path.Combine(project.Root, ".vise");
        Directory.CreateDirectory(vise);
        File.WriteAllText(Path.Combine(vise, ProjectConfigLoader.FileName), """{ "history": { "compact": { "enabled": true, "tailTurns": 2, "keepReasoning": true } } }""");

        Assert.Null(RunControls.Compact(new ProjectConfig()));
        Assert.Equal(new Vise.Core.Agent.CompactionSettings(2, 30_000, 30_000, true), RunControls.Compact(ProjectConfigLoader.Load(vise)));
    }

    [Fact]
    public void Trimming_is_by_the_window_unless_the_file_says_otherwise_and_an_unknown_mode_is_refused()
    {
        using var project = new TempWorkspace();
        var vise = Path.Combine(project.Root, ".vise");
        Directory.CreateDirectory(vise);
        File.WriteAllText(Path.Combine(vise, ProjectConfigLoader.FileName), """{ "history": { "trim": "sometimes" } }""");

        Assert.Equal(HistoryTrim.Window, new ProjectConfig().History.Trim);
        Assert.Contains("history.trim is 'sometimes'; it is one of window, price, off", Assert.Throws<ConfigException>(() => ProjectConfigLoader.Load(vise)).Message);
    }
}
