using System.Text.Json.Nodes;
using Vise.Config.Paths;
using Vise.Config.Project;
using Vise.Config.Providers;
using Vise.Config.Validation;
using Vise.TestSupport;

namespace Vise.Config.Tests;

public sealed class ConfigInitTests
{
    [Fact]
    public void Project_writer_merges_valid_patch_and_refuses_unknown_keys()
    {
        using var dir = new TempWorkspace().With("vise.json", """{ "build": { "command": "dotnet build" } }""");

        var config = ProjectConfigWriter.Apply(dir.Root, new JsonObject
        {
            ["tests"] = new JsonObject { ["command"] = "dotnet test" },
        });

        Assert.Equal("dotnet build", config.Build!.Command);
        Assert.Equal("dotnet test", config.Tests!.Command);
        Assert.DoesNotContain("\r\n", File.ReadAllText(Path.Combine(dir.Root, "vise.json")));

        var before = File.ReadAllText(Path.Combine(dir.Root, "vise.json"));
        Assert.Throws<ConfigException>(() => ProjectConfigWriter.Apply(dir.Root, new JsonObject { ["unknownFlag"] = true }));
        Assert.Equal(before, File.ReadAllText(Path.Combine(dir.Root, "vise.json")));
    }

    [Fact]
    public void Project_writer_can_replace_entire_file_or_write_local_overrides()
    {
        using var dir = new TempWorkspace().With("vise.json", """{ "build": { "command": "old" }, "tests": { "command": "t1" } }""");

        ProjectConfigWriter.Apply(dir.Root, new JsonObject { ["tests"] = new JsonObject { ["command"] = "t2" } }, replace: true);
        Assert.Null(ProjectConfigLoader.Load(dir.Root).Build);
        Assert.Equal("t2", ProjectConfigLoader.Load(dir.Root).Tests!.Command);

        ProjectConfigWriter.Apply(dir.Root, new JsonObject { ["review"] = new JsonObject { ["provider"] = "rev" } }, local: true);
        Assert.Equal("rev", ProjectConfigLoader.Load(dir.Root).Review.Provider);
        Assert.True(File.Exists(Path.Combine(dir.Root, "local.json")));
    }

    [Fact]
    public void Provider_writer_upserts_and_removes_without_disturbing_other_entries()
    {
        using var home = new TempWorkspace();
        var user = new UserPaths(home.Root, home.Root);
        var first = new ProviderSettings { Name = "alpha", Api = ProviderApi.OpenAi, Url = "https://example.com/v1", Model = "m1", KeyEnv = "A_KEY" };
        var second = new ProviderSettings { Name = "beta", Api = ProviderApi.Anthropic, Url = "https://api.anthropic.com/v1/messages", Model = "m2", KeyEnv = "B_KEY" };

        ProviderCatalogWriter.Upsert(user.ProvidersFile, first);
        ProviderCatalogWriter.Upsert(user.ProvidersFile, second);
        ProviderCatalogWriter.Upsert(user.ProvidersFile, first with { Model = "m1-v2" });

        var loaded = ProviderCatalog.Load(user.ProvidersFile);
        Assert.Equal(2, loaded.Providers.Count);
        Assert.Equal("m1-v2", loaded.Get("alpha").Model);
        Assert.Equal("m2", loaded.Get("beta").Model);

        Assert.True(ProviderCatalogWriter.Remove(user.ProvidersFile, "ALPHA"));
        Assert.False(ProviderCatalogWriter.Remove(user.ProvidersFile, "missing"));
        Assert.Single(ProviderCatalog.Load(user.ProvidersFile).Providers);
    }

    [Fact]
    public void Provider_writer_stores_key_under_keys_folder_and_refuses_bad_names()
    {
        using var home = new TempWorkspace();
        var user = new UserPaths(home.Root, home.Root);

        var path = ProviderCatalogWriter.WriteKey(user, "openrouter", "  sk-test-123  \n");
        Assert.Equal("sk-test-123", File.ReadAllText(path).Trim());
        Assert.Throws<ConfigException>(() => ProviderCatalogWriter.WriteKey(user, "../escape", "sk-x"));
        Assert.Throws<ConfigException>(() => ProviderCatalogWriter.WriteKey(user, "openrouter", "   "));
    }

    [Fact]
    public void Validator_reports_missing_tests_bad_regex_and_missing_keys()
    {
        using var projectDir = new TempWorkspace();
        using var homeDir = new TempWorkspace();
        Directory.CreateDirectory(Path.Combine(projectDir.Root, ".vise"));
        var project = new ProjectPaths(projectDir.Root);
        var user = new UserPaths(homeDir.Root, homeDir.Root);

        var (_, projectIssues) = ConfigValidator.ValidateProject(project);
        Assert.Contains(projectIssues, i => i.Code == "missing_tests" && i.Severity == ConfigValidator.Error);

        var (_, providerIssues) = ConfigValidator.ValidateProviders(user, _ => null);
        Assert.Contains(providerIssues, i => i.Code == "missing_providers");

        ProjectConfigWriter.Apply(project.ViseDir, new JsonObject
        {
            ["tests"] = new JsonObject
            {
                ["command"] = "test",
                ["selection"] = new JsonObject { ["names"] = "methods" },
                ["results"] = new JsonObject { ["format"] = "lines", ["passPattern"] = "no-group" },
                ["files"] = new JsonArray("tests/**"),
            },
            ["history"] = new JsonObject { ["keepTokens"] = 40000, ["windowTokens"] = 32000, ["triggerTokens"] = 180000, ["compact"] = new JsonObject { ["tailTurns"] = 0 } },
        });
        ProviderCatalogWriter.Upsert(user.ProvidersFile, new ProviderSettings
        {
            Name = "ds",
            Api = ProviderApi.OpenAi,
            Url = "https://openrouter.ai/api/v1/chat/completions",
            Model = "deepseek/deepseek-chat",
            KeyEnv = "OR_KEY",
            WindowTokens = 32_768,
        });

        var (catalog, pIssues) = ConfigValidator.ValidateProviders(user, _ => null);
        Assert.NotNull(catalog);
        Assert.Contains(pIssues, i => i.Code == "missing_api_key");

        var (_, issues2) = ConfigValidator.ValidateProject(project, catalog, new ApiKeyResolver(user, _ => "sk-ok"));
        Assert.Contains(issues2, i => i.Code == "missing_regex_group");
        Assert.Contains(issues2, i => i.Code == "invalid_window_tokens");
        Assert.Contains(issues2, i => i.Code == "unused_history_keys" && i.Severity == ConfigValidator.Warning);
        Assert.Contains(issues2, i => i.Code == "invalid_compact" && i.Path == "history.compact" && i.Message.Contains("(it has 0, 30000 and 0.95)", StringComparison.Ordinal));
        Assert.Contains(issues2, i => i.Code == "invalid_selection_names" && i.Path == "tests.selection.names");
        // The machine's provider with a window the project's kept tokens would fill: a warning, not an error for every project.
        Assert.Contains(issues2, i => i.Code == "window_under_kept_tokens" && i.Severity == ConfigValidator.Warning && i.Path == "providers.ds.windowTokens");
    }

    [Fact]
    public void Validator_passes_cleanly_for_complete_configuration()
    {
        using var projectDir = new TempWorkspace();
        using var homeDir = new TempWorkspace();
        Directory.CreateDirectory(Path.Combine(projectDir.Root, ".vise"));
        var project = new ProjectPaths(projectDir.Root);
        var user = new UserPaths(homeDir.Root, homeDir.Root);

        ProviderCatalogWriter.Upsert(user.ProvidersFile, new ProviderSettings
        {
            Name = "ds",
            Api = ProviderApi.OpenAi,
            Url = "https://openrouter.ai/api/v1/chat/completions",
            Model = "deepseek/deepseek-chat",
            KeyEnv = "OR_KEY",
        });
        ProjectConfigWriter.Apply(project.ViseDir, new JsonObject
        {
            ["tests"] = new JsonObject { ["command"] = "dotnet test", ["files"] = new JsonArray("tests/**") },
            ["review"] = new JsonObject { ["provider"] = "ds" },
        });

        var (catalog, pIssues) = ConfigValidator.ValidateProviders(user, k => k == "OR_KEY" ? "sk-ok" : null);
        Assert.Empty(pIssues);
        var (_, projectIssues) = ConfigValidator.ValidateProject(project, catalog, new ApiKeyResolver(user, k => k == "OR_KEY" ? "sk-ok" : null));
        Assert.Empty(projectIssues);
    }

    [Fact]
    public void Validator_checks_tree_mount_paths_overlaps_and_shadowing()
    {
        using var projectDir = new TempWorkspace().With("third_party/existing/a.txt", "a");
        using var external = new TempWorkspace();
        Directory.CreateDirectory(Path.Combine(projectDir.Root, ".vise"));
        var project = new ProjectPaths(projectDir.Root);

        ProjectConfigWriter.Apply(project.ViseDir, new JsonObject
        {
            ["trees"] = new JsonObject
            {
                ["../escape"] = external.Root,
                ["third_party/blink"] = external.Root,
                ["third_party/blink/core"] = external.Root,
                ["third_party/existing"] = external.Root,
            },
        });

        var (_, issues) = ConfigValidator.ValidateProject(project);

        Assert.Contains(issues, i => i.Code == "invalid_tree_mount" && i.Severity == ConfigValidator.Error);
        Assert.Contains(issues, i => i.Code == "overlapping_tree_mount" && i.Severity == ConfigValidator.Error);
        Assert.Contains(issues, i => i.Code == "shadowed_tree_mount" && i.Severity == ConfigValidator.Warning);
    }
}
