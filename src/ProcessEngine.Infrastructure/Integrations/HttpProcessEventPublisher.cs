using System.Net;
using System.Net.Http.Json;
using ProcessEngine.Application.Commands;
using ProcessEngine.Application.Ports;

namespace ProcessEngine.Infrastructure.Integrations;

public sealed class HttpProcessEventPublisher(HttpClient client) : IProcessEventPublisher
{
    public async Task PublishAsync(ProcessEvent evt, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/process-events");
        request.Headers.Add("Idempotency-Key", evt.EventId);
        request.Content = JsonContent.Create(evt, options: ProcessCommands.Json);
        using var response = await client.SendAsync(request, ct);
        if (response.StatusCode != HttpStatusCode.NoContent)
            throw new HttpRequestException("Event delivery returned an unexpected HTTP status.", null, response.StatusCode);
    }
}
