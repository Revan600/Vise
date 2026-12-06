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
        "name", "extends", "files", "comments", "strings", "operators", "identifier", "preprocessor", "conditionals", "blocks", "newlines",
        "valueBracesAfter", "valueBracesInStatementAfter", "labels", "keywords", "qualifiers", "definitions", "implicitParameters", "declarations", "parameters",
        "outline",
    ];

    private static readonly HashSet<string> OutlineKeys = ["cut", "attributes", "markup", "docstring"];

    /// <param name="resolve">Finds the definition an <c>extends</c> names; what the new one leaves out comes from it, and its rules follow the new ones.</param>
    public static LanguageDefinition Parse(string yaml, string source, Func<string, LanguageDefinition?>? resolve = null)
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

        var parent = reader.Optional(root, "extends") is { } baseName
            ? resolve?.Invoke(baseName) ?? throw reader.Error(root, $"extends '{baseName}', which is not loaded before it")
            : null;
        bool Has(string key) => root.Children.ContainsKey(key);
        var comments = reader.Map(root, "comments");
        var identifier = reader.Map(root, "identifier");
        var (style, openers, anywhere, closers) = Blocks(reader, root.Children.TryGetValue("blocks", out var blocks) ? blocks : null);
        var conditionals = reader.Map(root, "conditionals");
        var newlines = reader.Map(root, "newlines");
        var definition = new LanguageDefinition
        {
            Name = reader.Required(root, "name"),
            Files = Has("files") || parent is null ? reader.List(root, "files") : parent.Files,
            LineComments = comments is null ? parent?.LineComments ?? [] : reader.List(comments, "line"),
            BlockComments = comments is null ? parent?.BlockComments ?? [] : reader.Pairs(comments, "block"),
            NestedComments = comments is null ? parent?.NestedComments ?? false : reader.Bool(comments, "nested"),
            BlockCommentsAtLineStart = comments is null ? parent?.BlockCommentsAtLineStart ?? false : reader.Bool(comments, "atLineStart"),
            AnnotationMark = identifier is null ? parent?.AnnotationMark ?? "" : reader.Optional(identifier, "annotation") ?? "",
            EndlessOpeners = blocks is YamlMappingNode endless ? reader.List(endless, "endless") : parent?.EndlessOpeners ?? [],
            Strings = Has("strings") || parent is null ? reader.Seq(root, "strings").Select(reader.String).ToList() : parent.Strings,
            Operators = Has("operators") || parent is null ? [.. reader.List(root, "operators").OrderByDescending(o => o.Length)] : parent.Operators,
            IdentifierStart = identifier is null ? parent?.IdentifierStart ?? "" : reader.Optional(identifier, "start") ?? "",
            IdentifierPart = identifier is null ? parent?.IdentifierPart ?? "" : reader.Optional(identifier, "part") ?? "",
            Preprocessor = Has("preprocessor") ? reader.Optional(root, "preprocessor") : parent?.Preprocessor,
            Blocks = Has("blocks") || parent is null ? style : parent.Blocks,
            BlockOpeners = Has("blocks") || parent is null ? openers : parent.BlockOpeners,
            BlockOpenersAnywhere = Has("blocks") || parent is null ? anywhere : parent.BlockOpenersAnywhere,
            BlockClosers = Has("blocks") || parent is null ? closers : parent.BlockClosers,
            Conditionals = conditionals is null
                ? parent?.Conditionals
                : new Conditionals(reader.List(conditionals, "start"), reader.List(conditionals, "alternative"), reader.List(conditionals, "end")),
            Newlines = newlines is null ? parent?.Newlines : new NewlineRules(reader.List(newlines, "continueAfter"), reader.List(newlines, "continueBefore")),
            ValueBracesAfter = Has("valueBracesAfter") || parent is null ? reader.List(root, "valueBracesAfter") : parent.ValueBracesAfter,
            ValueBracesInStatementAfter = Has("valueBracesInStatementAfter") || parent is null
                ? reader.List(root, "valueBracesInStatementAfter")
                : parent.ValueBracesInStatementAfter,
            Labels = Has("labels") || parent is null ? reader.List(root, "labels") : parent.Labels,
            Keywords = Has("keywords") || parent is null
                ? reader.List(root, "keywords").ToHashSet(StringComparer.Ordinal)
                : parent.Keywords,
            Qualifiers = Has("qualifiers") ? reader.List(root, "qualifiers") : parent?.Qualifiers ?? ["."],
            Definitions = [.. reader.Seq(root, "definitions").Select(reader.Definition), .. parent?.Definitions ?? []],
            ImplicitParameters = Has("implicitParameters") || parent is null ? reader.List(root, "implicitParameters") : parent.ImplicitParameters,
            Parameters = reader.Map(root, "parameters") is { } parameters
                ? new ParameterRules(
                    parameters.Children.ContainsKey("variadic") ? reader.List(parameters, "variadic") : ParameterRules.Default.Variadic,
                    reader.List(parameters, "variadicFirst"), reader.List(parameters, "markers"), reader.Optional(parameters, "namedArgument"))
                : parent?.Parameters ?? ParameterRules.Default,
            Declarations = [.. reader.List(root, "declarations"), .. parent?.Declarations ?? []],
            Outline = reader.Map(root, "outline") is { } outline ? Outline(reader, outline) : parent?.Outline ?? OutlineRules.None,
            Hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(yaml + parent?.Hash)))[..16],
        };
        try
        {
            _ = new Engine.DefinitionFinder(definition);
            foreach (var declaration in definition.Declarations)
            {
                _ = Engine.TokenPattern.Declaration(declaration, definition);
            }
        }
        catch (LanguageDefinitionException e)
        {
            throw new LanguageDefinitionException($"{source}: {e.Message}");
        }

        return definition;
    }

    private static OutlineRules Outline(Reader reader, YamlMappingNode outline)
    {
        foreach (var key in outline.Children.Keys)
        {
            if (!OutlineKeys.Contains(reader.Scalar(key)))
            {
                throw reader.Error(key, $"unknown outline key '{reader.Scalar(key)}'; known: {string.Join(", ", OutlineKeys)}");
            }
        }

        return new OutlineRules(
            reader.List(outline, "cut"),
            reader.List(outline, "attributes"),
            reader.Optional(outline, "markup") switch
            {
                null => null,
                "xml" => "xml",
                _ => throw reader.Error(outline, "markup is xml"),
            },
            reader.Bool(outline, "docstring"));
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
                    var raw when raw is "cpp" or "quotes" or "triple" or "char" or "hashes" or "regex" => raw,
                    _ => throw Error(map, "raw is cpp, quotes, triple, char, hashes or regex"),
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
                    "whole" => Anchor.Whole,
                    _ => throw Error(map, "at is start, end, any or whole"),
                },
                List(map, "exclude"),
                Optional(map, "split"),
                Bool(map, "directive"),
                Optional(map, "after"),
                List(map, "cut"),
                Optional(map, "group"));
        }
    }
}
