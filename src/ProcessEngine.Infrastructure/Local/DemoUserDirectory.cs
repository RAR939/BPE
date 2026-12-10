using System.Text.Json;
using Microsoft.Data.Sqlite;
using ProcessEngine.Application.Ports;

namespace ProcessEngine.Infrastructure.Local;

public sealed record DemoUser(string Id, string Name, string Role);

public sealed record ProcessRole(string Id, string Name, IReadOnlyList<string> Permissions);

public enum RoleRemoval { Removed, NotFound, BuiltIn, InUse }
public enum UserRemoval { Removed, NotFound, InUse }

public sealed class DemoUserDirectory
{
    private static readonly DemoUser[] BuiltIn =
    [
        new("student", "Студент", "initiator"),
        new("secretary", "Секретарь", "executor"),
        new("supervisor", "Руководитель", "administrator")
    ];

    private static readonly IReadOnlyList<ProcessRole> DefaultRoles = Array.AsReadOnly<ProcessRole>(
    [
        new("initiator", "Инициатор", Array.AsReadOnly([ProcessPermissions.StartProcess])),
        new("executor", "Исполнитель", Array.Empty<string>()),
        new("administrator", "Администратор", Array.AsReadOnly([
            ProcessPermissions.StartProcess, ProcessPermissions.PublishProcess,
            ProcessPermissions.ManageInstances, ProcessPermissions.ManageUsers
        ]))
    ]);

    private readonly string connectionString;

    public DemoUserDirectory(string path)
    {
        path = Path.GetFullPath(path);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        connectionString = new SqliteConnectionStringBuilder { DataSource = path, DefaultTimeout = 10 }.ToString();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS demo_users (
                id TEXT PRIMARY KEY NOT NULL, name TEXT NOT NULL, role TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS removed_demo_users (id TEXT PRIMARY KEY NOT NULL);
            CREATE TABLE IF NOT EXISTS process_roles (
                id TEXT PRIMARY KEY NOT NULL, name TEXT NOT NULL, permissions_json TEXT NOT NULL
            );
            UPDATE demo_users SET role = CASE role
                WHEN 'student' THEN 'initiator'
                WHEN 'secretary' THEN 'executor'
                WHEN 'supervisor' THEN 'administrator'
                ELSE role
            END WHERE role IN ('student', 'secretary', 'supervisor');
            """;
        command.ExecuteNonQuery();
    }

    public DemoUser? Find(string id)
    {
        var builtIn = BuiltIn.FirstOrDefault(user => user.Id == id);
        if (builtIn is not null)
            return builtIn;

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, name, role FROM demo_users WHERE id = $id AND id NOT IN (SELECT id FROM removed_demo_users)";
        command.Parameters.AddWithValue("$id", id);
        using var reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    public IReadOnlyList<DemoUser> List()
    {
        var users = BuiltIn.ToList();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, name, role FROM demo_users WHERE id NOT IN (SELECT id FROM removed_demo_users) ORDER BY id";
        using var reader = command.ExecuteReader();
        while (reader.Read())
            users.Add(Read(reader));
        return users;
    }

    public bool TryAdd(DemoUser user)
    {
        if (BuiltIn.Any(existing => existing.Id == user.Id))
            return false;

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO demo_users (id, name, role)
            SELECT $id, $name, $role WHERE $builtIn OR EXISTS (SELECT 1 FROM process_roles WHERE id = $role)
            ON CONFLICT(id) DO NOTHING
            """;
        command.Parameters.AddWithValue("$builtIn", DefaultRoles.Any(role => role.Id == user.Role));
        command.Parameters.AddWithValue("$id", user.Id);
        command.Parameters.AddWithValue("$name", user.Name);
        command.Parameters.AddWithValue("$role", user.Role);
        return command.ExecuteNonQuery() == 1;
    }

    public static bool IsBuiltInUser(string id) => BuiltIn.Any(user => user.Id == id);

    public bool TryChangeRole(DemoUser user, string roleId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE demo_users SET role = $role
            WHERE id = $id AND role = $previous
              AND id NOT IN (SELECT id FROM removed_demo_users)
              AND ($builtIn OR EXISTS (SELECT 1 FROM process_roles WHERE id = $role))
            """;
        command.Parameters.AddWithValue("$role", roleId);
        command.Parameters.AddWithValue("$id", user.Id);
        command.Parameters.AddWithValue("$previous", user.Role);
        command.Parameters.AddWithValue("$builtIn", DefaultRoles.Any(role => role.Id == roleId));
        return command.ExecuteNonQuery() == 1;
    }

    public UserRemoval RemoveUser(DemoUser user)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$id", user.Id);
        command.Parameters.AddWithValue("$role", user.Role);

        command.CommandText = """
            SELECT 1 FROM demo_users WHERE id = $id AND role = $role
              AND id NOT IN (SELECT id FROM removed_demo_users)
            """;
        if (command.ExecuteScalar() is null)
            return UserRemoval.NotFound;

        // The API and user directory can be used before the process store has created its tables.
        command.CommandText = "SELECT 1 FROM sqlite_schema WHERE type = 'table' AND name = 'instances'";
        if (command.ExecuteScalar() is not null)
        {
            command.CommandText = """
                SELECT 1 FROM instances AS i, json_each(i.record_json, '$.state.tasks') AS t
                WHERE json_extract(t.value, '$.assigneeId') = $id AND json_extract(t.value, '$.status') = 'Open'
                UNION ALL
                SELECT 1 FROM definition_versions AS d, json_each(d.record_json, '$.graph.nodes') AS n
                WHERE json_extract(n.value, '$.assigneeId') = $id
                  AND (NOT EXISTS (SELECT 1 FROM archived_definitions AS a WHERE a.key = d.key)
                    OR EXISTS (
                        SELECT 1 FROM instances AS i
                        WHERE json_extract(i.record_json, '$.definitionKey') = d.key
                          AND json_extract(i.record_json, '$.version') = d.version
                          AND json_extract(i.record_json, '$.state.status') IN ('Running', 'Paused')
                    ))
                LIMIT 1
                """;
            if (command.ExecuteScalar() is not null)
                return UserRemoval.InUse;
        }

        // Retain the identity and reserve its ID for historical records.
        command.CommandText = "INSERT INTO removed_demo_users (id) VALUES ($id)";
        command.ExecuteNonQuery();
        transaction.Commit();
        return UserRemoval.Removed;
    }

    public bool Can(string userId, string permission) =>
        Find(userId) is { } user && FindRole(user.Role)?.Permissions.Contains(permission, StringComparer.Ordinal) == true;

    public ProcessRole? FindRole(string id)
    {
        if (DefaultRoles.FirstOrDefault(role => role.Id == id) is { } builtIn)
            return builtIn;

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, name, permissions_json FROM process_roles WHERE id = $id";
        command.Parameters.AddWithValue("$id", id);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadRole(reader) : null;
    }

    public IReadOnlyList<ProcessRole> ListRoles()
    {
        var roles = DefaultRoles.ToList();
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, name, permissions_json FROM process_roles ORDER BY id";
        using var reader = command.ExecuteReader();
        while (reader.Read())
            roles.Add(ReadRole(reader));
        return roles;
    }

    public bool TryAddRole(ProcessRole role)
    {
        if (DefaultRoles.Any(existing => existing.Id == role.Id) || role.Id is "student" or "secretary" or "supervisor")
            return false;

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO process_roles (id, name, permissions_json)
            VALUES ($id, $name, $permissions) ON CONFLICT(id) DO NOTHING
            """;
        command.Parameters.AddWithValue("$id", role.Id);
        command.Parameters.AddWithValue("$name", role.Name);
        command.Parameters.AddWithValue("$permissions", JsonSerializer.Serialize(role.Permissions));
        return command.ExecuteNonQuery() == 1;
    }

    public RoleRemoval RemoveRole(string id)
    {
        if (DefaultRoles.Any(role => role.Id == id))
            return RoleRemoval.BuiltIn;

        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.Parameters.AddWithValue("$id", id);

        command.CommandText = "SELECT 1 FROM demo_users WHERE role = $id AND id NOT IN (SELECT id FROM removed_demo_users) LIMIT 1";
        if (command.ExecuteScalar() is not null)
            return RoleRemoval.InUse;

        command.CommandText = "DELETE FROM process_roles WHERE id = $id";
        var removed = command.ExecuteNonQuery() == 1;
        transaction.Commit();
        return removed ? RoleRemoval.Removed : RoleRemoval.NotFound;
    }

    private static ProcessRole ReadRole(SqliteDataReader reader) =>
        new(reader.GetString(0), reader.GetString(1), JsonSerializer.Deserialize<string[]>(reader.GetString(2))!);

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(connectionString);
        try { connection.Open(); return connection; }
        catch { connection.Dispose(); throw; }
    }

    private static DemoUser Read(SqliteDataReader reader) => new(reader.GetString(0), reader.GetString(1), reader.GetString(2));
}
