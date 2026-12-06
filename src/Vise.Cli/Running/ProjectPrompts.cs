using System.Security.Cryptography;
using System.Text;
using Vise.Config.Paths;
using Vise.Config.Project;
using Vise.Contracts.Events;
using Vise.Prompts;

namespace Vise.Cli.Running;

/// <summary>A mode's prompt with the project's own rules, and the brief, includes expanded; what each was built from goes to the journal.</summary>
internal sealed class ProjectPrompts(ProjectPaths project, ProjectConfig config, AgentRunner runner)
{
    private const string RulesFile = "rules.md";

    private readonly MarkdownIncludes includes = new(
        [project.Root, UserPaths.FromEnvironment().Home, .. config.Prompts.IncludeRoots.Select(r => Path.Combine(project.Root, UserPaths.FromEnvironment().Expand(r)))],
        config.Prompts.MaxDepth, config.Prompts.MaxChars);

    public string System(string mode, string core)
    {
        var files = new List<PromptFile> { new($"core:{mode}", Hash(core), Encoding.UTF8.GetByteCount(core)) };
        var rules = Path.Combine(project.ViseDir, RulesFile);
        var text = core;
        if (File.Exists(rules))
        {
            var expanded = includes.ExpandFile(rules);
            files.AddRange(expanded.Files.Select(f => new PromptFile(f.Path, f.Hash, f.Bytes)));
            text = $"{core}\n\n# Project rules\n\n{expanded.Text.Trim()}";
        }

        if (ReferenceTrees.Describe(project, config) is { Length: > 0 } trees)
        {
            text = $"{text}\n\n{trees.Trim()}";
        }

        runner.Record(new PromptFiles(DateTimeOffset.UtcNow, "system", files));
        return text;
    }

    public string Brief(FileInfo brief)
    {
        var expanded = includes.ExpandFile(brief.FullName);
        runner.Record(new PromptFiles(DateTimeOffset.UtcNow, "brief", [.. expanded.Files.Select(f => new PromptFile(f.Path, f.Hash, f.Bytes))]));
        return expanded.Text;
    }

    private static string Hash(string text) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(text)))[..16];
}
