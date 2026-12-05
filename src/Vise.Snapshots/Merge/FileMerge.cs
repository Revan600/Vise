using System.Text;
using Vise.Workspace;

namespace Vise.Snapshots.Merge;

/// <summary>Merges one file's three versions; null content means the file does not exist in that version.</summary>
public static class FileMerge
{
    public sealed record Result(byte[]? Content, bool Conflict);

    public static Result Merge(byte[]? baseContent, byte[]? ours, byte[]? theirs)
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

        var text = ThreeWayMerge.Merge(Decode(baseContent), Decode(ours), Decode(theirs));
        return new Result(Encoding.UTF8.GetBytes(text.Text), !text.IsClean);
    }

    private static bool Same(byte[]? a, byte[]? b) => a is null ? b is null : b is not null && a.AsSpan().SequenceEqual(b);

    private static string Decode(byte[] content) => new UTF8Encoding(false).GetString(content);
}
