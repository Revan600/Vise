using Vise.Snapshots.Merge;

namespace Vise.Snapshots.Tests;

public class ThreeWayMergeTests
{
    private const string Base = "a\nb\nc\nd\ne\nf\ng\n";

    [Fact]
    public void Changes_in_different_places_both_land()
    {
        var result = ThreeWayMerge.Merge(Base, "A\nb\nc\nd\ne\nf\ng\n", "a\nb\nc\nd\ne\nf\nG\n");

        Assert.True(result.IsClean);
        Assert.Equal("A\nb\nc\nd\ne\nf\nG\n", result.Text);
    }

    [Fact]
    public void The_same_change_on_both_sides_lands_once()
    {
        var result = ThreeWayMerge.Merge(Base, "a\nB\nc\nd\ne\nf\ng\n", "a\nB\nc\nd\ne\nf\ng\n");

        Assert.True(result.IsClean);
        Assert.Equal("a\nB\nc\nd\ne\nf\ng\n", result.Text);
    }

    [Fact]
    public void Different_changes_of_one_line_conflict()
    {
        var result = ThreeWayMerge.Merge(Base, "a\nOURS\nc\nd\ne\nf\ng\n", "a\nTHEIRS\nc\nd\ne\nf\ng\n");

        var conflict = Assert.Single(result.Conflicts);
        Assert.Equal(["OURS"], conflict.Ours);
        Assert.Equal(["THEIRS"], conflict.Theirs);
        Assert.Equal(["b"], conflict.Base);
        Assert.Contains("<<<<<<< ours\nOURS\n||||||| base\nb\n=======\nTHEIRS\n>>>>>>> theirs\n", result.Text);
    }

    [Fact]
    public void A_deletion_against_an_edit_of_the_same_line_conflicts()
    {
        var result = ThreeWayMerge.Merge(Base, "a\nc\nd\ne\nf\ng\n", "a\nB\nc\nd\ne\nf\ng\n");

        Assert.False(result.IsClean);
    }

    [Fact]
    public void A_change_on_one_side_only_is_taken()
    {
        var result = ThreeWayMerge.Merge(Base, Base, "a\nb\nc\nX\nY\ne\nf\ng\n");

        Assert.True(result.IsClean);
        Assert.Equal("a\nb\nc\nX\nY\ne\nf\ng\n", result.Text);
    }

    [Fact]
    public void Different_insertions_at_the_same_place_conflict()
    {
        var result = ThreeWayMerge.Merge(Base, "a\nb\nc\nours\nd\ne\nf\ng\n", "a\nb\nc\ntheirs\nd\ne\nf\ng\n");

        Assert.False(result.IsClean);
    }
}
