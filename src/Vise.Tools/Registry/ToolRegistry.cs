using Vise.Abstractions.Tools;

namespace Vise.Tools.Registry;

/// <summary>The tools of one run, limited to the access its mode allows.</summary>
public sealed class ToolRegistry(IEnumerable<ITool> tools, ToolAccess maxAccess) : IToolSet
{
    private readonly Dictionary<string, ITool> tools = tools
        .Where(t => t.Access <= maxAccess)
        .ToDictionary(t => t.Schema.Name, StringComparer.Ordinal);

    public IReadOnlyList<ToolSchema> Schemas => [.. tools.Values.Select(t => t.Schema)];

    public ITool? Find(string name) => tools.GetValueOrDefault(name);
}
