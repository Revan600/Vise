using Vise.Abstractions.Work;

namespace Vise.Snapshots.Diff;

/// <summary>The last resort: says that a file changed and how its size moved.</summary>
public sealed class BinaryDiffHandler : IDiffHandler
{
    public bool CanDiff(string path, byte[]? before, byte[]? after) => true;

    public string Diff(string path, byte[]? before, byte[]? after) =>
        $"diff --git a/{path} b/{path}\nBinary files {(before is null ? "/dev/null" : "a/" + path)} and {(after is null ? "/dev/null" : "b/" + path)} differ"
        + $" ({before?.Length ?? 0} -> {after?.Length ?? 0} bytes)\n";
}
