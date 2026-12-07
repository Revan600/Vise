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
    [InlineData("\"window\"", false)]
    [InlineData("\"Off\"", true)]
    [InlineData("true", false)]
    [InlineData("false", true)]
    public void Each_trim_mode_reads_from_the_file_and_gives_its_settings(string value, bool none)
    {
        using var project = new TempWorkspace();
        var vise = Path.Combine(project.Root, ".vise");
        Directory.CreateDirectory(vise);
        File.WriteAllText(Path.Combine(vise, ProjectConfigLoader.FileName), $$"""{ "history": { "trim": {{value}} } }""");

        var trim = RunControls.Trim(ProjectConfigLoader.Load(vise));

        Assert.Equal(none, trim is null);
    }

    [Fact]
    public void Compaction_is_on_at_95_percent_unless_the_file_turns_it_off_and_takes_the_file_settings()
    {
        using var project = new TempWorkspace();
        var vise = Path.Combine(project.Root, ".vise");
        Directory.CreateDirectory(vise);
        File.WriteAllText(Path.Combine(vise, ProjectConfigLoader.FileName), """{ "history": { "compact": { "tailTurns": 2, "windowShare": 0.9, "keepReasoning": true } } }""");
        var off = new ProjectConfig();
        off.History.Compact.Enabled = false;

        Assert.Equal(new Vise.Core.Agent.CompactionSettings(4, 30_000, 0.95, false), RunControls.Compact(new ProjectConfig()));
        Assert.Equal(new Vise.Core.Agent.CompactionSettings(2, 30_000, 0.9, true), RunControls.Compact(ProjectConfigLoader.Load(vise)));
        Assert.Null(RunControls.Compact(off));
    }

    [Theory]
    [InlineData("sometimes")]
    [InlineData("price")]
    public void Trimming_is_by_the_window_unless_the_file_says_otherwise_and_an_unknown_mode_is_refused(string mode)
    {
        using var project = new TempWorkspace();
        var vise = Path.Combine(project.Root, ".vise");
        Directory.CreateDirectory(vise);
        File.WriteAllText(Path.Combine(vise, ProjectConfigLoader.FileName), $$"""{ "history": { "trim": "{{mode}}" } }""");

        Assert.Equal(HistoryTrim.Window, new ProjectConfig().History.Trim);
        Assert.Contains($"history.trim is '{mode}'; it is one of window, off", Assert.Throws<ConfigException>(() => ProjectConfigLoader.Load(vise)).Message);
    }

    [Fact]
    public void Keys_of_the_removed_trims_still_load_and_do_nothing()
    {
        using var project = new TempWorkspace();
        var vise = Path.Combine(project.Root, ".vise");
        Directory.CreateDirectory(vise);
        File.WriteAllText(Path.Combine(vise, ProjectConfigLoader.FileName), """{ "history": { "triggerTokens": 180000, "minTokens": 0, "keepTokens": 30000 } }""");

        var trim = RunControls.Trim(ProjectConfigLoader.Load(vise));

        Assert.Equal(new Vise.Core.Agent.TrimSettings(30_000, 0), trim);
    }
}
