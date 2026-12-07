using System.Text.Json.Nodes;

namespace Vise.Config.Init;

/// <summary>Starter <c>.vise/vise.json</c> presets for common stacks and fast root-marker detection.</summary>
public static class ProjectPresets
{
    public static readonly IReadOnlyList<string> Names = ["dotnet", "node", "python", "rust", "go"];

    public static JsonObject Get(string name) => name.ToLowerInvariant() switch
    {
        "dotnet" => new JsonObject
        {
            ["build"] = new JsonObject { ["command"] = "dotnet build -c Release" },
            ["tests"] = new JsonObject
            {
                ["command"] = "dotnet test {selection} -c Release --no-build --logger \"trx\" --results-directory {results}",
                ["selection"] = new JsonObject
                {
                    ["format"] = "--filter \"{items}\"",
                    ["item"] = "FullyQualifiedName~{name}",
                    ["separator"] = "|",
                },
                ["results"] = new JsonObject { ["format"] = "trx", ["files"] = "**/*.trx" },
                ["files"] = new JsonArray("tests/**", "**/*Tests*/**", "**/*Tests.cs"),
            },
        },
        "node" => new JsonObject
        {
            ["tests"] = new JsonObject
            {
                ["command"] = "npm test -- {selection}",
                ["results"] = new JsonObject { ["format"] = "exit-code" },
                ["files"] = new JsonArray("test/**", "tests/**", "**/*.test.*", "**/*.spec.*"),
            },
        },
        "python" => new JsonObject
        {
            ["tests"] = new JsonObject
            {
                ["command"] = "pytest {selection} --junitxml={results}/junit.xml",
                ["selection"] = new JsonObject
                {
                    ["format"] = "-k \"{items}\"",
                    ["item"] = "{name}",
                    ["separator"] = " or ",
                },
                ["results"] = new JsonObject { ["format"] = "junit", ["files"] = "**/*.xml" },
                ["files"] = new JsonArray("tests/**", "**/test_*.py", "**/*_test.py"),
            },
        },
        "rust" => new JsonObject
        {
            ["build"] = new JsonObject { ["command"] = "cargo test --no-run" },
            ["tests"] = new JsonObject
            {
                ["command"] = "cargo test {selection}",
                ["results"] = new JsonObject { ["format"] = "exit-code" },
                ["files"] = new JsonArray("tests/**", "**/*_test.rs"),
            },
        },
        "go" => new JsonObject
        {
            ["build"] = new JsonObject { ["command"] = "go build ./..." },
            ["tests"] = new JsonObject
            {
                ["command"] = "go test ./... {selection}",
                ["selection"] = new JsonObject
                {
                    ["format"] = "-run \"^({items})\"",
                    ["item"] = "{name}",
                    ["separator"] = "|",
                },
                ["results"] = new JsonObject { ["format"] = "exit-code" },
                ["files"] = new JsonArray("**/*_test.go"),
            },
        },
        _ => throw new ConfigException($"unknown preset '{name}'; known: {string.Join(", ", Names)}"),
    };

    /// <summary>Inspects top-level repository markers and returns matching preset names in priority order.</summary>
    public static IReadOnlyList<string> Detect(string projectRoot)
    {
        if (!Directory.Exists(projectRoot))
        {
            return [];
        }

        var found = new List<string>();
        if (HasAny(projectRoot, "*.slnx", "*.sln", "*.csproj") || HasDotNetUnderSrc(projectRoot))
        {
            found.Add("dotnet");
        }

        if (File.Exists(Path.Combine(projectRoot, "package.json")))
        {
            found.Add("node");
        }

        if (File.Exists(Path.Combine(projectRoot, "pyproject.toml"))
            || File.Exists(Path.Combine(projectRoot, "pytest.ini"))
            || File.Exists(Path.Combine(projectRoot, "setup.py"))
            || File.Exists(Path.Combine(projectRoot, "requirements.txt")))
        {
            found.Add("python");
        }

        if (File.Exists(Path.Combine(projectRoot, "Cargo.toml")))
        {
            found.Add("rust");
        }

        if (File.Exists(Path.Combine(projectRoot, "go.mod")))
        {
            found.Add("go");
        }

        return found;
    }

    private static bool HasAny(string folder, params string[] patterns) =>
        patterns.Any(p => Directory.EnumerateFiles(folder, p, SearchOption.TopDirectoryOnly).Any());

    private static bool HasDotNetUnderSrc(string projectRoot)
    {
        var src = Path.Combine(projectRoot, "src");
        return Directory.Exists(src)
            && Directory.EnumerateDirectories(src).Any(d => Directory.EnumerateFiles(d, "*.csproj", SearchOption.TopDirectoryOnly).Any());
    }
}
