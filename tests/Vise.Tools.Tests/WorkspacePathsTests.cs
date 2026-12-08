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
    [InlineData("docs/brief.md")]
    [InlineData("./docs/brief.md")]
    [InlineData(@"docs\brief.md")]
    public void A_hidden_file_stays_hidden_however_the_path_is_written(string asked)
    {
        using var workspace = new Vise.TestSupport.TempWorkspace().With("docs/brief.md", "the task").With("docs/other.md", "x");
        var files = new HiddenFiles(new DirectoryFiles(workspace.Root, Paths), new HashSet<string> { "docs/brief.md" });

        Assert.False(files.FileExists(asked));
        Assert.Throws<FileNotFoundException>(() => files.Read(asked));
        Assert.Equal(["docs/other.md"], files.Files("docs"));
        if (OperatingSystem.IsWindows())
        {
            Assert.False(files.FileExists(asked.ToUpperInvariant()));
        }
    }

    [Fact]
    public void A_link_inside_the_workspace_is_neither_listed_nor_followed()
    {
        using var workspace = new Vise.TestSupport.TempWorkspace().With("src/a.cs", "a");
        using var outside = new Vise.TestSupport.TempWorkspace().With("secret.txt", "s");
        try
        {
            Directory.CreateSymbolicLink(Path.Combine(workspace.Root, "src", "out"), outside.Root);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            Assert.Skip($"this machine does not let the test make a link: {e.Message}");
        }

        var files = new DirectoryFiles(workspace.Root, Paths);

        Assert.Equal(["src/a.cs"], files.Files(""));
        Assert.Throws<ToolInputException>(() => files.Read("src/out/secret.txt"));
        Assert.Throws<ToolInputException>(() => files.Write("src/out/new.txt", [1]));
        Assert.False(File.Exists(Path.Combine(outside.Root, "new.txt")));
    }

    [Fact]
    public void A_link_whose_target_is_gone_is_not_written_through()
    {
        using var workspace = new Vise.TestSupport.TempWorkspace().With("src/a.cs", "a");
        using var outside = new Vise.TestSupport.TempWorkspace();
        var target = Path.Combine(outside.Root, "made.txt");
        try
        {
            File.CreateSymbolicLink(Path.Combine(workspace.Root, "src", "dangling.txt"), target);
        }
        catch (Exception e) when (e is UnauthorizedAccessException or IOException)
        {
            Assert.Skip($"this machine does not let the test make a link: {e.Message}");
        }

        Assert.Throws<ToolInputException>(() => new DirectoryFiles(workspace.Root, Paths).Write("src/dangling.txt", [1]));
        Assert.False(File.Exists(target));
    }

    [Fact]
    public void A_brief_in_a_folder_the_tools_refuse_does_not_stop_the_hiding()
    {
        using var workspace = new Vise.TestSupport.TempWorkspace().With("a.cs", "a");

        var files = new HiddenFiles(new DirectoryFiles(workspace.Root, Paths), new HashSet<string> { ".vise/briefs/task.md", "a.cs" });

        Assert.False(files.FileExists("a.cs"));
    }

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("src/../../outside.txt")]
    [InlineData("C:/Windows/win.ini")]
    [InlineData(".vise./sessions/x.jsonl")]
    [InlineData(".git /config")]
    [InlineData("docs/brief.md.")]
    [InlineData("docs/brief.md ")]
    [InlineData("docs/a\u0001.md")]
    [InlineData("src/Foo.cpp<unknown")]
    [InlineData("src/Foo>Bar.cpp")]
    [InlineData("src/Foo|Bar.cpp")]
    [InlineData("src/Foo*.cpp")]
    [InlineData("src/Foo?.cpp")]
    [InlineData("src/\"Foo\".cpp")]
    public void Paths_outside_the_workspace_are_refused(string path) =>
        Assert.Throws<ToolInputException>(() => Paths.Normalize(path));

    [Theory]
    [InlineData(".vise/sessions/x.jsonl")]
    [InlineData(".git/config")]
    [InlineData(".git")]
    [InlineData("src/bin/out.dll")]
    public void Hidden_folders_are_refused(string path) =>
        Assert.Throws<ToolInputException>(() => Paths.Normalize(path));

    [Fact]
    public void A_git_worktree_file_is_not_listed_by_the_directory_walker()
    {
        using var workspace = new Vise.TestSupport.TempWorkspace()
            .With(".git", "gitdir: ../main/.git/worktrees/cmp\n")
            .With("src/a.cs", "class A {}");

        var files = new DirectoryFiles(workspace.Root, Paths);

        Assert.Equal(["src/a.cs"], files.Files(""));
    }
}
