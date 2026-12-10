using ProcessEngine.Application.Ports;
using ProcessEngine.Core.Execution;

namespace ProcessEngine.Infrastructure.Metagraph;

// The architecture document describes transports but specifies no atomic storage operation.
public sealed class MetagraphProcessStore : IProcessStore
{
    internal const string UnavailableMessage =
        "Metagraph storage requires a verified platform API with atomic conditional writes or transactions. Configure Store:Mode=Sqlite until that contract is available.";

    private static Task<T> Unavailable<T>(CancellationToken ct) => ct.IsCancellationRequested
        ? Task.FromCanceled<T>(ct)
        : Task.FromException<T>(new NotSupportedException(UnavailableMessage));

    public Task<DefinitionVersion?> GetDefinitionAsync(string key, int version, CancellationToken ct) => Unavailable<DefinitionVersion?>(ct);
    public Task<IReadOnlyList<DefinitionVersion>> ListLatestAsync(CancellationToken ct) => Unavailable<IReadOnlyList<DefinitionVersion>>(ct);
    public Task<bool> ArchiveDefinitionAsync(string key, CancellationToken ct) => Unavailable<bool>(ct);
    public Task<InstanceRecord?> GetInstanceAsync(string id, CancellationToken ct) => Unavailable<InstanceRecord?>(ct);
    public Task<IReadOnlyList<UserTask>> ListOpenTasksAsync(string assigneeId, CancellationToken ct) => Unavailable<IReadOnlyList<UserTask>>(ct);
    public Task<CommandReceipt?> GetReceiptAsync(CommandKey key, CancellationToken ct) => Unavailable<CommandReceipt?>(ct);
    public Task<CommitResult> PublishAsync(DefinitionVersion draft, CommandReceipt receipt, CancellationToken ct, bool createOnly = false) => Unavailable<CommitResult>(ct);
    public Task<CommitResult> CreateAsync(InstanceRecord instance, CommandReceipt receipt, CancellationToken ct) => Unavailable<CommitResult>(ct);
    public Task<CommitResult> SaveAsync(InstanceRecord instance, long expectedRevision, CommandReceipt? receipt, CancellationToken ct) => Unavailable<CommitResult>(ct);
    public Task<WorkLease?> ClaimAsync(string kind, DateTimeOffset now, DateTimeOffset leaseUntil, CancellationToken ct) => Unavailable<WorkLease?>(ct);
    public Task<bool> SettleAsync(WorkLease lease, DateTimeOffset? nextAttemptAt, string? error, CancellationToken ct) => Unavailable<bool>(ct);
}
