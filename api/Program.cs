using Eisenberg.Data;
using Azure.Monitor.OpenTelemetry.AspNetCore;
using Eisenberg.Data.Messaging;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddEnvironmentVariables();

RequiredSettings.Check(builder.Configuration, "The API",
    "DATABASE_URL", "RABBITMQ_URL", "KAFKA_BOOTSTRAP", "BLOB_CONNECTION_STRING",
    "FOUNDRY_ENDPOINT", "FOUNDRY_API_KEY",
    "QDRANT_URL", "QDRANT_API_KEY",
    "ENTRA_TENANT_ID", "ENTRA_API_CLIENT_ID", "ADMIN_EMAILS",
    "WEB_ORIGIN", "APPLICATIONINSIGHTS_CONNECTION_STRING");

builder.Services.AddOpenTelemetry().UseAzureMonitor();
builder.Services.AddDbContext<EisenbergDb>(options =>
    options.UseNpgsql(ConnectionStrings.ToNpgsql(builder.Configuration["DATABASE_URL"]!)));
builder.Services.AddSingleton<FileStore>();
// The API only publishes. Every publish goes through the EF outbox and commits with the request's save.
builder.Services.AddEisenbergBus(builder.Configuration);
builder.Services.AddHttpClient<FoundryChatClient>(client => client.Timeout = TimeSpan.FromMinutes(2));
builder.Services.AddHttpClient();
builder.Services.AddSingleton<DocumentLookup>();
var webOrigin = builder.Configuration["WEB_ORIGIN"]!.Trim().TrimEnd('/');
builder.Services.AddCors(options =>
{
    // The website and the browser extension. Nothing else calls the API from a browser.
    options.AddDefaultPolicy(policy =>
        policy.SetIsOriginAllowed(origin =>
                origin.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(origin.TrimEnd('/'), webOrigin, StringComparison.OrdinalIgnoreCase))
            .AllowAnyHeader()
            .AllowAnyMethod());
});

var app = builder.Build();

// An unexpected error answers with one sentence instead of an empty 500, and the details go to the log.
app.UseExceptionHandler(errors => errors.Run(async context =>
{
    var error = context.Features.Get<IExceptionHandlerFeature>()?.Error;
    var status = error switch
    {
        BadHttpRequestException bad => bad.StatusCode,
        DbUpdateConcurrencyException => StatusCodes.Status409Conflict,
        _ => StatusCodes.Status500InternalServerError
    };
    context.Response.StatusCode = status;
    context.Response.ContentType = "text/plain; charset=utf-8";
    await context.Response.WriteAsync(status switch
    {
        StatusCodes.Status409Conflict => "Someone else changed this at the same time. Reload and try again.",
        < 500 => error?.Message ?? "The request was not understood.",
        _ => "Something went wrong on the server. The error was logged."
    });
}));
app.UseCors();
app.Use(async (context, next) =>
{
    var correlation = context.Request.Headers["X-Correlation-Id"].ToString();
    if (string.IsNullOrWhiteSpace(correlation)) correlation = Guid.NewGuid().ToString("N");
    context.Response.Headers["X-Correlation-Id"] = correlation;
    using (context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Eisenberg.Api").BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlation }))
        await next();
});
await Seed.EnsureAsync(app.Services, app.Configuration);

app.UseEisenbergAuth();

app.MapGet("/health", async (EisenbergDb db, IConfiguration configuration, CancellationToken cancellationToken) =>
{
    var health = await ServiceHealth.CheckAsync(db, configuration["KAFKA_BOOTSTRAP"], cancellationToken);
    return health.Ok
        ? Results.Json(new { status = health.Detail })
        : Results.Json(new { status = health.Detail }, statusCode: StatusCodes.Status503ServiceUnavailable);
});

app.MapGet("/auth", (IConfiguration config) =>
    Results.Json(new { tenantId = config["ENTRA_TENANT_ID"], clientId = config["ENTRA_API_CLIENT_ID"] }));

app.MapGet("/me", (HttpContext http) =>
{
    var user = Auth.Current(http);
    return Results.Json(new
    {
        user.Id,
        user.Email,
        user.Role,
        organizationIds = user.Memberships.Select(m => m.OrganizationId),
        memberships = user.Memberships.Select(m => new { m.OrganizationId, m.CanUpload, m.CanEdit, m.CanFill })
    });
});

app.MapDirectory();
app.MapFiles();
app.MapRecords();
app.MapExtension();
app.MapForms();
app.MapReinterpretations();
app.MapActivity();

app.Run();
