using System.Text.Json;
using ProcessEngine.Application.Commands;
using ProcessEngine.Application.Ports;
using static ProcessEngine.Api.Endpoints.ApiContracts;

namespace ProcessEngine.Api.Endpoints;

internal static class DefinitionEndpoints
{
    public static void MapDefinitions(this RouteGroupBuilder api)
    {
        api.MapGet("/definitions", async ([Microsoft.AspNetCore.Mvc.FromServices] IProcessStore store, CancellationToken ct) =>
            (await store.ListLatestAsync(ct)).OrderBy(d => d.Key, StringComparer.Ordinal)
                .Select(d => new DefinitionSummary(d.Key, d.Name, d.Version)));

        api.MapGet("/definitions/{key}/versions/{version}", async (string key, string version, ProcessCommands commands,
            CancellationToken ct) => int.TryParse(version, out var parsed) && parsed > 0
                ? Results.Ok(ProcessCommands.Definition(await commands.GetDefinitionAsync(key, parsed, ct)))
                : throw ProcessProblem.NotFound());

        api.MapDelete("/definitions/{key}", async (string key, HttpContext context, ProcessCommands commands,
            CancellationToken ct) =>
        {
            await commands.ArchiveDefinitionAsync(key, Actor(context), ct);
            return Results.NoContent();
        });

        api.MapPost("/definitions/{key}/versions", async (string key, HttpContext context, ProcessCommands commands,
            CancellationToken ct) =>
        {
            var (body, receipt, replay) = await ReadCommandAsync(context, commands);
            if (replay is not null)
                return Reply(replay);
            var request = new PublishRequest(receipt.Key.CommandId, Required(body, "bpmnXml", JsonValueKind.String).GetString()!,
                Required(body, "nodeSettings", JsonValueKind.Object), Required(body, "transitionSettings", JsonValueKind.Object));
            var createOnly = false;
            if (body.TryGetProperty("createOnly", out var flag))
            {
                if (flag.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                    throw ProcessProblem.BadRequest();
                createOnly = flag.GetBoolean();
            }
            return Reply(await commands.PublishAsync(receipt, key, request.BpmnXml, request.NodeSettings,
                request.TransitionSettings, ct, createOnly));
        });
    }
}
