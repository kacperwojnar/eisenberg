using Azure.Monitor.OpenTelemetry.AspNetCore;
using Eisenberg.Data;
using Yarp.ReverseProxy.Configuration;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddEnvironmentVariables();
builder.Services.AddOpenTelemetry().UseAzureMonitor();

var routes = new[]
{
    Route("identity", 0, "identity", "/auth", "/me", "/organizations", "/organizations/{**catch-all}", "/users", "/users/{**catch-all}", "/settings-mismatches", "/content-understanding", "/admin/mismatches"),
    Route("documents", 1, "documents", "/files", "/files/{**catch-all}", "/admin/files", "/admin/files/{**catch-all}"),
    Route("records", 1, "records", "/published-models", "/form-instances", "/form-instances/{**catch-all}", "/records-changes", "/records-changes/{**catch-all}", "/admin/records", "/admin/records/{**catch-all}", "/admin/rebuilds", "/admin/rebuilds/{**catch-all}"),
    Route("fill", 1, "fill", "/filled-forms", "/fill-sessions", "/chat", "/computer-use", "/form-changes"),
    Route("forms", 1, "forms", "/admin/forms", "/admin/forms/{**catch-all}", "/admin/runs/{**catch-all}", "/admin/artifacts/{**catch-all}", "/admin/models/{**catch-all}", "/admin/form-changes", "/admin/form-changes/{**catch-all}", "/admin/reinterpretations", "/admin/reinterpretations/{**catch-all}"),
    Route("activity", 1, "activity", "/admin/attention", "/admin/notices", "/admin/notices/{**catch-all}", "/admin/audit", "/admin/audit.csv", "/admin/usage"),
    Route("notify", 1, "notify", "/notifications", "/notifications/{**catch-all}")
};

var clusters = new[]
{
    Cluster("identity", Env("IDENTITY_URL", "http://identity:5101")),
    Cluster("documents", Env("DOCUMENTS_URL", "http://documents:5102")),
    Cluster("records", Env("RECORDS_URL", "http://records:5103")),
    Cluster("fill", Env("FILL_URL", "http://fill:5104")),
    Cluster("forms", Env("FORMS_URL", "http://forms:5105")),
    Cluster("activity", Env("ACTIVITY_URL", "http://activity:5106")),
    Cluster("notify", Env("NOTIFY_URL", "http://notify:5107"))
};

builder.Services.AddReverseProxy().LoadFromMemory(routes.SelectMany(route => route).ToArray(), clusters);
builder.Services.AddHttpClient();

var app = builder.Build();
app.Use(async (context, next) =>
{
    var correlation = context.Request.Headers["X-Correlation-Id"].ToString();
    if (string.IsNullOrWhiteSpace(correlation)) correlation = Guid.NewGuid().ToString("N");
    context.Request.Headers["X-Correlation-Id"] = correlation;
    context.Response.Headers["X-Correlation-Id"] = correlation;
    TraceScope.CorrelationId = correlation;
    TraceScope.TraceParent = System.Diagnostics.Activity.Current?.Id;
    var traceId = System.Diagnostics.Activity.Current?.TraceId.ToString() ?? "";
    if (traceId.Length > 0) context.Response.Headers["X-Trace-Id"] = traceId;
    await next();
});
app.MapGet("/health", async (IHttpClientFactory httpFactory, CancellationToken cancellationToken) =>
{
    var http = httpFactory.CreateClient();
    http.Timeout = TimeSpan.FromSeconds(3);
    var targets = new Dictionary<string, string>
    {
        ["identity"] = Env("IDENTITY_URL", "http://identity:5101"),
        ["documents"] = Env("DOCUMENTS_URL", "http://documents:5102"),
        ["records"] = Env("RECORDS_URL", "http://records:5103"),
        ["fill"] = Env("FILL_URL", "http://fill:5104"),
        ["forms"] = Env("FORMS_URL", "http://forms:5105"),
        ["activity"] = Env("ACTIVITY_URL", "http://activity:5106"),
        ["notify"] = Env("NOTIFY_URL", "http://notify:5107")
    };
    var failed = new List<string>();
    foreach (var (name, url) in targets)
    {
        try
        {
            using var response = await http.GetAsync(url.TrimEnd('/') + "/health", cancellationToken);
            if (!response.IsSuccessStatusCode) failed.Add(name);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException)
        {
            failed.Add(name);
        }
    }
    return failed.Count == 0
        ? Results.Json(new { status = "ok" })
        : Results.Json(new { status = "unavailable", services = failed }, statusCode: StatusCodes.Status503ServiceUnavailable);
});
app.MapReverseProxy();
app.Run();

static RouteConfig[] Route(string cluster, int order, string prefix, params string[] paths) =>
    paths.Select((path, index) => new RouteConfig
    {
        RouteId = $"{prefix}-{index}",
        ClusterId = cluster,
        Order = order,
        Match = new RouteMatch { Path = path }
    }).ToArray();

static ClusterConfig Cluster(string id, string address) => new()
{
    ClusterId = id,
    Destinations = new Dictionary<string, DestinationConfig>
    {
        ["one"] = new() { Address = address.TrimEnd('/') + "/" }
    }
};

static string Env(string name, string fallback)
{
    var value = Environment.GetEnvironmentVariable(name);
    return string.IsNullOrWhiteSpace(value) ? fallback : value;
}
