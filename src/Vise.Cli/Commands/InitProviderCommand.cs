using System.CommandLine;
using System.Text.Json;
using Vise.Cli.Init;
using Vise.Cli.Running;
using Vise.Config;
using Vise.Config.Paths;
using Vise.Config.Providers;

namespace Vise.Cli.Commands;

/// <summary><c>vise init provider</c>: add, update, or remove a provider in <c>~/.vise/providers.json</c> and store keys safely.</summary>
internal static class InitProviderCommand
{
    public static Command Create()
    {
        var name = new Option<string>("--name") { Description = "Unique provider name.", Required = true };
        var api = new Option<string?>("--api") { Description = "Wire protocol: openAi or anthropic." };
        var url = new Option<string?>("--url") { Description = "Endpoint URL (Messages or chat completions)." };
        var model = new Option<string?>("--model") { Description = "Model identifier." };
        var thinking = new Option<string?>("--thinking") { Description = "Reasoning style: none, effort, budget, openRouter, reasoningEffort." };
        var effort = new Option<string?>("--effort") { Description = "Effort level: off, low, medium, high, max." };
        var maxTokens = new Option<int?>("--max-tokens") { Description = "Maximum output tokens per reply." };
        var keyEnv = new Option<string?>("--key-env") { Description = "Environment variable holding the API key." };
        var keyFile = new Option<string?>("--key-file") { Description = "File holding the API key." };
        var keyStdin = new Option<bool>("--key-stdin") { Description = "Read the API key from stdin and save it under ~/.vise/keys/<name>." };
        var promptCache = new Option<bool?>("--prompt-cache") { Description = "Anthropic: emit cache_control breakpoints." };
        var reviewOnly = new Option<bool?>("--review-only") { Description = "Restrict provider to reviews only." };
        var maxConcurrent = new Option<int?>("--max-concurrent") { Description = "Maximum concurrent runs on this machine (0 unlimited)." };
        var remove = new Option<bool>("--remove") { Description = "Remove the named provider from providers.json." };
        var json = new Option<bool>("--json") { Description = "Print machine-readable JSON." };

        var command = new Command("provider", "Add, update, or remove a model provider in ~/.vise/providers.json.")
        {
            name, api, url, model, thinking, effort, maxTokens, keyEnv, keyFile, keyStdin, promptCache, reviewOnly, maxConcurrent, remove, json,
        };

        command.SetAction((result, _) => CommandErrors.GuardAsync(() =>
        {
            var user = UserPaths.FromEnvironment();
            var providerName = result.GetValue(name)!;
            var asJson = result.GetValue(json);

            if (result.GetValue(remove))
            {
                var removed = ProviderCatalogWriter.Remove(user.ProvidersFile, providerName);
                Emit(asJson, new ProviderCommandResult("remove", user.ProvidersFile, null, null, removed));
                return Task.FromResult(removed ? 0 : 1);
            }

            string? keyPath = null;
            if (result.GetValue(keyStdin))
            {
                keyPath = ProviderCatalogWriter.WriteKey(user, providerName, Console.In.ReadToEnd());
            }

            var existing = FindExisting(user.ProvidersFile, providerName);
            var hasSettingsUpdate = result.GetValue(api) is not null
                || result.GetValue(url) is not null
                || result.GetValue(model) is not null
                || result.GetValue(thinking) is not null
                || result.GetValue(effort) is not null
                || result.GetValue(maxTokens) is not null
                || result.GetValue(keyEnv) is not null
                || result.GetValue(keyFile) is not null
                || result.GetValue(promptCache) is not null
                || result.GetValue(reviewOnly) is not null
                || result.GetValue(maxConcurrent) is not null;

            ProviderSettings saved;
            string action;
            if (existing is not null && !hasSettingsUpdate && keyPath is not null)
            {
                saved = existing;
                action = "key_updated";
            }
            else
            {
                var resolvedApi = result.GetValue(api) is { Length: > 0 } rawApi
                    ? ParseEnum<ProviderApi>(rawApi, "api")
                    : existing?.Api ?? throw new ConfigException($"provider '{providerName}': --api is required for a new provider (openAi or anthropic)");
                var resolvedUrl = result.GetValue(url)
                    ?? existing?.Url ?? throw new ConfigException($"provider '{providerName}': --url is required for a new provider");
                var resolvedModel = result.GetValue(model)
                    ?? existing?.Model ?? throw new ConfigException($"provider '{providerName}': --model is required for a new provider");

                var updated = existing is not null
                    ? existing with
                    {
                        Api = resolvedApi,
                        Url = resolvedUrl,
                        Model = resolvedModel,
                        KeyEnv = result.GetValue(keyEnv) ?? existing.KeyEnv,
                        KeyFile = result.GetValue(keyFile) ?? existing.KeyFile,
                    }
                    : new ProviderSettings
                    {
                        Name = providerName,
                        Api = resolvedApi,
                        Url = resolvedUrl,
                        Model = resolvedModel,
                        KeyEnv = result.GetValue(keyEnv),
                        KeyFile = result.GetValue(keyFile),
                    };

                if (result.GetValue(thinking) is { Length: > 0 } rawThinking)
                {
                    updated.Thinking = ParseEnum<ThinkingStyle>(rawThinking, "thinking");
                }

                if (result.GetValue(effort) is { Length: > 0 } rawEffort)
                {
                    updated.Effort = rawEffort;
                }

                if (result.GetValue(maxTokens) is { } mt)
                {
                    updated.MaxTokens = mt;
                }

                if (result.GetValue(promptCache) is { } pc)
                {
                    updated.PromptCache = pc;
                }

                if (result.GetValue(reviewOnly) is { } ro)
                {
                    updated.ReviewOnly = ro;
                }

                if (result.GetValue(maxConcurrent) is { } mc)
                {
                    updated.MaxConcurrent = mc;
                }

                ProviderCatalogWriter.Upsert(user.ProvidersFile, updated);
                saved = updated;
                action = existing is null ? "added" : "updated";
            }

            var keys = new ApiKeyResolver(user, Environment.GetEnvironmentVariable);
            var summary = InitInspector.Summarize(saved, keys);
            Emit(asJson, new ProviderCommandResult(action, user.ProvidersFile, keyPath, summary));
            return Task.FromResult(0);
        }));

        return command;
    }

    private static ProviderSettings? FindExisting(string providersPath, string name)
    {
        if (!File.Exists(providersPath))
        {
            return null;
        }

        return ProviderCatalog.Load(providersPath).Providers
            .FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase));
    }

    private static TEnum ParseEnum<TEnum>(string raw, string flag) where TEnum : struct, Enum =>
        Enum.TryParse<TEnum>(raw, ignoreCase: true, out var parsed)
            ? parsed
            : throw new ConfigException($"unknown --{flag} '{raw}'; known: {string.Join(", ", Enum.GetNames<TEnum>().Select(n => char.ToLowerInvariant(n[0]) + n[1..]))}");

    private static void Emit(bool asJson, ProviderCommandResult output)
    {
        if (asJson)
        {
            Console.WriteLine(JsonSerializer.Serialize(output, InitJsonContext.Default.ProviderCommandResult));
            return;
        }

        if (output.Action == "remove")
        {
            Console.WriteLine(output.Removed ? $"removed provider from {output.ProvidersPath}" : "provider not found");
            return;
        }

        var keyNote = output.Provider?.HasKey == true ? "key ok" : "no key yet";
        Console.WriteLine($"{output.Action} provider '{output.Provider?.Name}' ({output.Provider?.Model}, {keyNote}) in {output.ProvidersPath}");
    }
}
