using System.Text.Json.Nodes;
using ProcessEngine.Application.Ports;
using ProcessEngine.Core.Execution;

namespace ProcessEngine.Api.Tests;

internal sealed class TestStore : IProcessStore
{
    private readonly object gate = new();
    private readonly Dictionary<(string Key, int Version), DefinitionVersion> definitions = [];
    private readonly HashSet<string> archived = new(StringComparer.Ordinal);
    private readonly Dictionary<string, InstanceRecord> instances = new(StringComparer.Ordinal);
    private readonly Dictionary<CommandKey, CommandReceipt> receipts = [];
    public int ForcedConflicts { get; set; }
    public int SaveCalls { get; private set; }

    public Task<DefinitionVersion?> GetDefinitionAsync(string key, int version, CancellationToken ct)
    {
        lock (gate) return Task.FromResult(definitions.GetValueOrDefault((key, version)));
    }

    public Task<IReadOnlyList<DefinitionVersion>> ListLatestAsync(CancellationToken ct)
    {
        lock (gate) return Task.FromResult<IReadOnlyList<DefinitionVersion>>(
            definitions.Values.Where(d => !archived.Contains(d.Key)).GroupBy(d => d.Key).Select(group => group.MaxBy(d => d.Version)!).ToArray());
    }

    public Task<bool> ArchiveDefinitionAsync(string key, CancellationToken ct)
    {
        lock (gate)
        {
            if (!definitions.Keys.Any(definition => definition.Key == key)) return Task.FromResult(false);
            archived.Add(key);
            return Task.FromResult(true);
        }
    }

    public Task<InstanceRecord?> GetInstanceAsync(string id, CancellationToken ct)
    {
        lock (gate) return Task.FromResult(instances.GetValueOrDefault(id));
    }

    public Task<IReadOnlyList<UserTask>> ListOpenTasksAsync(string assigneeId, CancellationToken ct)
    {
        lock (gate) return Task.FromResult<IReadOnlyList<UserTask>>(instances.Values
            .SelectMany(i => i.State.Tasks).Where(t => t.AssigneeId == assigneeId && t.Status == UserTaskStatus.Open).ToArray());
    }

    public Task<CommandReceipt?> GetReceiptAsync(CommandKey key, CancellationToken ct)
    {
        lock (gate) return Task.FromResult(receipts.GetValueOrDefault(key));
    }

    public Task<CommitResult> PublishAsync(DefinitionVersion draft, CommandReceipt receipt, CancellationToken ct, bool createOnly = false)
    {
        lock (gate)
        {
            if (receipts.TryGetValue(receipt.Key, out var existing))
                return Task.FromResult(new CommitResult(CommitKind.Duplicate, Receipt: existing));
            if (archived.Contains(draft.Key))
                return Task.FromResult(new CommitResult(CommitKind.DefinitionArchived));
            var version = definitions.Keys.Where(key => key.Key == draft.Key).Select(key => key.Version).DefaultIfEmpty().Max() + 1;
            if (createOnly && version != 1)
                return Task.FromResult(new CommitResult(CommitKind.Conflict));
            var body = JsonNode.Parse(receipt.BodyJson)!;
            body["version"] = version;
            receipt = receipt with { BodyJson = body.ToJsonString() };
            definitions.Add((draft.Key, version), draft with { Version = version });
            receipts.Add(receipt.Key, receipt);
            return Task.FromResult(new CommitResult(CommitKind.Applied, Receipt: receipt));
        }
    }

    public Task<CommitResult> CreateAsync(InstanceRecord instance, CommandReceipt receipt, CancellationToken ct)
    {
        lock (gate)
        {
            if (receipts.TryGetValue(receipt.Key, out var existing))
                return Task.FromResult(new CommitResult(CommitKind.Duplicate, Receipt: existing));
            if (archived.Contains(instance.DefinitionKey))
                return Task.FromResult(new CommitResult(CommitKind.DefinitionArchived));
            if (!instances.TryAdd(instance.Id, instance))
                return Task.FromResult(new CommitResult(CommitKind.Conflict));
            receipts.Add(receipt.Key, receipt);
            return Task.FromResult(new CommitResult(CommitKind.Applied, 0, receipt));
        }
    }

    public Task<CommitResult> SaveAsync(InstanceRecord instance, long expectedRevision, CommandReceipt? receipt, CancellationToken ct)
    {
        lock (gate)
        {
            SaveCalls++;
            if (receipt is not null && receipts.TryGetValue(receipt.Key, out var existing))
                return Task.FromResult(new CommitResult(CommitKind.Duplicate, Receipt: existing));
            if (ForcedConflicts > 0)
            {
                ForcedConflicts--;
                instances[instance.Id] = instances[instance.Id] with { Revision = instances[instance.Id].Revision + 1 };
                return Task.FromResult(new CommitResult(CommitKind.Conflict));
            }
            if (instances[instance.Id].Revision != expectedRevision)
                return Task.FromResult(new CommitResult(CommitKind.Conflict));
            instances[instance.Id] = instance with { Revision = expectedRevision + 1 };
            if (receipt is not null)
                receipts.Add(receipt.Key, receipt);
            return Task.FromResult(new CommitResult(CommitKind.Applied, expectedRevision + 1, receipt));
        }
    }

    public Task<WorkLease?> ClaimAsync(string kind, DateTimeOffset now, DateTimeOffset leaseUntil, CancellationToken ct)
    {
        lock (gate)
        {
            foreach (var instance in instances.Values)
            {
                var item = instance.Work.FirstOrDefault(w => w.Kind == kind &&
                    (w.Status == WorkStatus.Pending && w.NextAttemptAt <= now ||
                     w.Status == WorkStatus.Leased && w.LeaseUntil <= now));
                if (item is null)
                    continue;
                var leased = item with { Status = WorkStatus.Leased, LeaseId = Guid.NewGuid(), LeaseUntil = leaseUntil,
                    Attempts = item.Attempts + 1 };
                Replace(instance, item, leased);
                return Task.FromResult<WorkLease?>(new WorkLease(instance.Id, leased, instance.Revision + 1));
            }
            return Task.FromResult<WorkLease?>(null);
        }
    }

    public Task<bool> SettleAsync(WorkLease lease, DateTimeOffset? nextAttemptAt, string? error, CancellationToken ct)
    {
        lock (gate)
        {
            var instance = instances[lease.InstanceId];
            var item = instance.Work.SingleOrDefault(w => w.Id == lease.WorkItem.Id && w.Kind == lease.WorkItem.Kind);
            if (item is null || item.Status != WorkStatus.Leased || item.LeaseId != lease.WorkItem.LeaseId)
                return Task.FromResult(false);
            var status = nextAttemptAt.HasValue ? WorkStatus.Pending : error is null ? WorkStatus.Delivered : WorkStatus.Failed;
            Replace(instance, item, item with { Status = status, LeaseId = null, LeaseUntil = null, LastError = error,
                NextAttemptAt = nextAttemptAt ?? item.NextAttemptAt });
            return Task.FromResult(true);
        }
    }

    private void Replace(InstanceRecord instance, WorkItem original, WorkItem replacement) =>
        instances[instance.Id] = instance with
        {
            Revision = instance.Revision + 1,
            Work = instance.Work.Select(w => w == original ? replacement : w).ToArray()
        };
}
