using System.Buffers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ProcessEngine.Application.Ports;
using ProcessEngine.Core.Definitions;
using ProcessEngine.Core.Execution;
using Engine = ProcessEngine.Core.Execution.ProcessEngine;

namespace ProcessEngine.Application.Commands;

public sealed class ProcessProblem(int status, string code, string detail, IReadOnlyList<GraphError>? errors = null)
    : Exception(detail)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
    public IReadOnlyList<GraphError>? Errors { get; } = errors;

    public static ProcessProblem BadRequest() => new(400, "bad_request", "Invalid request body.");
    public static ProcessProblem Forbidden() => new(403, "forbidden", "This user is not allowed to perform the operation.");
    public static ProcessProblem NotFound() => new(404, "not_found", "The requested resource does not exist.");
    public static ProcessProblem Unavailable() => new(503, "store_unavailable", "The store could not complete the operation.");
}

public sealed class ProcessCommands(IProcessStore store, Engine engine, TimeProvider time, Func<string, string, bool> can)
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private const int CasAttempts = 3;

    public async Task<CommandReceipt> PublishAsync(CommandReceipt receipt, string key, string xml,
        JsonElement nodes, JsonElement flows, CancellationToken ct, bool createOnly = false)
    {
        if (await ReplayAsync(receipt, ct) is { } stored)
            return stored;
        Require(can(receipt.Key.ActorId, ProcessPermissions.PublishProcess));
        var draft = BpmnDefinition.Parse(key, xml, nodes, flows, time.GetUtcNow());
        return await CommitAsync(store.PublishAsync(draft, WithBody(receipt, 201, Definition(draft)), ct, createOnly), receipt, ct)
            ?? throw (createOnly ? new ProcessProblem(409, "definition_exists", "This process key already exists.") : ProcessProblem.Unavailable());
    }

    public async Task ArchiveDefinitionAsync(string key, string actor, CancellationToken ct)
    {
        Require(can(actor, ProcessPermissions.PublishProcess));
        if (!await store.ArchiveDefinitionAsync(key, ct))
            throw ProcessProblem.NotFound();
    }

    public async Task<CommandReceipt> StartAsync(CommandReceipt receipt, string key, int version,
        JsonElement input, CancellationToken ct)
    {
        if (await ReplayAsync(receipt, ct) is { } stored)
            return stored;
        Require(can(receipt.Key.ActorId, ProcessPermissions.StartProcess));
        var definition = await GetDefinitionAsync(key, version, ct);
        PayloadRules.Require(definition.NodeSettings, definition.Graph.StartNodeId, PayloadRules.Input, input);
        var id = Guid.NewGuid().ToString();
        var state = new ExecutionState(id, ProcessStatus.Running, input, new Dictionary<string, JsonElement>(),
            [], [], new Dictionary<string, JobResult>(), null, 0);
        var record = new InstanceRecord(id, key, version, 0, state, [], [], receipt.Key.ActorId);
        record = Apply(definition, record, new EngineCommand(CommandKind.Start, time.GetUtcNow(), receipt.Key.ActorId));
        return await CommitAsync(store.CreateAsync(record, WithBody(receipt, 201, Instance(record)), ct), receipt, ct)
            ?? throw ProcessProblem.Unavailable();
    }

    public async Task<CommandReceipt> ChangeAsync(CommandReceipt receipt, string id, CommandKind kind,
        string? taskId, JsonElement? result, CancellationToken ct)
    {
        for (var attempt = 0; attempt < CasAttempts; attempt++)
        {
            if (await ReplayAsync(receipt, ct) is { } stored)
                return stored;
            var record = await store.GetInstanceAsync(id, ct) ?? throw ProcessProblem.NotFound();
            UserTask? task = null;
            if (taskId is null)
                Require(record.CreatedBy == receipt.Key.ActorId || can(receipt.Key.ActorId, ProcessPermissions.ManageInstances));
            else
            {
                task = record.State.Tasks.SingleOrDefault(task => task.Id == taskId) ?? throw ProcessProblem.NotFound();
                Require(task.AssigneeId == receipt.Key.ActorId);
            }
            var definition = await GetDefinitionAsync(record.DefinitionKey, record.Version, ct);
            if (task is not null)
                PayloadRules.Require(definition.NodeSettings, task.NodeId, PayloadRules.Result, result);
            InstanceRecord next;
            try
            {
                next = Apply(definition, record, new EngineCommand(kind, time.GetUtcNow(), receipt.Key.ActorId, taskId, Result: result));
            }
            catch (ProcessProblem ex) when (ex.Code == "invalid_state")
            {
                if (await ReplayAsync(receipt, ct) is { } concurrent)
                    return concurrent;
                throw;
            }
            var response = WithBody(receipt, 200, Instance(next with { Revision = record.Revision + 1 }));
            if (await CommitAsync(store.SaveAsync(next, record.Revision, response, ct), receipt, ct) is { } committed)
                return committed;
        }
        return await ReplayAsync(receipt, ct) ?? throw ProcessProblem.Unavailable();
    }

    public async Task FinishJobAsync(WorkLease lease, JsonElement? result, string? error, CancellationToken ct)
    {
        for (var attempt = 0; attempt < CasAttempts; attempt++)
        {
            var record = await store.GetInstanceAsync(lease.InstanceId, ct);
            if (record is null || IsTerminal(record.State.Status))
                return;
            var work = record.Work.SingleOrDefault(w => w.Id == lease.WorkItem.Id && w.Kind == WorkKind.ServiceTask);
            var now = time.GetUtcNow();
            if (work is null || work.Status != WorkStatus.Leased || work.LeaseId != lease.WorkItem.LeaseId ||
                work.LeaseUntil is not { } expiration || expiration <= now)
                return;
            var definition = await GetDefinitionAsync(record.DefinitionKey, record.Version, ct);
            var closed = work with
            {
                Status = error is null ? WorkStatus.Delivered : WorkStatus.Failed,
                LastError = error,
                LeaseId = null,
                LeaseUntil = null
            };
            var updated = record with { Work = record.Work.Select(w => w == work ? closed : w).ToArray() };
            var kind = error is null ? CommandKind.CompleteJob : CommandKind.FailJob;
            var next = Apply(definition, updated, new EngineCommand(kind, now, "system",
                JobId: work.Id, Result: result, ErrorCode: error is null ? null : "service_task_failed"));
            if ((await store.SaveAsync(next, record.Revision, null, ct)).Kind == CommitKind.Applied)
                return;
        }
        throw ProcessProblem.Unavailable();
    }

    public async Task<DefinitionVersion> GetDefinitionAsync(string key, int version, CancellationToken ct) =>
        await store.GetDefinitionAsync(key, version, ct) ?? throw ProcessProblem.NotFound();

    public async Task<InstanceRecord> ReadAsync(string id, string actor, CancellationToken ct)
    {
        var record = await store.GetInstanceAsync(id, ct) ?? throw ProcessProblem.NotFound();
        Require(actor == record.CreatedBy || can(actor, ProcessPermissions.ManageInstances) || record.State.Tasks.Any(t => t.AssigneeId == actor));
        return record;
    }

    public static object Definition(DefinitionVersion d) => new
    {
        d.Key, d.Version, d.Name, d.BpmnXml, d.NodeSettings, d.TransitionSettings, PublishedAt = d.PublishedAt.ToUniversalTime()
    };

    public static object Instance(InstanceRecord r) => new
    {
        r.Id, r.DefinitionKey, r.Version, r.State.Status,
        ActiveNodeIds = IsTerminal(r.State.Status) ? [] :
            r.State.Tokens.Select(t => t.NodeId).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray(),
        r.Revision, r.State.Outcome, r.State.Input, r.State.Results, r.CreatedBy
    };

    public static CommandReceipt Identify(string actor, Guid id, string method, string path, JsonElement body)
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var writer = new Utf8JsonWriter(buffer))
            Canonicalize(writer, body);
        var bytes = Encoding.UTF8.GetBytes(method + "\n" + path + "\n" + Encoding.UTF8.GetString(buffer.WrittenSpan));
        return new CommandReceipt(new CommandKey(actor, id), Convert.ToHexString(SHA256.HashData(bytes)), 0, "");
    }

    private static void Canonicalize(Utf8JsonWriter writer, JsonElement value)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                writer.WriteStartObject();
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (var property in value.EnumerateObject().OrderBy(p => p.Name, StringComparer.Ordinal))
                {
                    if (!names.Add(property.Name))
                        throw ProcessProblem.BadRequest();
                    writer.WritePropertyName(property.Name);
                    Canonicalize(writer, property.Value);
                }
                writer.WriteEndObject();
                break;
            case JsonValueKind.Array:
                writer.WriteStartArray();
                foreach (var item in value.EnumerateArray())
                    Canonicalize(writer, item);
                writer.WriteEndArray();
                break;
            default:
                value.WriteTo(writer);
                break;
        }
    }

    private InstanceRecord Apply(DefinitionVersion definition, InstanceRecord record, EngineCommand command)
    {
        var transition = engine.Apply(definition.Graph, record.State, command);
        if (transition.ErrorCode is not null)
            throw new ProcessProblem(409, "invalid_state", $"The engine rejected the command ({transition.ErrorCode}).");

        var work = record.Work.ToList();
        if (IsTerminal(transition.State.Status))
            for (var index = 0; index < work.Count; index++)
                if (work[index].Kind == WorkKind.ServiceTask && work[index].Status is WorkStatus.Pending or WorkStatus.Leased)
                    work[index] = work[index] with { Status = WorkStatus.Cancelled, LeaseUntil = null, LeaseId = null };

        foreach (var job in transition.NewJobs)
            work.Add(NewWork(job.JobId, WorkKind.ServiceTask, job, command.At));

        foreach (var history in transition.NewHistory)
        {
            var eventId = FormattableString.Invariant($"{record.Id}:{history.Sequence}");
            var evt = new ProcessEvent(eventId, record.Id, record.DefinitionKey, record.Version, history);
            work.Add(NewWork(eventId, WorkKind.Event, evt, command.At));
        }
        return record with { State = transition.State, History = [.. record.History, .. transition.NewHistory], Work = work };
    }

    private static WorkItem NewWork<T>(string id, string kind, T payload, DateTimeOffset now) =>
        new(id, kind, WorkStatus.Pending, JsonSerializer.SerializeToElement(payload, Json), 0, now);

    public async Task<CommandReceipt?> ReplayAsync(CommandReceipt request, CancellationToken ct)
    {
        var stored = await store.GetReceiptAsync(request.Key, ct);
        return stored is null ? null : Match(stored, request);
    }

    private async Task<CommandReceipt?> CommitAsync(Task<CommitResult> operation, CommandReceipt request, CancellationToken ct)
    {
        var result = await operation;
        if (result.Kind == CommitKind.RemovedAssignee)
            throw new ProcessProblem(409, "assignee_removed", "The process assigns a task to a deleted user.");
        if (result.Kind == CommitKind.DefinitionArchived)
            throw new ProcessProblem(409, "definition_archived", "This process has been archived.");
        if (result.Kind == CommitKind.Conflict)
            return null;
        return result.Receipt is { } receipt ? Match(receipt, request)
            : await ReplayAsync(request, ct) ?? throw ProcessProblem.Unavailable();
    }

    private static CommandReceipt Match(CommandReceipt stored, CommandReceipt request) =>
        stored.Fingerprint == request.Fingerprint ? stored :
            throw new ProcessProblem(409, "command_conflict", "This commandId already belongs to a different request.");

    private static CommandReceipt WithBody(CommandReceipt r, int status, object body) =>
        r with { HttpStatus = status, BodyJson = JsonSerializer.Serialize(body, Json) };

    private static bool IsTerminal(ProcessStatus status) =>
        status is ProcessStatus.Completed or ProcessStatus.Cancelled or ProcessStatus.Failed;


    private static void Require(bool allowed)
    {
        if (!allowed)
            throw ProcessProblem.Forbidden();
    }
}
