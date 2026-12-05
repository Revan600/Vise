using Vise.Config.Paths;
using Vise.Prompts;

namespace Vise.Cli.Running;

/// <summary>A mode's prompt with the project's own rules, and briefs with their includes expanded.</summary>
internal static class ProjectPrompts
{
    private const string RulesFile = "rules.md";

    public static string System(string core, ProjectPaths project)
    {
        var rules = Path.Combine(project.ViseDir, RulesFile);
        return File.Exists(rules) ? $"{core}\n\n# Project rules\n\n{MarkdownIncludes.ExpandFile(rules).Trim()}" : core;
    }

    public static string Brief(FileInfo brief) => MarkdownIncludes.ExpandFile(brief.FullName);
}
