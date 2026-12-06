namespace Vise.Prompts;

/// <summary>The core prompts shipped inside the binary.</summary>
public static class PromptLibrary
{
    public static string Research => Load("research");

    public static string Implement => Load("implement");

    public static string Review => Load("review");

    /// <summary>The method a run that goes on with existing work adds to its task: try to prove that work wrong, by cases.</summary>
    public static string FindWrong => Load("findwrong");

    /// <summary>Asks for short private reasoning; added to a working mode's prompt when the project turns it on.</summary>
    public static string Terse => Load("terse");

    private static string Load(string name)
    {
        using var stream = typeof(PromptLibrary).Assembly.GetManifestResourceStream($"Vise.Prompts.{name}.md")
            ?? throw new InvalidOperationException($"prompt resource '{name}' is missing");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd().Trim();
    }
}
