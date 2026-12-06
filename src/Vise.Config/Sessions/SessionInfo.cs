namespace Vise.Config.Sessions;

/// <summary>What a session started from: the live workspace and the revision it stood on.</summary>
public sealed record SessionInfo(string Zone, string Mode, string Vcs, string Workspace, string BaseReference, string BaseRevision, DateTimeOffset Created)
{
    /// <summary>Briefs of the session that live in the workspace, relative: a blind reviewer must not see them.</summary>
    public List<string> Briefs { get; set; } = [];
}
