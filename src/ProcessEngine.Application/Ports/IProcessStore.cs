using ProcessEngine.Core.Execution;

namespace ProcessEngine.Application.Ports;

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
    Task<WorkLease?> ClaimAsync(string kind, DateTimeOffset now, DateTimeOffset leaseUntil, CancellationToken ct);
    Task<bool> SettleAsync(WorkLease lease, DateTimeOffset? nextAttemptAt, string? error, CancellationToken ct);
}
