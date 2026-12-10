using System.Text.Json.Serialization;
using ProcessEngine.Api.Endpoints;
using ProcessEngine.Api.Workers;
using ProcessEngine.Application.Commands;
using ProcessEngine.Application.Ports;
using ProcessEngine.Infrastructure.Integrations;
using ProcessEngine.Infrastructure;
using ProcessEngine.Infrastructure.Local;

var builder = WebApplication.CreateBuilder(args);
builder.Services.ConfigureHttpJsonOptions(options => options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ProcessEngine.Core.Execution.ProcessEngine>();
builder.Services.AddSingleton(_ => new DemoUserDirectory(builder.Configuration["Store:SqlitePath"] ?? Path.Combine("data", "bpe.db")));
builder.Services.AddScoped(services => new ProcessCommands(services.GetService<IProcessStore>() ?? throw ProcessProblem.Unavailable(), services.GetRequiredService<ProcessEngine.Core.Execution.ProcessEngine>(), services.GetRequiredService<TimeProvider>(), services.GetRequiredService<DemoUserDirectory>().Can));
builder.Services.AddProcessStorage(builder.Configuration);
builder.Services.AddHttpClient<HttpValidationHandler>(client =>
{
    Configure(client, "ValidationBaseUrl");
    if (bool.TryParse(builder.Configuration["BPE:DemoFailValidation"], out var fail) && fail)
        client.DefaultRequestHeaders.Add("X-Demo-Fail", "true");
});
builder.Services.AddHttpClient<HttpProcessEventPublisher>(client => Configure(client, "EventsBaseUrl"));
builder.Services.AddTransient<IServiceTaskHandler>(services => services.GetRequiredService<HttpValidationHandler>());
builder.Services.AddTransient<IProcessEventPublisher>(services => services.GetRequiredService<HttpProcessEventPublisher>());
builder.Services.AddHostedService<ProcessWorkWorker>();
var app = builder.Build();

app.Use(async (context, next) =>
{
    if (!context.Request.Path.StartsWithSegments("/api"))
    {
        await next(context);
        return;
    }
    try
    {
        var header = context.Request.Headers["X-User-Id"];
        if (header.Count != 1 || header[0] is not { } id ||
            context.RequestServices.GetRequiredService<DemoUserDirectory>().Find(id) is null)
            throw new ProcessProblem(401, "unauthorized", "Set X-User-Id to a known demo user.");
        context.Items[ApiContracts.ActorKey] = header[0];
        await next(context);
        if (context.Response.StatusCode == 404 && !context.Response.HasStarted)
            await ApiContracts.Problem(ProcessProblem.NotFound()).ExecuteAsync(context);
    }
    catch (ProcessProblem problem) when (!context.Response.HasStarted)
    {
        await ApiContracts.Problem(problem).ExecuteAsync(context);
    }
    catch (BadHttpRequestException) when (!context.Response.HasStarted)
    {
        await ApiContracts.Problem(ProcessProblem.BadRequest()).ExecuteAsync(context);
    }
    catch (Exception ex) when (!context.RequestAborted.IsCancellationRequested && !context.Response.HasStarted)
    {
        app.Logger.LogError(ex, "API operation failed for {Path}.", context.Request.Path);
        await ApiContracts.Problem(ProcessProblem.Unavailable()).ExecuteAsync(context);
    }
});

app.MapGet("/health", () => Results.Ok(new { status = "ok" }));
app.MapGet("/openapi.yaml", () => Results.File(Path.Combine(AppContext.BaseDirectory, "openapi.yaml"), "application/yaml"));
var api = app.MapGroup("/api");
api.MapDefinitions();
api.MapInstances();
api.MapTasks();
api.MapUsers();
app.Run();

void Configure(HttpClient client, string key)
{
    client.BaseAddress = new Uri(builder.Configuration[$"Integrations:{key}"] ?? "http://localhost:8081");
    client.Timeout = TimeSpan.FromSeconds(5);
}

public partial class Program;
