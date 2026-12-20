using System.Text.Json;
using Eisenberg.Contracts;
using Eisenberg.Data;
using MassTransit;
using Microsoft.EntityFrameworkCore;

/// <summary>A user's own documents: list, upload, read, delete. A user never sees another user's files.</summary>
static class FileEndpoints
{
    private const long MaxUploadBytes = 25 * 1024 * 1024;

    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".pdf", ".png", ".jpg", ".jpeg", ".webp", ".tif", ".tiff", ".txt", ".csv", ".docx", ".xlsx"
    };

    private static bool AllowedUpload(string fileName, string? contentType)
    {
        var extension = Path.GetExtension(fileName);
        if (AllowedExtensions.Contains(extension)) return true;
        return contentType is "application/pdf" or "text/plain" or "text/csv"
            or "image/png" or "image/jpeg" or "image/webp" or "image/tiff"
            or "application/vnd.openxmlformats-officedocument.wordprocessingml.document"
            or "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
    }

    public static void MapFiles(this WebApplication app)
    {
        app.MapGet("/files", async (Guid? organizationId, string? q, HttpContext http, DocumentsDb db) =>
        {
            var user = Auth.Current(http);
            if (user.Role != "user") return Results.StatusCode(StatusCodes.Status403Forbidden);
            var organizationIds = user.Memberships.Select(m => m.OrganizationId).ToArray();
            var query = db.Files.AsNoTracking().Where(f => organizationIds.Contains(f.OrganizationId) && f.UploadedByUserId == user.Id);
            if (organizationId is Guid selected)
            {
                if (!organizationIds.Contains(selected)) return Results.StatusCode(StatusCodes.Status403Forbidden);
                query = query.Where(f => f.OrganizationId == selected);
            }
            var search = q?.Trim() ?? "";
            if (search.Length > 0)
                query = query.Where(f => f.OriginalFileName.Contains(search) || (f.Reading != null && f.Reading.Contains(search)));
            return Results.Json(await query.OrderByDescending(f => f.UploadedAt).Select(f => new
            {
                f.Id,
                f.OrganizationId,
                f.OriginalFileName,
                f.Status,
                f.StatusText,
                f.UploadedAt
            }).ToListAsync());
        });

        app.MapGet("/files/{id:guid}/reading", async (Guid id, HttpContext http, DocumentsDb db, IHttpClientFactory httpFactory, IConfiguration configuration) =>
        {
            var user = Auth.Current(http);
            if (user.Role != "user") return Results.StatusCode(StatusCodes.Status403Forbidden);
            var file = await db.Files.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id);
            if (file is null) return Results.NotFound();
            if (file.UploadedByUserId != user.Id || !user.Memberships.Any(membership => membership.OrganizationId == file.OrganizationId))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            var instances = await RecordsLookup.InstancesAsync(http, httpFactory, configuration, file.OrganizationId);
            return Results.Json(FileReading.Body(file, instances));
        });

        app.MapPost("/files", async (HttpRequest request, HttpContext http, DocumentsDb db, FileStore store, IPublishEndpoint bus, ILogger<FileStore> logger) =>
        {
            var user = Auth.Current(http);
            if (user.Role != "user") return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (!request.HasFormContentType) return Results.BadRequest("Expected a file upload.");
            var form = await request.ReadFormAsync();
            if (!Guid.TryParse(form["organizationId"], out var organizationId))
                return Results.BadRequest("organizationId is required.");
            if (!Access.CanUpload(user, organizationId))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (!RequestLimits.Allow($"upload:{user.Id}", 30, TimeSpan.FromMinutes(10)))
                return Results.Json("Too many uploads. Wait a few minutes and try again.", statusCode: StatusCodes.Status429TooManyRequests);
            var uploaded = form.Files.FirstOrDefault();
            if (uploaded is null) return Results.BadRequest("A file is required.");
            if (uploaded.Length == 0) return Results.BadRequest("The file is empty.");
            if (uploaded.Length > MaxUploadBytes) return Results.BadRequest("The file is larger than 25 MB.");
            if (!AllowedUpload(uploaded.FileName, uploaded.ContentType))
                return Results.BadRequest("Upload a PDF, an image, or a text document.");

            string hash;
            await using (var content = uploaded.OpenReadStream())
                hash = Convert.ToHexString(await System.Security.Cryptography.SHA256.HashDataAsync(content));
            var existing = await db.Files.AsNoTracking().SingleOrDefaultAsync(f =>
                f.UploadedByUserId == user.Id && f.OrganizationId == organizationId && f.ContentSha256 == hash);
            if (existing is not null)
                return Results.Json(new { existing.Id, existing.Status, duplicate = true });

            // Some browsers send a full client path; only the name is kept.
            var name = Path.GetFileName(uploaded.FileName.Replace('\\', '/').Split('/').Last()).Trim();
            if (name.Length == 0) name = "document";
            if (name.Length > 255) name = name[..255];
            var file = new StoredFile
            {
                Id = Guid.NewGuid(),
                OrganizationId = organizationId,
                UploadedByUserId = user.Id,
                OriginalFileName = name,
                UploadedAt = DateTimeOffset.UtcNow,
                Status = "stored",
                StatusText = "Waiting to be read.",
                ContentSha256 = hash
            };
            file.StorageLocation = await store.SaveAsync(file.Id, uploaded);
            try
            {
                db.Files.Add(file);
                await bus.Publish(new FileUploaded(file.Id));
                await db.SaveChangesAsync();
            }
            catch
            {
                // Without the row nobody can reach the bytes, so they go too.
                try { await store.DeleteAsync(file.StorageLocation); }
                catch (Exception cleanup) { logger.LogWarning(cleanup, "Could not remove the bytes of the unsaved file {FileId}", file.Id); }
                throw;
            }
            return Results.Json(new { file.Id, file.Status });
        });

        app.MapDelete("/files/{id:guid}", async (Guid id, HttpContext http, DocumentsDb db, FileStore store, IPublishEndpoint bus, ILogger<FileStore> logger) =>
        {
            var user = Auth.Current(http);
            if (user.Role != "user") return Results.StatusCode(StatusCodes.Status403Forbidden);
            var file = await db.Files.SingleOrDefaultAsync(f => f.Id == id);
            if (file is null) return Results.NotFound();
            if (!Access.CanUpload(user, file.OrganizationId) || file.UploadedByUserId != user.Id)
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            // The row and the message commit together; the worker then clears the index and rebuilds the records.
            db.Files.Remove(file);
            await bus.Publish(new FileDeleted(file.Id, file.OrganizationId));
            await db.SaveChangesAsync();
            try
            {
                await store.DeleteAsync(file.StorageLocation);
            }
            catch (Exception ex)
            {
                logger.LogWarning(ex, "The row of {FileId} is gone, but its bytes could not be removed", id);
            }
            return Results.NoContent();
        });

        app.MapGet("/admin/files", async (HttpContext http, DocumentsDb db, IHttpClientFactory httpFactory, IConfiguration configuration) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            using var orgsDoc = await Peer.GetAsync(http, httpFactory, Peer.Url(configuration, "IDENTITY_URL", "http://identity:5101"), "/organizations");
            using var usersDoc = await Peer.GetAsync(http, httpFactory, Peer.Url(configuration, "IDENTITY_URL", "http://identity:5101"), "/users");
            var orgs = orgsDoc.RootElement.EnumerateArray().ToDictionary(row => row.GetProperty("id").GetGuid(), row => row.GetProperty("name").GetString() ?? "");
            var users = usersDoc.RootElement.EnumerateArray().ToDictionary(row => row.GetProperty("id").GetGuid(), row => row.GetProperty("email").GetString() ?? "");
            var files = await db.Files.AsNoTracking().OrderByDescending(f => f.UploadedAt)
                .Select(f => new { f.Id, f.OrganizationId, f.UploadedByUserId, f.OriginalFileName, f.Status, f.StatusText, f.ContentUnderstandingEnabled, f.UploadedAt, hasReading = f.Reading != null && f.Reading != "" })
                .ToListAsync();
            return Results.Json(files.Select(f => new
            {
                f.Id,
                f.OrganizationId,
                organizationName = orgs.GetValueOrDefault(f.OrganizationId) ?? "",
                uploadedBy = users.GetValueOrDefault(f.UploadedByUserId) ?? "",
                f.OriginalFileName,
                f.Status,
                f.StatusText,
                f.ContentUnderstandingEnabled,
                f.UploadedAt,
                f.hasReading
            }));
        });

        app.MapPut("/files/{id:guid}/content-understanding", async (Guid id, OptionalEnabledBody body, HttpContext http, DocumentsDb db, IPublishEndpoint bus) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var file = await db.Files.SingleOrDefaultAsync(f => f.Id == id);
            if (file is null) return Results.NotFound();
            file.ContentUnderstandingEnabled = body.Enabled;
            var queued = body.Enabled != false ? await QueueUnreadAsync(db, bus, db.Files.Where(f => f.Id == id)) : 0;
            await db.SaveChangesAsync();
            return Results.Json(new { queued });
        });

        app.MapPost("/admin/files/{id:guid}/read", async (Guid id, HttpContext http, DocumentsDb db, IPublishEndpoint bus) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var file = await db.Files.SingleOrDefaultAsync(f => f.Id == id);
            if (file is null) return Results.NotFound();
            if (file.Status == "processing") return Results.Conflict("The file is being read now.");
            file.Reading = null;
            file.Status = "stored";
            file.StatusText = "Waiting to be read again.";
            await bus.Publish(new FileUploaded(file.Id));
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        app.MapPost("/internal/files/requeue", async (Guid? userId, HttpContext http, DocumentsDb db, IPublishEndpoint bus) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var query = db.Files.AsQueryable();
            if (userId is Guid id) query = query.Where(f => f.UploadedByUserId == id);
            var queued = await QueueUnreadAsync(db, bus, query);
            await db.SaveChangesAsync();
            return Results.Json(new { queued });
        });

        app.MapGet("/internal/failed-files", async (HttpContext http, DocumentsDb db) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var failedFiles = await db.Files.AsNoTracking().Where(f => f.Status == "failed").CountAsync();
            return Results.Json(new { failedFiles });
        });
    }

    private static async Task<int> QueueUnreadAsync(DocumentsDb db, IPublishEndpoint bus, IQueryable<StoredFile> files)
    {
        var unread = await files.Where(f => (f.Reading == null || f.Reading == "") && f.Status != "processing").ToListAsync();
        foreach (var file in unread)
        {
            file.Status = "stored";
            file.StatusText = "Waiting to be read.";
            await bus.Publish(new FileUploaded(file.Id));
        }
        return unread.Count;
    }
}

sealed record OptionalEnabledBody(bool? Enabled);

static class RecordsLookup
{
    public static async Task<List<FormInstance>> InstancesAsync(HttpContext http, IHttpClientFactory httpFactory, IConfiguration configuration, Guid organizationId)
    {
        var records = (configuration["RECORDS_URL"] ?? "http://records:5103").TrimEnd('/');
        var client = httpFactory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, records + "/form-instances");
        request.Headers.TryAddWithoutValidation("Authorization", http.Request.Headers.Authorization.ToString());
        var correlation = http.Request.Headers["X-Correlation-Id"].ToString();
        if (!string.IsNullOrWhiteSpace(correlation))
            request.Headers.TryAddWithoutValidation("X-Correlation-Id", correlation);
        using var response = await client.SendAsync(request, http.RequestAborted);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync(http.RequestAborted));
        var instances = new List<FormInstance>();
        if (!document.RootElement.TryGetProperty("instances", out var rows) || rows.ValueKind != JsonValueKind.Array)
            return instances;
        foreach (var row in rows.EnumerateArray())
        {
            if (row.GetProperty("organizationId").GetGuid() != organizationId) continue;
            instances.Add(new FormInstance
            {
                Id = row.GetProperty("id").GetGuid(),
                OrganizationId = organizationId,
                ModelId = row.GetProperty("modelId").GetGuid(),
                Label = row.GetProperty("label").GetString() ?? "",
                SourcesJson = row.TryGetProperty("sources", out var sources) ? sources.GetRawText() : "{}"
            });
        }
        return instances;
    }
}

static class FileReading
{
    public static object Body(StoredFile file, IEnumerable<FormInstance> instances)
    {
        var text = "";
        var segments = new List<object>();
        if (!string.IsNullOrWhiteSpace(file.Reading))
        {
            try
            {
                using var document = JsonDocument.Parse(file.Reading);
                var root = document.RootElement;
                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("text", out var textNode) && textNode.ValueKind == JsonValueKind.String)
                    text = textNode.GetString() ?? "";
                else
                    text = file.Reading;
                if (root.ValueKind == JsonValueKind.Object && root.TryGetProperty("segments", out var list) && list.ValueKind == JsonValueKind.Array)
                {
                    foreach (var segment in list.EnumerateArray())
                    {
                        string location = "";
                        if (segment.TryGetProperty("location", out var place) && place.ValueKind != JsonValueKind.Null)
                            location = place.ValueKind == JsonValueKind.String ? place.GetString() ?? "" : place.GetRawText();
                        segments.Add(new
                        {
                            page = segment.TryGetProperty("page", out var page) && page.TryGetInt32(out var number) ? number : (int?)null,
                            text = segment.TryGetProperty("text", out var segmentText) && segmentText.ValueKind == JsonValueKind.String ? segmentText.GetString() ?? "" : "",
                            location
                        });
                    }
                }
            }
            catch (JsonException)
            {
                text = file.Reading;
            }
        }

        var cited = new List<object>();
        foreach (var instance in instances)
        {
            var names = new List<string>();
            try
            {
                using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(instance.SourcesJson) ? "{}" : instance.SourcesJson);
                if (document.RootElement.ValueKind != JsonValueKind.Object) continue;
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    if (property.Value.ValueKind != JsonValueKind.Object) continue;
                    var fileId = property.Value.TryGetProperty("fileId", out var id) && id.ValueKind == JsonValueKind.String ? id.GetString() : null;
                    var fileName = property.Value.TryGetProperty("fileName", out var name) && name.ValueKind == JsonValueKind.String ? name.GetString() : null;
                    if (fileId == file.Id.ToString() || (fileId is null && string.Equals(fileName, file.OriginalFileName, StringComparison.OrdinalIgnoreCase)))
                        names.Add(property.Name);
                }
            }
            catch (JsonException)
            {
                continue;
            }
            if (names.Count > 0)
                cited.Add(new { instance.Id, instance.Label, instance.ModelId, properties = names });
        }

        return new { file.Status, file.StatusText, text, segments, records = cited };
    }
}
