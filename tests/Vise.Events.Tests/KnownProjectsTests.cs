using System.Text.Json.Nodes;
using Vise.Events.Runs;

namespace Vise.Events.Tests;

public sealed class KnownProjectsTests : IDisposable
{
    private readonly string home = Directory.CreateTempSubdirectory("vise-projects-").FullName;

    public void Dispose() => Directory.Delete(home, recursive: true);

    private string Work(string relative) => Path.GetFullPath(Path.Combine(home, "work", relative)).Replace('\\', '/').TrimEnd('/');

    [Fact]
    public void The_latest_project_comes_first_and_a_bench_clone_is_never_a_project()
    {
        var a = Work("a");
        var b = Work("b");
        KnownProjects.Add(home, a);
        KnownProjects.Add(home, $"{a}/.vise/cache/bench/l/work/e-p");
        KnownProjects.Add(home, b);
        KnownProjects.Add(home, a);

        Assert.Equal([a, b], KnownProjects.Read(home));
    }

    [Fact]
    public void Clones_listed_by_an_older_vise_go_at_the_next_change()
    {
        var a = Work("a");
        var b = Work("b");
        File.WriteAllText(Path.Combine(home, "projects.json"),
            new JsonObject { ["version"] = 1, ["projects"] = new JsonArray($"{a}/.vise/cache/bench/l/work/e-p", a) }.ToJsonString());

        KnownProjects.Add(home, b);

        Assert.Equal([b, a], KnownProjects.Read(home));
    }

    [Fact]
    public void A_reader_is_not_kept_out_while_a_writer_holds_its_turn()
    {
        var a = Work("a");
        KnownProjects.Add(home, a);
        using var turn = new FileStream(Path.Combine(home, "projects.json.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        Assert.Equal([a], KnownProjects.Read(home));
    }

    [Fact]
    public void One_folder_in_another_case_is_listed_once_where_case_does_not_matter()
    {
        KnownProjects.Add(home, Work("Shop"));
        KnownProjects.Add(home, Work("shop"));

        Assert.Equal(OperatingSystem.IsLinux() ? 2 : 1, KnownProjects.Read(home).Count);
    }
}
