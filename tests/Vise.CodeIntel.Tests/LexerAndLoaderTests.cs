using System.Text;
using Vise.CodeIntel.Engine;
using Vise.CodeIntel.Languages;
using Vise.CodeIntel.Text;

namespace Vise.CodeIntel.Tests;

public sealed class LexerAndLoaderTests
{
    private static readonly LanguageCatalog Catalog = LanguageCatalog.BuiltIn();

    private static List<string> Tokens(string language, string code) =>
        [.. new Lexer(Catalog.Named(language)!).Tokenize(code).Select(t => $"{t.Kind}:{code.Substring(t.Start, t.Length)}@{t.Line}")];

    [Fact]
    public void Comments_vanish_and_strings_are_single_tokens_with_their_first_line()
    {
        Assert.Equal(
            ["Identifier:a@1", "Symbol:=@1", "StringLiteral:R\"x(})\n\")x\"@1", "Symbol:;@2", "StringLiteral:u8\"q\\\"\"@4", "Identifier:b@5"],
            Tokens("cpp", "a = R\"x(})\n\")x\"; // tail {\n/* {\n */ u8\"q\\\"\"\nb"));
    }

    [Fact]
    public void A_directive_runs_to_the_end_of_its_line_and_continues_after_a_backslash()
    {
        Assert.Equal(
            ["Directive:#@1", "Identifier:define@1", "Identifier:X@1", "Symbol:(@1", "Identifier:a@1", "Symbol:)@1", "Identifier:a@2", "DirectiveEnd:@2", "Identifier:y@3"],
            Tokens("cpp", "#define X(a) \\\n a\ny"));
    }

    [Fact]
    public void Indentation_languages_get_line_ends_outside_brackets_only()
    {
        Assert.Equal(
            ["Identifier:x@1", "Symbol:=@1", "Symbol:(@1", "Number:1@1", "Symbol:,@1", "Number:2@2", "Symbol:)@2", "Newline:@2", "Identifier:y@3"],
            Tokens("python", "x = (1,\n 2)\ny"));
    }

    [Theory]
    [InlineData("name: x\nfiles: ['*.x']\ncolour: red\n", "unknown key 'colour'")]
    [InlineData("name: x\nfiles: ['*.x']\nblocks: curly\n", "blocks is braces, indent")]
    [InlineData("files: ['*.x']\n", "'name' is required")]
    [InlineData("name: x\nfiles: ['*.x']\ndefinitions:\n  - { kind: f, pattern: 'def {nmae}' }\n", "unknown capture")]
    [InlineData("name: x\nfiles: ['*.x']\noutline: { cuts: ['='] }\n", "unknown outline key 'cuts'")]
    [InlineData("name: x\nfiles: ['*.x']\noutline: { markup: html }\n", "markup is xml")]
    public void A_broken_definition_is_refused_with_its_place(string yaml, string reason)
    {
        var error = Assert.Throws<LanguageDefinitionException>(() => new CodeParser(LanguageLoader.Parse(yaml, "x.yaml")).Definitions(""));

        Assert.Contains(reason, error.Message);
        Assert.StartsWith("x.yaml", error.Message);
    }

    [Fact]
    public void An_extending_definition_keeps_the_outline_rules_it_does_not_set()
    {
        var parent = LanguageLoader.Parse("name: a\nfiles: ['*.a']\noutline: { cut: ['='], attributes: ['@'], docstring: true }\n", "a.yaml");

        var kept = LanguageLoader.Parse("name: b\nextends: a\nfiles: ['*.b']\n", "b.yaml", _ => parent);
        var replaced = LanguageLoader.Parse("name: c\nextends: a\nfiles: ['*.c']\noutline: { markup: xml }\n", "c.yaml", _ => parent);

        Assert.Same(parent.Outline, kept.Outline);
        Assert.Equal(["="], parent.Outline.Cut);
        Assert.Empty(replaced.Outline.Cut);
        Assert.Empty(replaced.Outline.Attributes);
        Assert.Equal("xml", replaced.Outline.Markup);
        Assert.False(replaced.Outline.Docstring);
    }

    [Fact]
    public void A_project_definition_may_extend_one_whose_file_sorts_after_it()
    {
        var folder = Directory.CreateTempSubdirectory("vise-languages-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "a.yaml"), "name: jobs\nextends: tasks\nfiles: ['*.jobs']\n");
            File.WriteAllText(Path.Combine(folder, "b.yaml"), "name: tasks\nfiles: ['*.tasks']\nblocks: indent\ndefinitions:\n  - { kind: task, pattern: 'task {name}' }\n");

            var catalog = LanguageCatalog.Load(folder);

            Assert.Equal(["build"], new CodeParser(catalog.ForFile("x.jobs")!).Definitions("task build\n").Select(d => d.Name));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void A_project_definition_replaces_the_built_in_one_of_its_name()
    {
        var folder = Directory.CreateTempSubdirectory("vise-languages-").FullName;
        try
        {
            File.WriteAllText(Path.Combine(folder, "python.yaml"), "name: python\nfiles: ['*.py']\nblocks: indent\ndefinitions:\n  - { kind: task, pattern: 'task {name}' }\n");
            var catalog = LanguageCatalog.Load(folder);

            var defs = new CodeParser(catalog.ForFile("jobs.py")!).Definitions("task build\ndef f(): pass\n");

            Assert.Equal(["build"], defs.Select(d => d.Name));
            Assert.Equal(Catalog.Languages.Count, catalog.Languages.Count);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public void Text_that_is_not_utf8_falls_back_to_the_configured_encoding()
    {
        var gb = SourceTextTestEncoding.Gb18030.GetBytes("// 怪物 monster\nint x;");
        var decoder = new SourceText(["gb18030"]);

        Assert.Equal(("// 怪物 monster\nint x;", "gb18030"), decoder.Decode(gb));
        Assert.Equal(("int y;", "utf-8"), decoder.Decode(Encoding.UTF8.GetBytes("int y;")));
        Assert.Equal("iso-8859-1", SourceText.Utf8Only.Decode(gb).Encoding);
    }

    [Fact]
    public void A_utf8_mark_before_bytes_that_are_not_utf8_falls_back_instead_of_failing()
    {
        byte[] bytes = [0xEF, 0xBB, 0xBF, (byte)'a', 0xFF, (byte)'b'];

        var decoded = SourceText.Utf8Only.DecodeText(bytes);

        Assert.Equal("iso-8859-1", decoded.EncodingName);
        Assert.Equal(bytes, SourceText.Encode(decoded.Text, decoded));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Utf32_with_its_mark_is_read_as_utf32_and_written_back_alike(bool bigEndian)
    {
        var encoding = new UTF32Encoding(bigEndian, false);
        byte[] bytes = [.. bigEndian ? new byte[] { 0, 0, 0xFE, 0xFF } : [0xFF, 0xFE, 0, 0], .. encoding.GetBytes("int x;\n")];

        var decoded = SourceText.Utf8Only.DecodeText(bytes);

        Assert.Equal("int x;\n", decoded.Text);
        Assert.Equal(bytes, SourceText.Encode(decoded.Text, decoded));
    }

    private static class SourceTextTestEncoding
    {
        public static Encoding Gb18030 { get; } = CodePagesEncodingProvider.Instance.GetEncoding("gb18030")!;
    }
}
