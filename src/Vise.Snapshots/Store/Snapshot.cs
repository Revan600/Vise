namespace Vise.Snapshots.Store;

/// <summary>
/// A step of the work: every path that differs from the base at that moment, with its content hash, or null for a
/// deleted file. Snapshot 0 is the base itself and has no changes.
/// </summary>
public sealed record Snapshot(int Id, int? Parent, string Message, DateTimeOffset Time, SortedDictionary<string, string?> Changes, int BaseEpoch = 0);
