using Vise.Abstractions.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vise.Testing.Gates;

/// <summary>
/// Tests that already fail on the base, run once per base and kept: a failure the work did not cause is not sent back to
/// the agent. The key names the base (its revision and its local changes), so a new base is measured anew.
/// </summary>
public sealed class BaseFailures(string cacheDirectory, Func<CancellationToken, Task<string>> baseKey, Func<CancellationToken, Task<TestRun>> runOnBase)
{
    public BaseFailures(string cacheDirectory, string baseKey, Func<CancellationToken, Task<TestRun>> runOnBase)
        : this(cacheDirectory, _ => Task.FromResult(baseKey), runOnBase)
    {
    }

    public async Task<IReadOnlySet<string>?> GetAsync(CancellationToken cancellationToken)
    {
        var key = await baseKey(cancellationToken);
        var path = Path.Combine(cacheDirectory, Workspace.ContentHash.Of(System.Text.Encoding.UTF8.GetBytes(key)) + ".json");
        if (File.Exists(path))
        {
            try
            {
                await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 4096, FileOptions.Asynchronous);
                if (await JsonSerializer.DeserializeAsync(stream, BaseFailuresJsonContext.Default.ListString, cancellationToken) is { } cached)
                {
                    return cached.ToHashSet(StringComparer.Ordinal);
                }
            }
            catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException or JsonException or IOException or UnauthorizedAccessException)
            {
                // Another run may be replacing the cache file right now; fall through to compute cleanly.
            }
        }

        var run = await runOnBase(cancellationToken);
        if (run.State is not (TestRunState.Passed or TestRunState.Failed))
        {
            // A base that does not build or test cleanly tells nothing about which failures are old.
            return null;
        }

        var failing = run.Outcomes.Failed.Select(f => f.Name).Distinct().Order(StringComparer.Ordinal).ToList();
        Directory.CreateDirectory(cacheDirectory);
        cancellationToken.ThrowIfCancellationRequested();
        try
        {
            AtomicFile.WriteText(path, JsonSerializer.Serialize(failing, BaseFailuresJsonContext.Default.ListString));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            // Cache write contention with another run on the same base is harmless.
        }

        return failing.ToHashSet(StringComparer.Ordinal);
    }
}

[JsonSerializable(typeof(List<string>))]
internal sealed partial class BaseFailuresJsonContext : JsonSerializerContext;
