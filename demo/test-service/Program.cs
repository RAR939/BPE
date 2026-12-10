using System.Text.Json;
using Microsoft.Data.Sqlite;

var builder = WebApplication.CreateBuilder(args);
var path = Path.GetFullPath(builder.Configuration["Demo:SqlitePath"] ?? "data/demo-service.db");
Directory.CreateDirectory(Path.GetDirectoryName(path)!);
var receipts = new DemoReceipts(new SqliteConnectionStringBuilder { DataSource = path }.ToString());
receipts.Initialize();

var app = builder.Build();
app.MapGet("/health", () => Results.Ok(new { status = "ok" }));

app.MapPost("/validate-request", (ValidationRequest request, HttpRequest http) =>
{
    if (!MatchesId(http, request.JobId) || string.IsNullOrWhiteSpace(request.InstanceId) ||
        string.IsNullOrWhiteSpace(request.NodeId) || request.Input?.Title is null ||
        request.Input.Description is null)
        return Results.BadRequest();

    if (string.Equals(http.Headers["X-Demo-Fail"], "true", StringComparison.OrdinalIgnoreCase))
        return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);

    var body = JsonSerializer.Serialize(new { valid = !string.IsNullOrWhiteSpace(request.Input.Title) });
    var receipt = receipts.GetOrAdd("validation", request.JobId!, new Receipt(200, body));
    return Results.Text(receipt.Body, "application/json", statusCode: receipt.Status);
});

app.MapPost("/process-events", (EventRequest request, HttpRequest http) =>
{
    if (!MatchesId(http, request.EventId) || string.IsNullOrWhiteSpace(request.InstanceId) ||
        string.IsNullOrWhiteSpace(request.DefinitionKey) || request.Version <= 0 ||
        request.HistoryItem.ValueKind != JsonValueKind.Object)
        return Results.BadRequest();

    var receipt = receipts.GetOrAdd("event", request.EventId!, new Receipt(204, ""));
    return Results.StatusCode(receipt.Status);
});

app.Run();

static bool MatchesId(HttpRequest request, string? id)
{
    var keys = request.Headers["Idempotency-Key"];
    return !string.IsNullOrWhiteSpace(id) && keys.Count == 1 && keys[0] == id;
}

record ValidationRequest(string? JobId, string? InstanceId, string? NodeId, RequestInput? Input);
record RequestInput(string? Title, string? Description);
record EventRequest(string? EventId, string? InstanceId, string? DefinitionKey, int Version, JsonElement HistoryItem);
record Receipt(int Status, string Body);

sealed class DemoReceipts(string connectionString)
{
    public void Initialize()
    {
        using var connection = new SqliteConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            PRAGMA journal_mode = WAL;
            CREATE TABLE IF NOT EXISTS receipts (
                kind TEXT NOT NULL,
                id TEXT NOT NULL,
                status INTEGER NOT NULL,
                body TEXT NOT NULL,
                PRIMARY KEY (kind, id)
            );
            """;
        command.ExecuteNonQuery();
    }

    public Receipt GetOrAdd(string kind, string id, Receipt response)
    {
        using var connection = new SqliteConnection(connectionString);
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO receipts (kind, id, status, body)
            VALUES ($kind, $id, $status, $body)
            ON CONFLICT (kind, id) DO NOTHING;
            SELECT status, body FROM receipts WHERE kind = $kind AND id = $id;
            """;
        command.Parameters.AddWithValue("$kind", kind);
        command.Parameters.AddWithValue("$id", id);
        command.Parameters.AddWithValue("$status", response.Status);
        command.Parameters.AddWithValue("$body", response.Body);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
            throw new InvalidOperationException("The demo receipt was not saved.");
        return new Receipt(reader.GetInt32(0), reader.GetString(1));
    }
}
