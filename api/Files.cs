using System.Text.Json;
using Eisenberg.Contracts;
using Eisenberg.Data;
using MassTransit;
using Microsoft.EntityFrameworkCore;

/// <summary>A user's own documents: list, upload, read, delete. A user never sees another user's files.</summary>
static class FileEndpoints
{
    public static void MapFiles(this WebApplication app)
    {
        app.MapGet("/files", async (Guid? organizationId, HttpContext http, EisenbergDb db) =>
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

        app.MapGet("/files/{id:guid}/reading", async (Guid id, HttpContext http, EisenbergDb db) =>
        {
            var user = Auth.Current(http);
            if (user.Role != "user") return Results.StatusCode(StatusCodes.Status403Forbidden);
            var file = await db.Files.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id);
            if (file is null) return Results.NotFound();
            if (file.UploadedByUserId != user.Id || !user.Memberships.Any(membership => membership.OrganizationId == file.OrganizationId))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            var current = await Publication.CurrentAsync(db, [file.OrganizationId]);
            var modelIds = current.Select(row => row.ModelId).ToArray();
            var instances = await db.Instances.AsNoTracking()
                .Where(instance => instance.OrganizationId == file.OrganizationId && modelIds.Contains(instance.ModelId))
                .ToListAsync();
            return Results.Json(FileReading.Body(file, instances));
        });

        app.MapPost("/files", async (HttpRequest request, HttpContext http, EisenbergDb db, FileStore store, Messaging publisher, IPublishEndpoint bus, ILogger<FileStore> logger) =>
        {
            var user = Auth.Current(http);
            if (user.Role != "user") return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (!publisher.IsConnected)
                return Results.Problem("RABBITMQ_URL is required.", statusCode: StatusCodes.Status503ServiceUnavailable);
            if (!request.HasFormContentType) return Results.BadRequest("Expected a file upload.");
            var form = await request.ReadFormAsync();
            if (!Guid.TryParse(form["organizationId"], out var organizationId))
                return Results.BadRequest("organizationId is required.");
            if (!user.Memberships.Any(m => m.OrganizationId == organizationId))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            var uploaded = form.Files.FirstOrDefault();
            if (uploaded is null) return Results.BadRequest("A file is required.");
            if (uploaded.Length == 0) return Results.BadRequest("The file is empty.");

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
                StatusText = "Waiting to be read."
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

        app.MapDelete("/files/{id:guid}", async (Guid id, HttpContext http, EisenbergDb db, FileStore store, IPublishEndpoint bus, ILogger<FileStore> logger) =>
        {
            var user = Auth.Current(http);
            if (user.Role != "user") return Results.StatusCode(StatusCodes.Status403Forbidden);
            var file = await db.Files.SingleOrDefaultAsync(f => f.Id == id);
            if (file is null) return Results.NotFound();
            if (!user.Memberships.Any(m => m.OrganizationId == file.OrganizationId) || file.UploadedByUserId != user.Id)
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
    }
}

sealed class FileStore
{
    private readonly string _root;
    private readonly string? _connection;

    public FileStore(IConfiguration configuration)
    {
        _connection = configuration["BLOB_CONNECTION_STRING"];
        _root = StoredFiles.Root(configuration["FILE_STORAGE_ROOT"]);
    }

    public bool IsUnderRoot(string path)
    {
        var full = Path.GetFullPath(path);
        var prefix = _root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return full.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }

    public async Task<string> SaveAsync(Guid id, IFormFile file)
    {
        await using var stream = file.OpenReadStream();
        return await StoredFiles.SaveAsync(_connection, _root, id, stream);
    }

    public Task DeleteAsync(string location) => StoredFiles.DeleteAsync(_connection, location);

    /// <summary>Opens a stored artifact or file, or returns null when it is gone or outside the storage.</summary>
    public async Task<Stream?> OpenAsync(string location, CancellationToken cancellationToken)
    {
        if (!StoredFiles.IsBlob(location) && (!IsUnderRoot(location) || !File.Exists(location)))
            return null;
        if (StoredFiles.IsBlob(location) && !await StoredFiles.ExistsAsync(_connection, location, cancellationToken))
            return null;
        return await StoredFiles.OpenReadAsync(_connection, location, cancellationToken);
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
