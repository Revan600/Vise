namespace Vise.Workspace;

public sealed record TrackedFile(string Hash, long Size, DateTime ModifiedUtc);
