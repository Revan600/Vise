using System.Text.Json.Serialization;
using Vise.Config.Validation;

namespace Vise.Cli.Init;

internal sealed record ProviderSummary(
    string Name,
    string Api,
    string Model,
    string Thinking,
    string Effort,
    bool Enabled,
    bool ReviewOnly,
    bool HasKey);

internal sealed record TestCheckResult(
    bool Ok,
    string State,
    int Passed,
    int Failed,
    int Skipped,
    long DurationMs,
    string Reason,
    string? OutputTail = null);

internal sealed record InitReport(
    bool Ready,
    string Workspace,
    string ViseDir,
    string Vcs,
    string ProjectConfigPath,
    bool ProjectConfigExists,
    string ProvidersPath,
    bool ProvidersExists,
    IReadOnlyList<string> DetectedPresets,
    IReadOnlyList<string> AvailablePresets,
    IReadOnlyList<string> ResultFormats,
    IReadOnlyList<string> Languages,
    IReadOnlyList<ProviderSummary> Providers,
    IReadOnlyList<ValidationIssue> Issues,
    IReadOnlyList<string> NextSteps,
    TestCheckResult? TestCheck = null);

internal sealed record ProviderCommandResult(
    string Action,
    string ProvidersPath,
    string? KeyPath,
    ProviderSummary? Provider,
    bool Removed = false);

[JsonSourceGenerationOptions(
    PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase,
    WriteIndented = true,
    NewLine = "\n",
    DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(InitReport))]
[JsonSerializable(typeof(ProviderCommandResult))]
internal sealed partial class InitJsonContext : JsonSerializerContext;
