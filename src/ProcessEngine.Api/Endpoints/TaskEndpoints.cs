using System.Text.Json;
using ProcessEngine.Application.Commands;
using ProcessEngine.Application.Ports;
using ProcessEngine.Core.Execution;
using static ProcessEngine.Api.Endpoints.ApiContracts;

namespace ProcessEngine.Api.Endpoints;

internal static class TaskEndpoints
{
    public static void MapTasks(this RouteGroupBuilder api)
    {
        api.MapGet("/tasks", async (HttpContext context, [Microsoft.AspNetCore.Mvc.FromServices] IProcessStore store, CancellationToken ct) =>
        {
            var actor = Actor(context);
            if (context.Request.Query["assigneeId"].Count != 1 || context.Request.Query["assigneeId"][0] != actor)
                throw ProcessProblem.Forbidden();
            return (await store.ListOpenTasksAsync(actor, ct)).OrderBy(t => t.Id, StringComparer.Ordinal);
        });

        api.MapPost("/tasks/{id}/complete", async (string id, HttpContext context, ProcessCommands commands,
            CancellationToken ct) =>
        {
            var (body, receipt, replay) = await ReadCommandAsync(context, commands);
            if (replay is not null)
                return Reply(replay);
            var request = new CompleteTaskRequest(receipt.Key.CommandId, Required(body, "result", JsonValueKind.Object));
            var delimiter = id.IndexOf(':');
            if (delimiter <= 0 || !Guid.TryParseExact(id[..delimiter], "D", out _))
                throw ProcessProblem.NotFound();
            return Reply(await commands.ChangeAsync(receipt, id[..delimiter], CommandKind.CompleteTask, id, request.Result, ct));
        });
    }
}
