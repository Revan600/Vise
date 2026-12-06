using System.Text;
using System.Text.RegularExpressions;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.CodeIntel.Text;
using Vise.Workspace;

namespace Vise.Tools.Files;

/// <summary>One pass of grep over files: the lines it shows, ripgrep style, and every file's count of matches.</summary>
internal sealed class GrepSearch(IWorkspaceFiles files, SourceText text, GrepOptions options, Annotations notes)
{
    public sealed record Result(string Text, IReadOnlyList<(string Path, int Matches)> Counts)
    {
        public int Matches => Counts.Sum(c => c.Matches);
    }

    /// <param name="countOnly">Count matches per file and render nothing.</param>
    public Result Run(Regex regex, IEnumerable<string> paths, int context, bool countOnly, CancellationToken cancellationToken)
    {
        var output = new StringBuilder();
        var counts = new List<(string, int)>();
        foreach (var path in paths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var content = files.Read(path);
            if (BinaryContent.Is(content))
            {
                continue;
            }

            var lines = TextFiles.Lines(text.DecodeText(content).Text);
            var hits = new List<int>();
            for (var i = 0; i < lines.Length; i++)
            {
                if (regex.IsMatch(lines[i]))
                {
                    hits.Add(i);
                }
            }

            if (hits.Count == 0)
            {
                continue;
            }

            counts.Add((path, hits.Count));
            if (!countOnly)
            {
                Render(path, lines, hits.Count > options.MaxPerFile ? hits[..options.MaxPerFile] : hits, context, output);
            }
        }

        return new Result(output.ToString(), counts);
    }

    private void Render(string path, string[] lines, List<int> hits, int context, StringBuilder output)
    {
        var rule = notes.For(path);
        var shown = hits.ToHashSet();
        var next = 0;
        foreach (var hit in hits)
        {
            var from = Math.Max(Math.Max(0, hit - context), next);
            if (context > 0 && output.Length > 0 && (from > next || next == 0))
            {
                output.Append("--\n");
            }

            var to = Math.Min(lines.Length - 1, hit + context);
            for (var i = from; i <= to; i++)
            {
                var match = shown.Contains(i);
                output.Append(path).Append(match ? ':' : '-').Append(i + 1).Append(match ? ": " : "- ").Append(Cut(lines[i].TrimEnd()));
                if (match && rule is not null && Annotations.Owner(lines, i, rule) is { Length: > 0 } owner)
                {
                    output.Append("   <- ").Append(owner);
                }

                output.Append('\n');
            }

            next = to + 1;
        }
    }

    private string Cut(string line) => line.Length <= options.MaxLineChars ? line : line[..options.MaxLineChars] + "...";
}
