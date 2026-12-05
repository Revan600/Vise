namespace Vise.Prompts;

/// <summary>The core prompts shipped inside the binary.</summary>
public static class PromptLibrary
{
    public static string Research => Load("research");

    public static string Implement => Load("implement");

    private static string Load(string name)
    {
        using var stream = typeof(PromptLibrary).Assembly.GetManifestResourceStream($"Vise.Prompts.{name}.md")
            ?? throw new InvalidOperationException($"prompt resource '{name}' is missing");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Trim();
    }
}
