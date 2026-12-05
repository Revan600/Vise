namespace Vise.Config.Sessions;

/// <summary>What a session started from: the live workspace and the revision it stood on.</summary>
public sealed record SessionInfo(string Zone, string Mode, string Vcs, string Workspace, string BaseReference, string BaseRevision, DateTimeOffset Created);
