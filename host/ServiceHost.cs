using Eisenberg.Data;
using Eisenberg.Data.Messaging;
using MassTransit;
using Azure.Monitor.OpenTelemetry.AspNetCore;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Eisenberg.Host;

/// <summary>The HTTP pipeline every service shares: settings, database, bus, sign-in, health and errors.</summary>
public static class ServiceHost
{
    public static WebApplicationBuilder Create<TDb>(string[] args, string name, string databaseVariable, params string[] required)
        where TDb : DbContext =>
        Create<TDb>(args, name, databaseVariable, null, null, required);

    public static WebApplicationBuilder Create<TDb>(string[] args, string name, string databaseVariable,
        Action<IRiderRegistrationConfigurator>? rider,
        Action<IRiderRegistrationContext, IKafkaFactoryConfigurator>? kafka,
        params string[] required)
        where TDb : DbContext
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Configuration.AddEnvironmentVariables();
        RequiredSettings.Check(builder.Configuration, name,
            ["DATABASE_URL", "RABBITMQ_URL", "KAFKA_BOOTSTRAP", "ENTRA_TENANT_ID", "ENTRA_API_CLIENT_ID", "WEB_ORIGIN", "APPLICATIONINSIGHTS_CONNECTION_STRING", .. required]);
        builder.Services.AddOpenTelemetry().UseAzureMonitor();
        var database = builder.Configuration[databaseVariable];
        if (string.IsNullOrWhiteSpace(database)) database = builder.Configuration["DATABASE_URL"];
        var connection = ConnectionStrings.ToNpgsql(database!);
        builder.Services.AddDbContext<EisenbergDb>(options => options.UseNpgsql(connection));
        builder.Services.AddDbContext<TDb>(options => options.UseNpgsql(connection));
        builder.Services.AddHttpClient();
        builder.Services.AddEisenbergBus<TDb>(builder.Configuration, registerRider: rider, configureKafka: kafka);
        var webOrigin = builder.Configuration["WEB_ORIGIN"]!.Trim().TrimEnd('/');
        builder.Services.AddCors(options =>
        {
            options.AddDefaultPolicy(policy =>
                policy.SetIsOriginAllowed(origin =>
                        origin.StartsWith("chrome-extension://", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(origin.TrimEnd('/'), webOrigin, StringComparison.OrdinalIgnoreCase))
                    .AllowAnyHeader()
                    .AllowAnyMethod());
        });
        return builder;
    }

    public static async Task UsePipelineAsync<TDb>(WebApplication app, bool seed, bool directory = true)
        where TDb : DbContext
    {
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
            TraceScope.CorrelationId = correlation;
            TraceScope.TraceParent = context.Request.Headers["traceparent"].ToString() is { Length: > 0 } parent ? parent : System.Diagnostics.Activity.Current?.Id;
            var traceId = System.Diagnostics.Activity.Current?.TraceId.ToString() ?? "";
            if (traceId.Length > 0) context.Response.Headers["X-Trace-Id"] = traceId;
            using (context.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("Eisenberg").BeginScope(new Dictionary<string, object> { ["CorrelationId"] = correlation, ["TraceId"] = traceId }))
                await next();
        });
        if (seed) await Seed.EnsureAsync(app.Services, app.Configuration);
        else
        {
            await using var scope = app.Services.CreateAsyncScope();
            await scope.ServiceProvider.GetRequiredService<EisenbergDb>().Database.MigrateAsync();
        }
        app.UseEisenbergAuth(directory);
        app.MapGet("/health", async (TDb db, IConfiguration configuration, CancellationToken cancellationToken) =>
        {
            var health = await ServiceHealth.CheckAsync(db, configuration["KAFKA_BOOTSTRAP"], cancellationToken);
            return health.Ok
                ? Results.Json(new { status = health.Detail })
                : Results.Json(new { status = health.Detail }, statusCode: StatusCodes.Status503ServiceUnavailable);
        });
    }

    public static Task RunAsync(WebApplication app) => app.RunAsync();
}
