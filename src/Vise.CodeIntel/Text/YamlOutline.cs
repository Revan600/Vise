using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Vise.CodeIntel.Text;

/// <summary>The keys of a YAML document down to a depth, with lines; list items show as <c>[index]</c>.</summary>
public static class YamlOutline
{
    public readonly record struct Entry(int Depth, string Key, int Line, string? Value);

    /// <exception cref="YamlException">The text is not YAML.</exception>
    public static IReadOnlyList<Entry> Of(string text, int maxDepth)
    {
        var stream = new YamlStream();
        stream.Load(new StringReader(text));
        var entries = new List<Entry>();
        foreach (var document in stream.Documents)
        {
            Walk(document.RootNode, 0, maxDepth, entries);
        }

        return entries;
    }

    private static void Walk(YamlNode node, int depth, int maxDepth, List<Entry> entries)
    {
        if (depth >= maxDepth)
        {
            return;
        }

        switch (node)
        {
            case YamlMappingNode map:
                foreach (var (key, value) in map.Children)
                {
                    entries.Add(new Entry(depth, key.ToString(), (int)key.Start.Line, Scalar(value)));
                    Walk(value, depth + 1, maxDepth, entries);
                }

                break;
            case YamlSequenceNode list:
                for (var i = 0; i < list.Children.Count; i++)
                {
                    entries.Add(new Entry(depth, $"[{i}]", (int)list.Children[i].Start.Line, Scalar(list.Children[i])));
                    Walk(list.Children[i], depth + 1, maxDepth, entries);
                }

                break;
        }
    }

    private static string? Scalar(YamlNode node) => node is YamlScalarNode { Value: { } value } ? value : null;
}
