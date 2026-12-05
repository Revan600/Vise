using Vise.Abstractions.Conversation;
using Vise.Abstractions.Tools;

namespace Vise.Abstractions.Models;

public sealed record ModelRequest(string System, IReadOnlyList<ToolSchema> Tools, IReadOnlyList<ChatMessage> Messages);
