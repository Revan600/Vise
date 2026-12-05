using Vise.Abstractions.Tools;
using Vise.Workspace;

namespace Vise.Tools.Tests;

public class WorkspacePathsTests
{
    private static readonly WorkspacePaths Paths = new(WorkspacePaths.DefaultHidden);

    [Theory]
    [InlineData("src/a.cs", "src/a.cs")]
    [InlineData("./src//a.cs", "src/a.cs")]
    [InlineData("src\\deep\\..\\a.cs", "src/a.cs")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void Paths_are_made_workspace_relative(string? path, string expected) =>
        Assert.Equal(expected, Paths.Normalize(path));

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("src/../../outside.txt")]
    [InlineData("C:/Windows/win.ini")]
    public void Paths_outside_the_workspace_are_refused(string path) =>
        Assert.Throws<ToolInputException>(() => Paths.Normalize(path));

    [Theory]
    [InlineData(".vise/sessions/x.jsonl")]
    [InlineData(".git/config")]
    [InlineData("src/bin/out.dll")]
    public void Hidden_folders_are_refused(string path) =>
        Assert.Throws<ToolInputException>(() => Paths.Normalize(path));
}
