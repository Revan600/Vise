using Vise.Abstractions.IO;
using System.Text.Json;

namespace Vise.Config.Sessions;

public static class SessionFile
{
    public const string Name = "session.json";

    public static void Save(string sessionDirectory, SessionInfo info)
    {
        AtomicFile.WriteText(Path.Combine(sessionDirectory, Name), JsonSerializer.Serialize(info, SessionJsonContext.Default.SessionInfo));
    }

    public static SessionInfo Load(string sessionDirectory)
    {
        var path = Path.Combine(sessionDirectory, Name);
        try
        {
            return JsonSerializer.Deserialize(AtomicFile.ReadText(path), SessionJsonContext.Default.SessionInfo)
                ?? throw new ConfigException($"{path} is empty");
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            throw new ConfigException($"no session at {sessionDirectory}");
        }
    }

    public static bool Exists(string sessionDirectory) => File.Exists(Path.Combine(sessionDirectory, Name));
}
