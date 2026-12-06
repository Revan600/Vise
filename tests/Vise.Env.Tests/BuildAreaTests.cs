using System.Text;
using Vise.Env.Areas;
using Vise.Env.Local;
using Vise.TestSupport;
using Vise.Workspace;

namespace Vise.Env.Tests;

public sealed class BuildAreaTests : IDisposable
{
    private readonly TempWorkspace area = new();
    private readonly string state = Directory.CreateTempSubdirectory("vise-area-state-").FullName;

    public void Dispose()
    {
        foreach (var file in Directory.EnumerateFiles(area.Root, "*", SearchOption.AllDirectories))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        area.Dispose();
        Directory.Delete(state, recursive: true);
    }

    private ObjectStore Objects => new(Path.Combine(state, "objects"));

    private AppliedChanges Journal => new(Path.Combine(state, "journal.json"), Objects);

    private BuildArea Area() => new(new LocalAreaFiles(area.Root), new FileLock(Path.Combine(state, "lock")), Journal, Objects);

    private string Read(string path) => File.ReadAllText(Path.Combine(area.Root, path));

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("../outside.txt")]
    [InlineData("a/../../outside.txt")]
    [InlineData("/etc/passwd")]
    [InlineData("C:/x.txt")]
    public void A_path_out_of_the_area_is_refused(string path)
    {
        var files = new LocalAreaFiles(area.Root);

        Assert.Throws<ArgumentException>(() => files.Write(path, [1]));
        Assert.False(File.Exists(Path.Combine(Path.GetDirectoryName(area.Root)!, "outside.txt")));
    }

    private static Dictionary<string, byte[]?> Changes(params (string Path, string? Content)[] changes) =>
        changes.ToDictionary(c => c.Path, c => c.Content is null ? null : Encoding.UTF8.GetBytes(c.Content));

    [Fact]
    public void Revert_puts_back_edits_new_files_deletions_and_the_read_only_flag()
    {
        area.With("src/a.cs", "a").With("gone.cs", "g");
        File.SetAttributes(Path.Combine(area.Root, "src/a.cs"), FileAttributes.ReadOnly);
        var buildArea = Area();

        buildArea.Apply(Changes(("src/a.cs", "A"), ("new.cs", "n"), ("gone.cs", null)));
        Assert.Equal("A", Read("src/a.cs"));
        buildArea.Revert();

        Assert.Equal("a", Read("src/a.cs"));
        Assert.True(File.GetAttributes(Path.Combine(area.Root, "src/a.cs")).HasFlag(FileAttributes.ReadOnly));
        Assert.False(File.Exists(Path.Combine(area.Root, "new.cs")));
        Assert.Equal("g", Read("gone.cs"));
        Assert.False(Journal.Active);
    }

    [Fact]
    public async Task A_run_that_died_with_changes_applied_is_put_back_by_the_next_one()
    {
        area.With("a.cs", "a");
        Area().Apply(Changes(("a.cs", "dead run")));

        using (await Area().AcquireAsync(_ => { }, Token))
        {
            Assert.Equal("a", Read("a.cs"));
        }
    }

    [Fact]
    public async Task A_second_run_waits_until_the_first_releases_the_area()
    {
        var first = await Area().AcquireAsync(_ => { }, Token);
        var waited = new List<string>();
        var second = Area().AcquireAsync(waited.Add, Token);
        await Task.Delay(300, Token);

        Assert.False(second.IsCompleted);
        first.Dispose();
        (await second).Dispose();
        Assert.Single(waited);
    }

    [Fact]
    public void Readers_of_the_folder_see_originals_while_a_build_has_changes_applied()
    {
        area.With("a.cs", "original").With("keep.cs", "k");
        var reader = new DirectoryFiles(area.Root, new WorkspacePaths(WorkspacePaths.DefaultHidden), Journal);
        var buildArea = Area();

        buildArea.Apply(Changes(("a.cs", "build only"), ("added.cs", "x"), ("keep.cs", null)));

        Assert.Equal("original", Encoding.UTF8.GetString(reader.Read("a.cs")));
        Assert.False(reader.FileExists("added.cs"));
        Assert.True(reader.FileExists("keep.cs"));
        Assert.Equal(["a.cs", "keep.cs"], reader.Files("").Order());
        buildArea.Revert();
        Assert.Equal("original", Encoding.UTF8.GetString(reader.Read("a.cs")));
    }
}
