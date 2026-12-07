using Vise.Config.Paths;
using Vise.Config.Providers;

namespace Vise.Config.Tests;

public sealed class ProviderConfigTests : IDisposable
{
    private readonly string home = Directory.CreateTempSubdirectory("vise-config-").FullName;

    public void Dispose() => Directory.Delete(home, recursive: true);

    private string WriteProviders(string json)
    {
        var path = Path.Combine(home, "providers.json");
        File.WriteAllText(path, json);
        return path;
    }

    [Fact]
    public void Catalog_reads_enums_routing_and_prices()
    {
        var path = WriteProviders("""
            {
              // comments are allowed
              "providers": [
                {"name": "or", "api": "openAi", "url": "https://x", "model": "m", "thinking": "openRouter",
                 "routing": {"order": ["a"]}, "price": {"input": 0.1, "cacheRead": 0.01, "cacheWrite": 0, "output": 0.4}},
              ]
            }
            """);

        var provider = ProviderCatalog.Load(path).Get("OR");

        Assert.Equal(ProviderApi.OpenAi, provider.Api);
        Assert.Equal(ThinkingStyle.OpenRouter, provider.Thinking);
        Assert.Equal("a", provider.Routing!["order"]![0]!.GetValue<string>());
        Assert.Equal(0.4, provider.Price!.Output);
    }

    [Fact]
    public void An_effort_in_any_case_is_kept_in_lower_case()
    {
        var path = WriteProviders("""{"providers": [{"name": "a", "api": "openai", "url": "u", "model": "m", "effort": "Max"}]}""");

        Assert.Equal("max", ProviderCatalog.Load(path).Get("a").Effort);
    }

    [Fact]
    public void Missing_settings_keep_their_defaults()
    {
        var path = WriteProviders("""{"providers": [{"name": "a", "api": "anthropic", "url": "u", "model": "m"}]}""");

        var provider = ProviderCatalog.Load(path).Get("a");

        Assert.Equal(32_000, provider.MaxTokens);
        // No effort, no reasoning field; with one, Vise picks the field by the API and server.
        Assert.Null(provider.Effort);
        Assert.Equal(ThinkingStyle.Auto, provider.Thinking);
        Assert.Equal(ThinkingStyle.None, ThinkingStyles.Of(provider));
        Assert.True(provider.Enabled);
    }

    [Fact]
    public void An_unknown_provider_names_the_known_ones()
    {
        var path = WriteProviders("""{"providers": [{"name": "a", "api": "anthropic", "url": "u", "model": "m"}]}""");

        var error = Assert.Throws<ConfigException>(() => ProviderCatalog.Load(path).Get("b"));

        Assert.Contains("known: a", error.Message);
    }

    [Fact]
    public void Key_comes_from_the_environment_first_then_the_key_file()
    {
        var paths = new UserPaths(home, home);
        Directory.CreateDirectory(Path.Combine(home, "keys"));
        File.WriteAllText(Path.Combine(home, "keys", "p"), " from-file \n");
        var provider = new ProviderSettings { Name = "p", Api = ProviderApi.OpenAi, Url = "u", Model = "m", KeyEnv = "P_KEY" };

        Assert.Equal("from-env", new ApiKeyResolver(paths, v => v == "P_KEY" ? "from-env" : null).Resolve(provider));
        Assert.Equal("from-file", new ApiKeyResolver(paths, _ => null).Resolve(provider));
    }

    [Fact]
    public void A_missing_key_is_a_config_error_that_names_where_to_put_it()
    {
        var provider = new ProviderSettings { Name = "p", Api = ProviderApi.OpenAi, Url = "u", Model = "m" };

        var error = Assert.Throws<ConfigException>(() => new ApiKeyResolver(new UserPaths(home, home), _ => null).Resolve(provider));

        Assert.Contains(Path.Combine(home, "keys", "p"), error.Message);
    }
}
