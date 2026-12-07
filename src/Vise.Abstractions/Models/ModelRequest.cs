using Vise.Abstractions.Conversation;
using Vise.Abstractions.Tools;

namespace Vise.Abstractions.Models;

/// <param name="NoToolCalls">
/// The answer must be text: the tools are still sent (the cached prefix and the calls in the conversation need them), but
/// the model is told not to call any.
/// </param>
public sealed record ModelRequest(string System, IReadOnlyList<ToolSchema> Tools, IReadOnlyList<ChatMessage> Messages, bool NoToolCalls = false);
