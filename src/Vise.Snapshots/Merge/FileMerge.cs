using System.Text;
using Vise.Workspace;

namespace Vise.Snapshots.Merge;

/// <summary>Merges one file's three versions; null content means the file does not exist in that version.</summary>
public static class FileMerge
{
    /// <param name="HasMarkers">True when <paramref name="Content"/> carries inline three-way conflict markers.</param>
    public sealed record Result(byte[]? Content, bool Conflict, bool HasMarkers = false);

    public static Result Merge(byte[]? baseContent, byte[]? ours, byte[]? theirs, string oursLabel = "ours", string theirsLabel = "theirs")
    {
        if (Same(ours, theirs) || Same(baseContent, theirs))
        {
            return new Result(ours, false);
        }

        if (Same(baseContent, ours))
        {
            return new Result(theirs, false);
        }

        // Both sides changed it, and at least one deleted it, created it, or it is not text: only a person can choose.
        if (baseContent is null || ours is null || theirs is null || BinaryContent.Is(baseContent) || BinaryContent.Is(ours) || BinaryContent.Is(theirs))
        {
            return new Result(ours, true);
        }

        // All three must read the same way, or the merged bytes would mix encodings.
        var codec = TextBytes.Of(ours);
        if (TextBytes.Of(baseContent) != codec || TextBytes.Of(theirs) != codec)
        {
            return new Result(ours, true);
        }

        var text = ThreeWayMerge.Merge(TextBytes.Decode(baseContent, codec), TextBytes.Decode(ours, codec), TextBytes.Decode(theirs, codec), oursLabel, theirsLabel);
        return new Result(TextBytes.Encode(text.Text, codec), !text.IsClean, !text.IsClean);
    }

    private static bool Same(byte[]? a, byte[]? b) => a is null ? b is null : b is not null && a.AsSpan().SequenceEqual(b);

}
