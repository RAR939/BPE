using System.Net;
using System.Text.Json;
using ProcessEngine.Application.Commands;
using ProcessEngine.Application.Ports;
using ProcessEngine.Core.Execution;

namespace ProcessEngine.Api.Workers;

internal sealed class ProcessWorkWorker(IServiceScopeFactory scopes, TimeProvider time, ILogger<ProcessWorkWorker> logger)
    : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) =>
        Task.WhenAll(RunAsync(WorkKind.ServiceTask, stoppingToken), RunAsync(WorkKind.Event, stoppingToken));

    private async Task RunAsync(string kind, CancellationToken ct)
    {
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var services = scope.ServiceProvider;
                var store = services.GetService<IProcessStore>();
                var now = time.GetUtcNow();
                var lease = store is null ? null : await store.ClaimAsync(kind, now, now.AddSeconds(30), ct);
                if (lease is not null)
                {
                    await ProcessAsync(services, store!, lease, ct);
                    continue;
                }
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogError(ex, "Could not process {WorkKind} work.", kind);
            }
            await Task.Delay(TimeSpan.FromMilliseconds(200), time, ct);
        }
    }

    private async Task ProcessAsync(IServiceProvider services, IProcessStore store, WorkLease lease, CancellationToken ct)
    {
        var item = lease.WorkItem;
        JsonElement? result = null;
        string? error = null;
        var retry = false;
        try
        {
            if (item.Attempts > 3)
                throw new InvalidOperationException("The delivery attempt limit has been reached.");
            if (item.Kind == WorkKind.Event)
            {
                var evt = item.Payload.Deserialize<ProcessEvent>(ProcessCommands.Json)!;
                await services.GetRequiredService<IProcessEventPublisher>().PublishAsync(evt, ct);
            }
            else
            {
                var job = item.Payload.Deserialize<ServiceTaskJob>(ProcessCommands.Json)!;
                var handler = services.GetServices<IServiceTaskHandler>().SingleOrDefault(h => h.ActionKey == job.ActionKey)
                    ?? throw new InvalidOperationException($"Unknown action key {job.ActionKey}.");
                result = await handler.ExecuteAsync(job, ct);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            logger.LogWarning(ex, "Delivery of {WorkId} failed on attempt {Attempt}.", item.Id, item.Attempts);
            error = ex.Message;
            retry = item.Attempts < 3 && (item.Kind == WorkKind.Event || IsRetryable(ex));
        }

        if (retry)
            await store.SettleAsync(lease, time.GetUtcNow().AddSeconds(item.Attempts), error, ct);
        else if (item.Kind == WorkKind.Event)
            await store.SettleAsync(lease, null, error, ct);
        else
            await services.GetRequiredService<ProcessCommands>().FinishJobAsync(lease, result, error, ct);
    }

    private static bool IsRetryable(Exception ex) => ex is OperationCanceledException ||
        ex is HttpRequestException http && (http.StatusCode is null or HttpStatusCode.TooManyRequests ||
            (int)http.StatusCode >= 500);
}
