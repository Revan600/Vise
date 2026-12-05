namespace Vise.Abstractions.Tools;

/// <summary>Bad tool input; the message goes back to the model as the tool's error.</summary>
public sealed class ToolInputException(string message) : Exception(message);
