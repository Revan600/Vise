using System.Security.Cryptography;
using System.Text;
using YamlDotNet.Core;
using YamlDotNet.RepresentationModel;

namespace Vise.CodeIntel.Languages;

public sealed class LanguageDefinitionException(string message) : Exception(message);

/// <summary>Reads a language definition from YAML and refuses anything it does not know, naming the place.</summary>
public static class LanguageLoader
{
    private static readonly HashSet<string> TopKeys =
    [
        "name", "files", "comments", "strings", "operators", "identifier", "preprocessor", "conditionals", "blocks", "valueBracesAfter", "labels",
        "keywords", "qualifiers", "definitions",
    ];

    public static LanguageDefinition Parse(string yaml, string source)
    {
        var stream = new YamlStream();
        try
        {
            stream.Load(new StringReader(yaml));
        }
        catch (YamlException e)
        {
            throw new LanguageDefinitionException($"{source}:{e.Start.Line}: {e.Message}");
        }

        if (stream.Documents.Count != 1 || stream.Documents[0].RootNode is not YamlMappingNode root)
        {
            throw new LanguageDefinitionException($"{source}: expected one mapping");
        }

        var reader = new Reader(source);
        foreach (var key in root.Children.Keys)
        {
            if (!TopKeys.Contains(reader.Scalar(key)))
            {
                throw reader.Error(key, $"unknown key '{reader.Scalar(key)}'; known: {string.Join(", ", TopKeys)}");
            }
        }

        var comments = reader.Map(root, "comments");
        var identifier = reader.Map(root, "identifier");
        var blocks = root.Children.TryGetValue("blocks", out var blocksNode) ? blocksNode : null;
        var (style, openers, anywhere, closers) = Blocks(reader, blocks);
        var conditionals = reader.Map(root, "conditionals");
        var definition = new LanguageDefinition
        {
            Name = reader.Required(root, "name"),
            Files = reader.List(root, "files"),
            LineComments = comments is null ? [] : reader.List(comments, "line"),
            BlockComments = comments is null ? [] : reader.Pairs(comments, "block"),
            NestedComments = comments is not null && reader.Bool(comments, "nested"),
            Strings = reader.Seq(root, "strings").Select(reader.String).ToList(),
            Operators = [.. reader.List(root, "operators").OrderByDescending(o => o.Length)],
            IdentifierStart = identifier is null ? "" : reader.Optional(identifier, "start") ?? "",
            IdentifierPart = identifier is null ? "" : reader.Optional(identifier, "part") ?? "",
            Preprocessor = reader.Optional(root, "preprocessor"),
            Blocks = style,
            BlockOpeners = openers,
            BlockOpenersAnywhere = anywhere,
            BlockClosers = closers,
            ValueBracesAfter = reader.List(root, "valueBracesAfter"),
            Labels = reader.List(root, "labels"),
            Conditionals = conditionals is null
                ? null
                : new Conditionals(reader.List(conditionals, "start"), reader.List(conditionals, "alternative"), reader.List(conditionals, "end")),
            Keywords = reader.List(root, "keywords").ToHashSet(StringComparer.Ordinal),
            Qualifiers = root.Children.ContainsKey("qualifiers") ? reader.List(root, "qualifiers") : ["."],
            Definitions = reader.Seq(root, "definitions").Select(reader.Definition).ToList(),
            Hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(yaml)))[..16],
        };
        try
        {
            _ = new Engine.DefinitionFinder(definition);
        }
        catch (LanguageDefinitionException e)
        {
            throw new LanguageDefinitionException($"{source}: {e.Message}");
        }

        return definition;
    }

    private static (BlockStyle Style, IReadOnlyList<string> Openers, IReadOnlyList<string> Anywhere, IReadOnlyList<string> Closers) Blocks(
        Reader reader, YamlNode? blocksNode)
    {
        switch (blocksNode)
        {
            case null:
                return (BlockStyle.Braces, [], [], ["end"]);
            case YamlScalarNode scalar:
                return (reader.Scalar(scalar) switch
                {
                    "braces" => BlockStyle.Braces,
                    "indent" => BlockStyle.Indent,
                    _ => throw reader.Error(scalar, "blocks is braces, indent, or a mapping with open and close keywords"),
                }, [], [], ["end"]);
            case YamlMappingNode map:
                return (BlockStyle.Keywords, reader.List(map, "open"), reader.List(map, "openAnywhere"), reader.List(map, "close"));
            default:
                throw reader.Error(blocksNode, "blocks is braces, indent, or a mapping with open and close keywords");
        }
    }

    private sealed class Reader(string source)
    {
        public LanguageDefinitionException Error(YamlNode node, string message) => new($"{source}:{node.Start.Line}: {message}");

        public string Scalar(YamlNode node) => node is YamlScalarNode { Value: { } value } ? value : throw Error(node, "expected a value");

        public string Required(YamlMappingNode map, string key) => Optional(map, key) ?? throw Error(map, $"'{key}' is required");

        public string? Optional(YamlMappingNode map, string key) => map.Children.TryGetValue(key, out var node) ? Scalar(node) : null;

        public bool Bool(YamlMappingNode map, string key) => Optional(map, key) switch
        {
            null or "false" => false,
            "true" => true,
            _ => throw Error(map.Children[key], $"'{key}' is true or false"),
        };

        public YamlMappingNode? Map(YamlMappingNode map, string key) => map.Children.TryGetValue(key, out var node)
            ? node as YamlMappingNode ?? throw Error(node, $"'{key}' is a mapping")
            : null;

        public IEnumerable<YamlNode> Seq(YamlMappingNode map, string key) => map.Children.TryGetValue(key, out var node)
            ? node as YamlSequenceNode ?? throw Error(node, $"'{key}' is a list")
            : [];

        public IReadOnlyList<string> List(YamlMappingNode map, string key) => [.. Seq(map, key).Select(Scalar)];

        public IReadOnlyList<(string, string)> Pairs(YamlMappingNode map, string key) => [.. Seq(map, key).Select(n => Pair(n, key))];

        public (string, string) Pair(YamlNode node, string key) => node is YamlSequenceNode { Children.Count: 2 } pair
            ? (Scalar(pair.Children[0]), Scalar(pair.Children[1]))
            : throw Error(node, $"'{key}' is [open, close]");

        public StringRule String(YamlNode node)
        {
            if (node is not YamlMappingNode map)
            {
                throw Error(node, "a string rule is a mapping with open, close, escape, ...");
            }

            var open = Required(map, "open");
            var escape = Optional(map, "escape");
            var interpolation = map.Children.TryGetValue("interpolation", out var holes) ? Pair(holes, "interpolation") : ((string, string)?)null;
            return new StringRule(
                open,
                Optional(map, "close") ?? open,
                escape is { Length: 1 } ? escape[0] : escape is null ? null : throw Error(map, "escape is one character"),
                Bool(map, "doubled"),
                map.Children.ContainsKey("prefixes") ? List(map, "prefixes") : [""],
                Bool(map, "multiline"),
                Optional(map, "raw") switch
                {
                    null => null,
                    var raw when raw is "cpp" or "quotes" => raw,
                    _ => throw Error(map, "raw is cpp or quotes"),
                },
                interpolation);
        }

        public DefinitionRule Definition(YamlNode node)
        {
            if (node is not YamlMappingNode map)
            {
                throw Error(node, "a definition is a mapping with kind and pattern");
            }

            return new DefinitionRule(
                Required(map, "kind"),
                Required(map, "pattern"),
                Bool(map, "scope"),
                Optional(map, "body") switch
                {
                    null or "any" => BodyRule.Any,
                    "required" => BodyRule.Required,
                    "none" => BodyRule.None,
                    _ => throw Error(map, "body is any, required or none"),
                },
                map.Children.TryGetValue("inside", out var inside) ? inside is YamlSequenceNode ? List(map, "inside") : [Scalar(inside)] : [],
                Optional(map, "at") switch
                {
                    null or "start" => Anchor.Start,
                    "end" => Anchor.End,
                    "any" => Anchor.Any,
                    _ => throw Error(map, "at is start, end or any"),
                },
                List(map, "exclude"),
                Optional(map, "split"),
                Bool(map, "directive"),
                Optional(map, "after"),
                List(map, "cut"));
        }
    }
}
