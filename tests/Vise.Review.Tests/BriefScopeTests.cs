using Vise.Review;

namespace Vise.Review.Tests;

public sealed class BriefScopeTests
{
    [Fact]
    public void Extracts_only_out_of_scope_and_do_not_touch_without_leaking_the_task()
    {
        const string brief = """
            # Task

            Implement DOMException factory and 4 error messages.

            ## Out of scope

            - Document parent child-list validation (`CanAcceptChild`)
            - Prelude `document.appendChild` path

            ### Notes inside out of scope

            Leave existing prelude behaviour untouched.

            ## Acceptance criteria

            Run dom/DOMException.html.

            ## Do not touch

            - `src/dom/prelude.js`
            - `NodeName`
            """;

        var scope = BriefScope.Extract(brief);

        Assert.NotNull(scope);
        Assert.Contains("CanAcceptChild", scope, StringComparison.Ordinal);
        Assert.Contains("Leave existing prelude behaviour untouched.", scope, StringComparison.Ordinal);
        Assert.Contains("Do not touch:\n- `src/dom/prelude.js`\n- `NodeName`", scope, StringComparison.Ordinal);
        Assert.DoesNotContain("Implement DOMException factory", scope, StringComparison.Ordinal);
        Assert.DoesNotContain("Acceptance criteria", scope, StringComparison.Ordinal);
        Assert.DoesNotContain("DOMException.html", scope, StringComparison.Ordinal);
    }

    [Fact]
    public void Combines_boundaries_from_original_and_resume_briefs_without_duplicates()
    {
        const string original = """
            # Brief

            ## Out of scope
            - Prelude paths

            ## Do not touch
            - `Prelude.js`
            """;
        const string resume = """
            # Trim

            ## Out of scope
            - Prelude paths

            ## Out of scope (extra)
            - Document parent rules

            ## Do not touch
            - `Prelude.js`
            - `NodeName`
            """;

        var scope = BriefScope.Extract(original, resume);

        Assert.NotNull(scope);
        Assert.Equal(1, scope.Split("Prelude paths").Length - 1);
        Assert.Contains("Document parent rules", scope, StringComparison.Ordinal);
        Assert.Equal(1, scope.Split("`Prelude.js`").Length - 1);
        Assert.Contains("- `NodeName`", scope, StringComparison.Ordinal);
    }

    [Fact]
    public void Ignores_headings_inside_fenced_code_blocks_and_returns_null_when_absent()
    {
        const string brief = """
            # Task

            ```markdown
            ## Out of scope
            - Fake item inside code fence
            ```
            """;

        Assert.Null(BriefScope.Extract(brief));
        Assert.Null(BriefScope.Extract(null, "", "   "));
    }

    [Fact]
    public void ReviewTask_includes_out_of_scope_section_only_when_provided()
    {
        var without = ReviewTask.Build("diff --git a/a.cs b/a.cs\n+x\n", [], [], []);
        var with = ReviewTask.Build("diff --git a/a.cs b/a.cs\n+x\n", [], [], [], outOfScope: "- Document parent rules");

        Assert.DoesNotContain("# Out of scope for this slice", without, StringComparison.Ordinal);
        Assert.Contains("# Out of scope for this slice", with, StringComparison.Ordinal);
        Assert.Contains("- Document parent rules", with, StringComparison.Ordinal);
        Assert.Contains("defect or regression the diff itself introduces", with, StringComparison.Ordinal);
    }
}
