using System.Text.Json;

namespace Vise.Config.Providers;

/// <summary>The providers of <c>~/.vise/providers.json</c>.</summary>
public sealed class ProviderCatalog(IReadOnlyList<ProviderSettings> providers, PoolSettings? pool = null)
{
    public IReadOnlyList<ProviderSettings> Providers { get; } = providers;

    public PoolSettings Pool { get; } = pool ?? new PoolSettings();

    public static ProviderCatalog Load(string path)
    {
        if (!File.Exists(path))
        {
            throw new ConfigException($"no providers file at {path}");
        }

        try
        {
            var file = JsonSerializer.Deserialize(File.ReadAllText(path), ConfigJsonContext.Default.ProvidersFile)
                ?? throw new ConfigException($"{path} is empty");
            return new ProviderCatalog(file.Providers, file.Pool);
        }
        catch (JsonException e)
        {
            throw new ConfigException($"{path}: {e.Message}");
        }
    }

    public ProviderSettings Get(string name) =>
        Providers.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
        ?? throw new ConfigException($"no provider '{name}'; known: {string.Join(", ", Providers.Select(p => p.Name))}");
}
