using System.Text.Json.Nodes;
using Vise.Config.Json;
using Vise.Config.Project;
using Vise.Config.Validation;

namespace Vise.Config.Init;

/// <summary>Built-in JSON Schemas (Draft 2020-12) for <c>.vise/vise.json</c> and <c>~/.vise/providers.json</c>.</summary>
public static class InitSchemas
{
    private const string Draft2020 = "https://json-schema.org/draft/2020-12/schema";

    public static string Format(string target) => target.ToLowerInvariant() switch
    {
        "project" => JsonFiles.Format(Project()),
        "providers" => JsonFiles.Format(Providers()),
        "all" => JsonFiles.Format(new JsonObject { ["project"] = Project(), ["providers"] = Providers() }),
        _ => throw new ConfigException($"unknown schema '{target}'; known: project, providers, all"),
    };

    public static JsonObject Project() => new()
    {
        ["$schema"] = Draft2020,
        ["title"] = "Vise project configuration (.vise/vise.json)",
        ["type"] = "object",
        ["additionalProperties"] = false,
        ["properties"] = new JsonObject
        {
            ["environment"] = Prop("string", "Active environment name from environments.", "local"),
            ["environments"] = new JsonObject
            {
                ["type"] = "object",
                ["description"] = "Named build/test environments (local, script, or ssh).",
                ["additionalProperties"] = EnvironmentSchema(),
            },
            ["build"] = Obj("Optional build command run before tests.", ["command"], new JsonObject
            {
                ["command"] = Prop("string", "Shell command that builds the project."),
                ["timeoutMinutes"] = Prop("number", "Hard timeout in minutes.", 30),
                ["silenceMinutes"] = Prop("number", "Stop after this many silent minutes.", 10),
            }),
            ["tests"] = Obj("Test runner configuration.", ["command"], new JsonObject
            {
                ["command"] = Prop("string", "Test command; {selection} expands to selected tests and {results} to a fresh folder."),
                ["selection"] = Obj("How test names expand into {selection}.", [], new JsonObject
                {
                    ["format"] = Prop("string", "Wrapper around {items}.", "{items}"),
                    ["item"] = Prop("string", "Per-test template using {name}.", "{name}"),
                    ["separator"] = Prop("string", "Separator between items.", " "),
                    ["namePattern"] = Prop("string", "Allowed regex for test names passed by the agent."),
                    ["names"] = EnumProp(SelectionConfig.NameKinds, "What the runner selects by: any (tests or classes) or classes (whole classes only).",
                        SelectionConfig.AnyNames),
                }),
                ["defaultSelection"] = ArrayProp("string", "Selection used when run_tests names no tests; empty runs the full suite."),
                ["results"] = Obj("Test result parser.", [], new JsonObject
                {
                    ["format"] = EnumProp(ConfigValidator.ResultFormats, "Result parser format.", "exit-code"),
                    ["files"] = Prop("string", "Glob of result files under {results} for trx/junit/xunit."),
                    ["passPattern"] = Prop("string", "Regex with (?<name>...) group for lines format."),
                    ["failPattern"] = Prop("string", "Regex with (?<name>...) and optional (?<message>...) groups for lines format."),
                }),
                ["timeoutMinutes"] = Prop("number", "Hard timeout in minutes.", 30),
                ["silenceMinutes"] = Prop("number", "Stop after this many silent minutes.", 10),
                ["baseCheck"] = Prop("boolean", "Run brief-named tests on base before step 1.", true),
                ["files"] = ArrayProp("string", "Globs identifying test files for the test-changes gate."),
                ["assertionPattern"] = Prop("string", "Regex identifying assertion lines."),
                ["skipPattern"] = Prop("string", "Regex identifying skipped/disabled tests."),
                ["oppositePairs"] = new JsonObject
                {
                    ["type"] = "array",
                    ["description"] = "Pairs of regexes treated as opposite assertions.",
                    ["items"] = new JsonObject { ["type"] = "array", ["items"] = new JsonObject { ["type"] = "string" }, ["minItems"] = 2, ["maxItems"] = 2 },
                },
            }),
            ["gates"] = ArrayProp("string", "Ordered done gates: red-tests, full-run, test-changes, do-not-touch, review."),
            ["review"] = Obj("Blind review gate settings.", [], new JsonObject
            {
                ["provider"] = Prop("string", "Reviewer provider name from ~/.vise/providers.json."),
                ["rounds"] = Prop("integer", "Maximum review rounds before blocking.", 3),
                ["pack"] = Prop("boolean", "Collect structural fact pack for the reviewer.", true),
                ["continueSession"] = Prop("boolean", "Continue the reviewer's conversation across rounds, showing only the delta.", true),
                ["deltaPreloadChars"] = Prop("integer", "Budget for preloading changed definitions of the round 2+ delta diff when continuing a session (0 disables).", 20_000),
            }),
            ["code"] = Obj("Code index settings.", [], new JsonObject
            {
                ["fallbackEncodings"] = ArrayProp("string", "Encodings tried after UTF-8 (e.g. gb18030)."),
                ["cacheLimitMegabytes"] = Prop("integer", "LRU cache limit for stored code indexes in MB.", 1024),
            }),
            ["trees"] = new JsonObject
            {
                ["type"] = "object",
                ["description"] = "Read-only reference trees overlaid into the workspace: mount path (relative to workspace root) to external folder.",
                ["additionalProperties"] = new JsonObject { ["type"] = "string" },
            },
            ["prompts"] = Obj("Prompt preprocessing and preloading.", [], new JsonObject
            {
                ["includeRoots"] = ArrayProp("string", "Extra folders allowed for @file.md includes."),
                ["maxDepth"] = Prop("integer", "Maximum @include nesting depth.", 8),
                ["maxChars"] = Prop("integer", "Maximum expanded prompt size in characters.", 400_000),
                ["preloadChars"] = Prop("integer", "Budget for preloaded brief-mentioned code before step 1 (0 disables).", 60_000),
                ["preloadMapChars"] = Prop("integer", "Budget for symbol map after preloaded code (0 disables).", 4_000),
                ["preloadMapCommonNames"] = Prop("integer", "Skip names defined in more than this many places (0 follows all).", 3),
                ["terse"] = Prop("boolean", "Ask the model to keep private reasoning concise.", false),
                ["batchNudge"] = Prop("boolean", "Remind the model to batch repeated single calls.", false),
            }),
            ["history"] = Obj("Conversation trimming.", [], new JsonObject
            {
                ["trim"] = new JsonObject
                {
                    ["description"] = "When old read-only tool results become stubs: window (only to fit the model's window) or off; true and false mean window and off.",
                    ["oneOf"] = new JsonArray(
                        new JsonObject { ["type"] = "string", ["enum"] = new JsonArray([.. HistoryTrimConverter.Names.Select(n => (JsonNode)n)]) },
                        new JsonObject { ["type"] = "boolean" }),
                    ["default"] = "window",
                },
                ["keepTokens"] = Prop("integer", "Newest tool results kept whole, in tokens.", 40_000),
                ["windowTokens"] = Prop("integer", "Model context window in tokens (0 unknown); forces trim within keepTokens of it.", 0),
                ["compact"] = Obj("Compaction near the window: the model's notes replace the conversation instead of cut results.", [], new JsonObject
                {
                    ["enabled"] = Prop("boolean", "Compact as the last measure before the model's window, when trims leave too much.", true),
                    ["tailTurns"] = Prop("integer", "Model turns kept verbatim after the notes.", 4),
                    ["tailTokens"] = Prop("integer", "Most tokens the kept turns may take; fewer turns are kept past it.", 30_000),
                    ["windowShare"] = Prop("number", "Share of the window the prompt and an answer's room fill when a compaction starts.", 0.95),
                    ["keepReasoning"] = Prop("boolean", "Carry the kept turns' reasoning.", false),
                }),
            }),
            ["tools"] = Obj("Built-in tool customization.", [], new JsonObject
            {
                ["disable"] = ArrayProp("string", "Built-in tool names to exclude."),
                ["describe"] = new JsonObject
                {
                    ["type"] = "object",
                    ["description"] = "Per-tool description replacement or appended note.",
                    ["additionalProperties"] = Obj("Tool description override.", [], new JsonObject
                    {
                        ["description"] = Prop("string", "Replaces the tool description."),
                        ["note"] = Prop("string", "Appended to the tool description."),
                    }),
                },
                ["read"] = Obj("Read tool options.", [], new JsonObject
                {
                    ["outlineOverChars"] = Prop("integer", "Whole-file reads larger than this return an outline.", 12_000),
                    ["outlineLineChars"] = Prop("integer", "Maximum characters per outline line (0 unlimited).", 180),
                }),
                ["grep"] = Obj("Grep tool options.", [], new JsonObject
                {
                    ["maxPerFile"] = Prop("integer", "Maximum matches per file.", 20),
                    ["budgetChars"] = Prop("integer", "Maximum grep answer size in characters.", 8_000),
                    ["maxContext"] = Prop("integer", "Maximum context lines.", 20),
                    ["maxLineChars"] = Prop("integer", "Maximum characters per output line.", 300),
                    ["symbolCards"] = Prop("boolean", "Group identifier matches into symbol cards.", true),
                    ["cardUses"] = Prop("integer", "Maximum uses listed per symbol card.", 10),
                    ["cardMentions"] = Prop("integer", "Maximum mentions listed per symbol card.", 6),
                }),
            }),
        },
    };

    public static JsonObject Providers() => new()
    {
        ["$schema"] = Draft2020,
        ["title"] = "Vise providers configuration (~/.vise/providers.json)",
        ["type"] = "object",
        ["additionalProperties"] = false,
        ["required"] = new JsonArray("providers"),
        ["properties"] = new JsonObject
        {
            ["providers"] = new JsonObject
            {
                ["type"] = "array",
                ["description"] = "Configured model endpoints.",
                ["items"] = Obj("One model provider.", ["name", "api", "url", "model"], new JsonObject
                {
                    ["name"] = Prop("string", "Unique provider name used in --provider and review.provider."),
                    ["api"] = EnumProp(["anthropic", "openAi"], "Wire protocol."),
                    ["url"] = Prop("string", "Endpoint URL (Messages or chat completions)."),
                    ["model"] = Prop("string", "Model identifier sent to the endpoint."),
                    ["thinking"] = EnumProp(["auto", "none", "effort", "budget", "adaptive", "openRouter", "reasoningEffort", "standard"],
                        "Which field carries effort; auto picks it by the API and server.", "auto"),
                    ["effort"] = EnumProp(["off", "low", "medium", "high", "max"], "Reasoning effort level; unset sends no reasoning field."),
                    ["maxTokens"] = Prop("integer", "Maximum output tokens per reply.", 32_000),
                    ["windowTokens"] = Prop("integer", "The model's context window in tokens, prompt and answer together; 0 unknown.", 0),
                    ["bearer"] = Prop("boolean", "Anthropic: send key as Authorization Bearer header too.", false),
                    ["keyEnv"] = Prop("string", "Environment variable holding the API key."),
                    ["keyFile"] = Prop("string", "File holding the API key (default ~/.vise/keys/<name>)."),
                    ["headers"] = new JsonObject { ["type"] = "object", ["additionalProperties"] = new JsonObject { ["type"] = "string" } },
                    ["promptCache"] = Prop("boolean", "Anthropic: emit cache_control breakpoints.", false),
                    ["routing"] = new JsonObject { ["type"] = "object", ["description"] = "OpenRouter provider routing object (supports autoOrder)." },
                    ["price"] = Obj("Fallback USD per million tokens when replies carry no cost.", ["input", "cacheRead", "cacheWrite", "output"], new JsonObject
                    {
                        ["input"] = Prop("number", "Uncached input USD per 1M tokens."),
                        ["cacheRead"] = Prop("number", "Cache read USD per 1M tokens."),
                        ["cacheWrite"] = Prop("number", "Cache write USD per 1M tokens."),
                        ["output"] = Prop("number", "Output USD per 1M tokens."),
                        ["peakUtc"] = Prop("string", "Peak hours in UTC, e.g. \"Mon-Fri 01:00-04:00,06:00-10:00\"; outside them prices are multiplied by offPeakFactor."),
                        ["offPeakFactor"] = Prop("number", "Price factor outside peakUtc.", 1),
                    }),
                    ["enabled"] = Prop("boolean", "Whether the pool may select this provider.", true),
                    ["weight"] = Prop("integer", "Relative selection weight in the pool.", 1),
                    ["maxConcurrent"] = Prop("integer", "Maximum concurrent runs on this machine (0 unlimited).", 0),
                    ["reviewOnly"] = Prop("boolean", "Use only for reviews, never as implementer or pool fallback.", false),
                    ["rpm"] = Prop("integer", "Requests per minute limit (0 unlimited).", 0),
                    ["tpm"] = Prop("integer", "Input tokens per minute limit (0 unlimited).", 0),
                    ["rpd"] = Prop("integer", "Requests per UTC day limit (0 unlimited).", 0),
                    ["tpmCountsCached"] = Prop("boolean", "Count cached input tokens toward tpm.", true),
                }),
            },
            ["pool"] = Obj("Provider failover and cooldown settings.", [], new JsonObject
            {
                ["switchAfter"] = Prop("integer", "Consecutive failures before switching provider (0 disables).", 3),
                ["cooldownMinutes"] = Prop("number", "Cooldown after transient failures in minutes.", 15),
                ["accountCooldownMinutes"] = Prop("number", "Cooldown after quota/billing/key errors in minutes.", 60),
            }),
        },
    };

    private static JsonObject EnvironmentSchema() => Obj("Build/test environment.", [], new JsonObject
    {
        ["kind"] = EnumProp(ConfigValidator.EnvironmentKinds, "Environment type.", "local"),
        ["buildArea"] = Prop("string", "Folder where changes are applied (relative to root for local; remote path for ssh).", "."),
        ["buildAreas"] = ArrayProp("string", "Local, instead of buildArea: several build folders (a worktree each); every build takes a free one."),
        ["watchSources"] = Prop("boolean", "Local: capture generated source files written by build.", true),
        ["ignoreWritten"] = ArrayProp("string", "Local: globs of build-written files to ignore."),
        ["script"] = Prop("string", "Script environment command with {session}, {environment}, {project}, {run}, {changes}, {results}."),
        ["host"] = Prop("string", "SSH host."),
        ["port"] = Prop("integer", "SSH port.", 22),
        ["user"] = Prop("string", "SSH user."),
        ["keyFile"] = Prop("string", "SSH private key path."),
        ["hostKey"] = Prop("string", "Pinned SSH host key (SHA256:...)."),
        ["sync"] = EnumProp(ConfigValidator.SshSyncModes, "SSH base sync mode.", "none"),
    });

    private static JsonObject Obj(string description, string[] required, JsonObject properties)
    {
        var obj = new JsonObject
        {
            ["type"] = "object",
            ["description"] = description,
            ["additionalProperties"] = false,
            ["properties"] = properties,
        };
        if (required.Length > 0)
        {
            obj["required"] = new JsonArray([.. required.Select(r => (JsonNode?)JsonValue.Create(r))]);
        }

        return obj;
    }

    private static JsonObject Prop(string type, string description, JsonNode? defaultValue = null)
    {
        var prop = new JsonObject { ["type"] = type, ["description"] = description };
        if (defaultValue is not null)
        {
            prop["default"] = defaultValue;
        }

        return prop;
    }

    private static JsonObject EnumProp(IEnumerable<string> values, string description, string? defaultValue = null)
    {
        var arr = new JsonArray([.. values.Select(v => (JsonNode?)JsonValue.Create(v))]);
        var prop = new JsonObject { ["type"] = "string", ["enum"] = arr, ["description"] = description };
        if (defaultValue is not null)
        {
            prop["default"] = defaultValue;
        }

        return prop;
    }

    private static JsonObject ArrayProp(string itemType, string description) => new()
    {
        ["type"] = "array",
        ["description"] = description,
        ["items"] = new JsonObject { ["type"] = itemType },
    };
}
