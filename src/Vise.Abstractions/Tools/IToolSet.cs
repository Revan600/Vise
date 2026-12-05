namespace Vise.Abstractions.Tools;

/// <summary>The tools one run may call.</summary>
public interface IToolSet
{
    IReadOnlyList<ToolSchema> Schemas { get; }

    ITool? Find(string name);
}
