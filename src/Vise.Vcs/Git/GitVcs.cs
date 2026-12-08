using System.Globalization;
using System.Formats.Tar;
using System.Text;
using Vise.Abstractions.IO;
using Vise.Abstractions.Vcs;

namespace Vise.Vcs.Git;

public sealed class GitVcs(string repository) : IVcs
{
    private const string DefaultMode = "100644";
    private const string NoRevision = "0000000000000000000000000000000000000000";
    private const string SubmoduleMode = "160000";

    private readonly GitProcess git = new(repository);

    public string Name => "git";

    public async Task<string> ResolveAsync(string reference, CancellationToken cancellationToken) =>
        (await git.RunAsync(["rev-parse", "--verify", "--quiet", Revision(reference) + "^{commit}"], cancellationToken)).Trim();

    public async Task<IReadOnlyList<string>> LocalChangesAsync(CancellationToken cancellationToken)
    {
        // With -z a path comes as it is (no quotes, no escapes) and a rename names both of its paths.
        var status = await git.RunAsync(["status", "--porcelain=v1", "-z", "--untracked-files=no"], cancellationToken);
        var entries = status.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var paths = new List<string>();
        for (var i = 0; i < entries.Length; i++)
        {
            var entry = entries[i];
            if (entry.Length < 4)
            {
                continue;
            }

            paths.Add(entry[3..]);
            if ((entry[0] is 'R' or 'C' || entry[1] is 'R' or 'C') && i + 1 < entries.Length)
            {
                paths.Add(entries[++i]);
            }
        }

        return paths;
    }

    public async Task MaterializeAsync(string revision, string directory, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(directory);
        // On disk, not in memory: a repository's archive can pass what one memory buffer holds.
        var tar = Path.Combine(Path.GetTempPath(), $"vise-archive-{Guid.NewGuid():N}.tar");
        try
        {
            await using (var archive = new FileStream(tar, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1 << 16, FileOptions.Asynchronous))
            {
                await git.RunAsync(["archive", "--format=tar", Revision(revision)], archive, cancellationToken);
            }

            await using var read = new FileStream(tar, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16, FileOptions.Asynchronous | FileOptions.SequentialScan);
            await TarFile.ExtractToDirectoryAsync(read, directory, overwriteFiles: false, cancellationToken);
        }
        finally
        {
            File.Delete(tar);
        }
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
        var changes = new Dictionary<string, byte[]?>(StringComparer.Ordinal);
        var wanted = new List<(string Path, string Blob)>();
        foreach (var (path, blob) in await DiffAsync(source, target, cancellationToken))
        {
            if (blob is null)
            {
                changes[path] = null;
            }
            else
            {
                wanted.Add((path, blob));
            }
        }

        if (wanted.Count == 0)
        {
            return changes;
        }

        // The blobs come in one cat-file run.
        var contents = await ContentsAsync([.. wanted.Select(w => w.Blob)], cancellationToken);
        for (var i = 0; i < wanted.Count; i++)
        {
            changes[wanted[i].Path] = contents[i] ?? throw new VcsException($"git cat-file: no blob {wanted[i].Blob} for {wanted[i].Path}");
        }

        return changes;
    }

    public async Task<IReadOnlyList<string>> ChangedPathsAsync(string source, string target, CancellationToken cancellationToken) =>
        [.. (await DiffAsync(source, target, cancellationToken)).Select(d => d.Path)];

    // Each file that differs between the revisions with its blob at the target, null when the target has no such file.
    private async Task<List<(string Path, string? Blob)>> DiffAsync(string source, string target, CancellationToken cancellationToken)
    {
        // ":old-mode new-mode old-blob new-blob status\0path\0" for each file.
        var listing = await git.RunAsync(["diff", "--raw", "-z", "--no-renames", "--no-abbrev", Revision(source), Revision(target)], cancellationToken);
        var parts = listing.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var files = new List<(string Path, string? Blob)>();
        for (var i = 0; i + 1 < parts.Length; i += 2)
        {
            var fields = parts[i].TrimStart(':').Split(' ');
            var path = parts[i + 1];
            if (fields.Length < 5)
            {
                continue;
            }

            // A submodule, added, changed or removed, is a commit of another repository, not a file of this one.
            if (fields[0] == SubmoduleMode || fields[1] == SubmoduleMode)
            {
                continue;
            }

            files.Add((path, fields[4] == "D" ? null : fields[3]));
        }

        return files;
    }

    public async Task<CommitFile?> CommitFileAsync(string revision, string path, CancellationToken cancellationToken)
    {
        // cat-file reads one object name per line.
        if (path.Length == 0 || path.Any(char.IsControl))
        {
            throw new VcsException($"'{path}' is not a path");
        }

        // The diff CommitAsync lists, "M\0path\0" or "R100\0old\0new\0", so a renamed file is read from its old path.
        var commit = Revision(revision);
        var parts = (await git.RunAsync(["show", "--format=", "-M", "-m", "--first-parent", "-z", "--name-status", commit], cancellationToken))
            .Split('\0', StringSplitOptions.RemoveEmptyEntries);
        for (var i = 0; i + 1 < parts.Length; i++)
        {
            var renamed = parts[i][0] == 'R';
            var paths = parts[i][0] is 'R' or 'C' && i + 2 < parts.Length ? 2 : 1;
            var (old, now) = (parts[i + 1], parts[i + paths]);
            i += paths;
            if (now == path || renamed && old == path)
            {
                // A side the commit's parent or the commit itself lacks comes back missing: an added or deleted file.
                var contents = await ContentsAsync([$"{commit}^1:{old}", $"{commit}:{now}"], cancellationToken);
                return new CommitFile(contents[0], contents[1]);
            }
        }

        return null;
    }

    // Objects ("<blob>", "<revision>:<path>") from one cat-file run; null for one git does not have.
    private async Task<List<byte[]?>> ContentsAsync(IReadOnlyList<string> names, CancellationToken cancellationToken)
    {
        using var output = new MemoryStream();
        await git.RunAsync(["cat-file", "--batch"], output, cancellationToken, Encoding.UTF8.GetBytes(string.Join('\n', names) + "\n"));
        var bytes = output.GetBuffer().AsMemory(0, (int)output.Length);
        var contents = new List<byte[]?>(names.Count);
        var at = 0;
        foreach (var name in names)
        {
            // "<object> <type> <size>\n<content>\n" or "<name> missing\n"; an answer cut short is git's failure, not a crash here.
            var newline = at < bytes.Length ? bytes.Span[at..].IndexOf((byte)'\n') : -1;
            if (newline < 0)
            {
                throw new VcsException($"git cat-file: no answer for {name}");
            }

            var line = Encoding.UTF8.GetString(bytes.Span[at..(at + newline)]);
            at += newline + 1;
            if (line.EndsWith(" missing", StringComparison.Ordinal))
            {
                contents.Add(null);
                continue;
            }

            if (line.Split(' ') is not [_, _, var sizeText] || !int.TryParse(sizeText, CultureInfo.InvariantCulture, out var size) || size < 0
                || at + size > bytes.Length)
            {
                throw new VcsException($"git cat-file: unexpected '{line}' for {name}");
            }

            contents.Add(bytes.Span.Slice(at, size).ToArray());
            at += size + 1;
        }

        return contents;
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

    public Task IgnoreAsync(string directory, IReadOnlyList<string> patterns, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var file = Path.Combine(directory, ".gitignore");
        string text;
        try
        {
            text = AtomicFile.ReadText(file);
        }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException)
        {
            text = "";
        }

        var present = text.Split('\n').Select(l => l.TrimEnd('\r')).ToHashSet(StringComparer.Ordinal);
        var missing = patterns.Where(p => !present.Contains(p)).ToList();
        if (missing.Count > 0)
        {
            // A last line without its line end would run into the first new pattern.
            var lead = text.Length > 0 && !text.EndsWith('\n') ? "\n" : "";
            AtomicFile.WriteText(file, text + lead + string.Concat(missing.Select(m => m + "\n")));
        }

        return Task.CompletedTask;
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

        // One diff for both lists, against the first parent: a merge then shows what it brought, like any commit.
        string[] diff = ["show", "--format=", "-M", "-m", "--first-parent", "-z"];
        var statuses = NameStatus(await git.RunAsync([.. diff, "--name-status", Revision(revision)], cancellationToken));
        var counts = NumStat(await git.RunAsync([.. diff, "--numstat", Revision(revision)], cancellationToken));
        var files = statuses.Select((l, i) => l + (counts.Count == statuses.Count ? counts[i] : ""));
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

    public async Task<IReadOnlySet<string>> IgnoredEntriesAsync(CancellationToken cancellationToken)
    {
        using var output = new MemoryStream();
        await git.RunAcceptingAsync(["ls-files", "--others", "--ignored", "--exclude-standard", "--directory", "-z"], output, [0], cancellationToken);
        var comparer = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;
        return Encoding.UTF8.GetString(output.ToArray()).Split('\0', StringSplitOptions.RemoveEmptyEntries).ToHashSet(comparer);
    }

    // A revision an agent names is never an option: "--output=x" would make git write a file.
    private static string Revision(string revision) =>
        revision.Length > 0 && !revision.StartsWith('-') && !revision.Any(char.IsControl)
            ? revision
            : throw new VcsException($"'{revision}' is not a revision");

    // "M\0path\0", "R100\0old\0new\0": "M path", "R100 old new".
    private static List<string> NameStatus(string z)
    {
        var parts = z.Split('\0', StringSplitOptions.RemoveEmptyEntries);
        var lines = new List<string>();
        for (var i = 0; i < parts.Length; i++)
        {
            var status = parts[i];
            var paths = status.Length > 0 && status[0] is 'R' or 'C' ? 2 : 1;
            lines.Add(string.Join(' ', parts.Skip(i).Take(paths + 1)));
            i += paths;
        }

        return lines;
    }

    // "3\t1\tpath\0" is three lines added and one removed; a rename has an empty path and its two paths after it; a
    // binary file has "-" for both counts.
    private static List<string> NumStat(string z)
    {
        var parts = z.Split('\0');
        var counts = new List<string>();
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Split('\t') is not [var added, var removed, var path])
            {
                continue;
            }

            counts.Add(added != "-" ? $" +{added} -{removed}" : "");
            i += path.Length == 0 ? 2 : 0;
        }

        return counts;
    }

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
