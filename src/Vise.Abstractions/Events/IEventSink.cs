using Vise.Contracts.Events;

namespace Vise.Abstractions.Events;

public interface IEventSink
{
    void Write(RunEvent runEvent);
}
