using Vise.Abstractions.Conversation;

namespace Vise.Abstractions.Models;

public enum StopReason
{
    EndTurn,
    ToolUse,
    MaxTokens,
}

/// <summary>Tokens of one request. <see cref="Input"/> excludes cached tokens.</summary>
public sealed record TokenUsage(long Input, long CacheRead, long CacheWrite, long Output, long Reasoning);

/// <param name="CostUsd">Money the provider charged for this request, when known.</param>
/// <param name="ServedBy">The upstream that answered, for routers such as OpenRouter.</param>
/// <param name="GenerationId">The provider's id of this generation, for looking up its billed cost later.</param>
public sealed record ModelResponse(
    IReadOnlyList<ContentBlock> Content,
    StopReason StopReason,
    TokenUsage Usage,
    double? CostUsd,
    string? ServedBy,
    string? GenerationId);
