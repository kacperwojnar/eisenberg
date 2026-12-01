using Eisenberg.Data;
using Eisenberg.Data.Messaging;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.EntityFrameworkCore;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddEnvironmentVariables();

var databaseUrl = builder.Configuration["DATABASE_URL"];
if (string.IsNullOrWhiteSpace(databaseUrl))
    throw new InvalidOperationException("DATABASE_URL is required.");
builder.Services.AddDbContext<EisenbergDb>(options =>
    options.UseNpgsql(ConnectionStrings.ToNpgsql(databaseUrl)));
builder.Services.AddSingleton<FileStore>();
builder.Services.AddSingleton<Messaging>();
// The API only publishes. Every publish goes through the EF outbox and commits with the request's save.
builder.Services.AddEisenbergBus(builder.Configuration);
builder.Services.AddHttpClient<FoundryChatClient>(client => client.Timeout = TimeSpan.FromMinutes(2));
var webOrigin = builder.Configuration["WEB_ORIGIN"]?.Trim().TrimEnd('/');
builder.Services.AddCors(options =>
{
    options.AddDefaultPolicy(policy =>
        policy.SetIsOriginAllowed(origin =>
                origin.StartsWith("http://localhost:", StringComparison.OrdinalIgnoreCase) ||
                origin.StartsWith("https://localhost:", StringComparison.OrdinalIgnoreCase) ||
                origin.StartsWith("http://127.0.0.1:", StringComparison.OrdinalIgnoreCase) ||
                origin.StartsWith("https://127.0.0.1:", StringComparison.OrdinalIgnoreCase) ||
                origin.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrWhiteSpace(webOrigin) && string.Equals(origin.TrimEnd('/'), webOrigin, StringComparison.OrdinalIgnoreCase)))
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
await Seed.EnsureAsync(app.Services, app.Configuration);

app.UseEisenbergAuth();

app.MapGet("/health", async (EisenbergDb db, CancellationToken cancellationToken) =>
    await db.Database.CanConnectAsync(cancellationToken)
        ? Results.Json(new { status = "ok" })
        : Results.Json(new { status = "database unavailable" }, statusCode: StatusCodes.Status503ServiceUnavailable));

app.MapGet("/auth", (IConfiguration config) =>
{
    var tenant = config["ENTRA_TENANT_ID"];
    var clientId = config["ENTRA_API_CLIENT_ID"];
    if (string.IsNullOrWhiteSpace(tenant) || string.IsNullOrWhiteSpace(clientId))
        return Results.Json(new { mode = Auth.DevelopmentEnabled(config) ? "development" : "none" });
    return Results.Json(new { mode = "entra", tenantId = tenant, clientId });
});

app.MapGet("/me", (HttpContext http) =>
{
    var user = Auth.Current(http);
    return Results.Json(new
    {
        user.Id,
        user.Email,
        user.Role,
        organizationIds = user.Memberships.Select(m => m.OrganizationId)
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

/// <summary>Whether a broker is configured. Without one, published messages wait in the outbox.</summary>
sealed class Messaging(IConfiguration configuration)
{
    public bool IsConnected => EisenbergBus.IsConfigured(configuration);
}
