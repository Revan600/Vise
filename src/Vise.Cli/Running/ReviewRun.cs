using System.Text.Json;
using System.Text.Json.Nodes;
using Vise.Abstractions.Vcs;
using Vise.Config;
using Vise.Config.Paths;
using Vise.Config.Project;
using Vise.Config.Sessions;
using Vise.Core.Agent;
using Vise.Events.Runs;
using Vise.Review;

namespace Vise.Cli.Running;

/// <param name="EndStatus">Stopped or stalled from outside, else null.</param>
/// <param name="Journals">The run's journals: the host's and the reviewer's.</param>
internal sealed record ReviewOutcome(ReviewGate Gate, string? EndStatus, string? EndReason, IReadOnlyList<string> Journals);

/// <summary>One blind review round: of a session's work as it is, or of the work between two revisions.</summary>
internal static class ReviewRun
{
    /// <param name="adopt">Files to take into the session's work before the review, or null.</param>
    public static async Task<ReviewOutcome> RunAsync(
        ProjectPaths project, string zone, string provider, IReadOnlyDictionary<string, byte[]?>? adopt, CancellationToken cancellationToken)
    {
        var sessionDir = project.SessionDir(zone);
        if (!SessionFile.Exists(sessionDir))
        {
            throw new ConfigException($"no session '{zone}' to review");
        }

        var info = SessionFile.Load(sessionDir);
        var vcs = await ProjectSetup.EnsureAsync(project, cancellationToken);
        var config = ProjectConfigLoader.Load(project.ViseDir);
        using var control = RunControls.Start(zone, project.Root, config, cancellationToken);
        using var host = new AgentRunner(provider, Path.Combine(sessionDir, "review"), pooled: false, control);
        var opened = SessionContext.Open(project, config, sessionDir, vcs, info.BaseRevision, host, control.Token);
        if (adopt is not null)
        {
            opened.Session.Adopt(adopt);
        }

        var gate = Reviews.Create(config, zone, sessionDir, provider, opened.Tools, opened.Session, new ProjectPrompts(project, config, host), info.Briefs,
            control, rounds: 1)!;
        try
        {
            await gate.CheckAsync("", control.Token);
        }
        catch (OperationCanceledException) when (control.EndStatus is not null || cancellationToken.IsCancellationRequested)
        {
            // The outcome says it ended from outside: a stop, a stall or Ctrl+C.
        }

        // The host's journal (index, warnings) ends as the review does, so no reader takes it for a run still going.
        var interrupted = control.EndStatus is null && cancellationToken.IsCancellationRequested;
        var endStatus = control.EndStatus ?? (interrupted ? RunControl.Stopped : null);
        var status = endStatus ?? gate.State switch { ReviewState.Green => "ok", ReviewState.Open => "open", _ => "unreviewed" };
        await host.CloseAsync(status, new AgentResult(AgentStatus.Ok, string.Join('\n', gate.Lines), 0, new(0, 0, 0, 0, 0), gate.CostUsd), CancellationToken.None);
        return new ReviewOutcome(gate, endStatus, control.EndReason ?? (interrupted ? RunControls.InterruptedReason : null), [.. control.JournalFiles]);
    }

    /// <summary>
    /// A blind review of the work between two revisions (a branch someone pushed), in a workspace of its own: a clone at
    /// the base with the project's current <c>.vise</c> (whatever the base held), the work taken into a session there.
    /// </summary>
    public static async Task<ReviewOutcome> OfRevisionsAsync(
        ProjectPaths project, IVcs vcs, string workspace, string zone, string baseReference, string workReference, string provider,
        CancellationToken cancellationToken)
    {
        // Names of the project's branches are not the clone's: revisions are resolved where they were written.
        var baseRevision = await vcs.ResolveAsync(baseReference, cancellationToken);
        var workRevision = await vcs.ResolveAsync(workReference, cancellationToken);
        if (baseRevision.Length == 0 || workRevision.Length == 0)
        {
            throw new ConfigException($"no revision {(baseRevision.Length == 0 ? baseReference : workReference)}");
        }

        DeleteTree(workspace);
        Directory.CreateDirectory(Path.GetDirectoryName(workspace)!);
        await vcs.CloneAsync(baseRevision, workspace, cancellationToken);
        var clone = new ProjectPaths(workspace);
        CopyConfig(project, clone);

        var cloneVcs = await ProjectSetup.EnsureAsync(clone, cancellationToken);
        SessionFile.Save(clone.SessionDir(zone), new SessionInfo(zone, "review", cloneVcs.Name, clone.Root, baseReference, baseRevision, DateTimeOffset.UtcNow));
        var changes = await vcs.ChangesAsync(baseRevision, workRevision, cancellationToken);
        return await RunAsync(clone, zone, provider, changes, cancellationToken);
    }

    // The project's .vise as it is now (tools, environments, prompts), without its caches and sessions.
    private static void CopyConfig(ProjectPaths project, ProjectPaths clone)
    {
        foreach (var file in Directory.EnumerateFiles(project.ViseDir, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(project.ViseDir, file).Replace('\\', '/');
            if (relative.StartsWith("cache/", StringComparison.Ordinal) || relative.StartsWith("sessions/", StringComparison.Ordinal))
            {
                continue;
            }

            var target = Path.Combine(clone.ViseDir, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target, overwrite: true);
        }

        AnchorFolders(project, Path.Combine(clone.ViseDir, ProjectConfigLoader.FileName));
        AnchorFolders(project, Path.Combine(clone.ViseDir, ProjectConfigLoader.LocalFileName));
    }

    // Folders the config names relative to the project root (reference trees, include roots) are the project's, not the clone's.
    private static void AnchorFolders(ProjectPaths project, string configPath)
    {
        if (!File.Exists(configPath))
        {
            return;
        }

        var config = JsonNode.Parse(File.ReadAllText(configPath), documentOptions: new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true,
        })!.AsObject();
        // As the project reads them: ~ is the user's home, a relative folder is the project's.
        var user = UserPaths.FromEnvironment();
        string Anchored(string folder) => Path.GetFullPath(Path.Combine(project.Root, user.Expand(folder)));
        foreach (var (key, value) in config)
        {
            if (key.Equals("trees", StringComparison.OrdinalIgnoreCase) && value is JsonObject trees)
            {
                foreach (var name in trees.Select(t => t.Key).ToList())
                {
                    trees[name] = Anchored(trees[name]!.GetValue<string>());
                }
            }
            else if (key.Equals("prompts", StringComparison.OrdinalIgnoreCase) && value is JsonObject prompts
                && prompts.FirstOrDefault(p => p.Key.Equals("includeRoots", StringComparison.OrdinalIgnoreCase)) is { Value: JsonArray roots } entry)
            {
                prompts[entry.Key] = new JsonArray([.. roots.Select(r => (JsonNode)Anchored(r!.GetValue<string>()))]);
            }
        }

        File.WriteAllText(configPath, config.ToJsonString());
    }

    // Git marks its object files read-only; a workspace of an earlier review goes whole.
    private static void DeleteTree(string path)
    {
        if (!Directory.Exists(path))
        {
            return;
        }

        // Files reached through a link are not the clone's: their attributes stay, and the delete removes only the link.
        foreach (var file in Workspace.DirectoryWalker.Files(path, []))
        {
            File.SetAttributes(file, FileAttributes.Normal);
        }

        Directory.Delete(path, recursive: true);
    }
}
