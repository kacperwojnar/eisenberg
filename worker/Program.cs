using Azure.Monitor.OpenTelemetry.AspNetCore;
using Eisenberg.Data;
using Eisenberg.Data.Messaging;
using Eisenberg.Worker;
using Eisenberg.Worker.Documents;
using Eisenberg.Worker.Instances;
using Eisenberg.Worker.Interpretation;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddEnvironmentVariables();
var role = WorkerRole.Parse(builder.Configuration["WORKER_ROLE"]);

var required = new List<string> { "DATABASE_URL", "RABBITMQ_URL", "KAFKA_BOOTSTRAP", "APPLICATIONINSIGHTS_CONNECTION_STRING" };
if (WorkerRole.Runs(role, WorkerRole.Documents))
    required.AddRange(["BLOB_CONNECTION_STRING", "FOUNDRY_ENDPOINT", "FOUNDRY_API_KEY", "CONTENT_UNDERSTANDING_ENDPOINT", "CONTENT_UNDERSTANDING_API_KEY", "QDRANT_URL", "QDRANT_API_KEY"]);
if (WorkerRole.Runs(role, WorkerRole.Interpretation))
    required.AddRange(["BLOB_CONNECTION_STRING", "FOUNDRY_ENDPOINT", "FOUNDRY_API_KEY", "PLAYWRIGHT_MCP_URL", "PLAYWRIGHT_MCP_API_KEY"]);
if (WorkerRole.Runs(role, WorkerRole.Records))
    required.AddRange(["FOUNDRY_ENDPOINT", "FOUNDRY_API_KEY", "QDRANT_URL", "QDRANT_API_KEY"]);
RequiredSettings.Check(builder.Configuration, $"The {role} worker", required.Distinct().ToArray());

builder.Services.AddOpenTelemetry().UseAzureMonitor();
builder.Services.AddDbContext<EisenbergDb>(options =>
    options.UseNpgsql(ConnectionStrings.ToNpgsql(builder.Configuration["DATABASE_URL"]!)));
builder.Services.AddHttpClient();
builder.Services.AddHttpClient("interpretation", client => client.Timeout = TimeSpan.FromMinutes(6));
if (WorkerRole.Runs(role, WorkerRole.Interpretation))
    builder.Services.AddSingleton<Interpreter>();
if (WorkerRole.Runs(role, WorkerRole.Records))
    builder.Services.AddSingleton<InstanceBuilder>();
if (WorkerRole.Runs(role, WorkerRole.Documents) || WorkerRole.Runs(role, WorkerRole.Records))
    builder.Services.AddSingleton<DocumentIndex>();
builder.Services.AddWorkerMessaging(builder.Configuration, role);
if (WorkerRole.Runs(role, WorkerRole.Process))
    builder.Services.AddHostedService<Eisenberg.Worker.Process.FormDriftWatcher>();

var app = builder.Build();

// The interpretation runner reads the runs table as soon as the host starts, so the schema has to be
// current first. The API does the same; EF Core's migration lock lets whichever starts first apply them.
await using (var scope = app.Services.CreateAsyncScope())
    await scope.ServiceProvider.GetRequiredService<EisenbergDb>().Database.MigrateAsync();

// The worker has no public site. This endpoint is only for container and Kubernetes health checks.
app.MapGet("/health", async (EisenbergDb db, IConfiguration configuration, CancellationToken cancellationToken) =>
{
    var health = await ServiceHealth.CheckAsync(db, configuration["KAFKA_BOOTSTRAP"], cancellationToken);
    return health.Ok
        ? Results.Json(new { status = health.Detail, role })
        : Results.Json(new { status = health.Detail, role }, statusCode: StatusCodes.Status503ServiceUnavailable);
});

app.Run();
