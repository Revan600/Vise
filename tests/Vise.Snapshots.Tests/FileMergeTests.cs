using System.Text;
using Vise.Snapshots.Merge;

namespace Vise.Snapshots.Tests;

public class FileMergeTests
{
    private static byte[]? B(string? text) => text is null ? null : Encoding.UTF8.GetBytes(text);

    private static string? T(byte[]? bytes) => bytes is null ? null : Encoding.UTF8.GetString(bytes);

    [Fact]
    public void Changes_to_different_lines_merge()
    {
        var result = FileMerge.Merge(B("a\nb\nc\nd\ne\n"), B("A\nb\nc\nd\ne\n"), B("a\nb\nc\nd\nE\n"));

        Assert.False(result.Conflict);
        Assert.Equal("A\nb\nc\nd\nE\n", T(result.Content));
    }

    [Fact]
    public void Only_the_workspace_changed_it_takes_the_workspace_version() =>
        Assert.Equal("new", T(FileMerge.Merge(B("old"), B("old"), B("new")).Content));

    [Fact]
    public void The_same_line_changed_differently_conflicts() =>
        Assert.True(FileMerge.Merge(B("a\n"), B("ours\n"), B("theirs\n")).Conflict);

    [Fact]
    public void A_deletion_against_an_edit_conflicts() =>
        Assert.True(FileMerge.Merge(B("a\n"), null, B("edited\n")).Conflict);

    [Fact]
    public void Both_created_the_same_file_differently_conflicts() =>
        Assert.True(FileMerge.Merge(null, B("ours\n"), B("theirs\n")).Conflict);
}
