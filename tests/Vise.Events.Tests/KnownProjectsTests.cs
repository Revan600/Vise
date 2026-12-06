using System.Text.Json.Nodes;
using Vise.Events.Runs;

namespace Vise.Events.Tests;

public sealed class KnownProjectsTests : IDisposable
{
    private readonly string home = Directory.CreateTempSubdirectory("vise-projects-").FullName;

    public void Dispose() => Directory.Delete(home, recursive: true);

    [Fact]
    public void The_latest_project_comes_first_and_a_bench_clone_is_never_a_project()
    {
        KnownProjects.Add(home, "C:/work/a");
        KnownProjects.Add(home, "C:/work/a/.vise/cache/bench/l/work/e-p");
        KnownProjects.Add(home, "C:/work/b");
        KnownProjects.Add(home, "C:/work/a");

        Assert.Equal(["C:/work/a", "C:/work/b"], KnownProjects.Read(home));
    }

    [Fact]
    public void Clones_listed_by_an_older_vise_go_at_the_next_change()
    {
        File.WriteAllText(Path.Combine(home, "projects.json"),
            new JsonObject { ["version"] = 1, ["projects"] = new JsonArray("C:/work/a/.vise/cache/bench/l/work/e-p", "C:/work/a") }.ToJsonString());

        KnownProjects.Add(home, "C:/work/b");

        Assert.Equal(["C:/work/b", "C:/work/a"], KnownProjects.Read(home));
    }

    [Fact]
    public void A_reader_is_not_kept_out_while_a_writer_holds_its_turn()
    {
        KnownProjects.Add(home, "C:/work/a");
        using var turn = new FileStream(Path.Combine(home, "projects.json.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

        Assert.Equal(["C:/work/a"], KnownProjects.Read(home));
    }

    [Fact]
    public void One_folder_in_another_case_is_listed_once_where_case_does_not_matter()
    {
        KnownProjects.Add(home, "C:/work/Shop");
        KnownProjects.Add(home, "C:/work/shop");

        Assert.Equal(OperatingSystem.IsLinux() ? 2 : 1, KnownProjects.Read(home).Count);
    }
}
