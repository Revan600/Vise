namespace Vise.Env.Areas;

/// <summary>Files of a build area, wherever it lives; paths are relative with forward slashes.</summary>
public interface IAreaFiles
{
    /// <summary>The area's folder as its own machine names it.</summary>
    string Root { get; }

    bool Exists(string path);

    byte[] Read(string path);

    /// <summary>Creates or replaces the file, creating its folders.</summary>
    void Write(string path, byte[] content);

    void Delete(string path);

    bool IsReadOnly(string path);

    void SetReadOnly(string path, bool isReadOnly);
}

/// <summary>Who holds a build area.</summary>
public interface IAreaLock
{
    /// <summary>The held lock, or null while another run holds it.</summary>
    IDisposable? TryAcquire();
}
