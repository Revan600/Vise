using System.Diagnostics;
using System.Text.Json.Nodes;
using Vise.Tools.Project;

namespace Vise.Tools.Tests;

public sealed class ProjectToolsTests : IDisposable
{
    private static readonly HashSet<string> BuiltIn = ["read", "edit"];
    private readonly string root = Directory.CreateTempSubdirectory("vise-tools-").FullName;
    private readonly List<string> warnings = [];

    private string ToolsDir => Path.Combine(root, ".vise", "tools");

    public void Dispose() => Directory.Delete(root, recursive: true);

    private void Tool(string name, JsonObject spec)
    {
        Directory.CreateDirectory(ToolsDir);
        File.WriteAllText(Path.Combine(ToolsDir, name + ".json"), spec.ToJsonString());
    }

    private static JsonObject Spec(JsonArray command, JsonArray? modes = null, bool? readOnly = null)
    {
        var spec = new JsonObject { ["description"] = "a test tool", ["command"] = command };
        if (modes is not null)
        {
            spec["modes"] = modes;
        }

        if (readOnly is { } value)
        {
            spec["readOnly"] = value;
        }

        return spec;
    }

    private IReadOnlyList<Abstractions.Tools.ITool> Load(string mode) =>
        ProjectTools.Load(Path.Combine(root, ".vise"), root, mode, new Dictionary<string, string>(), BuiltIn, warnings.Add);

    [Fact]
    public void Tools_are_offered_in_their_modes_and_unusable_files_are_left_out_with_a_reason()
    {
        Tool("hash", Spec(["git", "hash-object", "--stdin"]));
        Tool("research_only", Spec(["git", "--version"], modes: ["research"]));
        Tool("read", Spec(["git", "--version"]));
        Tool("Bad-Name", Spec(["git", "--version"]));
        Tool("writer", Spec(["git", "--version"], readOnly: false));
        Tool("odd_mode", Spec(["git", "--version"], modes: ["deploy"]));

        Assert.Equal(["hash"], Load("implement").Select(t => t.Schema.Name));
        Assert.Equal(["hash", "research_only"], Load("research").Select(t => t.Schema.Name));
        Assert.Equal(8, warnings.Count);
        Assert.Contains(warnings, w => w.Contains("name of a built-in tool", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Contains("lower case", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Contains("not supported", StringComparison.Ordinal));
        Assert.Contains(warnings, w => w.Contains("unknown mode 'deploy'", StringComparison.Ordinal));
    }

    [Fact]
    public async Task The_input_reaches_standard_input_and_standard_output_is_the_answer()
    {
        Tool("hash", Spec(["git", "hash-object", "--stdin"]));
        var input = new JsonObject { ["id"] = 44408 };

        var outcome = await Load("implement")[0].InvokeAsync(input, TestContext.Current.CancellationToken);

        Assert.False(outcome.IsError, outcome.Content);
        Assert.Equal(GitHash(input.ToJsonString()), outcome.Content.Trim());
    }

    [Fact]
    public async Task A_failing_program_is_an_error_with_its_exit_code_and_message()
    {
        Tool("broken", Spec(["git", "cat-file", "-t", "0000000000000000000000000000000000000001"]));

        var outcome = await Load("review")[0].InvokeAsync([], TestContext.Current.CancellationToken);

        Assert.True(outcome.IsError);
        Assert.StartsWith("broken exited ", outcome.Content, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_program_that_cannot_start_is_an_error()
    {
        Tool("missing", Spec(["no-such-program-for-vise-tests"]));

        var outcome = await Load("research")[0].InvokeAsync([], TestContext.Current.CancellationToken);

        Assert.True(outcome.IsError);
        Assert.Contains("cannot start", outcome.Content, StringComparison.Ordinal);
    }

    private string GitHash(string text)
    {
        using var git = Process.Start(new ProcessStartInfo("git", "hash-object --stdin")
        {
            RedirectStandardInput = true, RedirectStandardOutput = true, UseShellExecute = false, WorkingDirectory = root,
        })!;
        git.StandardInput.Write(text);
        git.StandardInput.Close();
        var hash = git.StandardOutput.ReadToEnd().Trim();
        git.WaitForExit();
        return hash;
    }
}
