using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using ProcessEngine.Application.Ports;
using ProcessEngine.Infrastructure.Integrations;
using Xunit;

namespace ProcessEngine.Api.Tests;

public sealed class ApiTests
{
    [Fact]
    public async Task Authorizes_and_returns_problem_details_for_invalid_xml_and_json()
    {
        using var app = new ApiFactory();
        using var client = app.CreateClient();
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync("/health")).StatusCode);
        await Problem(await client.GetAsync("/api/definitions"), 401, "unauthorized");
        client.DefaultRequestHeaders.Add("X-User-Id", "student");
        await Problem(await client.PostAsJsonAsync("/api/definitions/flow/versions", Publication("<invalid>")), 403, "forbidden");
        await Problem(await client.GetAsync("/api/tasks?assigneeId=secretary"), 403, "forbidden");
        await Problem(await client.GetAsync("/api/instances/missing"), 404, "not_found");
        As(client, "supervisor");
        var problem = await Problem(await client.PostAsJsonAsync("/api/definitions/flow/versions",
            Publication("<!DOCTYPE a [<!ENTITY x SYSTEM 'file:///missing'>]><a>&x;</a>")), 422, "invalid_definition");
        Assert.Equal("invalid_xml", problem.GetProperty("errors")[0].GetProperty("code").GetString());
        await Problem(await client.PostAsync("/api/instances", new StringContent("{", Encoding.UTF8, "application/json")),
            400, "bad_request");
    }

    [Fact]
    public async Task Replays_receipt_and_recomputes_after_CAS_conflict()
    {
        using var app = new ApiFactory(runWorker: false);
        using var client = app.CreateClient();
        var id = await Start(client);
        app.Store.ForcedConflicts = 1;
        var commandId = Guid.NewGuid();
        var path = $"/api/instances/{id}/pause";
        var first = await client.PostAsJsonAsync(path, new { commandId, a = 1 });
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var original = await first.Content.ReadAsStringAsync();
        Assert.Equal(2, app.Store.SaveCalls);
        Assert.Equal(2, JsonNode.Parse(original)!["revision"]!.GetValue<long>());
        await Success(await client.PostAsJsonAsync($"/api/instances/{id}/resume", new { commandId = Guid.NewGuid() }));
        var replay = await client.PostAsJsonAsync(path + "?irrelevant=true", new { a = 1, commandId });
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(original, await replay.Content.ReadAsStringAsync());
        await Problem(await client.PostAsJsonAsync(path, new { commandId, a = 2 }), 409, "command_conflict");

        app.Store.ForcedConflicts = 3;
        var retry = new { commandId = Guid.NewGuid() };
        await Problem(await client.PostAsJsonAsync(path, retry), 503, "store_unavailable");
        Assert.Equal(HttpStatusCode.OK, (await client.PostAsJsonAsync(path, retry)).StatusCode);
    }

    [Fact]
    public async Task Executes_demo_and_completes_parallel_branches_once()
    {
        using var app = new ApiFactory();
        using var client = app.CreateClient();
        var id = await Start(client);
        await Eventually(async () => (await app.Store.GetInstanceAsync(id, default))!.State.Tasks.Count == 2);
        As(client, "secretary");
        var tasks = await Success(await client.GetAsync("/api/tasks?assigneeId=secretary"));
        var task = tasks[0].GetProperty("id").GetString()!;
        var first = await Success(await client.PostAsJsonAsync($"/api/tasks/{Uri.EscapeDataString(task)}/complete",
            new { commandId = Guid.NewGuid(), result = new { approved = true } }));
        Assert.Equal(new[] { "Join", "SupervisorReview" }, first.GetProperty("activeNodeIds").EnumerateArray().Select(x => x.GetString()));
        As(client, "supervisor");
        var path = $"/api/tasks/{Uri.EscapeDataString(id + ":SupervisorReview")}/complete";
        var posts = await Task.WhenAll(Enumerable.Range(0, 2).Select(_ => client.PostAsJsonAsync(path,
            new { commandId = Guid.NewGuid(), result = new { approved = true } })));
        Assert.Single(posts, response => response.StatusCode == HttpStatusCode.OK);
        Assert.Single(posts, response => response.StatusCode == HttpStatusCode.Conflict);
        var current = await Success(await client.GetAsync($"/api/instances/{id}"));
        Assert.Equal("Approved", current.GetProperty("outcome").GetString());
        var history = await Success(await client.GetAsync($"/api/instances/{id}/history"));
        Assert.Single(history.EnumerateArray(), entry => entry.GetProperty("kind").GetString() == "Completed");
    }

    [Fact]
    public async Task Retries_service_failure_with_the_same_id_and_marks_process_failed()
    {
        using var app = new ApiFactory(validation: (_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));
        using var client = app.CreateClient();
        var id = await Start(client);
        await Eventually(async () => (await app.Store.GetInstanceAsync(id, default))!.State.Status.ToString() == "Failed");
        Assert.Equal(Enumerable.Repeat(id + ":ValidateRequest", 3), app.JobIds);
        var record = (await app.Store.GetInstanceAsync(id, default))!;
        Assert.Contains(record.Work, item => item.Kind == WorkKind.ServiceTask && item.Status == WorkStatus.Failed);
        Assert.Contains(record.History, entry => entry.Kind == "Failed" && entry.ActorId == "system");
    }

    [Fact]
    public async Task Ignores_a_response_received_after_cancellation()
    {
        var received = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var app = new ApiFactory(validation: async (_, ct) =>
        {
            received.TrySetResult();
            await release.Task.WaitAsync(ct);
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { valid = true }) };
        });
        using var client = app.CreateClient();
        var id = await Start(client);
        await received.Task.WaitAsync(TimeSpan.FromSeconds(4));
        try
        {
            await Success(await client.PostAsJsonAsync($"/api/instances/{id}/cancel", new { commandId = Guid.NewGuid() }));
        }
        finally
        {
            release.TrySetResult();
        }
        await Eventually(async () => (await app.Store.GetInstanceAsync(id, default))!.Work
            .Where(item => item.Kind == WorkKind.Event).All(item => item.Status == WorkStatus.Delivered));
        var record = (await app.Store.GetInstanceAsync(id, default))!;
        Assert.Equal("Cancelled", record.State.Status.ToString());
        Assert.DoesNotContain(record.History, entry => entry.Kind == "ServiceCompleted");
        Assert.Contains(record.Work, item => item.Kind == WorkKind.ServiceTask && item.Status == WorkStatus.Cancelled);
    }

    private static async Task<string> Start(HttpClient client)
    {
        As(client, "supervisor");
        var xml = await File.ReadAllTextAsync("Demo/department-approval.bpmn");
        var settings = JsonNode.Parse(await File.ReadAllTextAsync("Demo/department-approval.json"))!;
        var publish = await client.PostAsJsonAsync("/api/definitions/department-approval/versions", new
        {
            commandId = Guid.NewGuid(), bpmnXml = xml,
            nodeSettings = settings["nodeSettings"], transitionSettings = settings["transitionSettings"]
        });
        var definition = await Success(publish);
        Assert.Equal(HttpStatusCode.Created, publish.StatusCode);
        Assert.Equal(xml, definition.GetProperty("bpmnXml").GetString());
        Assert.Equal(1, definition.GetProperty("version").GetInt32());
        As(client, "student");
        var start = await client.PostAsJsonAsync("/api/instances", new
        {
            commandId = Guid.NewGuid(), definitionKey = "department-approval", version = 1,
            input = new { title = "BPE", description = "" }
        });
        var instance = await Success(start);
        Assert.Equal(HttpStatusCode.Created, start.StatusCode);
        return instance.GetProperty("id").GetString()!;
    }

    private static object Publication(string xml) => new
    {
        commandId = Guid.NewGuid(), bpmnXml = xml, nodeSettings = new { }, transitionSettings = new { }
    };

    private static void As(HttpClient client, string actor)
    {
        client.DefaultRequestHeaders.Remove("X-User-Id");
        client.DefaultRequestHeaders.Add("X-User-Id", actor);
    }

    private static async Task<JsonElement> Success(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, body);
        return JsonSerializer.Deserialize<JsonElement>(body);
    }

    private static async Task<JsonElement> Problem(HttpResponseMessage response, int status, string code)
    {
        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("about:blank", body.GetProperty("type").GetString());
        Assert.Equal(code, body.GetProperty("code").GetString());
        return body;
    }

    private static async Task Eventually(Func<Task<bool>> condition)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(12));
        while (!await condition())
            await Task.Delay(50, timeout.Token);
    }

    private sealed class ApiFactory(bool runWorker = true,
        Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>>? validation = null) : WebApplicationFactory<Program>
    {
        public TestStore Store { get; } = new();
        public ConcurrentQueue<string> JobIds { get; } = new();

        protected override void ConfigureWebHost(IWebHostBuilder builder) => builder.ConfigureServices(services =>
        {
            services.RemoveAll<IProcessStore>();
            services.AddSingleton<IProcessStore>(Store);
            if (!runWorker)
                services.RemoveAll<IHostedService>();
            services.AddHttpClient<HttpValidationHandler>().ConfigurePrimaryHttpMessageHandler(() => new Stub(async (request, ct) =>
            {
                Assert.Equal("/validate-request", request.RequestUri!.AbsolutePath);
                JobIds.Enqueue(request.Headers.GetValues("Idempotency-Key").Single());
                if (validation is not null)
                    return await validation(request, ct);
                return new HttpResponseMessage(HttpStatusCode.OK) { Content = JsonContent.Create(new { valid = true }) };
            }));
            services.AddHttpClient<HttpProcessEventPublisher>().ConfigurePrimaryHttpMessageHandler(() => new Stub(async (request, ct) =>
            {
                Assert.Equal("/process-events", request.RequestUri!.AbsolutePath);
                var body = await request.Content!.ReadFromJsonAsync<JsonElement>(ct);
                Assert.Equal(body.GetProperty("eventId").GetString(), request.Headers.GetValues("Idempotency-Key").Single());
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }));
        });
    }

    private sealed class Stub(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> handler) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => handler(request, ct);
    }
}
