using System.Text.Json.Nodes;
using Vise.Abstractions.Tools;
using Vise.Abstractions.Work;
using Vise.Tools.Files;

namespace Vise.Tools.Work;

public sealed class RestoreTool(IWorkspaceFiles files, IWorkChanges work) : ITool
{
    private const string Base = "base";

    public ToolSchema Schema { get; } = new(
        "restore",
        "Bring one file back to its text at your last snapshot (default; the base when you have made none) or at the base (from base: as "
        + "if you never touched it, a file you created goes away). Undoes edits and writes of that file since then.",
        (JsonObject)JsonNode.Parse("""
            {"type":"object","properties":{
              "path":{"type":"string"},
              "from":{"type":"string","enum":["snapshot","base"]}},
             "required":["path"]}
            """)!);

    public ToolAccess Access => ToolAccess.Write;

    public Task<ToolOutcome> InvokeAsync(JsonObject input, CancellationToken cancellationToken)
    {
        var path = files.Normalize(ToolInput.RequiredString(input, "path"));
        var toBase = string.Equals(ToolInput.String(input, "from"), Base, StringComparison.OrdinalIgnoreCase);
        var done = toBase ? work.Restore(path) : work.RestoreToSnapshot(path);
        var at = toBase ? "the base" : "your last snapshot";
        return Task.FromResult(done
            ? ToolOutcome.Ok($"restored {path} to its text at {at}{(files.FileExists(path) ? "" : " (it does not exist there)")}")
            : ToolOutcome.Error($"{path} is already as at {at}"));
    }
}
