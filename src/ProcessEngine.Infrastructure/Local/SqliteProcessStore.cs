using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.Data.Sqlite;
using ProcessEngine.Application.Ports;
using ProcessEngine.Core.Execution;

namespace ProcessEngine.Infrastructure.Local;

public sealed class SqliteProcessStore : IProcessStore
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        Converters = { new JsonStringEnumConverter() }
    };

    private readonly string connectionString;

    public SqliteProcessStore(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (path == ":memory:")
            throw new ArgumentException("A persistent SQLite file is required.", nameof(path));

        var fullPath = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(fullPath)!);
        connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = fullPath, DefaultTimeout = 10
        }.ToString();

        using var connection = Open();
        using var schema = Command(connection, null, """
            CREATE TABLE IF NOT EXISTS definition_versions (
                key TEXT NOT NULL, version INTEGER NOT NULL, record_json TEXT NOT NULL,
                PRIMARY KEY (key, version));
            CREATE TABLE IF NOT EXISTS removed_demo_users (id TEXT PRIMARY KEY NOT NULL);
            CREATE TABLE IF NOT EXISTS archived_definitions (key TEXT NOT NULL PRIMARY KEY);
            CREATE TABLE IF NOT EXISTS instances (
                id TEXT NOT NULL PRIMARY KEY, revision INTEGER NOT NULL, record_json TEXT NOT NULL);
            CREATE TABLE IF NOT EXISTS command_receipts (
                actor_id TEXT NOT NULL, command_id TEXT NOT NULL, fingerprint TEXT NOT NULL,
                http_status INTEGER NOT NULL, body_json TEXT NOT NULL,
                PRIMARY KEY (actor_id, command_id));
            """);
        schema.ExecuteNonQuery();
    }

    public Task<DefinitionVersion?> GetDefinitionAsync(string key, int version, CancellationToken ct) =>
        Read(ct, db => Query<DefinitionVersion>(db, null,
            "SELECT record_json FROM definition_versions WHERE key = $key AND version = $version",
            ("$key", key), ("$version", version)).SingleOrDefault());

    public Task<IReadOnlyList<DefinitionVersion>> ListLatestAsync(CancellationToken ct) =>
        Read<IReadOnlyList<DefinitionVersion>>(ct, db => Query<DefinitionVersion>(db, null, """
            SELECT d.record_json FROM definition_versions d
            JOIN (SELECT key, MAX(version) AS version FROM definition_versions GROUP BY key) latest
            ON latest.key = d.key AND latest.version = d.version
            WHERE d.key NOT IN (SELECT key FROM archived_definitions)
            """).OrderBy(d => d.Key, StringComparer.Ordinal).ToArray());

    public Task<bool> ArchiveDefinitionAsync(string key, CancellationToken ct) =>
        Write(ct, (db, tx) =>
        {
            if (IsArchived(db, tx, key))
                return true;

            return Execute(db, tx, """
                INSERT INTO archived_definitions (key)
                SELECT $key WHERE EXISTS (SELECT 1 FROM definition_versions WHERE key = $key)
                """, ("$key", key)) == 1;
        });

    private static bool IsArchived(SqliteConnection db, SqliteTransaction tx, string key)
    {
        using var command = Command(db, tx, "SELECT 1 FROM archived_definitions WHERE key = $key", ("$key", key));
        return command.ExecuteScalar() is not null;
    }

    public Task<InstanceRecord?> GetInstanceAsync(string id, CancellationToken ct) =>
        Read(ct, db => GetInstance(db, null, id));

    public Task<IReadOnlyList<UserTask>> ListOpenTasksAsync(string assigneeId, CancellationToken ct) =>
        Read<IReadOnlyList<UserTask>>(ct, db => Query<InstanceRecord>(db, null,
            "SELECT record_json FROM instances").SelectMany(i => i.State.Tasks)
            .Where(t => t.Status == UserTaskStatus.Open && t.AssigneeId == assigneeId)
            .OrderBy(t => t.Id, StringComparer.Ordinal).ToArray());

    public Task<CommandReceipt?> GetReceiptAsync(CommandKey key, CancellationToken ct) =>
        Read(ct, db => GetReceipt(db, null, key));

    public Task<CommitResult> PublishAsync(DefinitionVersion draft, CommandReceipt receipt, CancellationToken ct, bool createOnly = false) =>
        Commit(ct, receipt, (db, tx) =>
        {
            if (IsArchived(db, tx, draft.Key))
                return new(CommitKind.DefinitionArchived);
            foreach (var assignee in draft.Graph.Nodes.Values.Select(node => node.AssigneeId).OfType<string>().Distinct())
            {
                using var removed = Command(db, tx, "SELECT 1 FROM removed_demo_users WHERE id = $id", ("$id", assignee));
                if (removed.ExecuteScalar() is not null)
                    return new(CommitKind.RemovedAssignee);
            }
            using var next = Command(db, tx,
                "SELECT COALESCE(MAX(version), 0) + 1 FROM definition_versions WHERE key = $key",
                ("$key", draft.Key));
            var version = checked((int)(long)next.ExecuteScalar()!);
            if (createOnly && version != 1)
                return new(CommitKind.Conflict);
            var published = draft with { Version = version };
            var body = JsonNode.Parse(receipt.BodyJson)?.AsObject()
                ?? throw new JsonException("Publication receipt must contain a JSON object.");
            body["version"] = version;
            var saved = receipt with { BodyJson = body.ToJsonString(Json) };
            Execute(db, tx,
                "INSERT INTO definition_versions (key, version, record_json) VALUES ($key, $version, $json)",
                ("$key", draft.Key), ("$version", version), ("$json", Encode(published)));
            return new(CommitKind.Applied, Receipt: saved);
        });

    public Task<CommitResult> CreateAsync(InstanceRecord instance, CommandReceipt receipt, CancellationToken ct) =>
        Commit(ct, receipt, (db, tx) =>
        {
            if (IsArchived(db, tx, instance.DefinitionKey))
                return new(CommitKind.DefinitionArchived);
            var created = instance with { Revision = 0 };
            var count = Execute(db, tx, """
                INSERT INTO instances (id, revision, record_json) VALUES ($id, 0, $json)
                ON CONFLICT(id) DO NOTHING
                """, ("$id", created.Id), ("$json", Encode(created)));
            return count == 1 ? new(CommitKind.Applied, 0, receipt) : new(CommitKind.Conflict);
        });

    public Task<CommitResult> SaveAsync(InstanceRecord instance, long expectedRevision, CommandReceipt? receipt, CancellationToken ct) =>
        Commit(ct, receipt, (db, tx) =>
        {
            var current = GetInstance(db, tx, instance.Id);
            if (current is null || current.Revision != expectedRevision ||
                current.DefinitionKey != instance.DefinitionKey || current.Version != instance.Version)
                return new(CommitKind.Conflict, current?.Revision);

            var saved = instance with { Revision = checked(expectedRevision + 1) };
            return Update(db, tx, saved, expectedRevision)
                ? new(CommitKind.Applied, saved.Revision, receipt)
                : new(CommitKind.Conflict);
        });

    public Task<WorkLease?> ClaimAsync(string kind, DateTimeOffset now, DateTimeOffset leaseUntil, CancellationToken ct)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(leaseUntil, now);
        return Write<WorkLease?>(ct, (db, tx) =>
        {
            var candidate = Query<InstanceRecord>(db, tx, "SELECT record_json FROM instances")
                .SelectMany(i => i.Work.Select((work, index) => (Instance: i, Work: work, Index: index)))
                .Where(x => x.Work.Kind == kind &&
                    ((x.Work.Status == "Pending" && x.Work.NextAttemptAt <= now) ||
                     (x.Work.Status == "Leased" && x.Work.LeaseUntil <= now)))
                .OrderBy(x => x.Work.NextAttemptAt)
                .ThenBy(x => x.Instance.Id, StringComparer.Ordinal)
                .ThenBy(x => x.Work.Id, StringComparer.Ordinal)
                .FirstOrDefault();

            if (candidate.Instance is null)
                return null;

            var claimed = candidate.Work with
            {
                Status = "Leased", Attempts = checked(candidate.Work.Attempts + 1),
                LeaseId = Guid.NewGuid(), LeaseUntil = leaseUntil.ToUniversalTime()
            };
            var saved = UpdateWork(db, tx, candidate.Instance, candidate.Index, claimed);
            return new WorkLease(saved.Id, claimed, saved.Revision);
        });
    }

    public Task<bool> SettleAsync(WorkLease lease, DateTimeOffset? nextAttemptAt, string? error, CancellationToken ct) =>
        Write(ct, (db, tx) =>
        {
            var instance = GetInstance(db, tx, lease.InstanceId);
            if (instance is null || lease.WorkItem.LeaseId is null)
                return false;

            // Other jobs can advance the revision while this lease is still valid.
            for (var index = 0; index < instance.Work.Count; index++)
            {
                var current = instance.Work[index];
                if (current.Id != lease.WorkItem.Id || current.Kind != lease.WorkItem.Kind ||
                    current.Status != "Leased" || current.LeaseId != lease.WorkItem.LeaseId)
                    continue;

                var settled = current with
                {
                    Status = nextAttemptAt.HasValue ? "Pending" : error is null ? "Delivered" : "Failed",
                    NextAttemptAt = nextAttemptAt?.ToUniversalTime() ?? current.NextAttemptAt,
                    LeaseId = null, LeaseUntil = null, LastError = error
                };
                UpdateWork(db, tx, instance, index, settled);
                return true;
            }

            return false;
        });

    private Task<CommitResult> Commit(CancellationToken ct, CommandReceipt? receipt,
        Func<SqliteConnection, SqliteTransaction, CommitResult> change) =>
        Write(ct, (db, tx) =>
        {
            if (receipt is not null && GetReceipt(db, tx, receipt.Key) is { } previous)
                return new CommitResult(previous.Fingerprint == receipt.Fingerprint
                    ? CommitKind.Duplicate : CommitKind.Conflict, Receipt: previous);

            var result = change(db, tx);
            if (result.Kind == CommitKind.Applied && result.Receipt is { } saved)
                Execute(db, tx, """
                    INSERT INTO command_receipts (actor_id, command_id, fingerprint, http_status, body_json)
                    VALUES ($actor, $command, $fingerprint, $status, $body)
                    """, ("$actor", saved.Key.ActorId), ("$command", saved.Key.CommandId.ToString("D")),
                    ("$fingerprint", saved.Fingerprint), ("$status", saved.HttpStatus), ("$body", saved.BodyJson));
            return result;
        });

    private static InstanceRecord UpdateWork(SqliteConnection db, SqliteTransaction tx,
        InstanceRecord instance, int index, WorkItem changed)
    {
        var items = instance.Work.ToArray();
        items[index] = changed;
        var saved = instance with { Revision = checked(instance.Revision + 1), Work = items };
        if (!Update(db, tx, saved, instance.Revision))
            throw new InvalidOperationException("The locked instance revision changed.");
        return saved;
    }

    private static bool Update(SqliteConnection db, SqliteTransaction tx, InstanceRecord saved, long expected) =>
        Execute(db, tx, """
            UPDATE instances SET revision = $revision, record_json = $json
            WHERE id = $id AND revision = $expected
            """, ("$revision", saved.Revision), ("$json", Encode(saved)),
            ("$id", saved.Id), ("$expected", expected)) == 1;

    private static InstanceRecord? GetInstance(SqliteConnection db, SqliteTransaction? tx, string id) =>
        Query<InstanceRecord>(db, tx, "SELECT record_json FROM instances WHERE id = $id",
            ("$id", id)).SingleOrDefault();

    private static CommandReceipt? GetReceipt(SqliteConnection db, SqliteTransaction? tx, CommandKey key)
    {
        using var command = Command(db, tx, """
            SELECT fingerprint, http_status, body_json FROM command_receipts
            WHERE actor_id = $actor AND command_id = $command
            """, ("$actor", key.ActorId), ("$command", key.CommandId.ToString("D")));
        using var reader = command.ExecuteReader();
        return reader.Read() ? new(key, reader.GetString(0), reader.GetInt32(1), reader.GetString(2)) : null;
    }

    private SqliteConnection Open()
    {
        var db = new SqliteConnection(connectionString);
        try
        {
            db.Open();
            return db;
        }
        catch
        {
            db.Dispose();
            throw;
        }
    }

    // Microsoft.Data.Sqlite executes database operations synchronously.
    private Task<T> Read<T>(CancellationToken ct, Func<SqliteConnection, T> operation)
    {
        ct.ThrowIfCancellationRequested();
        using var db = Open();
        return Task.FromResult(operation(db));
    }

    private Task<T> Write<T>(CancellationToken ct, Func<SqliteConnection, SqliteTransaction, T> operation) =>
        Read(ct, db =>
        {
            // Reserve the writer lock before checking receipts, versions or leases.
            using var tx = db.BeginTransaction(deferred: false);
            ct.ThrowIfCancellationRequested();
            var result = operation(db, tx);
            ct.ThrowIfCancellationRequested();
            tx.Commit();
            return result;
        });

    private static List<T> Query<T>(SqliteConnection db, SqliteTransaction? tx, string sql,
        params (string Name, object Value)[] parameters)
    {
        using var command = Command(db, tx, sql, parameters);
        using var reader = command.ExecuteReader();
        var rows = new List<T>();
        while (reader.Read())
            rows.Add(JsonSerializer.Deserialize<T>(reader.GetString(0), Json)
                ?? throw new JsonException("Stored record is null."));
        return rows;
    }

    private static int Execute(SqliteConnection db, SqliteTransaction tx, string sql,
        params (string Name, object Value)[] parameters)
    {
        using var command = Command(db, tx, sql, parameters);
        return command.ExecuteNonQuery();
    }

    private static SqliteCommand Command(SqliteConnection db, SqliteTransaction? tx, string sql,
        params (string Name, object Value)[] parameters)
    {
        var command = db.CreateCommand();
        command.Transaction = tx;
        command.CommandText = sql;
        foreach (var (name, value) in parameters)
            command.Parameters.AddWithValue(name, value);
        return command;
    }

    private static string Encode<T>(T value) => JsonSerializer.Serialize(value, Json);
}
