using System.Text.Json;
using Vise.Config.Json;
using Vise.Config.Paths;

namespace Vise.Config.Providers;

/// <summary>Updates <c>~/.vise/providers.json</c> and <c>~/.vise/keys/&lt;name&gt;</c> without disturbing other entries.</summary>
public static class ProviderCatalogWriter
{
    public static readonly IReadOnlySet<string> ValidEfforts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        "off", "low", "medium", "high", "max",
    };

    /// <summary>Adds or updates a provider by case-insensitive name, preserving all other providers and pool settings.</summary>
    public static ProviderCatalog Upsert(string providersPath, ProviderSettings provider)
    {
        ValidateEntry(provider);
        var file = LoadOrEmpty(providersPath);
        var index = file.Providers.FindIndex(p => string.Equals(p.Name, provider.Name, StringComparison.OrdinalIgnoreCase));
        if (index >= 0)
        {
            file.Providers[index] = provider;
        }
        else
        {
            file.Providers.Add(provider);
        }

        Save(providersPath, file);
        return new ProviderCatalog(file.Providers, file.Pool);
    }

    /// <summary>Removes a provider by case-insensitive name; returns true when an entry was removed.</summary>
    public static bool Remove(string providersPath, string name)
    {
        if (!File.Exists(providersPath))
        {
            return false;
        }

        var file = LoadOrEmpty(providersPath);
        var removed = file.Providers.RemoveAll(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase)) > 0;
        if (removed)
        {
            Save(providersPath, file);
        }

        return removed;
    }

    /// <summary>Stores a provider's API key under <c>~/.vise/keys/&lt;name&gt;</c> with owner-only permissions on Unix.</summary>
    public static string WriteKey(UserPaths paths, string providerName, string key)
    {
        if (!ProjectPaths.FolderName(providerName))
        {
            throw new ConfigException($"provider name '{providerName}': use letters, digits, '.', '-' and '_', starting with a letter or digit");
        }

        var trimmed = key.Trim();
        if (trimmed.Length == 0)
        {
            throw new ConfigException($"empty key for provider '{providerName}'");
        }

        var keyPath = Path.Combine(paths.Home, "keys", providerName);
        JsonFiles.WriteAtomic(keyPath, trimmed + "\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(keyPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        return keyPath;
    }

    internal static void ValidateEntry(ProviderSettings provider)
    {
        if (string.IsNullOrWhiteSpace(provider.Name) || !ProjectPaths.FolderName(provider.Name))
        {
            throw new ConfigException($"provider name '{provider.Name}': use letters, digits, '.', '-' and '_', starting with a letter or digit");
        }

        if (string.IsNullOrWhiteSpace(provider.Url) || !Uri.TryCreate(provider.Url, UriKind.Absolute, out var uri)
            || uri.Scheme is not ("http" or "https"))
        {
            throw new ConfigException($"provider '{provider.Name}': url '{provider.Url}' must be an http or https URL");
        }

        if (string.IsNullOrWhiteSpace(provider.Model))
        {
            throw new ConfigException($"provider '{provider.Name}': model is required");
        }

        if (provider.Effort is { } effort && !ValidEfforts.Contains(effort))
        {
            throw new ConfigException($"provider '{provider.Name}': unknown effort '{provider.Effort}'; known: off, low, medium, high, max");
        }

        if (provider.MaxTokens <= 0)
        {
            throw new ConfigException($"provider '{provider.Name}': maxTokens must be positive");
        }
    }

    private static ProvidersFile LoadOrEmpty(string providersPath)
    {
        if (!File.Exists(providersPath))
        {
            return new ProvidersFile([]);
        }

        try
        {
            return JsonSerializer.Deserialize(File.ReadAllText(providersPath, JsonFiles.Utf8NoBom), ConfigJsonContext.Default.ProvidersFile)
                ?? new ProvidersFile([]);
        }
        catch (JsonException e)
        {
            throw new ConfigException($"{providersPath}: {e.Message}");
        }
    }

    private static void Save(string providersPath, ProvidersFile file)
    {
        var json = JsonSerializer.Serialize(file, StrictConfigJsonContext.Default.ProvidersFile) + "\n";
        JsonFiles.WriteAtomic(providersPath, json);
    }
}
