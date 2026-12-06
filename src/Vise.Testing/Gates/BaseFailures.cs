using Vise.Abstractions.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vise.Testing.Gates;

/// <summary>
/// Tests that already fail on the base, run once per base and kept: a failure the work did not cause is not sent back to
/// the agent. The key names the base (its revision and its local changes), so a new base is measured anew.
/// </summary>
public sealed class BaseFailures(string cacheDirectory, string baseKey, Func<CancellationToken, Task<TestRun>> runOnBase)
{
    public async Task<IReadOnlySet<string>?> GetAsync(CancellationToken cancellationToken)
    {
        var path = Path.Combine(cacheDirectory, Workspace.ContentHash.Of(System.Text.Encoding.UTF8.GetBytes(baseKey)) + ".json");
        if (File.Exists(path))
        {
            return JsonSerializer.Deserialize(await File.ReadAllTextAsync(path, cancellationToken), BaseFailuresJsonContext.Default.ListString)?.ToHashSet(StringComparer.Ordinal);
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
        AtomicFile.WriteText(path, JsonSerializer.Serialize(failing, BaseFailuresJsonContext.Default.ListString));
        return failing.ToHashSet(StringComparer.Ordinal);
    }
}

[JsonSerializable(typeof(List<string>))]
internal sealed partial class BaseFailuresJsonContext : JsonSerializerContext;
