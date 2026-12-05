namespace Vise.Abstractions.Models;

public interface IModelClient
{
    string Provider { get; }

    string Model { get; }

    Task<ModelResponse> SendAsync(ModelRequest request, CancellationToken cancellationToken);
}
