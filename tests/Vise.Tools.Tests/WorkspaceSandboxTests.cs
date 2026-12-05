using Vise.Abstractions.Tools;
using Vise.Tools.Sandbox;
using Vise.TestSupport;

namespace Vise.Tools.Tests;

public class WorkspaceSandboxTests
{
    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("src/../../outside.txt")]
    public void Paths_outside_the_workspace_are_refused(string path)
    {
        using var workspace = new TempWorkspace();
        var sandbox = new WorkspaceSandbox(workspace.Root, WorkspaceSandbox.DefaultHidden);

        Assert.Throws<ToolInputException>(() => sandbox.Resolve(path));
    }

    [Theory]
    [InlineData(".vise/sessions/x.jsonl")]
    [InlineData(".git/config")]
    [InlineData("src/bin/out.dll")]
    public void Hidden_folders_are_refused(string path)
    {
        using var workspace = new TempWorkspace();
        var sandbox = new WorkspaceSandbox(workspace.Root, WorkspaceSandbox.DefaultHidden);

        Assert.Throws<ToolInputException>(() => sandbox.Resolve(path));
    }

    [Fact]
    public void Listing_skips_hidden_folders()
    {
        using var workspace = new TempWorkspace().With("src/a.cs", "a").With(".vise/cache/x", "x").With("src/obj/b.cs", "b");
        var sandbox = new WorkspaceSandbox(workspace.Root, WorkspaceSandbox.DefaultHidden);

        Assert.Equal(["src/a.cs"], sandbox.Files(workspace.Root).Select(sandbox.Relative));
    }
}
