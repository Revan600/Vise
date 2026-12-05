namespace Vise.Abstractions.Work;

/// <summary>Shows how one file changed; picked by path, so a project can plug in its own for its file types.</summary>
public interface IDiffHandler
{
    bool CanDiff(string path, byte[]? before, byte[]? after);

    /// <param name="before">Null for a new file.</param>
    /// <param name="after">Null for a deleted file.</param>
    string Diff(string path, byte[]? before, byte[]? after);
}
