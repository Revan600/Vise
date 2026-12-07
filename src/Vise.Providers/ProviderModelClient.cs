using System.Text.RegularExpressions;
using Vise.Abstractions.Models;
using Vise.Config.Providers;
using Vise.Providers.Http;
using Vise.Providers.Pricing;
using Vise.Providers.Wire;

namespace Vise.Providers;

/// <param name="note">Told when the provider refuses the reasoning field and requests go on without it.</param>
internal sealed partial class ProviderModelClient(
    ProviderSettings settings, string apiKey, IWireFormat wire, ProviderHttp http, ICostCalculator cost, string? session = null, Action<string>? note = null)
    : IModelClient
{
    // A client made without a session still has one id for its lifetime: an empty {session} header is refused (OpenCode).
    private readonly string session = session ?? "vise-" + Guid.NewGuid().ToString("N")[..12];

    // The provider refused the reasoning field once: every later request goes without it (a server or model that takes
    // none, where the style Vise picked by the server was wrong).
    private ProviderSettings? withoutReasoning;

    public string Provider => settings.Name;

    public string Model => settings.Model;

    public long WindowTokens => settings.WindowTokens;

    public long MaxOutputTokens => settings.MaxTokens;

    public async Task<ModelResponse> SendAsync(ModelRequest request, CancellationToken cancellationToken)
    {
        if (withoutReasoning is { } plain)
        {
            return await SendAsync(request, plain, cancellationToken);
        }

        try
        {
            return await SendAsync(request, settings, cancellationToken);
        }
        catch (ProviderException e) when (e.Failure != ProviderFailure.ContextTooLong && ThinkingStyles.Of(settings) != ThinkingStyle.None
            && ReasoningRefused().IsMatch(e.Message))
        {
            withoutReasoning = settings with { Thinking = ThinkingStyle.None };
            note?.Invoke($"{settings.Name} refused the reasoning field; its requests go without it from now on ({e.Message})");
            return await SendAsync(request, withoutReasoning, cancellationToken);
        }
    }

    private async Task<ModelResponse> SendAsync(ModelRequest request, ProviderSettings used, CancellationToken cancellationToken)
    {
        var body = wire.BuildRequest(request, used);
        var reply = await http.PostAsync(used.Name, () =>
        {
            var message = new HttpRequestMessage(HttpMethod.Post, used.Url) { Content = ProviderHttp.JsonContent(body) };
            message.Headers.UserAgent.ParseAdd(ProviderHeaders.UserAgent);
            wire.Authenticate(message, apiKey, used);
            foreach (var (name, value) in used.Headers ?? [])
            {
                // Vise's own headers (key and User-Agent): the file cannot replace them or send a second value.
                if (!ProviderHeaders.IsReserved(name))
                {
                    message.Headers.TryAddWithoutValidation(name, ProviderHeaders.Expand(value, session));
                }
            }

            return message;
        }, cancellationToken, wire.Fault);
        var response = wire.ParseResponse(reply);
        return response with { CostUsd = cost.Cost(response) };
    }

    // A 400 or 422 that names a reasoning field and says it is not taken: "Unrecognized request argument supplied:
    // reasoning_effort", "'reasoning_effort' is not supported with this model", "thinking: Extra inputs are not permitted".
    [GeneratedRegex(@"HTTP 4(00|22)\b(?=.*\b(reasoning\w*|thinking|output_config|budget_tokens|effort)\b)(?=.*(unrecogni[sz]ed|unknown|unsupported|not supported|not permitted|extra inputs|not allowed))",
        RegexOptions.IgnoreCase | RegexOptions.Singleline)]
    private static partial Regex ReasoningRefused();
}
