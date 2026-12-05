using System.Text;
using Vise.Abstractions.Work;
using Vise.Workspace;

namespace Vise.Snapshots.Diff;

public sealed class TextDiffHandler : IDiffHandler
{
    public bool CanDiff(string path, byte[]? before, byte[]? after) =>
        (before is null || !BinaryContent.Is(before)) && (after is null || !BinaryContent.Is(after));

    public string Diff(string path, byte[]? before, byte[]? after) =>
        UnifiedDiff.Format(
            before is null ? null : path,
            after is null ? null : path,
            before is null ? TextLines.Empty : TextLines.Parse(Encoding.UTF8.GetString(before)),
            after is null ? TextLines.Empty : TextLines.Parse(Encoding.UTF8.GetString(after)));
}
