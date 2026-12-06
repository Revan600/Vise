using System.Text.Json.Nodes;
using Vise.Bench.Ab;

namespace Vise.Bench.Tests;

public sealed class AbTests
{
    [Fact]
    public void An_arm_merges_objects_key_by_key_and_replaces_anything_else()
    {
        var project = JsonNode.Parse("""{"gates":["full-run","review"],"review":{"provider":"a","rounds":3},"tests":{"command":"x"}}""")!.AsObject();
        var arm = JsonNode.Parse("""{"gates":[],"review":{"provider":"b"}}""")!.AsObject();

        var merged = AbPlan.Merge(project, arm);

        Assert.Equal("""{"gates":[],"review":{"provider":"b","rounds":3},"tests":{"command":"x"}}""", merged.ToJsonString());
        Assert.Equal("""["full-run","review"]""", project["gates"]!.ToJsonString());
    }

    [Fact]
    public void A_plan_makes_every_task_run_on_every_arm_that_many_times_with_paths_from_the_plan()
    {
        var dir = Directory.CreateTempSubdirectory("vise-ab-").FullName;
        try
        {
            var path = Path.Combine(dir, "ab.json");
            File.WriteAllText(path, """
                {"tasks":[{"name":"t1","base":"main","brief":"briefs/t1.md"},{"name":"t2","base":"main","brief":"t2.md"}],
                 "arms":[{"name":"a","provider":"p","files":{"rules.md":"variants/rules-a.md"}},{"name":"b","provider":"q"}],
                 "repeats":2}
                """);

            var plan = AbPlan.Load(path);

            Assert.Equal(8, plan.Cells.Count());
            Assert.Equal("t1-a-2", plan.Cells.ElementAt(1).Zone);
            Assert.Equal(Path.Combine(dir, "briefs", "t1.md"), plan.Tasks[0].Brief);
            Assert.Equal(Path.Combine(dir, "variants", "rules-a.md"), plan.Arms[0].Files["rules.md"]);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void The_blind_tests_say_what_was_changed_after_the_last_test_run()
    {
        string[] lines =
        [
            """{"type":"tool_call","tool":"edit","input":"{\"path\":\"a.py\"}"}""",
            """{"type":"tool_call","tool":"run_tests","input":"{\"tests\":[\"t\"]}"}""",
            """{"type":"tool_call","tool":"edit","input":"{\"path\":\"b.py\"}"}""",
            """{"type":"gate","gate":"full-run","passed":false,"feedback":"FAIL test_b\nmore"}""",
        ];
        var events = lines.Select(e => JsonNode.Parse(e)!.AsObject());

        var tests = BlindPack.Tests(events);

        Assert.Equal("run_tests {\"tests\":[\"t\"]}\ngate full-run: refused\n    FAIL test_b\n    more\nCHANGED AFTER THE LAST RUN_TESTS: b.py\n", tests);
    }
}
