using System.Text;
using Vise.Abstractions.Work;
using Vise.CodeIntel;
using Vise.CodeIntel.Engine;

namespace Vise.Tools.Files;

/// <summary>
/// Every place that changes a field or variable, the function each sits in, and where those functions are called: a rule
/// about a timer, counter or state holds only when every writer is known, not only the code that counts it down.
/// </summary>
internal sealed class Writers(IWorkspaceFiles files, CodeIndex index)
{
    public const int MaxWrites = 40;
    public const int MaxFunctions = 8;
    public const int CallsPerFunction = 10;
    public const int WrapperLines = 6;
    private const int MaxFound = 2_000;
    private const int MaxLineChars = 160;
    // Definitions with a body that runs: a write in a class body or a namespace sits in no function. A variable over several
    // lines holds one too (const onTick = () => { left--; }).
    private static readonly HashSet<string> Callable = new(["function", "method", "func", "property", "singleton"], StringComparer.Ordinal);
    private static readonly HashSet<string> Bound = new(["variable", "constant", "var", "const"], StringComparer.Ordinal);

    /// <summary>Where <paramref name="name"/> is changed in the scope, the functions that change it, and their callers.</summary>
    public string Report(string name, CardScope scope, CancellationToken cancellationToken)
    {
        // What the tools may not read (a brief hidden from a reviewer, a file gone from the disk) is not shown.
        var writes = index.References(name, scope.Under, MaxFound, writesOnly: true).Where(r => scope.Takes(r.Path) && files.FileExists(r.Path)).ToList();
        if (writes.Count == 0)
        {
            return $"nothing in code{scope.Text} changes {name}. Writes through a pointer or reference passed elsewhere, and in macros, are not "
                + "found by this search: grep the name to see those.";
        }

        var text = new StringBuilder($"Writes of {name}{scope.Text} ({writes.Count} line{(writes.Count == 1 ? "" : "s")}):\n");
        var writers = new List<(Definition Function, string Path, string At)>();
        foreach (var write in writes.Take(MaxWrites))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var function = Enclosing(write.Path, write.Line, LastSegment(name));
            text.Append($"  {write.Path}:{write.Line}{(function is null ? "" : $"  in {function.Qualified}")}  `{Cut(write.Text)}`\n");
            if (function is not null && !writers.Any(w => w.Function.Qualified == function.Qualified))
            {
                writers.Add((function, write.Path, $"{write.Path}:{write.Line}"));
            }
        }

        if (writes.Count > MaxWrites)
        {
            text.Append($"  ... {writes.Count - MaxWrites} more (give a path to narrow)\n");
        }

        if (writers.Count > 0)
        {
            text.Append("\nCalls of the functions that write it (a caller that runs often keeps the value from running out); by name, the "
                + "calls on the writer's own type first:\n");
            var wrappersShown = new HashSet<string>(StringComparer.Ordinal);
            foreach (var (function, _, at) in writers.Take(MaxFunctions))
            {
                cancellationToken.ThrowIfCancellationRequested();
                var calls = Calls(function, scope);
                text.Append($"  {function.Qualified} (writes at {at}): {calls.Count} call{(calls.Count == 1 ? "" : "s")}\n");
                foreach (var call in calls.Take(CallsPerFunction))
                {
                    var caller = Enclosing(call.Path, call.Line);
                    text.Append($"    {call.Path}:{call.Line}{(caller is null ? "" : $"  in {caller.Qualified}")}  `{Cut(call.Text)}`\n");
                    // A wrapper only passes the write on: its callers are the real writers.
                    if (caller is not null && caller.EndLine - caller.Line <= WrapperLines && caller.Name != function.Name)
                    {
                        if (!wrappersShown.Add(caller.Qualified))
                        {
                            text.Append($"      {caller.Name} is a wrapper: its calls are listed above\n");
                            continue;
                        }

                        var up = Calls(caller, scope);
                        text.Append($"      {caller.Name} is a wrapper: {up.Count} call{(up.Count == 1 ? "" : "s")}\n");
                        foreach (var upper in up.Take(CallsPerFunction))
                        {
                            var at2 = Enclosing(upper.Path, upper.Line);
                            text.Append($"        {upper.Path}:{upper.Line}{(at2 is null ? "" : $"  in {at2.Qualified}")}  `{Cut(upper.Text)}`\n");
                        }

                        if (up.Count > CallsPerFunction)
                        {
                            text.Append($"        ... {up.Count - CallsPerFunction} more\n");
                        }
                    }
                }

                if (calls.Count > CallsPerFunction)
                {
                    text.Append($"    ... {calls.Count - CallsPerFunction} more\n");
                }
            }

            if (writers.Count > MaxFunctions)
            {
                text.Append($"  ... {writers.Count - MaxFunctions} more writing functions\n");
            }
        }

        return text.Append("Not found by this search: writes through a pointer or reference passed elsewhere, and in macros.").ToString();
    }

    // Calls of a function by name, without its own definition lines; with a qualified name, those on its own type come first,
    // and those known to be another function (a receiver of another type, a count of arguments it does not take) are left out.
    private List<Reference> Calls(Definition function, CardScope scope)
    {
        var defined = index.Find(function.Name).Select(d => (d.File.Path, d.Definition.Line)).ToHashSet();
        var query = function.Qualified.Contains('.', StringComparison.Ordinal) || function.Qualified.Contains("::", StringComparison.Ordinal)
            ? function.Qualified
            : function.Name;
        return [.. index.References(query, scope.Under, MaxFound)
            .Where(r => r.Arguments is not null && r.Why is not ("other type" or "arguments") && !defined.Contains((r.Path, r.Line)) && scope.Takes(r.Path) && files.FileExists(r.Path))];
    }

    // The innermost function that holds the line, other than the written name's own declaration.
    private Definition? Enclosing(string path, int line, string? written = null) =>
        index.File(path)?.Definitions.Where(d => (Callable.Contains(d.Kind) || (Bound.Contains(d.Kind) && d.EndLine > d.Line)) && d.Line <= line && line <= d.EndLine && d.Name != written).MaxBy(d => d.Line);

    private static string LastSegment(string name) => name.Split('.', ':').LastOrDefault(s => s.Length > 0) ?? name;

    private static string Cut(string line)
    {
        var trimmed = line.Trim();
        return trimmed.Length <= MaxLineChars ? trimmed : trimmed[..MaxLineChars] + " ...";
    }
}
