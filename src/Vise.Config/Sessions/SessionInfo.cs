namespace Vise.Config.Sessions;

/// <summary>What a session started from and where its working copy lives.</summary>
public sealed record SessionInfo(string Zone, string Mode, string Vcs, string BaseReference, string BaseRevision, string Slot, DateTimeOffset Created);
