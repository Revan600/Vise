using System.Xml.Linq;

namespace Vise.Architecture.Tests;

public class ProjectReferenceRules
{
    // What each project may reference among the Vise projects. Every project of src is here: a new one says its place.
    private static readonly Dictionary<string, string[]> Allowed = new()
    {
        ["Vise.Contracts"] = [],
        ["Vise.CodeIntel"] = [],
        ["Vise.Abstractions"] = ["Vise.Contracts"],
        ["Vise.Core"] = ["Vise.Abstractions"],
        ["Vise.Config"] = ["Vise.Abstractions"],
        ["Vise.Events"] = ["Vise.Abstractions"],
        ["Vise.Vcs"] = ["Vise.Abstractions"],
        ["Vise.Workspace"] = ["Vise.Abstractions"],
        ["Vise.Prompts"] = ["Vise.CodeIntel"],
        ["Vise.Review"] = ["Vise.Abstractions", "Vise.CodeIntel"],
        ["Vise.Providers"] = ["Vise.Abstractions", "Vise.Config"],
        ["Vise.Env"] = ["Vise.Abstractions", "Vise.Workspace"],
        ["Vise.Snapshots"] = ["Vise.Abstractions", "Vise.Workspace"],
        ["Vise.Tools"] = ["Vise.Abstractions", "Vise.Workspace", "Vise.CodeIntel"],
        ["Vise.Testing"] = ["Vise.Abstractions", "Vise.Config", "Vise.Tools"],
        ["Vise.Cli"] =
        [
            "Vise.Abstractions", "Vise.Config", "Vise.Core", "Vise.Env", "Vise.Events", "Vise.Prompts", "Vise.Providers", "Vise.Review",
            "Vise.Snapshots", "Vise.Testing", "Vise.Tools", "Vise.Vcs", "Vise.Workspace",
        ],
    };

    [Fact]
    public void EveryProjectHasItsPlace()
    {
        Assert.Equal(Allowed.Keys.Order(StringComparer.Ordinal), SourceProjects().Select(p => p.Name).Order(StringComparer.Ordinal));
    }

    // The command line library belongs to the composition root only.
    private const string CommandLinePackage = "System.CommandLine";
    private const string CompositionRoot = "Vise.Cli";

    [Fact]
    public void LayersReferenceOnlyWhatTheyMay()
    {
        foreach (var project in SourceProjects())
        {
            Assert.All(project.ProjectReferences, reference => Assert.Contains(reference, Allowed[project.Name]));
        }
    }

    [Fact]
    public void OnlyTheCompositionRootUsesTheCommandLineLibrary()
    {
        var users = SourceProjects().Where(p => p.Packages.Contains(CommandLinePackage)).Select(p => p.Name);
        Assert.All(users, name => Assert.Equal(CompositionRoot, name));
    }

    [Fact]
    public void NoSourceProjectReferencesTheCompositionRoot()
    {
        foreach (var project in SourceProjects())
        {
            Assert.DoesNotContain(CompositionRoot, project.ProjectReferences);
        }
    }

    private sealed record ProjectInfo(string Name, IReadOnlyList<string> ProjectReferences, IReadOnlySet<string> Packages);

    private static IEnumerable<ProjectInfo> SourceProjects()
    {
        var src = Path.Combine(RepositoryRoot(), "src");
        foreach (var file in Directory.GetFiles(src, "*.csproj", SearchOption.AllDirectories))
        {
            var xml = XDocument.Load(file);
            var references = xml.Descendants("ProjectReference")
                .Select(r => Path.GetFileNameWithoutExtension(((string)r.Attribute("Include")!).Replace('\\', '/')))
                .ToList();
            var packages = xml.Descendants("PackageReference")
                .Select(r => (string)r.Attribute("Include")!)
                .ToHashSet(StringComparer.Ordinal);
            yield return new ProjectInfo(Path.GetFileNameWithoutExtension(file), references, packages);
        }
    }

    private static string RepositoryRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "Vise.slnx")))
        {
            dir = dir.Parent;
        }

        return dir?.FullName ?? throw new InvalidOperationException("Vise.slnx not found above the test directory.");
    }
}
