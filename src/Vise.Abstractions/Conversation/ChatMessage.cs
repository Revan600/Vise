namespace Vise.Abstractions.Conversation;

public enum ChatRole
{
    User,
    Assistant,
}

public sealed record ChatMessage(ChatRole Role, IReadOnlyList<ContentBlock> Content)
{
    public static ChatMessage UserText(string text) => new(ChatRole.User, [new TextBlock(text)]);
}
