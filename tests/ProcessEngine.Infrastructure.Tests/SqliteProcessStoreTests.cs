using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using ProcessEngine.Application.Ports;
using ProcessEngine.Core.Definitions;
using ProcessEngine.Core.Execution;
using ProcessEngine.Infrastructure.Local;
using Xunit;

namespace ProcessEngine.Infrastructure.Tests;

public sealed class SqliteProcessStoreTests : IDisposable
{
    private static readonly DateTimeOffset Now = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
    private static readonly JsonElement Empty = JsonSerializer.SerializeToElement(new { });
    private static readonly CancellationToken Ct = CancellationToken.None;
    private readonly string directory = Path.Combine(Path.GetTempPath(), "bpe-tests-" + Guid.NewGuid());
    private string Database => Path.Combine(directory, "bpe.db");

    [Fact]
    public async Task CompetingSavesApplyOnlyOneSnapshotAndReceipt()
    {
        var first = new SqliteProcessStore(Database);
        var second = new SqliteProcessStore(Database);
        var initial = Instance("one");
        Assert.Equal(0L, (await first.CreateAsync(initial with { Revision = 42 }, Receipt(), Ct)).Revision);
        var left = Receipt();
        var right = Receipt();
        var outcomes = await Race(
            () => first.SaveAsync(initial with { History = [History("left")] }, 0, left, Ct),
            () => second.SaveAsync(initial with { History = [History("right")] }, 0, right, Ct));

        Assert.Single(outcomes, x => x.Kind == CommitKind.Applied);
        Assert.Single(outcomes, x => x.Kind == CommitKind.Conflict);
        var wonLeft = outcomes[0].Kind == CommitKind.Applied;
        var stored = Assert.IsType<InstanceRecord>(await second.GetInstanceAsync(initial.Id, Ct));
        Assert.Equal(1, stored.Revision);
        Assert.Equal(wonLeft ? "left" : "right", Assert.Single(stored.History).Kind);
        Assert.Equal(wonLeft ? left : right, await first.GetReceiptAsync((wonLeft ? left : right).Key, Ct));
        Assert.Null(await second.GetReceiptAsync((wonLeft ? right : left).Key, Ct));
    }

    [Fact]
    public async Task CommandKeyIsGlobalAcrossOperationsAndInstances()
    {
        var first = new SqliteProcessStore(Database);
        var second = new SqliteProcessStore(Database);
        var receipt = Receipt();
        var outcomes = await Race(
            () => first.CreateAsync(Instance("one"), receipt, Ct),
            () => second.CreateAsync(Instance("two"), receipt with { BodyJson = "{\"id\":\"two\"}" }, Ct));
        var applied = Assert.Single(outcomes, x => x.Kind == CommitKind.Applied);
        Assert.Equal(applied.Receipt, Assert.Single(outcomes, x => x.Kind == CommitKind.Duplicate).Receipt);
        Assert.Null(await first.GetInstanceAsync(outcomes[0].Kind == CommitKind.Applied ? "two" : "one", Ct));
        var conflict = await second.PublishAsync(Draft("v1"), receipt with { Fingerprint = "different" }, Ct);
        Assert.Equal(CommitKind.Conflict, conflict.Kind);
        Assert.Empty(await second.ListLatestAsync(Ct));

        var anotherActor = receipt with { Key = receipt.Key with { ActorId = "supervisor" } };
        Assert.Equal(CommitKind.Applied, (await second.PublishAsync(Draft("v1"), anotherActor, Ct)).Kind);
    }

    [Fact]
    public async Task ConcurrentPublicationAssignsDistinctVersions()
    {
        var first = new SqliteProcessStore(Database);
        var second = new SqliteProcessStore(Database);
        var outcomes = await Race(
            () => first.PublishAsync(Draft("a"), Receipt(), Ct),
            () => second.PublishAsync(Draft("b"), Receipt(), Ct));
        Assert.All(outcomes, x => Assert.Equal(CommitKind.Applied, x.Kind));
        Assert.Equal(new[] { 1, 2 }, outcomes.Select(x => VersionOf(x.Receipt!)).Order().ToArray());
        Assert.Equal(2, Assert.Single(await first.ListLatestAsync(Ct)).Version);
    }

    [Fact]
    public async Task RestartRestoresPinnedVersionTasksHistoryAndWork()
    {
        var first = new SqliteProcessStore(Database);
        var receipt = Receipt();
        var published = await first.PublishAsync(Draft("old"), receipt, Ct);
        var initial = Instance("one") with { History = [History("Started")] };
        await first.CreateAsync(initial, Receipt(), Ct);
        await first.PublishAsync(Draft("new"), Receipt(), Ct);

        SqliteConnection.ClearAllPools();
        var restarted = new SqliteProcessStore(Database);
        var duplicate = await restarted.PublishAsync(Draft("old"), receipt, Ct);
        Assert.Equal(CommitKind.Duplicate, duplicate.Kind);
        Assert.Equal(published.Receipt, duplicate.Receipt);
        Assert.Equal(1, VersionOf(duplicate.Receipt!));
        Assert.Equal("new", Assert.Single(await restarted.ListLatestAsync(Ct)).Name);
        var restored = Assert.IsType<InstanceRecord>(await restarted.GetInstanceAsync("one", Ct));
        Assert.Equal(1, restored.Version);
        Assert.Equal("old", (await restarted.GetDefinitionAsync(restored.DefinitionKey, restored.Version, Ct))!.Name);
        Assert.Equal(CommitKind.Conflict, (await restarted.SaveAsync(restored with { Version = 2 }, 0, null, Ct)).Kind);
        Assert.Equal("Started", Assert.Single(restored.History).Kind);
        Assert.Equal("one:review", Assert.Single(await restarted.ListOpenTasksAsync("secretary", Ct)).Id);
        Assert.Equal("Pending", Assert.Single(restored.Work).Status);
    }

    [Fact]
    public async Task ExpiredLeaseCanBeClaimedOnceAndOldOwnerCannotSettle()
    {
        var first = new SqliteProcessStore(Database);
        var second = new SqliteProcessStore(Database);
        await first.CreateAsync(Instance("one"), Receipt(), Ct);
        var old = Assert.IsType<WorkLease>(await first.ClaimAsync("Event", Now, Now.AddSeconds(1), Ct));
        Assert.Equal(1, old.Revision);
        Assert.Null(await second.ClaimAsync("Event", Now, Now.AddSeconds(2), Ct));
        var outcomes = await Race(
            () => first.ClaimAsync("Event", Now.AddSeconds(1), Now.AddSeconds(2), Ct),
            () => second.ClaimAsync("Event", Now.AddSeconds(1), Now.AddSeconds(2), Ct));
        var current = Assert.IsType<WorkLease>(Assert.Single(outcomes, x => x is not null));
        Assert.Equal(2, current.Revision);
        Assert.Equal(2, current.WorkItem.Attempts);
        Assert.NotEqual(old.WorkItem.LeaseId, current.WorkItem.LeaseId);
        Assert.False(await first.SettleAsync(old, null, null, Ct));

        var retryAt = Now.AddSeconds(4);
        Assert.True(await second.SettleAsync(current, retryAt, "retry", Ct));
        Assert.Null(await first.ClaimAsync("Event", Now.AddSeconds(3), Now.AddSeconds(5), Ct));
        var retry = Assert.IsType<WorkLease>(await first.ClaimAsync("Event", retryAt, retryAt.AddSeconds(1), Ct));
        Assert.Equal(4, retry.Revision);
        Assert.Equal("retry", retry.WorkItem.LastError);
        Assert.True(await first.SettleAsync(retry, null, "terminal", Ct));
        var saved = Assert.IsType<InstanceRecord>(await second.GetInstanceAsync("one", Ct));
        Assert.Equal(5, saved.Revision);
        var work = Assert.Single(saved.Work);
        Assert.Equal("Failed", work.Status);
        Assert.Null(work.LeaseId);
        Assert.Null(work.LeaseUntil);
    }

    [Fact]
    public async Task ReceiptWriteFailureRollsBackSnapshot()
    {
        var store = new SqliteProcessStore(Database);
        var initial = Instance("one");
        await store.CreateAsync(initial, Receipt(), Ct);
        using var connection = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = Database }.ToString());
        connection.Open();
        using var trigger = connection.CreateCommand();
        trigger.CommandText = """
            CREATE TRIGGER reject_receipt BEFORE INSERT ON command_receipts
            BEGIN SELECT RAISE(ABORT, 'receipt unavailable'); END;
            """;
        trigger.ExecuteNonQuery();

        var receipt = Receipt();
        await Assert.ThrowsAsync<SqliteException>(async () =>
            await store.SaveAsync(initial with { History = [History("unsaved")] }, 0, receipt, Ct));
        Assert.Null(await store.GetReceiptAsync(receipt.Key, Ct));
        var stored = Assert.IsType<InstanceRecord>(await store.GetInstanceAsync(initial.Id, Ct));
        Assert.Equal(0, stored.Revision);
        Assert.Empty(stored.History);
    }

    [Fact]
    public void MetagraphModeRejectsUnverifiedAtomicWrites()
    {
        var config = new ConfigurationManager { ["Store:Mode"] = "Metagraph" };
        Assert.Throws<NotSupportedException>(() => new ServiceCollection().AddProcessStorage(config));
    }

    [Fact]
    public async Task ConfiguredSqliteProfileUsesThePersistentFile()
    {
        var config = new ConfigurationManager
        {
            ["Store:Mode"] = "Sqlite", ["Store:SqlitePath"] = Database
        };
        using (var provider = new ServiceCollection().AddProcessStorage(config).BuildServiceProvider())
        {
            var store = provider.GetRequiredService<IProcessStore>();
            await store.CreateAsync(Instance("one"), Receipt(), Ct);
            var lease = Assert.IsType<WorkLease>(await store.ClaimAsync("Event", Now, Now.AddSeconds(1), Ct));
            Assert.True(await store.SettleAsync(lease, null, null, Ct));
        }

        Assert.True(File.Exists(Database));
        using var restarted = new ServiceCollection().AddProcessStorage(config).BuildServiceProvider();
        var snapshot = Assert.IsType<InstanceRecord>(
            await restarted.GetRequiredService<IProcessStore>().GetInstanceAsync("one", Ct));
        Assert.Equal(2, snapshot.Revision);
        Assert.Equal("Delivered", Assert.Single(snapshot.Work).Status);
    }

    private static async Task<T[]> Race<T>(Func<Task<T>> first, Func<Task<T>> second)
    {
        var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var left = Task.Run(async () => { await start.Task; return await first(); });
        var right = Task.Run(async () => { await start.Task; return await second(); });
        start.SetResult();
        return await Task.WhenAll(left, right);
    }

    private static DefinitionVersion Draft(string name) =>
        new("approval", 0, name, "<definitions/>", Empty, Empty, new ProcessGraph("start",
            new Dictionary<string, Node> { ["start"] = new("start", NodeKind.Start) },
            new Dictionary<string, Flow>(), new Dictionary<string, string>()), Now);

    private static InstanceRecord Instance(string id) =>
        new(id, "approval", 1, 0,
            new ExecutionState(id, ProcessStatus.Running, Empty, new Dictionary<string, JsonElement>(),
                [new("review", "incoming", TokenState.WaitingTask)],
                [new(id + ":review", id, "review", "secretary", UserTaskStatus.Open)],
                new Dictionary<string, JobResult>(), null, 0),
            [], [new(id + ":1", "Event", "Pending", Empty, 0, Now)], "student");

    private static CommandReceipt Receipt() => new(new("student", Guid.NewGuid()), "fingerprint", 201, "{}");

    private static TransitionRecord History(string kind) =>
        new(1, kind, Now, "student", null, null, null, null, ProcessStatus.Running);

    private static int VersionOf(CommandReceipt receipt)
    {
        using var body = JsonDocument.Parse(receipt.BodyJson);
        return body.RootElement.GetProperty("version").GetInt32();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        if (Directory.Exists(directory))
            Directory.Delete(directory, recursive: true);
    }
}

