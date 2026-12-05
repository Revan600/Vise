using System.Text.Json.Nodes;

namespace Vise.Abstractions.Conversation;

/// <summary>A part of a message. <c>ProviderData</c> is returned to the provider exactly as it came (signatures, reasoning details).</summary>
public abstract record ContentBlock;

public sealed record TextBlock(string Text) : ContentBlock;

public sealed record ThinkingBlock(string Text, JsonNode? ProviderData = null) : ContentBlock;

public sealed record ToolUseBlock(string Id, string Name, JsonObject Input, JsonNode? ProviderData = null) : ContentBlock;

public sealed record ToolResultBlock(string ToolUseId, string Content, bool IsError) : ContentBlock;
