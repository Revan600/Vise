using System.Text;
using System.Text.Json.Nodes;
using Vise.Snapshots;
using Vise.Snapshots.Diff;
using Vise.Snapshots.Store;
using Vise.TestSupport;
using Vise.Tools.Edit;
using Vise.Tools.Work;
using Vise.Workspace;

namespace Vise.Tools.Tests;

public sealed class ReplaceAndRestoreTests : IDisposable
{
    private readonly TempWorkspace live = new();
    private readonly string state = Directory.CreateTempSubdirectory("vise-overlay-").FullName;

    public void Dispose()
    {
        live.Dispose();
        Directory.Delete(state, recursive: true);
    }

    private static CancellationToken Token => TestContext.Current.CancellationToken;

    private (OverlayFiles Files, WorkSession Work) Session()
    {
        var objects = new ObjectStore(Path.Combine(state, "objects"));
        var overlay = new OverlayFiles(live.Root, new WorkspacePaths(WorkspacePaths.DefaultHidden), Path.Combine(state, "overlay"), objects);
        var session = new WorkSession(overlay, objects, new SnapshotStore(Path.Combine(state, "snapshots"), TimeProvider.System), [new TextDiffHandler(), new BinaryDiffHandler()]);
        session.EnsureBase();
        return (overlay, session);
    }

    private static string Read(OverlayFiles files, string path) => Encoding.UTF8.GetString(files.Read(path));

    [Fact]
    public async Task Replace_in_files_with_a_regex_changes_every_match_the_glob_names_and_a_dry_run_changes_nothing()
    {
        live.With("src/a.cs", "Total(1);\nTotal(2);\n").With("src/b.cs", "Sum();\n").With("docs/a.md", "Total\n");
        var (files, _) = Session();
        var tool = new ReplaceInFilesTool(files);
        JsonObject Input(bool dryRun) => new()
        {
            ["glob"] = "src/**/*.cs", ["old_string"] = @"Total\((\d)\)", ["new_string"] = "Sum($1, 0)", ["regex"] = true, ["dry_run"] = dryRun,
        };

        var dry = await tool.InvokeAsync(Input(true), Token);
        Assert.Equal("dry run: would change 2 occurrences in 1 of 2 files\nsrc/a.cs: 2\n", dry.Content);
        Assert.Equal("Total(1);\nTotal(2);\n", Read(files, "src/a.cs"));

        var done = await tool.InvokeAsync(Input(false), Token);
        Assert.Equal("Sum(1, 0);\nSum(2, 0);\n", Read(files, "src/a.cs"));
        Assert.Equal("Total\n", Read(files, "docs/a.md"));
        Assert.Equal("Total(1);\nTotal(2);\n", File.ReadAllText(Path.Combine(live.Root, "src/a.cs")));
        Assert.Contains("--- src/a.cs\nlines 1-2 now:\n1\tSum(1, 0);\n2\tSum(2, 0);", done.Content);
    }

    [Fact]
    public async Task Replace_in_files_takes_text_as_it_is_by_default_and_keeps_to_the_path()
    {
        live.With("src/a.cs", "price(x) * $rate;\n").With("lib/a.cs", "price(x) * $rate;\n").With("src/conf.yaml", "rate: 1\n");
        var (files, _) = Session();
        var tool = new ReplaceInFilesTool(files);

        var exact = await tool.InvokeAsync(new JsonObject { ["glob"] = "*.cs", ["path"] = "src", ["old_string"] = "price(x) * $rate", ["new_string"] = "cost(x, $rate)" }, Token);
        var broken = await tool.InvokeAsync(new JsonObject { ["glob"] = "*.yaml", ["old_string"] = "rate: 1", ["new_string"] = "rate: [1" }, Token);

        Assert.Equal("cost(x, $rate);\n", Read(files, "src/a.cs"));
        Assert.Equal("price(x) * $rate;\n", Read(files, "lib/a.cs"));
        Assert.StartsWith("changed 1 occurrences in 1 of 1 files", exact.Content);
        Assert.Contains("src/conf.yaml: 1\nYAML ERROR at line", broken.Content);
    }

    [Fact]
    public async Task Restore_undoes_an_edit_and_a_new_file_and_refuses_an_untouched_one()
    {
        live.With("a.txt", "original");
        var (files, work) = Session();
        files.Write("a.txt", "changed"u8.ToArray());
        files.Write("new.txt", "n"u8.ToArray());
        var tool = new RestoreTool(files, work);

        Assert.False((await tool.InvokeAsync(new JsonObject { ["path"] = "a.txt" }, Token)).IsError);
        Assert.False((await tool.InvokeAsync(new JsonObject { ["path"] = "new.txt" }, Token)).IsError);
        Assert.True((await tool.InvokeAsync(new JsonObject { ["path"] = "other.txt" }, Token)).IsError);

        Assert.Equal("original", Read(files, "a.txt"));
        Assert.False(files.FileExists("new.txt"));
        Assert.Empty(work.PendingChanges());
    }
}
