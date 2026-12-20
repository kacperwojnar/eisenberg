using System.Text.Json;

/// <summary>
/// Reads document fragments from Qdrant so the extension chat can answer from the caller's organizations.
/// The API searches. It does not write the index.
/// </summary>
sealed class DocumentLookup(IConfiguration configuration, IHttpClientFactory httpFactory, ILogger<DocumentLookup> logger)
{
    public async Task<IReadOnlyList<DocumentHit>> SearchAsync(IReadOnlyCollection<Guid> organizationIds, string query, CancellationToken cancellationToken)
    {
        if (organizationIds.Count == 0 || string.IsNullOrWhiteSpace(query)) return [];
        try
        {
            var vector = await EmbedAsync(query, cancellationToken);
            var http = httpFactory.CreateClient();
            http.DefaultRequestHeaders.TryAddWithoutValidation("api-key", configuration["QDRANT_API_KEY"]);
            var root = configuration["QDRANT_URL"]!.TrimEnd('/');
            using var response = await http.PostAsJsonAsync($"{root}/collections/documents/points/search", new
            {
                vector,
                limit = 8,
                with_payload = true,
                filter = new
                {
                    should = organizationIds.Select(id => new { key = "organizationId", match = new { value = id.ToString() } }).ToArray()
                }
            }, cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Qdrant search returned {Status}", (int)response.StatusCode);
                return [];
            }
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
            if (!document.RootElement.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Array)
                return [];
            var hits = new List<DocumentHit>();
            foreach (var point in result.EnumerateArray())
            {
                if (!point.TryGetProperty("payload", out var payload)) continue;
                var text = Text(payload, "text");
                if (text.Length == 0) continue;
                hits.Add(new DocumentHit(Text(payload, "fileName"), Page(payload), text.Length > 1200 ? text[..1200] : text));
            }
            return hits;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException or InvalidOperationException)
        {
            logger.LogWarning(ex, "Document search failed");
            return [];
        }
    }

    private async Task<float[]> EmbedAsync(string text, CancellationToken cancellationToken)
    {
        var deployment = string.IsNullOrWhiteSpace(configuration["FOUNDRY_EMBEDDING_DEPLOYMENT"])
            ? "text-embedding-3-large"
            : configuration["FOUNDRY_EMBEDDING_DEPLOYMENT"]!;
        var endpoint = configuration["FOUNDRY_ENDPOINT"]!.TrimEnd('/');
        var http = httpFactory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, $"{endpoint}/openai/deployments/{deployment}/embeddings?api-version=2024-10-21");
        request.Headers.TryAddWithoutValidation("api-key", configuration["FOUNDRY_API_KEY"]);
        request.Content = JsonContent.Create(new { input = new[] { text } });
        using var response = await http.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException("Embeddings returned " + (int)response.StatusCode);
        using var document = JsonDocument.Parse(body);
        return document.RootElement.GetProperty("data")[0].GetProperty("embedding").EnumerateArray().Select(item => item.GetSingle()).ToArray();
    }

    private static string Text(JsonElement payload, string name) =>
        payload.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() ?? "" : "";

    private static int? Page(JsonElement payload) =>
        payload.TryGetProperty("page", out var value) && value.TryGetInt32(out var page) ? page : null;
}

sealed record DocumentHit(string FileName, int? Page, string Text);
