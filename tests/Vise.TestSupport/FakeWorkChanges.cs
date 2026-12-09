using System.Text;
using Vise.Abstractions.Work;

namespace Vise.TestSupport;

/// <summary>Work given by hand: pending files, their base content, and the conflicts a merge onto the latest base would hit.</summary>
public sealed class FakeWorkChanges : IWorkChanges
{
    public Dictionary<string, byte[]?> Pending { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, byte[]?> Base { get; } = new(StringComparer.Ordinal);

    public List<string> Conflicts { get; } = [];

    public List<string> Rebased { get; } = [];

    public string DiffText { get; set; } = "";

    public FakeWorkChanges Change(string path, string? baseText, string? newText)
    {
        Base[path] = baseText is null ? null : Encoding.UTF8.GetBytes(baseText);
        Pending[path] = newText is null ? null : Encoding.UTF8.GetBytes(newText);
        return this;
    }

    public string Diff(string? path = null) => DiffText;

    public SnapshotSummary Snapshot(string message) =>
        Pending.Count == 0 ? throw new InvalidOperationException("nothing changed since the last snapshot") : new(1, message, [.. Pending.Keys]);

    public IReadOnlyDictionary<string, byte[]?> PendingChanges() => Pending;

    public byte[]? BaseContent(string path) => Base.GetValueOrDefault(path);

    public MergedWork MergeOntoLatestBase() => new(Pending, Conflicts, Rebased);

    public bool Restore(string path) => Pending.Remove(path);

    public bool RestoreToSnapshot(string path) => Restore(path);

    public void Adopt(IReadOnlyDictionary<string, byte[]?> files)
    {
        foreach (var (path, content) in files)
        {
            Pending[path] = content;
        }
    }
}
