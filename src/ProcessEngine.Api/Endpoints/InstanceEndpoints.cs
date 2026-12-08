using System.Text.Json;
using ProcessEngine.Application.Commands;
using ProcessEngine.Core.Execution;
using static ProcessEngine.Api.Endpoints.ApiContracts;

namespace ProcessEngine.Api.Endpoints;

internal static class InstanceEndpoints
{
    public static void MapInstances(this RouteGroupBuilder api)
    {
        var instances = api.MapGroup("/instances");
        instances.MapPost("", async (HttpContext context, ProcessCommands commands, CancellationToken ct) =>
        {
            var (body, receipt, replay) = await ReadCommandAsync(context, commands);
            if (replay is not null)
                return Reply(replay);
            if (!Required(body, "version", JsonValueKind.Number).TryGetInt32(out var version) || version <= 0)
                throw ProcessProblem.BadRequest();
            var request = new StartRequest(receipt.Key.CommandId, String(body, "definitionKey"), version,
                Required(body, "input", JsonValueKind.Object));
            return Reply(await commands.StartAsync(receipt, request.DefinitionKey, request.Version, request.Input, ct));
        });
        instances.MapGet("/{id}", async (string id, HttpContext context, ProcessCommands commands, CancellationToken ct) =>
            ProcessCommands.Instance(await commands.ReadAsync(id, Actor(context), ct)));
        instances.MapGet("/{id}/history", async (string id, HttpContext context, ProcessCommands commands, CancellationToken ct) =>
            (await commands.ReadAsync(id, Actor(context), ct)).History.OrderBy(h => h.Sequence));

        MapCommand(instances, "/{id}/pause", CommandKind.Pause);
        MapCommand(instances, "/{id}/resume", CommandKind.Resume);
        MapCommand(instances, "/{id}/cancel", CommandKind.Cancel);
    }

    private static void MapCommand(RouteGroupBuilder instances, string route, CommandKind kind) =>
        instances.MapPost(route, async (string id, HttpContext context, ProcessCommands commands, CancellationToken ct) =>
        {
            var (_, receipt, replay) = await ReadCommandAsync(context, commands);
            if (replay is not null)
                return Reply(replay);
            return Reply(await commands.ChangeAsync(receipt, id, kind, null, null, ct));
        });
}
