using ProcessEngine.Core.Execution;

namespace ProcessEngine.Application.Ports;

public sealed record ProcessEvent(string EventId, string InstanceId, string DefinitionKey, int Version,
    TransitionRecord HistoryItem);

public interface IProcessEventPublisher
{
    Task PublishAsync(ProcessEvent evt, CancellationToken ct);
}
