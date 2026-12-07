using Vise.Cli.Running;
using Vise.Config;
using Vise.Config.Project;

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
}
