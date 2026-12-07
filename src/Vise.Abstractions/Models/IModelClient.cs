namespace Vise.Abstractions.Models;

public interface IModelClient
{
    string Provider { get; }

    string Model { get; }

    /// <summary>The context window of the model this client talks to now, in tokens; 0 when it is not known.</summary>
    long WindowTokens => 0;

    /// <summary>The most tokens one answer may take, which the window must leave room for; 0 when it is not known.</summary>
    long MaxOutputTokens => 0;

    Task<ModelResponse> SendAsync(ModelRequest request, CancellationToken cancellationToken);
}
