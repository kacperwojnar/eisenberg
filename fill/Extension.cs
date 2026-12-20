using System.Text.Json;
using Eisenberg.Data;
using Microsoft.EntityFrameworkCore;

/// <summary>
/// What the extension calls besides the records: the filled-form notes, the form-change report, the
/// chat endpoint and the point on a screenshot. Only a user account may call them.
/// </summary>
static class ExtensionEndpoints
{
    public static void MapExtension(this WebApplication app)
    {
        app.MapGet("/filled-forms", async (HttpContext http, FillDb db, IHttpClientFactory httpFactory, IConfiguration configuration) =>
        {
            var user = Auth.Current(http);
            if (user.Role != "user") return Results.StatusCode(StatusCodes.Status403Forbidden);
            using var orgs = await Peer.GetAsync(http, httpFactory, Peer.Url(configuration, "IDENTITY_URL", "http://identity:5101"), "/organizations");
            var names = orgs.RootElement.EnumerateArray().ToDictionary(row => row.GetProperty("id").GetGuid(), row => row.GetProperty("name").GetString() ?? "");
            var rows = await db.FilledForms.AsNoTracking().Where(f => f.UserId == user.Id)
                .OrderByDescending(f => f.CreatedAt)
                .Take(1000)
                .Select(f => new { f.Id, f.OrganizationId, f.CreatedAt, f.Summary, f.FormAddress, f.RecordLabel })
                .ToListAsync();
            return Results.Json(rows.Select(f => new { f.Id, f.OrganizationId, organizationName = names.GetValueOrDefault(f.OrganizationId) ?? "", f.CreatedAt, f.Summary, f.FormAddress, f.RecordLabel }));
        });

        // Create and read only. There is no update and no delete for a filled-form note, ever.
        app.MapGet("/fill-sessions", async (HttpContext http, FillDb db) =>
        {
            var user = Auth.Current(http);
            if (user.Role != "user") return Results.StatusCode(StatusCodes.Status403Forbidden);
            var rows = await db.FillSessions.AsNoTracking().Where(session => session.UserId == user.Id)
                .OrderByDescending(session => session.UpdatedAt).Take(200).ToListAsync();
            return Results.Json(rows.Select(session => new { session.Id, session.OrganizationId, session.FormId, session.InstanceId, session.Step, session.UpdatedAt }));
        });

        app.MapPost("/fill-sessions", async (FillSessionBody body, HttpContext http, FillDb db, IHttpClientFactory httpFactory, IConfiguration configuration) =>
        {
            var user = Auth.Current(http);
            if (user.Role != "user") return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (!Access.CanFill(user, body.OrganizationId))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (body.Step < 1) return Results.BadRequest("The step is required.");
            if (!await RecordsLookup.BelongsAsync(http, httpFactory, configuration, body.InstanceId, body.OrganizationId))
                return Results.BadRequest("The record does not belong to this organization.");
            var session = await db.FillSessions.SingleOrDefaultAsync(item => item.UserId == user.Id && item.InstanceId == body.InstanceId);
            if (session is null)
            {
                session = new FillSession
                {
                    Id = Guid.NewGuid(),
                    OrganizationId = body.OrganizationId,
                    UserId = user.Id,
                    FormId = body.FormId,
                    InstanceId = body.InstanceId
                };
                db.FillSessions.Add(session);
            }
            session.Step = body.Step;
            session.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
            return Results.Json(new { session.Id, session.Step });
        });

        app.MapPost("/filled-forms", async (SummaryBody body, HttpContext http, FillDb db, IHttpClientFactory httpFactory, IConfiguration configuration) =>
        {
            var user = Auth.Current(http);
            if (user.Role != "user") return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (!Access.CanFill(user, body.OrganizationId))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            var summary = body.Summary?.Trim() ?? "";
            if (summary.Length == 0) return Results.BadRequest("The summary is required.");
            if (body.InstanceId is Guid instanceId &&
                !await RecordsLookup.BelongsAsync(http, httpFactory, configuration, instanceId, body.OrganizationId))
                return Results.BadRequest("The record does not belong to this organization.");
            var info = new FilledFormInfo
            {
                Id = Guid.NewGuid(),
                OrganizationId = body.OrganizationId,
                UserId = user.Id,
                CreatedAt = DateTimeOffset.UtcNow,
                Summary = Limit(summary, 8000),
                FormAddress = Limit(body.FormAddress?.Trim() ?? "", 2000),
                RecordLabel = Limit(body.RecordLabel?.Trim() ?? "", 200),
                InstanceId = body.InstanceId
            };
            db.FilledForms.Add(info);
            await db.SaveChangesAsync();
            return Results.Json(new { info.Id });
        });

        app.MapPost("/form-changes", async (FormChangeBody body, HttpContext http, FillDb db, IHttpClientFactory httpFactory, IConfiguration configuration) =>
        {
            var user = Auth.Current(http);
            if (user.Role != "user") return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (!Access.CanFill(user, body.OrganizationId))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            var publishedHere = await RecordsLookup.PublishedAsync(http, httpFactory, configuration, body.FormId, body.OrganizationId);
            if (!publishedHere) return Results.BadRequest("That form is not published to this organization.");
            var text = body.Text?.Trim() ?? "";
            if (text.Length == 0) return Results.BadRequest("Text is required.");
            using var content = JsonContent.Create(new { body.OrganizationId, body.FormId, Text = Limit(text, 8000) });
            using var response = await Peer.SendAsync(http, httpFactory, HttpMethod.Post, Peer.Url(configuration, "FORMS_URL", "http://forms:5105"), "/internal/form-changes", content);
            var payload = await response.Content.ReadAsStringAsync();
            return Results.Content(payload, "application/json", statusCode: (int)response.StatusCode);
        });

        app.MapPost("/chat", async (MessageBody body, HttpContext http, FillDb db, FoundryChatClient chat, DocumentLookup documents, IHttpClientFactory httpFactory, IConfiguration configuration, CancellationToken cancellationToken) =>
        {
            if (!Auth.IsUser(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var user = Auth.Current(http);
            if (!RequestLimits.Allow($"chat:{user.Id}", 20, TimeSpan.FromMinutes(10)))
                return Results.Json(new { reply = "Too many questions. Wait a few minutes and try again." }, statusCode: StatusCodes.Status429TooManyRequests);
            var message = body.Message?.Trim() ?? "";
            if (message.Length == 0) return Results.BadRequest("Write a message.");
            if (message.Length > 8000) return Results.BadRequest("The message is longer than 8000 characters.");
            var organizationIds = user.Memberships.Select(membership => membership.OrganizationId).ToArray();
            var hits = await documents.SearchAsync(organizationIds, message, cancellationToken);
            var reply = await chat.ReplyAsync(message, hits, cancellationToken);
            await RecordUsageAsync(http, httpFactory, configuration, "chat", organizationIds.Length == 1 ? organizationIds[0] : null);
            return Results.Json(new
            {
                reply,
                sources = hits.Select(hit => new { hit.FileName, hit.Page })
            });
        });

        app.MapPost("/computer-use", async (ComputerUseBody body, HttpContext http, FillDb db, FoundryChatClient chat, IHttpClientFactory httpFactory, IConfiguration configuration, CancellationToken cancellationToken) =>
        {
            if (!Auth.IsUser(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (!RequestLimits.Allow($"computer-use:{Auth.Current(http).Id}", 40, TimeSpan.FromMinutes(10)))
                return Results.Json(new { found = false }, statusCode: StatusCodes.Status429TooManyRequests);
            if (string.IsNullOrWhiteSpace(body.Screenshot) || string.IsNullOrWhiteSpace(body.PageLabel))
                return Results.BadRequest("A screenshot and the text of the control are required.");
            var point = await chat.PointAsync(body.Screenshot, body.PageLabel, body.MediaType, cancellationToken);
            await RecordUsageAsync(http, httpFactory, configuration, "computer-use", null);
            return point is null ? Results.Json(new { found = false }) : Results.Json(new { found = true, x = point.Value.X, y = point.Value.Y });
        });
    }

    private static string Limit(string text, int length) => text.Length > length ? text[..length] : text;

    private static async Task RecordUsageAsync(HttpContext http, IHttpClientFactory httpFactory, IConfiguration configuration, string kind, Guid? organizationId)
    {
        using var content = JsonContent.Create(new { kind, organizationId });
        using var response = await Peer.SendAsync(http, httpFactory, HttpMethod.Post, Peer.Url(configuration, "ACTIVITY_URL", "http://activity:5106"), "/internal/usage", content);
        response.EnsureSuccessStatusCode();
    }
}

sealed class FoundryChatClient(IConfiguration configuration, HttpClient http, ILogger<FoundryChatClient> logger)
{
    private string Deployment =>
        string.IsNullOrWhiteSpace(configuration["FOUNDRY_CHAT_DEPLOYMENT"]) ? "claude-haiku-5-5" : configuration["FOUNDRY_CHAT_DEPLOYMENT"]!;

    public async Task<string> ReplyAsync(string message, IReadOnlyList<DocumentHit> hits, CancellationToken cancellationToken)
    {
        var context = hits.Count == 0
            ? "No document fragment matched this question."
            : string.Join("\n\n", hits.Select((hit, index) => $"[{index + 1}] {hit.FileName}{(hit.Page is int page ? $", page {page}" : "")}: {hit.Text}"));
        var text = await SendAsync(new
        {
            model = Deployment,
            max_tokens = 1024,
            system = "You help a person who is filling in a web form with the eisenberg browser extension. Answer briefly and plainly. Use the document fragments when they answer the question, and name the file. If the fragments do not contain the answer, say so. You cannot see the open page unless the person pastes it.",
            messages = new[] { new { role = "user", content = $"Question:\n{message}\n\nDocument fragments:\n{context}" } }
        }, cancellationToken);
        return text ?? "The model call failed. Try again in a moment.";
    }

    public async Task<(int X, int Y)?> PointAsync(string screenshot, string pageLabel, string? mediaType, CancellationToken cancellationToken)
    {
        var type = mediaType is "image/png" or "image/jpeg" or "image/webp" ? mediaType : "image/jpeg";
        var label = pageLabel.Length > 300 ? pageLabel[..300] : pageLabel;
        var text = await SendAsync(new
        {
            model = Deployment,
            max_tokens = 200,
            messages = new object[]
            {
                new
                {
                    role = "user",
                    content = new object[]
                    {
                        new { type = "image", source = new { type = "base64", media_type = type, data = screenshot } },
                        new { type = "text", text = $"Point at the input control for the field labeled \"{label}\". Return only JSON {{\"x\":0,\"y\":0}} in CSS pixels of this image, origin top-left. If there is no such control, return {{\"x\":null,\"y\":null}}." }
                    }
                }
            }
        }, cancellationToken);
        if (text is null) return null;
        var start = text.IndexOf('{');
        var end = text.LastIndexOf('}');
        if (start < 0 || end <= start) return null;
        try
        {
            using var point = JsonDocument.Parse(text[start..(end + 1)]);
            if (!point.RootElement.TryGetProperty("x", out var x) || !point.RootElement.TryGetProperty("y", out var y)) return null;
            if (x.ValueKind != JsonValueKind.Number || y.ValueKind != JsonValueKind.Number) return null;
            var (px, py) = ((int)Math.Round(x.GetDouble()), (int)Math.Round(y.GetDouble()));
            return px < 0 || py < 0 ? null : (px, py);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Calls the Anthropic Messages API of the Foundry deployment and returns the first text, or null on any failure.</summary>
    private async Task<string?> SendAsync(object body, CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, configuration["FOUNDRY_ENDPOINT"]!.TrimEnd('/') + "/anthropic/v1/messages");
            request.Headers.TryAddWithoutValidation("api-key", configuration["FOUNDRY_API_KEY"]);
            request.Headers.TryAddWithoutValidation("anthropic-version", "2023-06-01");
            request.Content = JsonContent.Create(body);
            using var response = await http.SendAsync(request, cancellationToken);
            var reply = await response.Content.ReadAsStringAsync(cancellationToken);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning("Foundry returned {Status}: {Body}", (int)response.StatusCode, reply.Length > 300 ? reply[..300] : reply);
                return null;
            }
            using var document = JsonDocument.Parse(reply);
            if (!document.RootElement.TryGetProperty("content", out var content) || content.ValueKind != JsonValueKind.Array) return null;
            foreach (var block in content.EnumerateArray())
            {
                if (block.TryGetProperty("text", out var text) && text.ValueKind == JsonValueKind.String)
                    return text.GetString() ?? "";
            }
            return null;
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            logger.LogWarning(ex, "The Foundry call failed");
            return null;
        }
    }
}

static class RecordsLookup
{
    public static async Task<bool> BelongsAsync(HttpContext http, IHttpClientFactory httpFactory, IConfiguration configuration, Guid instanceId, Guid organizationId)
    {
        using var response = await Send(http, httpFactory, configuration, $"/form-instances/{instanceId}");
        if (response.StatusCode == System.Net.HttpStatusCode.NotFound || response.StatusCode == System.Net.HttpStatusCode.Forbidden)
            return false;
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(http.RequestAborted));
        return document.RootElement.GetProperty("organizationId").GetGuid() == organizationId;
    }

    public static async Task<bool> PublishedAsync(HttpContext http, IHttpClientFactory httpFactory, IConfiguration configuration, Guid formId, Guid organizationId)
    {
        using var response = await Send(http, httpFactory, configuration, "/published-models");
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(http.RequestAborted));
        if (document.RootElement.ValueKind != JsonValueKind.Array) return false;
        foreach (var row in document.RootElement.EnumerateArray())
        {
            if (row.GetProperty("formId").GetGuid() == formId && row.GetProperty("organizationId").GetGuid() == organizationId)
                return true;
        }
        return false;
    }

    private static async Task<HttpResponseMessage> Send(HttpContext http, IHttpClientFactory httpFactory, IConfiguration configuration, string path)
    {
        var records = (configuration["RECORDS_URL"] ?? "http://records:5103").TrimEnd('/');
        var client = httpFactory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, records + path);
        request.Headers.TryAddWithoutValidation("Authorization", http.Request.Headers.Authorization.ToString());
        var correlation = http.Request.Headers["X-Correlation-Id"].ToString();
        if (!string.IsNullOrWhiteSpace(correlation))
            request.Headers.TryAddWithoutValidation("X-Correlation-Id", correlation);
        return await client.SendAsync(request, http.RequestAborted);
    }
}

sealed record SummaryBody(Guid OrganizationId, string? Summary, string? FormAddress, string? RecordLabel, Guid? InstanceId);
sealed record MessageBody(string? Message);
sealed record FormChangeBody(Guid OrganizationId, Guid FormId, string? Text);
sealed record ComputerUseBody(string? Screenshot, string? PageLabel, string? MediaType);
sealed record FillSessionBody(Guid OrganizationId, Guid FormId, Guid InstanceId, int Step);
