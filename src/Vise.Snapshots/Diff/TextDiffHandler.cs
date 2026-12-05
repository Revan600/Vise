using System.Text;
using Vise.Abstractions.Work;

namespace Vise.Snapshots.Diff;

public sealed class TextDiffHandler : IDiffHandler
{
    public bool CanDiff(string path, byte[]? before, byte[]? after) => !IsBinary(before) && !IsBinary(after);

    public string Diff(string path, byte[]? before, byte[]? after) =>
        UnifiedDiff.Format(
            before is null ? null : path,
            after is null ? null : path,
            before is null ? TextLines.Empty : TextLines.Parse(Encoding.UTF8.GetString(before)),
            after is null ? TextLines.Empty : TextLines.Parse(Encoding.UTF8.GetString(after)));

    private const int SniffBytes = 8192;

    private static bool IsBinary(byte[]? content) =>
        content is not null && content.AsSpan(0, Math.Min(content.Length, SniffBytes)).Contains((byte)0);
}
