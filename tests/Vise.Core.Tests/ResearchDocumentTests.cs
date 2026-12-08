using Vise.Core.Agent;

namespace Vise.Core.Tests;

public class ResearchDocumentTests
{
    [Theory]
    [InlineData("# The page has its own container\n\n## Answer\nIt does.\n\n## Evidence\n- `a.cpp:12`", true)]
    [InlineData("\n  # The page has its own container\r\n\r\n## Answer\r\nIt does.", true)]
    [InlineData("# Die Seite hat einen eigenen Container\n\n## Antwort\nJa.", true)]
    [InlineData("# The page has its own container\n\nIt does.", false)]
    [InlineData("Let me read flex_layout_algorithm.cc 860-1060 for the flex basis.\n\n## Answer\nIt does.", false)]
    [InlineData("The parser skips it:\n# not a title\n## nor a section", false)]
    [InlineData("#No space after the mark\n\n## Answer", false)]
    public void A_document_opens_with_a_title_and_has_sections(string text, bool expected) =>
        Assert.Equal(expected, ResearchDocument.Is(text));
}
