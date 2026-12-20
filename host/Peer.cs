using System.Text.Json;
using Eisenberg.Data;

/// <summary>Calls another service and forwards the caller's bearer token and correlation id.</summary>
public static class Peer
{
    public static async Task<JsonDocument> GetAsync(HttpContext http, IHttpClientFactory httpFactory, string baseUrl, string path)
    {
        using var response = await SendAsync(http, httpFactory, HttpMethod.Get, baseUrl, path, null);
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync(http.RequestAborted));
    }

    public static async Task<HttpResponseMessage> SendAsync(HttpContext http, IHttpClientFactory httpFactory, HttpMethod method, string baseUrl, string path, HttpContent? content)
    {
        var client = httpFactory.CreateClient();
        var request = new HttpRequestMessage(method, baseUrl.TrimEnd('/') + path) { Content = content };
        var authorization = http.Request.Headers.Authorization.ToString();
        if (!string.IsNullOrWhiteSpace(authorization))
            request.Headers.TryAddWithoutValidation("Authorization", authorization);
        var correlation = http.Request.Headers["X-Correlation-Id"].ToString();
        if (!string.IsNullOrWhiteSpace(correlation))
            request.Headers.TryAddWithoutValidation("X-Correlation-Id", correlation);
        var traceParent = TraceScope.TraceParent;
        if (!string.IsNullOrWhiteSpace(traceParent))
            request.Headers.TryAddWithoutValidation("traceparent", traceParent);
        return await client.SendAsync(request, http.RequestAborted);
    }

    public static string Url(IConfiguration configuration, string name, string fallback)
    {
        var value = configuration[name];
        return string.IsNullOrWhiteSpace(value) ? fallback : value;
    }
}
