using System.Buffers;
using Vise.Abstractions.Tools;

namespace Vise.Workspace;

/// <summary>Turns a path the agent gave into a workspace-relative one, refusing escapes and hidden folders.</summary>
public sealed class WorkspacePaths(IReadOnlyCollection<string> hiddenDirectories)
{
    public static readonly IReadOnlyCollection<string> DefaultHidden = [".git", ".vise", ".svn", "bin", "obj", "node_modules"];
    private static readonly SearchValues<char> InvalidSegmentChars = SearchValues.Create("<>\"|?*");

    public IReadOnlyCollection<string> Hidden { get; } = hiddenDirectories;

    public string Normalize(string? path)
    {
        var parts = new List<string>();
        foreach (var part in (path ?? "").Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".")
            {
                continue;
            }

            if (part == "..")
            {
                if (parts.Count == 0)
                {
                    throw new ToolInputException($"'{path}' is outside the workspace");
                }

                parts.RemoveAt(parts.Count - 1);
                continue;
            }

            if (part.Contains(':', StringComparison.Ordinal))
            {
                throw new ToolInputException($"'{path}' is not a workspace-relative path");
            }

            // Windows drops a trailing dot or space (".vise." is ".vise"), and control or wildcard chars name no file anyone meant.
            if (part.EndsWith('.') || part.EndsWith(' ') || part.Any(char.IsControl) || part.AsSpan().IndexOfAny(InvalidSegmentChars) >= 0)
            {
                throw new ToolInputException($"'{path}': a part of a path may not end with a dot or a space, or hold control or invalid filename characters");
            }

            parts.Add(part);
        }

        if (parts.Any(IsHidden))
        {
            throw new ToolInputException($"'{path}' is in a folder the tools do not read");
        }

        return string.Join('/', parts);
    }

    public bool IsHidden(string name) => Hidden.Contains(name, StringComparer.OrdinalIgnoreCase);
}
