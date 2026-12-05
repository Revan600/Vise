using System.CommandLine;
using Vise.Cli.Running;
using Vise.Config.Paths;

namespace Vise.Cli.Commands;

/// <summary><c>vise init</c>: creates <c>.vise</c> and keeps its cache, sessions and local settings out of version control.</summary>
internal static class InitCommand
{
    public static Command Create()
    {
        var workspace = CommonOptions.Workspace();
        var command = new Command("init", "Prepare the project's .vise folder.") { workspace };
        command.SetAction((result, cancellationToken) => CommandErrors.GuardAsync(async () =>
        {
            var project = new ProjectPaths(result.WorkspaceOrCurrent(workspace).FullName);
            var vcs = await ProjectSetup.EnsureAsync(project, cancellationToken);
            Console.WriteLine($"{project.ViseDir} ready; {string.Join(", ", ProjectPaths.Untracked)} kept out of {vcs.Name}");
            return 0;
        }));
        return command;
    }
}
