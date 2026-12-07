using Vise.Abstractions.Vcs;
using Vise.Config;
using Vise.Config.Paths;
using Vise.Events.Runs;
using Vise.Vcs.Git;

namespace Vise.Cli.Running;

/// <summary>Finds a project's version control and keeps the untracked parts of <c>.vise</c> out of it.</summary>
internal static class ProjectSetup
{
    /// <summary>Whether a folder is the root of a git checkout (a worktree's root holds a .git file).</summary>
    public static bool IsGitCheckout(string root) => Directory.Exists(Path.Combine(root, ".git")) || File.Exists(Path.Combine(root, ".git"));

    public static IVcs DetectVcs(ProjectPaths project) =>
        IsGitCheckout(project.Root)
            ? new GitVcs(project.Root)
            : throw new ConfigException($"{project.Root} is not the root of a git repository; other systems are not supported yet");

    public static async Task<IVcs> EnsureAsync(ProjectPaths project, CancellationToken cancellationToken)
    {
        var vcs = DetectVcs(project);
        Directory.CreateDirectory(project.ViseDir);
        await vcs.IgnoreAsync(project.ViseDir, ProjectPaths.Untracked, cancellationToken);
        KnownProjects.Add(UserPaths.FromEnvironment().Home, project.Root);
        return vcs;
    }
}
