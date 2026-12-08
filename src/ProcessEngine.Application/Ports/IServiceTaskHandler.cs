using System.Text.Json;
using ProcessEngine.Core.Execution;

namespace ProcessEngine.Application.Ports;

public interface IServiceTaskHandler
{
    string ActionKey { get; }
    Task<JsonElement> ExecuteAsync(ServiceTaskJob job, CancellationToken ct);
}
