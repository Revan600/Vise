namespace Vise.Snapshots.Store;

/// <summary>A state of the working copy: path to content hash. Snapshot 0 is the base.</summary>
public sealed record Snapshot(int Id, int? Parent, string Message, DateTimeOffset Time, SortedDictionary<string, string> Files);
