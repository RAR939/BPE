#if BPE_STORAGE_CONTRACT
using System.Text.Json;
using ProcessEngine.Core.Definitions;
using ProcessEngine.Core.Execution;

namespace ProcessEngine.Application.Ports;

public sealed record DefinitionVersion(string Key, int Version, string Name, string BpmnXml,
    JsonElement NodeSettings, JsonElement TransitionSettings, ProcessGraph Graph, DateTimeOffset PublishedAt);
public sealed record InstanceRecord(string Id, string DefinitionKey, int Version, long Revision,
    ExecutionState State, IReadOnlyList<TransitionRecord> History, IReadOnlyList<WorkItem> Work, string CreatedBy);
public enum WorkKind { ServiceTask, Event }
public enum WorkStatus { Pending, Leased, Delivered, Failed, Cancelled }
public sealed record WorkItem(string Id, WorkKind Kind, WorkStatus Status, JsonElement Payload, int Attempts,
    DateTimeOffset NextAttemptAt, DateTimeOffset? LeaseUntil = null, Guid? LeaseId = null, string? LastError = null);
public sealed record WorkLease(string InstanceId, WorkItem Item, long Revision);
public sealed record CommandKey(string ActorId, Guid CommandId);
public sealed record CommandReceipt(CommandKey Key, string Fingerprint, int HttpStatus, string BodyJson);
public enum CommitKind { Applied, Conflict, Duplicate, DefinitionArchived, RemovedAssignee }
public sealed record CommitResult(CommitKind Kind, long? Revision = null, CommandReceipt? Receipt = null);

public interface IProcessStore
{
    Task<DefinitionVersion?> GetDefinitionAsync(string key, int version, CancellationToken ct);
    Task<IReadOnlyList<DefinitionVersion>> ListLatestAsync(CancellationToken ct);
    Task<bool> ArchiveDefinitionAsync(string key, CancellationToken ct);
    Task<InstanceRecord?> GetInstanceAsync(string id, CancellationToken ct);
    Task<IReadOnlyList<UserTask>> ListOpenTasksAsync(string assigneeId, CancellationToken ct);
    Task<CommandReceipt?> GetReceiptAsync(CommandKey key, CancellationToken ct);
    Task<CommitResult> PublishAsync(DefinitionVersion draft, CommandReceipt receipt, CancellationToken ct, bool createOnly = false);
    Task<CommitResult> CreateAsync(InstanceRecord instance, CommandReceipt receipt, CancellationToken ct);
    Task<CommitResult> SaveAsync(InstanceRecord instance, long expectedRevision, CommandReceipt? receipt, CancellationToken ct);
    Task<WorkLease?> ClaimAsync(WorkKind kind, DateTimeOffset now, DateTimeOffset leaseUntil, CancellationToken ct);
    Task<bool> SettleAsync(WorkLease lease, DateTimeOffset? nextAttemptAt, string? error, CancellationToken ct);
}
#endif
