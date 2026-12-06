using System.Globalization;
using System.Formats.Tar;
using System.Text;
using Vise.Abstractions.Vcs;

namespace Vise.Vcs.Git;

public sealed class GitVcs(string repository) : IVcs
{
    private const string DefaultMode = "100644";
    private const string NoRevision = "0000000000000000000000000000000000000000";

    private readonly GitProcess git = new(repository);

    public string Name => "git";

    public async Task<string> ResolveAsync(string reference, CancellationToken cancellationToken) =>
        (await git.RunAsync(["rev-parse", "--verify", "--quiet", Revision(reference) + "^{commit}"], cancellationToken)).Trim();

    public async Task<IReadOnlyList<string>> LocalChangesAsync(CancellationToken cancellationToken)
    {
        var status = await git.RunAsync(["status", "--porcelain=v1", "--untracked-files=no"], cancellationToken);
        return [.. status.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(line => line[3..].Trim())];
    }

    public async Task MaterializeAsync(string revision, string directory, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(directory);
        using var archive = new MemoryStream();
        await git.RunAsync(["archive", "--format=tar", Revision(revision)], archive, cancellationToken);
        archive.Position = 0;
        await TarFile.ExtractToDirectoryAsync(archive, directory, overwriteFiles: false, cancellationToken);
    }

    // Objects are shared with the repository, not copied; the clone stays detached at the revision.
    public async Task CloneAsync(string revision, string directory, CancellationToken cancellationToken)
    {
        var commit = await ResolveAsync(revision, cancellationToken);
        if (commit.Length == 0)
        {
            throw new VcsException($"no revision {revision}");
        }

        await git.RunAsync(["clone", "--quiet", "--shared", "--no-checkout", repository, directory], cancellationToken);
        await new GitProcess(directory).RunAsync(["checkout", "--quiet", "--detach", commit], cancellationToken);
    }

    public async Task<IReadOnlyDictionary<string, byte[]?>> ChangesAsync(string source, string target, CancellationToken cancellationToken)
    {
        var listing = await git.RunAsync(["diff", "--name-status", "--no-renames", "-z", Revision(source), Revision(target)], cancellationToken);
        var parts = listing.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var changes = new Dictionary<string, byte[]?>(StringComparer.Ordinal);
        for (var i = 0; i + 1 < parts.Length; i += 2)
        {
            if (parts[i] == "D")
            {
                changes[parts[i + 1]] = null;
                continue;
            }

            using var content = new MemoryStream();
            await git.RunAsync(["show", $"{target}:{parts[i + 1]}"], content, cancellationToken);
            changes[parts[i + 1]] = content.ToArray();
        }

        return changes;
    }

    // Builds the commits in a private index, so the user's working tree and index stay untouched.
    public async Task<string> PublishBranchAsync(string baseRevision, string branch, IReadOnlyList<PublishedCommit> commits, CancellationToken cancellationToken)
    {
        var index = Path.Combine(Path.GetTempPath(), $"vise-index-{Guid.NewGuid():N}");
        var environment = new Dictionary<string, string> { ["GIT_INDEX_FILE"] = index };
        try
        {
            await git.RunAsync(["read-tree", Revision(baseRevision)], cancellationToken, environment: environment);
            var head = baseRevision;
            foreach (var commit in commits)
            {
                foreach (var (path, content) in commit.Changes)
                {
                    await StageAsync(path, content, environment, cancellationToken);
                }

                var tree = (await git.RunAsync(["write-tree"], cancellationToken, environment: environment)).Trim();
                head = (await git.RunAsync(["commit-tree", tree, "-p", head, "-m", commit.Message], cancellationToken)).Trim();
            }

            await git.RunAsync(["update-ref", "refs/heads/" + branch, head, NoRevision], cancellationToken);
            return head;
        }
        finally
        {
            File.Delete(index);
        }
    }

    public async Task IgnoreAsync(string directory, IReadOnlyList<string> patterns, CancellationToken cancellationToken)
    {
        var file = Path.Combine(directory, ".gitignore");
        var present = File.Exists(file) ? await File.ReadAllLinesAsync(file, cancellationToken) : [];
        var missing = patterns.Where(p => !present.Contains(p, StringComparer.Ordinal)).ToList();
        if (missing.Count > 0)
        {
            Directory.CreateDirectory(directory);
            await File.AppendAllLinesAsync(file, missing, cancellationToken);
        }
    }

    public async Task<IReadOnlyList<BlameLine>> BlameAsync(string revision, string path, byte[] content, int startLine, int endLine, CancellationToken cancellationToken)
    {
        string porcelain;
        try
        {
            porcelain = await git.RunAsync(["blame", "--porcelain", "-L", $"{startLine},{endLine}", "--contents", "-", Revision(revision), "--", path], cancellationToken, content);
        }
        catch (VcsException)
        {
            // A file the revision does not have: none of its lines has a history yet.
            return [.. Enumerable.Range(startLine, Math.Max(0, endLine - startLine + 1)).Select(l => new BlameLine(l, null, "", "", ""))];
        }

        var commits = new Dictionary<string, (string Author, string Date, string Summary)>(StringComparer.Ordinal);
        var lines = new List<BlameLine>();
        string? sha = null;
        var final = 0;
        var author = "";
        var date = "";
        foreach (var line in porcelain.Split('\n'))
        {
            if (line.StartsWith('\t'))
            {
                var known = commits.GetValueOrDefault(sha!);
                lines.Add(new BlameLine(final, sha == NoRevision ? null : sha, known.Date, known.Author, known.Summary));
                continue;
            }

            var parts = line.Split(' ');
            if (parts.Length >= 3 && parts[0].Length == 40 && parts[0].All(char.IsAsciiHexDigit))
            {
                sha = parts[0];
                final = int.Parse(parts[2], CultureInfo.InvariantCulture);
            }
            else if (line.StartsWith("author ", StringComparison.Ordinal))
            {
                author = line[7..];
            }
            else if (line.StartsWith("author-time ", StringComparison.Ordinal))
            {
                date = DateTimeOffset.FromUnixTimeSeconds(long.Parse(line[12..], CultureInfo.InvariantCulture)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            }
            else if (line.StartsWith("summary ", StringComparison.Ordinal) && sha is not null)
            {
                commits[sha] = (author, date, line[8..]);
            }
        }

        return lines;
    }

    public async Task<IReadOnlyList<LogEntry>> LogAsync(
        string revision, string? path, string? messagePattern, string? changedText, int limit, CancellationToken cancellationToken)
    {
        List<string> args = ["log", $"-n{limit}", "--date=short", "--format=%H%x1f%ad%x1f%an%x1f%s"];
        if (messagePattern is { Length: > 0 })
        {
            args.AddRange(["-i", "--extended-regexp", "--grep=" + messagePattern]);
        }

        if (changedText is { Length: > 0 })
        {
            args.Add("-S" + changedText);
        }

        args.Add(Revision(revision));
        if (path is { Length: > 0 })
        {
            args.AddRange(["--", path]);
        }

        var output = await git.RunAsync(args, cancellationToken);
        return [.. output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split('\u001f')).Where(f => f.Length == 4)
            .Select(f => new LogEntry(f[0], f[1], f[2], f[3]))];
    }

    public async Task<CommitInfo> CommitAsync(string revision, CancellationToken cancellationToken)
    {
        var header = await git.RunAsync(["show", "-s", "--date=short", "--format=%H%x1f%ad%x1f%an%x1f%B", Revision(revision)], cancellationToken);
        var fields = header.Split('\u001f', 4);
        if (fields.Length < 4)
        {
            throw new VcsException($"no commit {revision}");
        }

        var statuses = (await git.RunAsync(["show", "--format=", "-M", "--name-status", Revision(revision)], cancellationToken))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        var counts = (await git.RunAsync(["show", "--format=", "-M", "--numstat", Revision(revision)], cancellationToken))
            .Split('\n', StringSplitOptions.RemoveEmptyEntries);
        // Both lists come from the same diff, file for file.
        var files = statuses.Select((l, i) => l.Replace('\t', ' ').Trim() + (counts.Length == statuses.Length ? LineCounts(counts[i]) : ""));
        return new CommitInfo(fields[0], fields[1], fields[2], fields[3].Trim(), [.. files]);
    }

    public async Task<IReadOnlyList<string>> BranchesWithAsync(string revision, CancellationToken cancellationToken)
    {
        var output = await git.RunAsync(["branch", "--all", "--contains", Revision(revision), "--format=%(refname:short)"], cancellationToken);
        return [.. output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(b => b.Trim()).Where(b => !b.EndsWith("/HEAD", StringComparison.Ordinal))];
    }

    public async Task<IReadOnlySet<string>> IgnoredAsync(IReadOnlyList<string> paths, CancellationToken cancellationToken)
    {
        if (paths.Count == 0)
        {
            return new HashSet<string>(StringComparer.Ordinal);
        }

        using var output = new MemoryStream();
        // Exit 1: none of them is ignored. --no-index: the rules decide, not whether a file is tracked.
        await git.RunAcceptingAsync(["check-ignore", "--no-index", "-z", "--stdin"], output, [0, 1], cancellationToken,
            Encoding.UTF8.GetBytes(string.Join('\0', paths) + "\0"));
        return Encoding.UTF8.GetString(output.ToArray()).Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(StringComparer.Ordinal);
    }

    // A revision an agent names is never an option: "--output=x" would make git write a file.
    private static string Revision(string revision) =>
        revision.Length > 0 && !revision.StartsWith('-') && !revision.Any(char.IsControl)
            ? revision
            : throw new VcsException($"'{revision}' is not a revision");

    // "3<tab>1<tab>path" is three lines added and one removed; a binary file has "-" for both.
    private static string LineCounts(string numstat) => numstat.Split('\t') is [var added, var removed, ..] && added != "-"
        ? $" +{added} -{removed}"
        : "";

    private async Task StageAsync(string path, byte[]? content, Dictionary<string, string> environment, CancellationToken cancellationToken)
    {
        if (content is null)
        {
            await git.RunAsync(["update-index", "--force-remove", "--", path], cancellationToken, environment: environment);
            return;
        }

        // --path applies the repository's attributes, so line endings are normalized as a normal commit would.
        var blob = (await git.RunAsync(["hash-object", "-w", "--stdin", "--path=" + path], cancellationToken, content)).Trim();
        var staged = (await git.RunAsync(["ls-files", "--stage", "--", path], cancellationToken, environment: environment)).Trim();
        var mode = staged.Length > 0 ? staged.Split(' ')[0] : DefaultMode;
        await git.RunAsync(["update-index", "--add", "--cacheinfo", $"{mode},{blob},{path}"], cancellationToken, environment: environment);
    }
}
