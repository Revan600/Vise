using Vise.Abstractions.Tools;
using Vise.Cli.Running;
using Vise.CodeIntel.Text;
using Vise.Config.Project;
using Vise.TestSupport;
using Vise.Workspace;

namespace Vise.Integration.Tests;

public sealed class ToolSetsTests
{
    [Fact]
    public void The_project_leaves_out_and_redescribes_built_in_tools_and_hears_of_unknown_names()
    {
        using var workspace = new TempWorkspace();
        var warnings = new List<string>();
        var settings = new ToolsConfig
        {
            Disable = ["writers", "no_such_tool"],
            Describe = new() { ["why"] = new ToolText { Note = "Cite the commit." }, ["grep"] = new ToolText { Description = "Search." } },
        };
        var context = new ToolContext(new DirectoryFiles(workspace.Root, WorkSessions.Paths), null!, SourceText.Utf8Only, null!, "base")
        {
            Settings = settings,
            Warn = warnings.Add,
        };

        var tools = ToolSets.Read(context).ToDictionary(t => t.Schema.Name);

        Assert.DoesNotContain("writers", tools.Keys);
        Assert.EndsWith("At most 200 lines per call. Cite the commit.", tools["why"].Schema.Description);
        Assert.Equal("Search.", tools["grep"].Schema.Description);
        Assert.Equal(["tools: no built-in tool no_such_tool"], warnings);
    }
}
