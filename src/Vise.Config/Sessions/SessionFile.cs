using System.Text.Json;

namespace Vise.Config.Sessions;

public static class SessionFile
{
    public const string Name = "session.json";

    public static void Save(string sessionDirectory, SessionInfo info)
    {
        Directory.CreateDirectory(sessionDirectory);
        File.WriteAllText(Path.Combine(sessionDirectory, Name), JsonSerializer.Serialize(info, SessionJsonContext.Default.SessionInfo));
    }

    public static SessionInfo Load(string sessionDirectory)
    {
        var path = Path.Combine(sessionDirectory, Name);
        return File.Exists(path)
            ? JsonSerializer.Deserialize(File.ReadAllText(path), SessionJsonContext.Default.SessionInfo) ?? throw new ConfigException($"{path} is empty")
            : throw new ConfigException($"no session at {sessionDirectory}");
    }

    public static bool Exists(string sessionDirectory) => File.Exists(Path.Combine(sessionDirectory, Name));
}
