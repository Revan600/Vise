using Vise.Abstractions.Models;
using Vise.Cli.Commands;
using Vise.Core.Agent;

namespace Vise.Integration.Tests;

public sealed class ResearchStatusTests
{
    [Theory]
    [InlineData(AgentStatus.Ok, "# The answer\n\n## Answer\nYes.", "ok")]
    [InlineData(AgentStatus.Ok, "Let me grep for the caller first.", "unreported")]
    [InlineData(AgentStatus.Failed, "# The answer\n\n## Answer\nYes.", "fail")]
    public void A_run_is_ok_only_with_the_document(AgentStatus agent, string text, string expected) =>
        Assert.Equal(expected, ResearchCommand.Status(new AgentResult(agent, text, 3, new TokenUsage(0, 0, 0, 0, 0), 0)));
}
