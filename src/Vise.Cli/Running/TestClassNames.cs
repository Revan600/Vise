using System.Text.RegularExpressions;
using Vise.CodeIntel;
using Vise.CodeIntel.Index;

namespace Vise.Cli.Running;

/// <summary>
/// What a name given to <c>run_tests</c> stands for in the test files, where the runner takes whole classes only: a class
/// (or struct) is fine; a test of a class, or a name no test file defines, is answered with what to name instead. The
/// code index covers the work, so a class the agent has just written counts.
/// </summary>
/// <param name="testFiles">The project's test files; empty takes every file.</param>
internal sealed class TestClassNames(CodeIndex code, IReadOnlyList<Regex> testFiles)
{
    private static readonly string[] TypeKinds = ["class", "struct"];

    // How runners write a test of a class: Class.Test, Class::Test, Class#test.
    private static readonly string[] Separators = ["::", ".", "#"];

    /// <summary>Why the name is not a test class, with what to name instead; null when it is one.</summary>
    public string? Refusal(string name)
    {
        if (Defined(name, TypeKinds).Count > 0)
        {
            return null;
        }

        foreach (var separator in Separators)
        {
            var at = name.LastIndexOf(separator, StringComparison.Ordinal);
            if (at > 0 && Defined(name[..at], TypeKinds).Count > 0)
            {
                return $"{name} is a test of {name[..at]}: name {name[..at]}";
            }
        }

        // A test named alone: the class that holds it.
        return Defined(name, null).Select(a => Owner(a.Definition.Qualified)).FirstOrDefault(o => o is not null) is { } owner
            ? $"{name} is a test of {owner}: name {owner}"
            : $"no test class {name} in the test files";
    }

    private List<DefinitionAt> Defined(string name, string[]? kinds) =>
        [.. code.Find(name).Where(a => (kinds is null || kinds.Contains(a.Definition.Kind)) && (testFiles.Count == 0 || testFiles.Any(t => t.IsMatch(a.File.Path))))];

    // The class a member is defined in: the segment of its qualified name before its own.
    private static string? Owner(string qualified)
    {
        var parts = qualified.Split(Separators, StringSplitOptions.RemoveEmptyEntries);
        return parts.Length >= 2 ? parts[^2] : null;
    }
}
