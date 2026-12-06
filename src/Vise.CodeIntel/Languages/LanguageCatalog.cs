namespace Vise.CodeIntel.Languages;

/// <summary>
/// The built-in language definitions, overridden by name and extended by the project's own
/// (<c>.vise/languages/*.yaml</c>). A file goes to the last definition whose file patterns match it.
/// </summary>
public sealed class LanguageCatalog
{
    private const string ResourcePrefix = "Vise.CodeIntel.Languages.";
    private readonly List<LanguageDefinition> languages;

    private LanguageCatalog(List<LanguageDefinition> languages) => this.languages = languages;

    public IReadOnlyList<LanguageDefinition> Languages => languages;

    public static LanguageCatalog BuiltIn() => Load(null);

    public static LanguageCatalog Load(string? projectLanguages)
    {
        var byName = new Dictionary<string, LanguageDefinition>(StringComparer.Ordinal);
        var order = new List<string>();
        void Put(LanguageDefinition definition)
        {
            if (!byName.ContainsKey(definition.Name))
            {
                order.Add(definition.Name);
            }

            byName[definition.Name] = definition;
        }

        // A definition loads after the one it extends, whatever the file names: a.yaml may extend b.yaml.
        void LoadAll(List<(string Source, string Yaml)> pending)
        {
            while (pending.Count > 0)
            {
                var ready = pending.FindIndex(p => Extends(p.Yaml) is not { } parent || byName.ContainsKey(parent) && !pending.Any(o => o != p && Name(o.Yaml) == parent));
                // None ready: what is left extends something missing or itself; parsing the first says which.
                var (source, yaml) = pending[ready < 0 ? 0 : ready];
                pending.RemoveAt(ready < 0 ? 0 : ready);
                Put(LanguageLoader.Parse(yaml, source, byName.GetValueOrDefault));
            }
        }

        var assembly = typeof(LanguageCatalog).Assembly;
        LoadAll([.. assembly.GetManifestResourceNames().Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal)
            .Select(resource =>
            {
                using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
                return ("built-in " + resource[ResourcePrefix.Length..], reader.ReadToEnd());
            })]);

        if (projectLanguages is not null && Directory.Exists(projectLanguages))
        {
            LoadAll([.. Directory.GetFiles(projectLanguages, "*.yaml").Order(StringComparer.Ordinal).Select(file => (file, File.ReadAllText(file)))]);
        }

        return new LanguageCatalog([.. order.Select(n => byName[n])]);
    }

    private static string? Extends(string yaml) => TopValue(yaml, "extends");

    private static string? Name(string yaml) => TopValue(yaml, "name");

    // A top-level "key: value" line, read before the whole definition is.
    private static string? TopValue(string yaml, string key)
    {
        foreach (var line in yaml.Split('\n'))
        {
            if (line.StartsWith(key + ":", StringComparison.Ordinal))
            {
                return line[(key.Length + 1)..].Trim().Trim('"', '\'', '\r').Trim();
            }
        }

        return null;
    }

    public LanguageDefinition? ForFile(string path)
    {
        for (var i = languages.Count - 1; i >= 0; i--)
        {
            if (languages[i].MatchesFile(path))
            {
                return languages[i];
            }
        }

        return null;
    }

    public LanguageDefinition? Named(string name) => languages.FirstOrDefault(l => l.Name == name);
}
