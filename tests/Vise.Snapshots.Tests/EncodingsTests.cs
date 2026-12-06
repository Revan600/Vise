using System.Text;
using Vise.Snapshots.Diff;
using Vise.Snapshots.Merge;
using Vise.Workspace;

namespace Vise.Snapshots.Tests;

/// <summary>Merges and diffs keep a file's encoding: no byte of a GB18030 or UTF-16 file is lost on the way.</summary>
public sealed class EncodingsTests
{
    private static readonly Encoding Gb18030 = CodePagesEncodingProvider.Instance.GetEncoding("gb18030")!;

    [Fact]
    public void A_merge_of_a_gb18030_file_keeps_its_bytes()
    {
        var result = FileMerge.Merge(
            Gb18030.GetBytes("// 怪物\nhp = 1\nx\ny\nz\nmp = 1\n"),
            Gb18030.GetBytes("// 怪物\nhp = 2\nx\ny\nz\nmp = 1\n"),
            Gb18030.GetBytes("// 怪物\nhp = 1\nx\ny\nz\nmp = 3\n"));

        Assert.False(result.Conflict);
        Assert.Equal("// 怪物\nhp = 2\nx\ny\nz\nmp = 3\n", Gb18030.GetString(result.Content!));
    }

    [Fact]
    public void A_merge_of_a_utf16_file_keeps_its_mark_and_encoding()
    {
        static byte[] Utf16(string text) => [0xFF, 0xFE, .. Encoding.Unicode.GetBytes(text)];

        var result = FileMerge.Merge(Utf16("a\nb\nc\nd\n"), Utf16("A\nb\nc\nd\n"), Utf16("a\nb\nc\nD\n"));

        Assert.False(result.Conflict);
        Assert.Equal(Utf16("A\nb\nc\nD\n"), result.Content);
    }

    [Fact]
    public void Versions_in_different_encodings_are_left_to_a_person()
    {
        var result = FileMerge.Merge(Encoding.UTF8.GetBytes("a\nb\n"), Encoding.UTF8.GetBytes("A\nb\n"), [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("a\nB\n")]);

        Assert.True(result.Conflict);
    }

    [Theory]
    [InlineData(new byte[] { 0xFF, 0xFE, (byte)'a', 0, (byte)'\n', 0 }, false)]
    [InlineData(new byte[] { 0xFE, 0xFF, 0, (byte)'a' }, false)]
    [InlineData(new byte[] { 0xFF, 0xFE, 0, 0, (byte)'a', 0, 0, 0 }, true)]
    [InlineData(new byte[] { (byte)'a', 0, (byte)'b' }, true)]
    public void Utf16_with_its_mark_is_text_and_other_nul_bytes_are_binary(byte[] content, bool binary) =>
        Assert.Equal(binary, BinaryContent.Is(content));

    [Fact]
    public void A_diff_of_a_utf16_file_shows_its_text()
    {
        var diff = new TextDiffHandler().Diff("a.txt", [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("old\n")], [0xFF, 0xFE, .. Encoding.Unicode.GetBytes("new\n")]);

        Assert.Contains("-old", diff);
        Assert.Contains("+new", diff);
    }
}
