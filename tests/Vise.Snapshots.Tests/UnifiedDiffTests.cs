using Vise.Snapshots.Diff;
using Vise.TestSupport;

namespace Vise.Snapshots.Tests;

public class UnifiedDiffTests
{
    public static TheoryData<string, string> Pairs() => new()
    {
        { "a\nb\nc\n", "a\nB\nc\n" },
        { "a\nb\nc\n", "a\nb\nc\nd\n" },
        { "a\nb\nc\n", "b\nc\n" },
        { "a\nb\nc", "a\nb\nc\n" },
        { "a\nb\nc\n", "a\nb\nc" },
        { "", "new\nfile\n" },
        { string.Join('\n', Enumerable.Range(0, 40).Select(n => $"line {n}")) + "\n",
          string.Join('\n', Enumerable.Range(0, 40).Select(n => n is 3 or 30 ? $"changed {n}" : $"line {n}")) + "\n" },
        { string.Join('\n', Enumerable.Range(0, 40).Select(n => $"line {n}")) + "\n",
          string.Join('\n', Enumerable.Range(0, 40).Where(n => n % 7 != 0).Select(n => n % 5 == 0 ? $"x{n}" : $"line {n}")) + "\nend\n" },
    };

    [Theory]
    [MemberData(nameof(Pairs))]
    public void Git_applies_our_diff_and_counts_the_same_lines(string before, string after)
    {
        using var repo = new GitRepo();
        repo.Write("f.txt", before);
        repo.Commit();
        var ours = UnifiedDiff.Format(before.Length == 0 ? null : "f.txt", "f.txt", TextLines.Parse(before), TextLines.Parse(after));
        repo.Write("f.txt", after);
        var gitNumstat = repo.Git("diff", "--numstat");
        repo.Git("checkout", "--", "f.txt");
        if (before.Length == 0)
        {
            File.Delete(Path.Combine(repo.Root, "f.txt"));
            repo.Git("rm", "-q", "--cached", "f.txt");
        }

        var ourNumstat = repo.Run(ours, "apply", "--numstat", "-");
        repo.Run(ours, "apply", "-");

        Assert.Equal(after, repo.Read("f.txt"));
        if (before.Length > 0)
        {
            Assert.Equal(gitNumstat.Replace("f.txt", "").Trim(), ourNumstat.Replace("f.txt", "").Trim());
        }
    }

    [Fact]
    public void Texts_that_differ_past_the_search_limit_still_give_a_diff_git_applies_in_bounded_memory()
    {
        var before = string.Concat(Enumerable.Range(0, LineDiff.MaxEdits).Select(n => $"old {n}\n"));
        var after = string.Concat(Enumerable.Range(0, LineDiff.MaxEdits).Select(n => $"new {n}\n"));
        using var repo = new GitRepo();
        repo.Write("f.txt", before);
        repo.Commit();

        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var ours = UnifiedDiff.Format("f.txt", "f.txt", TextLines.Parse(before), TextLines.Parse(after));
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;
        repo.Run(ours, "apply", "-");

        Assert.Equal(after, repo.Read("f.txt"));
        Assert.True(allocated < 200_000_000, $"{allocated} bytes");
    }

    [Fact]
    public void A_large_new_file_is_all_insertions_without_a_search()
    {
        var text = string.Concat(Enumerable.Range(0, 20_000).Select(n => $"line {n}\n"));

        var allocated = GC.GetAllocatedBytesForCurrentThread();
        var edits = LineDiff.Compute([], TextLines.Parse(text).Lines);
        allocated = GC.GetAllocatedBytesForCurrentThread() - allocated;

        Assert.Equal([new Edit(EditKind.Insert, 0, 0, 20_000)], edits);
        Assert.True(allocated < 20_000_000, $"{allocated} bytes");
    }

    [Fact]
    public void Identical_texts_have_no_diff() =>
        Assert.Equal("", UnifiedDiff.Format("f", "f", TextLines.Parse("a\n"), TextLines.Parse("a\n")));

    [Fact]
    public void A_single_change_gives_the_expected_hunk()
    {
        var diff = UnifiedDiff.Format("f", "f", TextLines.Parse("a\nb\nc\n"), TextLines.Parse("a\nB\nc\n"));

        Assert.Equal("diff --git a/f b/f\n--- a/f\n+++ b/f\n@@ -1,3 +1,3 @@\n a\n-b\n+B\n c\n", diff);
    }
}
