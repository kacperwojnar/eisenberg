using Eisenberg.Data;
using Eisenberg.Data.Messaging;
using Eisenberg.Worker;
using Eisenberg.Worker.Documents;
using Eisenberg.Worker.Instances;
using Eisenberg.Worker.Interpretation;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddEnvironmentVariables();
var databaseUrl = builder.Configuration["DATABASE_URL"];
if (string.IsNullOrWhiteSpace(databaseUrl))
    throw new InvalidOperationException("DATABASE_URL is required.");
if (!EisenbergBus.IsConfigured(builder.Configuration))
    throw new InvalidOperationException("RABBITMQ_URL is required.");

builder.Services.AddDbContext<EisenbergDb>(options =>
    options.UseNpgsql(ConnectionStrings.ToNpgsql(databaseUrl)));
builder.Services.AddHttpClient();
builder.Services.AddHttpClient("interpretation", client => client.Timeout = TimeSpan.FromMinutes(6));
builder.Services.AddSingleton<Interpreter>();
builder.Services.AddSingleton<InstanceBuilder>();
builder.Services.AddSingleton<DocumentIndex>();
builder.Services.AddWorkerMessaging(builder.Configuration);

var app = builder.Build();

// The interpretation runner reads the runs table as soon as the host starts, so the schema has to exist
// first. The API does the same; the advisory lock in Schema lets whichever starts first create it.
await using (var scope = app.Services.CreateAsyncScope())
    await Schema.EnsureAsync(scope.ServiceProvider.GetRequiredService<EisenbergDb>());

// The worker has no public site. This endpoint is only for container and Kubernetes health checks.
app.MapGet("/health", async (EisenbergDb db, CancellationToken cancellationToken) =>
    await db.Database.CanConnectAsync(cancellationToken)
        ? Results.Json(new { status = "ok" })
        : Results.Json(new { status = "database unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable));

app.Run();
