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
    public async Task Write_guards_a_base_file_the_work_never_touched()
    {
        live.With("big.cs", string.Concat(Enumerable.Range(1, 100).Select(n => $"line {n}\n")));
        var (files, work) = Session();
        // As the run wires it: the base has the file when the work's base content of it exists.
        var tool = new WriteTool(files, inBase: p => work.BaseContent(p) is not null);

        var refused = await tool.InvokeAsync(new JsonObject { ["path"] = "big.cs", ["content"] = "x\n" }, Token);
        var created = await tool.InvokeAsync(new JsonObject { ["path"] = "new.cs", ["content"] = "x\n" }, Token);

        Assert.True(refused.IsError);
        Assert.False(created.IsError);
        Assert.StartsWith("line 1", Read(files, "big.cs"));
    }

    [Fact]
    public async Task Restore_goes_back_to_the_last_snapshot_by_default_and_to_the_base_when_asked()
    {
        live.With("a.txt", "original");
        var (files, work) = Session();
        var tool = new RestoreTool(files, work);
        files.Write("a.txt", "snapshotted"u8.ToArray());
        work.Snapshot("first step");
        files.Write("a.txt", "slip"u8.ToArray());

        var toSnapshot = await tool.InvokeAsync(new JsonObject { ["path"] = "a.txt" }, Token);
        var again = await tool.InvokeAsync(new JsonObject { ["path"] = "a.txt" }, Token);
        Assert.Equal("snapshotted", Read(files, "a.txt"));
        var toBase = await tool.InvokeAsync(new JsonObject { ["path"] = "a.txt", ["from"] = "base" }, Token);

        Assert.Equal("restored a.txt to its text at your last snapshot", toSnapshot.Content);
        Assert.True(again.IsError);
        Assert.False(toBase.IsError);
        Assert.Equal("original", Read(files, "a.txt"));
    }

    [Fact]
    public async Task Changes_of_thousands_of_files_and_added_lines_that_look_like_headers_are_told_right()
    {
        var many = new FakeWorkChanges
        {
            DiffText = string.Concat(Enumerable.Range(0, 3000).Select(n => $"diff --git a/f{n:0000}.txt b/f{n:0000}.txt\n--- a/f{n:0000}.txt\n+++ b/f{n:0000}.txt\n@@ -1 +1 @@\n-a\n+b\n")),
        };
        var lookalike = new FakeWorkChanges { DiffText = "diff --git a/a.md b/a.md\n--- a/a.md\n+++ b/a.md\n@@ -1,2 +1,2 @@\n---old\n+++new\n" };

        var cut = await new ChangesTool(many).InvokeAsync([], Token);
        var counted = await new ChangesTool(lookalike).InvokeAsync([], Token);

        Assert.False(cut.IsError);
        Assert.Contains("[the list of files is cut; ask for one folder with path]", cut.Content);
        Assert.StartsWith("Changed files (1):\n  a.md +1 -1\n", counted.Content);
    }

    [Fact]
    public async Task Changes_lists_files_with_line_counts_before_the_diff_and_takes_a_folder()
    {
        live.With("src/a.txt", "one\ntwo\n").With("docs/b.txt", "x\n");
        var (files, work) = Session();
        files.Write("src/a.txt", "one\nTWO\nthree\n"u8.ToArray());
        files.Write("docs/b.txt", "y\n"u8.ToArray());

        var all = await new ChangesTool(work).InvokeAsync([], Token);
        var folder = await new ChangesTool(work).InvokeAsync(new JsonObject { ["path"] = "./src/" }, Token);

        Assert.StartsWith("Changed files (2):\n  docs/b.txt +1 -1\n  src/a.txt +2 -1\n\ndiff --git", all.Content);
        Assert.StartsWith("Changed files (1):\n  src/a.txt +2 -1\n", folder.Content);
    }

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
    public async Task Replace_in_files_needs_new_string_matches_crlf_files_and_shows_a_whole_multiline_change()
    {
        live.With("a.cs", "one\r\ntwo\r\nthree\r\n").With("sub/a.cs", "one\r\ntwo\r\n");
        var (files, _) = Session();
        var tool = new ReplaceInFilesTool(files);

        var missing = await tool.InvokeAsync(new JsonObject { ["glob"] = "./*.cs", ["old_string"] = "one" }, Token);
        var done = await tool.InvokeAsync(new JsonObject { ["glob"] = "./*.cs", ["old_string"] = "one\ntwo", ["new_string"] = "1\n2\n2.5" }, Token);

        Assert.True(missing.IsError);
        Assert.Equal("1\r\n2\r\n2.5\r\nthree\r\n", Read(files, "a.cs"));
        Assert.Equal("one\r\ntwo\r\n", Read(files, "sub/a.cs"));
        Assert.Contains("lines 1-4 now:\n1\t1\n2\t2\n3\t2.5\n4\tthree", done.Content);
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
