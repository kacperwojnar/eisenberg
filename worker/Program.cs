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
RequiredSettings.Check(builder.Configuration, "The worker",
    "DATABASE_URL", "RABBITMQ_URL", "BLOB_CONNECTION_STRING",
    "FOUNDRY_ENDPOINT", "FOUNDRY_API_KEY",
    "CONTENT_UNDERSTANDING_ENDPOINT", "CONTENT_UNDERSTANDING_API_KEY",
    "QDRANT_URL", "QDRANT_API_KEY",
    "PLAYWRIGHT_MCP_URL", "PLAYWRIGHT_MCP_API_KEY",
    "APPLICATIONINSIGHTS_CONNECTION_STRING");

builder.Services.AddOpenTelemetry().UseAzureMonitor();
builder.Services.AddDbContext<EisenbergDb>(options =>
    options.UseNpgsql(ConnectionStrings.ToNpgsql(builder.Configuration["DATABASE_URL"]!)));
builder.Services.AddHttpClient();
builder.Services.AddHttpClient("interpretation", client => client.Timeout = TimeSpan.FromMinutes(6));
builder.Services.AddSingleton<Interpreter>();
builder.Services.AddSingleton<InstanceBuilder>();
builder.Services.AddSingleton<DocumentIndex>();
builder.Services.AddWorkerMessaging(builder.Configuration);

var app = builder.Build();

// The interpretation runner reads the runs table as soon as the host starts, so the schema has to be
// current first. The API does the same; EF Core's migration lock lets whichever starts first apply them.
await using (var scope = app.Services.CreateAsyncScope())
    await scope.ServiceProvider.GetRequiredService<EisenbergDb>().Database.MigrateAsync();

// The worker has no public site. This endpoint is only for container and Kubernetes health checks.
app.MapGet("/health", async (EisenbergDb db, CancellationToken cancellationToken) =>
    await db.Database.CanConnectAsync(cancellationToken)
        ? Results.Json(new { status = "ok" })
        : Results.Json(new { status = "database unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable));

app.Run();
