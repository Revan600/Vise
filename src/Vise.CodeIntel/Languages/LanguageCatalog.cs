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

        var assembly = typeof(LanguageCatalog).Assembly;
        foreach (var resource in assembly.GetManifestResourceNames().Where(n => n.StartsWith(ResourcePrefix, StringComparison.Ordinal)).Order(StringComparer.Ordinal))
        {
            using var reader = new StreamReader(assembly.GetManifestResourceStream(resource)!);
            Put(LanguageLoader.Parse(reader.ReadToEnd(), "built-in " + resource[ResourcePrefix.Length..], byName.GetValueOrDefault));
        }

        if (projectLanguages is not null && Directory.Exists(projectLanguages))
        {
            foreach (var file in Directory.GetFiles(projectLanguages, "*.yaml").Order(StringComparer.Ordinal))
            {
                Put(LanguageLoader.Parse(File.ReadAllText(file), file, byName.GetValueOrDefault));
            }
        }

        return new LanguageCatalog([.. order.Select(n => byName[n])]);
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
