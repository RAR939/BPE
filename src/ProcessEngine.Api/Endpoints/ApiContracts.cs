using System.Text.Json;
using ProcessEngine.Application.Commands;
using ProcessEngine.Application.Ports;
using ProcessEngine.Core.Definitions;

namespace ProcessEngine.Api.Endpoints;

public sealed record PublishRequest(Guid CommandId, string BpmnXml, JsonElement NodeSettings, JsonElement TransitionSettings);
public sealed record StartRequest(Guid CommandId, string DefinitionKey, int Version, JsonElement Input);
public sealed record CompleteTaskRequest(Guid CommandId, JsonElement Result);
public sealed record InstanceCommandRequest(Guid CommandId);
public sealed record DefinitionSummary(string Key, string Name, int LatestVersion);
public sealed record ApiProblem(string Type, string Title, int Status, string Detail, string Code,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<GraphError>? Errors);

internal static class ApiContracts
{
    internal const string ActorKey = "BPE.Actor";

    public static string Actor(HttpContext context) => (string)context.Items[ActorKey]!;

    public static async Task<(JsonElement Body, CommandReceipt Receipt, CommandReceipt? Replay)> ReadCommandAsync(HttpContext context, ProcessCommands commands)
    {
        if (!context.Request.HasJsonContentType())
            throw ProcessProblem.BadRequest();
        try
        {
            using var document = await JsonDocument.ParseAsync(context.Request.Body, cancellationToken: context.RequestAborted);
            var body = document.RootElement.Clone();
            var id = Required(body, "commandId", JsonValueKind.String);
            if (!id.TryGetGuid(out var commandId))
                throw ProcessProblem.BadRequest();
            var receipt = ProcessCommands.Identify(Actor(context), commandId, context.Request.Method,
                context.Request.Path.Value!, body);
            return (body, receipt, await commands.ReplayAsync(receipt, context.RequestAborted));
        }
        catch (JsonException)
        {
            throw ProcessProblem.BadRequest();
        }
    }

    public static JsonElement Required(JsonElement obj, string name, JsonValueKind kind) =>
        obj.ValueKind == JsonValueKind.Object && obj.TryGetProperty(name, out var value) && value.ValueKind == kind
            ? value : throw ProcessProblem.BadRequest();

    public static string String(JsonElement obj, string name)
    {
        var value = Required(obj, name, JsonValueKind.String).GetString()!;
        return string.IsNullOrWhiteSpace(value) ? throw ProcessProblem.BadRequest() : value;
    }

    public static IResult Reply(CommandReceipt receipt) =>
        Results.Content(receipt.BodyJson, "application/json", statusCode: receipt.HttpStatus);

    public static IResult Problem(ProcessProblem problem)
    {
        var title = Microsoft.AspNetCore.WebUtilities.ReasonPhrases.GetReasonPhrase(problem.Status);
        return Results.Json(new ApiProblem("about:blank", title, problem.Status, problem.Message, problem.Code, problem.Errors),
            ProcessCommands.Json, "application/problem+json", problem.Status);
    }
}
