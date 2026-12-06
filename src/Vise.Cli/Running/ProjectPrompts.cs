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
    public const string ReviewFile = "review.md";

    private readonly MarkdownIncludes includes = new(
        [project.Root, UserPaths.FromEnvironment().Home, .. config.Prompts.IncludeRoots.Select(r => Path.Combine(project.Root, UserPaths.FromEnvironment().Expand(r)))],
        config.Prompts.MaxDepth, config.Prompts.MaxChars);

    /// <summary>The reviewer's prompt: the core, the project's rules, and the project's part for reviewers (<c>.vise/review.md</c>).</summary>
    public string Review() => System("review", PromptLibrary.Review, (ReviewFile, "# The project's part"));

    public string System(string mode, string core) => System(mode, core, null);

    private string System(string mode, string core, (string File, string Heading)? part)
    {
        var files = new List<PromptFile> { new($"core:{mode}", Hash(core), Encoding.UTF8.GetByteCount(core)) };
        var text = core;
        if (config.Prompts.Terse && mode is "implement" or "research")
        {
            var terse = PromptLibrary.Terse;
            files.Add(new PromptFile("core:terse", Hash(terse), Encoding.UTF8.GetByteCount(terse)));
            text = $"{text}\n\n{terse}";
        }
        foreach (var (file, heading) in (IEnumerable<(string, string)>)[(RulesFile, "# Project rules"), .. part is { } p ? [p] : Array.Empty<(string, string)>()])
        {
            var path = Path.Combine(project.ViseDir, file);
            if (File.Exists(path))
            {
                var expanded = includes.ExpandFile(path);
                files.AddRange(expanded.Files.Select(f => new PromptFile(f.Path, f.Hash, f.Bytes)));
                text = $"{text}\n\n{heading}\n\n{expanded.Text.Trim()}";
            }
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
