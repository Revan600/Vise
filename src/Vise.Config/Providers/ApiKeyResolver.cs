using Vise.Config.Paths;

namespace Vise.Config.Providers;

/// <summary>Finds a provider's key: its environment variable, its key file, or <c>keys/&lt;name&gt;</c> in the user's Vise home.</summary>
public sealed class ApiKeyResolver(UserPaths paths, Func<string, string?> environment)
{
    public string Resolve(ProviderSettings provider)
    {
        if (provider.KeyEnv is { Length: > 0 } variable && environment(variable) is { Length: > 0 } fromEnv)
        {
            return fromEnv.Trim();
        }

        var file = provider.KeyFile is { Length: > 0 } configured
            ? paths.Expand(configured)
            : Path.Combine(paths.Home, "keys", provider.Name);
        if (File.Exists(file) && File.ReadAllText(file).Trim() is { Length: > 0 } fromFile)
        {
            return fromFile;
        }

        throw new ConfigException($"no key for provider '{provider.Name}': set {provider.KeyEnv ?? "keyEnv"} or put it in {file}");
    }
}
