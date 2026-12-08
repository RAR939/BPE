using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using ProcessEngine.Application.Commands;
using ProcessEngine.Application.Ports;
using ProcessEngine.Core.Execution;

namespace ProcessEngine.Infrastructure.Integrations;

public sealed class HttpValidationHandler(HttpClient client) : IServiceTaskHandler
{
    public string ActionKey => "validate-request";

    public async Task<JsonElement> ExecuteAsync(ServiceTaskJob job, CancellationToken ct)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/validate-request");
        request.Headers.Add("Idempotency-Key", job.JobId);
        request.Content = JsonContent.Create(new { job.JobId, job.InstanceId, job.NodeId, job.Input }, options: ProcessCommands.Json);
        using var response = await client.SendAsync(request, ct);
        if (response.StatusCode != HttpStatusCode.OK)
            throw new HttpRequestException("Validation returned an unexpected HTTP status.", null, response.StatusCode);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>(ProcessCommands.Json, ct);
        if (result.ValueKind != JsonValueKind.Object || !result.TryGetProperty("valid", out var valid) ||
            valid.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            throw new JsonException("Validation must return a boolean valid field.");
        return JsonSerializer.SerializeToElement(new { valid = valid.GetBoolean() }, ProcessCommands.Json);
    }
}
