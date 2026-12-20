using System.Text.Json;
using Eisenberg.Data;

namespace Eisenberg.Worker.Documents;

/// <summary>
/// The Qdrant index of the readings. One point per fragment, with the file id and the organization id in
/// the payload, so a file's fragments can be replaced when it is read again and removed when it is deleted.
/// </summary>
sealed class DocumentIndex(IConfiguration configuration, IHttpClientFactory httpFactory, ILogger<DocumentIndex> logger)
{
    private const string Collection = "documents";
    private const int MaxFragmentCharacters = 24_000;
    private const int EmbeddingBatch = 16;

    private string EmbeddingDeployment =>
        string.IsNullOrWhiteSpace(configuration["FOUNDRY_EMBEDDING_DEPLOYMENT"])
            ? "text-embedding-3-large"
            : configuration["FOUNDRY_EMBEDDING_DEPLOYMENT"]!;

    /// <summary>Replaces every fragment of this file with the fragments of its current reading.</summary>
    public async Task WriteAsync(StoredFile file, CancellationToken cancellationToken)
    {
        var segments = Segments(file.Reading ?? "");
        if (segments.Count == 0) return;
        var vectors = new List<float[]>();
        for (var start = 0; start < segments.Count; start += EmbeddingBatch)
            vectors.AddRange(await EmbedAsync(segments.Skip(start).Take(EmbeddingBatch).Select(segment => segment.Text).ToList(), cancellationToken));

        var http = Qdrant();
        await EnsureCollectionAsync(http, vectors[0].Length, cancellationToken);
        await DeleteFileAsync(http, file.Id, cancellationToken);
        var points = segments.Select((segment, index) => new
        {
            id = PointId(file.Id, index),
            vector = vectors[index],
            payload = new
            {
                fileId = file.Id.ToString(),
                organizationId = file.OrganizationId.ToString(),
                fileName = file.OriginalFileName,
                text = segment.Text,
                page = segment.Page,
                location = segment.Location
            }
        }).ToList();
        using var upsert = await http.PutAsJsonAsync($"{Root}/collections/{Collection}/points?wait=true", new { points }, cancellationToken);
        await EnsureSuccessAsync(upsert, "Qdrant upsert", cancellationToken);
    }

    /// <summary>Removes every fragment of a file. A missing collection means there is nothing to remove.</summary>
    public async Task DeleteAsync(Guid fileId, CancellationToken cancellationToken)
    {
        await DeleteFileAsync(Qdrant(), fileId, cancellationToken);
    }

    /// <summary>The fragments of one organization closest to the query. Used when the readings no longer fit in one model call.</summary>
    public async Task<List<(Guid Id, string Name, string Text)>> SearchAsync(Guid organizationId, string query, int limit, CancellationToken cancellationToken)
    {
        var vectors = await EmbedAsync([query], cancellationToken);
        var http = Qdrant();
        using var response = await http.PostAsJsonAsync($"{Root}/collections/{Collection}/points/search", new
        {
            vector = vectors[0],
            limit,
            with_payload = true,
            filter = new { must = new object[] { new { key = "organizationId", match = new { value = organizationId.ToString() } } } }
        }, cancellationToken);
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return [];
        await EnsureSuccessAsync(response, "Qdrant search", cancellationToken);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken));
        if (!document.RootElement.TryGetProperty("result", out var result) || result.ValueKind != JsonValueKind.Array)
            return [];
        var hits = new List<(Guid Id, string Name, string Text)>();
        foreach (var point in result.EnumerateArray())
        {
            if (!point.TryGetProperty("payload", out var payload)) continue;
            var fileId = payload.TryGetProperty("fileId", out var idNode) && Guid.TryParse(idNode.GetString(), out var parsed) ? parsed : Guid.Empty;
            var name = payload.TryGetProperty("fileName", out var nameNode) && nameNode.ValueKind == JsonValueKind.String ? nameNode.GetString() ?? "" : "";
            var text = payload.TryGetProperty("text", out var textNode) && textNode.ValueKind == JsonValueKind.String ? textNode.GetString() ?? "" : "";
            if (text.Length == 0) continue;
            hits.Add((fileId, name, text));
        }
        return hits;
    }

    private string Root => configuration["QDRANT_URL"]!.TrimEnd('/');

    private HttpClient Qdrant()
    {
        var http = httpFactory.CreateClient();
        http.DefaultRequestHeaders.TryAddWithoutValidation("api-key", configuration["QDRANT_API_KEY"]);
        return http;
    }

    private async Task EnsureCollectionAsync(HttpClient http, int size, CancellationToken cancellationToken)
    {
        using var existing = await http.GetAsync($"{Root}/collections/{Collection}", cancellationToken);
        if (existing.StatusCode != System.Net.HttpStatusCode.NotFound)
        {
            await EnsureSuccessAsync(existing, "Qdrant collection", cancellationToken);
            return;
        }
        using var created = await http.PutAsJsonAsync($"{Root}/collections/{Collection}", new
        {
            vectors = new { size, distance = "Cosine" }
        }, cancellationToken);
        // Another worker may have created it a moment ago.
        if (created.StatusCode != System.Net.HttpStatusCode.Conflict)
            await EnsureSuccessAsync(created, "Qdrant create collection", cancellationToken);
        foreach (var field in new[] { "fileId", "organizationId" })
        {
            using var index = await http.PutAsJsonAsync($"{Root}/collections/{Collection}/index?wait=true",
                new { field_name = field, field_schema = "keyword" }, cancellationToken);
            if (!index.IsSuccessStatusCode)
                logger.LogWarning("Qdrant did not index the payload field {Field}: {Status}", field, (int)index.StatusCode);
        }
    }

    private async Task DeleteFileAsync(HttpClient http, Guid fileId, CancellationToken cancellationToken)
    {
        using var deleted = await http.PostAsJsonAsync($"{Root}/collections/{Collection}/points/delete?wait=true", new
        {
            filter = new { must = new object[] { new { key = "fileId", match = new { value = fileId.ToString() } } } }
        }, cancellationToken);
        if (deleted.StatusCode == System.Net.HttpStatusCode.NotFound) return;
        await EnsureSuccessAsync(deleted, "Qdrant delete", cancellationToken);
    }

    private async Task<List<float[]>> EmbedAsync(IReadOnlyList<string> texts, CancellationToken cancellationToken)
    {
        var endpoint = configuration["FOUNDRY_ENDPOINT"]!.TrimEnd('/');
        var url = $"{endpoint}/openai/deployments/{EmbeddingDeployment}/embeddings?api-version=2024-10-21";
        var http = httpFactory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Post, url);
        request.Headers.TryAddWithoutValidation("api-key", configuration["FOUNDRY_API_KEY"]);
        request.Content = JsonContent.Create(new { input = texts });
        using var response = await http.SendAsync(request, cancellationToken);
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
            throw new InvalidOperationException($"Embeddings returned {(int)response.StatusCode}.");
        using var document = JsonDocument.Parse(body);
        var vectors = document.RootElement.GetProperty("data").EnumerateArray()
            .OrderBy(item => item.TryGetProperty("index", out var index) ? index.GetInt32() : 0)
            .Select(item => item.GetProperty("embedding").EnumerateArray().Select(number => number.GetSingle()).ToArray())
            .ToList();
        if (vectors.Count != texts.Count)
            throw new InvalidOperationException("Embeddings returned a different number of vectors.");
        return vectors;
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response, string what, CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode) return;
        var body = await response.Content.ReadAsStringAsync(cancellationToken);
        throw new InvalidOperationException($"{what} returned {(int)response.StatusCode}: {(body.Length > 200 ? body[..200] : body)}");
    }

    /// <summary>A stable id per fragment: the file id with the fragment number mixed into its last bytes.</summary>
    public static Guid PointId(Guid fileId, int index)
    {
        var bytes = fileId.ToByteArray();
        var number = BitConverter.GetBytes(index);
        for (var i = 0; i < 4; i++) bytes[12 + i] ^= number[i];
        return new Guid(bytes);
    }

    public static List<(int Page, string Text, string? Location)> Segments(string reading)
    {
        if (string.IsNullOrWhiteSpace(reading)) return [];
        List<(int Page, string Text, string? Location)> segments;
        try
        {
            using var document = JsonDocument.Parse(reading);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("segments", out var list) && list.ValueKind == JsonValueKind.Array && list.GetArrayLength() > 0)
            {
                segments = list.EnumerateArray().Select(segment => (
                    segment.TryGetProperty("page", out var page) && page.TryGetInt32(out var number) ? number : 0,
                    segment.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String ? text.GetString() ?? "" : "",
                    segment.TryGetProperty("location", out var location) && location.ValueKind != JsonValueKind.Null ? location.GetRawText() : null
                )).ToList();
            }
            else
            {
                var text = root.ValueKind == JsonValueKind.Object && root.TryGetProperty("text", out var whole) && whole.ValueKind == JsonValueKind.String
                    ? whole.GetString() ?? ""
                    : reading;
                segments = [(0, text, null)];
            }
        }
        catch (JsonException)
        {
            segments = [(0, reading, null)];
        }
        return segments
            .Where(segment => !string.IsNullOrWhiteSpace(segment.Text))
            .Select(segment => (segment.Page, segment.Text.Length > MaxFragmentCharacters ? segment.Text[..MaxFragmentCharacters] : segment.Text, segment.Location))
            .ToList();
    }
}
