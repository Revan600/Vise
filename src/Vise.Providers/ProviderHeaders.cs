using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Vise.Providers;

/// <summary>
/// The extra headers of a provider (<c>headers</c> in providers.json), their placeholders filled for each request:
/// <c>{session}</c> the run's session id (the same for the whole session, so providers that route and cache by
/// conversation, such as OpenCode, keep it together), <c>{guid}</c> a new GUID, <c>{random}</c> 16 random hex characters,
/// <c>{random:N}</c> N of them (1 to 64).
/// </summary>
public static partial class ProviderHeaders
{
    public static string Expand(string template, string? session) =>
        Placeholder().Replace(template, m => m.Groups[1].Value switch
        {
            "guid" => Guid.NewGuid().ToString(),
            "session" => session ?? "",
            _ => Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(32))[
                ..Math.Clamp(m.Groups[2].Success ? int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture) : 16, 1, 64)],
        });

    /// <summary>Whether a header carries the key (<c>Authorization</c>, <c>x-api-key</c>): those come from the key, never from <c>headers</c>.</summary>
    public static bool IsKey(string name) =>
        name.Equals("Authorization", StringComparison.OrdinalIgnoreCase) || name.Equals("x-api-key", StringComparison.OrdinalIgnoreCase);

    /// <summary>A session's id: the same for every run of the session (it is made from the session's folder), unlike any other's.</summary>
    public static string SessionId(string sessionDirectory) =>
        "vise-" + Convert.ToHexStringLower(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(Path.GetFullPath(sessionDirectory))))[..12];

    [GeneratedRegex(@"\{(guid|session|random)(?::(\d{1,2}))?\}")]
    private static partial Regex Placeholder();
}
