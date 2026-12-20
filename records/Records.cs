using System.Text.Json;
using System.Text.Json.Nodes;
using Eisenberg.Contracts;
using Eisenberg.Data;
using Microsoft.EntityFrameworkCore;

/// <summary>
/// Records of published models, as users see, correct, add, delete and fill them. Only records of the
/// model a form publishes now, for the organizations it is published to, are shown and can change.
/// Records of an older model are kept in the database, unused (decision 25).
/// </summary>
static class RecordEndpoints
{
    public static void MapRecords(this WebApplication app)
    {
        app.MapGet("/published-models", async (HttpContext http, RecordsDb db, IHttpClientFactory httpFactory, IConfiguration configuration) =>
        {
            var user = Auth.Current(http);
            if (user.Role != "user") return Results.StatusCode(StatusCodes.Status403Forbidden);
            var organizationIds = user.Memberships.Select(membership => membership.OrganizationId).ToArray();
            var current = await FormsLookup.PublicationsAsync(http, httpFactory, configuration);
            var names = await FormsLookup.OrganizationsAsync(http, httpFactory, configuration);
            var runtimes = await FormsLookup.RuntimesAsync(http, httpFactory, configuration, current.Select(row => row.ModelId));
            return Results.Json(current
                .OrderBy(row => names.GetValueOrDefault(row.OrganizationId)).ThenBy(row => row.Address)
                .Select(row => new
                {
                    key = $"{row.OrganizationId}:{row.ModelId}",
                    row.OrganizationId,
                    organizationName = names.GetValueOrDefault(row.OrganizationId) ?? "",
                    row.FormId,
                    row.Address,
                    modelId = row.ModelId,
                    frozen = row.Frozen,
                    freezeMode = row.Frozen ? FreezeMode.Normalize(row.FrozenMode) : null,
                    types = runtimes.TryGetValue(row.ModelId, out var runtime) ? InstanceShape.Types(runtime) : []
                }));
        });

        app.MapGet("/form-instances", async (string? q, HttpContext http, RecordsDb db, IHttpClientFactory httpFactory, IConfiguration configuration) =>
        {
            var user = Auth.Current(http);
            if (user.Role != "user") return Results.StatusCode(StatusCodes.Status403Forbidden);
            var organizationIds = user.Memberships.Select(membership => membership.OrganizationId).ToArray();
            var current = await FormsLookup.PublicationsAsync(http, httpFactory, configuration);
            var pairs = current.Select(row => (row.OrganizationId, row.ModelId)).ToHashSet();
            var modelIds = current.Select(row => row.ModelId).Distinct().ToArray();
            var instances = (await db.Instances.AsNoTracking()
                    .Where(instance => organizationIds.Contains(instance.OrganizationId) && modelIds.Contains(instance.ModelId))
                    .OrderBy(instance => instance.Label)
                    .ToListAsync())
                .Where(instance => pairs.Contains((instance.OrganizationId, instance.ModelId)))
                .ToList();
            var search = q?.Trim() ?? "";
            if (search.Length > 0)
                instances = instances.Where(instance =>
                    instance.Label.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    instance.TypeName.Contains(search, StringComparison.OrdinalIgnoreCase) ||
                    instance.ValuesJson.Contains(search, StringComparison.OrdinalIgnoreCase)).ToList();
            var runtimes = await FormsLookup.RuntimesAsync(http, httpFactory, configuration, modelIds);
            var orgs = await FormsLookup.OrganizationsAsync(http, httpFactory, configuration);
            return Results.Json(new
            {
                instances = instances.Select(instance =>
                {
                    var row = current.First(item => item.OrganizationId == instance.OrganizationId && item.ModelId == instance.ModelId);
                    return new
                    {
                        instance.Id,
                        instance.OrganizationId,
                        organizationName = orgs.GetValueOrDefault(instance.OrganizationId) ?? "",
                        instance.ModelId,
                        formId = row.FormId,
                        formAddress = row.Address,
                        frozen = row.Frozen,
                        freezeMode = row.Frozen ? FreezeMode.Normalize(row.FrozenMode) : null,
                        instance.TypeName,
                        instance.SubclassName,
                        instance.Label,
                        instance.Generated,
                        instance.NeedsReview,
                        missing = InstanceShape.Parse(instance.ReviewJson),
                        instance.UpdatedAt,
                        values = InstanceShape.Parse(instance.ValuesJson),
                        sources = InstanceShape.Parse(instance.SourcesJson),
                        properties = runtimes.TryGetValue(instance.ModelId, out var runtime)
                            ? InstanceShape.Properties(runtime, instance.TypeName, instance.SubclassName)
                            : []
                    };
                })
            });
        });

        app.MapGet("/form-instances/{id:guid}", async (Guid id, HttpContext http, RecordsDb db) =>
        {
            var user = Auth.Current(http);
            if (user.Role != "user") return Results.StatusCode(StatusCodes.Status403Forbidden);
            var instance = await db.Instances.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id);
            if (instance is null) return Results.NotFound();
            if (!user.Memberships.Any(membership => membership.OrganizationId == instance.OrganizationId))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            return Results.Json(new { instance.Id, instance.OrganizationId, instance.ModelId, instance.Label });
        });

        app.MapPut("/form-instances/{id:guid}", async (Guid id, InstanceBody body, HttpContext http, RecordsDb db, IHttpClientFactory httpFactory, IConfiguration configuration) =>
        {
            var user = Auth.Current(http);
            if (user.Role != "user") return Results.StatusCode(StatusCodes.Status403Forbidden);
            var instance = await db.Instances.SingleOrDefaultAsync(item => item.Id == id);
            if (instance is null) return Results.NotFound();
            if (!Access.CanEdit(user, instance.OrganizationId))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (await FormsLookup.CurrentAsync(http, httpFactory, configuration, instance.OrganizationId, instance.ModelId) is null)
                return Results.Conflict(Publication.RetiredText);
            if (body.Values.ValueKind != JsonValueKind.Object) return Results.BadRequest("Values must be an object.");
            var runtime = await FormsLookup.RuntimeAsync(http, httpFactory, configuration, instance.ModelId);
            var edited = InstanceShape.Clean(runtime, instance.TypeName, instance.SubclassName, body.Values);
            var problems = runtime.Problems(instance.TypeName, instance.SubclassName, edited);
            if (problems.Count > 0) return FieldErrors(problems);
            var label = body.Label?.Trim();
            if (!string.IsNullOrEmpty(label)) instance.Label = label.Length > 200 ? label[..200] : label;
            instance.SourcesJson = KeepSources(instance.SourcesJson, instance.ValuesJson, edited);
            instance.ValuesJson = InstanceShape.Serialize(edited);
            instance.Generated = false;
            instance.NeedsReview = false;
            instance.ReviewJson = "[]";
            instance.UpdatedAt = DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        app.MapPost("/form-instances", async (NewInstanceBody body, HttpContext http, RecordsDb db, IHttpClientFactory httpFactory, IConfiguration configuration) =>
        {
            var user = Auth.Current(http);
            if (user.Role != "user") return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (!Access.CanEdit(user, body.OrganizationId))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (await FormsLookup.CurrentAsync(http, httpFactory, configuration, body.OrganizationId, body.ModelId) is null)
                return Results.BadRequest("The model is not published to this organization.");
            if (body.Values.ValueKind != JsonValueKind.Object) return Results.BadRequest("Values must be an object.");
            var typeName = body.TypeName?.Trim() ?? "";
            if (typeName.Length == 0) return Results.BadRequest("Choose a type.");
            var subclass = string.IsNullOrWhiteSpace(body.SubclassName) ? null : body.SubclassName.Trim();
            var runtime = await FormsLookup.RuntimeAsync(http, httpFactory, configuration, body.ModelId);
            var values = InstanceShape.Clean(runtime, typeName, subclass, body.Values);
            var problems = runtime.Problems(typeName, subclass, values);
            if (problems.Count > 0) return FieldErrors(problems);
            var label = body.Label?.Trim();
            if (string.IsNullOrEmpty(label)) label = typeName;
            var now = DateTimeOffset.UtcNow;
            var instance = new FormInstance
            {
                Id = Guid.NewGuid(),
                OrganizationId = body.OrganizationId,
                ModelId = body.ModelId,
                TypeName = typeName,
                SubclassName = subclass,
                Label = label.Length > 200 ? label[..200] : label,
                ValuesJson = InstanceShape.Serialize(values),
                Generated = false,
                CreatedAt = now,
                UpdatedAt = now
            };
            db.Instances.Add(instance);
            await db.SaveChangesAsync();
            return Results.Json(new { instance.Id });
        });

        // A corrected record is kept when the records are rebuilt, so a rebuild can add a generated twin of
        // it. Deleting is how a user removes the one they do not want.
        app.MapDelete("/form-instances/{id:guid}", async (Guid id, HttpContext http, RecordsDb db) =>
        {
            var user = Auth.Current(http);
            if (user.Role != "user") return Results.StatusCode(StatusCodes.Status403Forbidden);
            var instance = await db.Instances.SingleOrDefaultAsync(item => item.Id == id);
            if (instance is null) return Results.NotFound();
            if (!Access.CanEdit(user, instance.OrganizationId))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            db.Instances.Remove(instance);
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        app.MapGet("/form-instances/{id:guid}/fill-plan", async (Guid id, HttpContext http, RecordsDb db, IHttpClientFactory httpFactory, IConfiguration configuration) =>
        {
            var user = Auth.Current(http);
            if (user.Role != "user") return Results.StatusCode(StatusCodes.Status403Forbidden);
            var instance = await db.Instances.AsNoTracking().SingleOrDefaultAsync(item => item.Id == id);
            if (instance is null) return Results.NotFound("The record no longer exists. Reload the list.");
            if (!Access.CanFill(user, instance.OrganizationId))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            var row = await FormsLookup.CurrentAsync(http, httpFactory, configuration, instance.OrganizationId, instance.ModelId);
            if (row is null) return Results.Conflict(Publication.RetiredText);
            if (instance.NeedsReview)
                return Results.Conflict("This record is missing required values. Correct it before filling.");
            var required = await FormsLookup.RequiredAsync(http, httpFactory, configuration, instance.OrganizationId);
            var valuesNow = InstanceShape.Values(instance.ValuesJson);
            var absent = required.Where(name => !valuesNow.TryGetValue(name, out var value) || string.IsNullOrWhiteSpace(value)).ToArray();
            if (absent.Length > 0)
                return Results.Conflict("This organization requires " + string.Join(", ", absent) + " before a record can be filled.");
            if (row.Frozen && FreezeMode.Normalize(row.FrozenMode) == FreezeMode.Block)
                return Results.Json(new { frozen = true, mode = FreezeMode.Block, message = Publication.BlockedText, formId = row.FormId }, statusCode: StatusCodes.Status423Locked);
            var runtime = await FormsLookup.RuntimeAsync(http, httpFactory, configuration, instance.ModelId);
            var values = InstanceShape.Values(instance.ValuesJson);
            return Results.Json(new
            {
                formId = row.FormId,
                address = row.Address,
                frozen = row.Frozen,
                warning = row.Frozen ? Publication.WarnText : null,
                steps = runtime.Plan(instance.TypeName, instance.SubclassName, values)
            });
        });

        app.MapGet("/admin/records", async (Guid? organizationId, HttpContext http, RecordsDb db, IHttpClientFactory httpFactory, IConfiguration configuration) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var query = db.Instances.AsNoTracking().AsQueryable();
            if (organizationId is Guid id) query = query.Where(instance => instance.OrganizationId == id);
            var rows = await query.OrderByDescending(instance => instance.UpdatedAt).Take(300).ToListAsync();
            var names = await FormsLookup.OrganizationsAsync(http, httpFactory, configuration);
            return Results.Json(rows.Select(instance => new
            {
                instance.Id,
                instance.OrganizationId,
                organizationName = names.GetValueOrDefault(instance.OrganizationId) ?? "",
                instance.ModelId,
                instance.TypeName,
                instance.Label,
                instance.Generated,
                instance.NeedsReview,
                instance.UpdatedAt
            }));
        });

        app.MapPost("/admin/records/retire", async (HttpContext http, RecordsDb db, IHttpClientFactory httpFactory, IConfiguration configuration) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            using var document = await Peer.GetAsync(http, httpFactory, Peer.Url(configuration, "FORMS_URL", "http://forms:5105"), "/internal/published-model-ids");
            var published = document.RootElement.EnumerateArray().Select(item => item.GetGuid()).ToHashSet();
            var old = await db.Instances.Where(instance => !published.Contains(instance.ModelId)).ToListAsync();
            db.Instances.RemoveRange(old);
            await db.SaveChangesAsync();
            return Results.Json(new { removed = old.Count });
        });

        app.MapGet("/admin/rebuilds", async (Guid? formId, HttpContext http, RecordsDb db, IHttpClientFactory httpFactory, IConfiguration configuration) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var query = db.RecordRebuilds.AsNoTracking();
            if (formId is Guid id) query = query.Where(r => r.FormId == id);
            var rows = await query.OrderByDescending(r => r.UpdatedAt).Take(100).ToListAsync();
            var names = await FormsLookup.OrganizationsAsync(http, httpFactory, configuration);
            return Results.Json(rows.Select(r => new { r.RequestId, r.OrganizationId, organizationName = names.GetValueOrDefault(r.OrganizationId) ?? "", r.FormId, r.ModelId, r.Status, r.Attempts, r.Error, r.UpdatedAt }));
        });

        app.MapPost("/admin/rebuilds/{requestId:guid}/retry", async (Guid requestId, HttpContext http, RecordsDb db, MassTransit.IPublishEndpoint bus) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var row = await db.RecordRebuilds.SingleOrDefaultAsync(item => item.RequestId == requestId);
            if (row is null) return Results.NotFound();
            if (row.Status != RebuildStatus.Failed) return Results.Conflict("Only a failed rebuild can be tried again.");
            var next = new OrganizationRecordsRebuildRequested(Guid.NewGuid(), row.OrganizationId, row.FormId, row.ModelId);
            await bus.Publish(next);
            await db.SaveChangesAsync();
            return Results.Json(new { next.RequestId });
        });

        app.MapGet("/records-changes", async (long? after, HttpContext http, RecordsDb db) =>
        {
            var user = Auth.Current(http);
            if (user.Role != "user") return Results.StatusCode(StatusCodes.Status403Forbidden);
            var organizationIds = user.Memberships.Select(m => m.OrganizationId).ToArray();
            var since = after ?? 0;
            var changes = await db.RecordsChanges.AsNoTracking()
                .Where(c => organizationIds.Contains(c.OrganizationId) && c.Id > since)
                .OrderBy(c => c.Id).Take(200).ToListAsync();
            var latest = changes.Count > 0
                ? changes[^1].Id
                : await db.RecordsChanges.Where(c => organizationIds.Contains(c.OrganizationId)).MaxAsync(c => (long?)c.Id) ?? 0;
            return Results.Json(new { latest, changes = changes.Select(c => new { c.Id, c.OrganizationId, c.FormId, c.ModelId, c.Reason, c.ChangedAt }) });
        });

        app.MapGet("/records-changes/stream", async (HttpContext http, RecordsDb db, CancellationToken cancellationToken) =>
        {
            var user = Auth.Current(http);
            if (user.Role != "user")
            {
                http.Response.StatusCode = StatusCodes.Status403Forbidden;
                return;
            }
            var organizationIds = user.Memberships.Select(m => m.OrganizationId).ToArray();
            http.Response.Headers.ContentType = "text/event-stream";
            http.Response.Headers.CacheControl = "no-cache";
            var latest = await db.RecordsChanges.Where(c => organizationIds.Contains(c.OrganizationId)).MaxAsync(c => (long?)c.Id, cancellationToken) ?? 0;
            await http.Response.WriteAsync($"data: {latest}\n\n", cancellationToken);
            await http.Response.Body.FlushAsync(cancellationToken);
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(TimeSpan.FromSeconds(2), cancellationToken);
                var next = await db.RecordsChanges.Where(c => organizationIds.Contains(c.OrganizationId) && c.Id > latest).MaxAsync(c => (long?)c.Id, cancellationToken);
                if (next is null) continue;
                latest = next.Value;
                await http.Response.WriteAsync($"data: {latest}\n\n", cancellationToken);
                await http.Response.Body.FlushAsync(cancellationToken);
            }
        });
    }

    private static IResult FieldErrors(IReadOnlyList<FieldProblem> problems) =>
        Results.Json(new { problems = problems.Select(problem => new { property = problem.Property, message = problem.Message }) }, statusCode: StatusCodes.Status400BadRequest);

    /// <summary>Keeps the source of every value the user did not change. A changed value has no document behind it.</summary>
    private static string KeepSources(string sourcesJson, string previousValuesJson, IReadOnlyDictionary<string, string?> edited)
    {
        JsonObject sources;
        try
        {
            sources = JsonNode.Parse(string.IsNullOrWhiteSpace(sourcesJson) ? "{}" : sourcesJson) as JsonObject ?? new JsonObject();
        }
        catch (JsonException)
        {
            sources = new JsonObject();
        }
        var previous = InstanceShape.Values(previousValuesJson);
        foreach (var name in sources.Select(pair => pair.Key).ToList())
        {
            previous.TryGetValue(name, out var before);
            edited.TryGetValue(name, out var after);
            if (!string.Equals(before ?? "", after ?? "", StringComparison.Ordinal))
                sources.Remove(name);
        }
        return sources.ToJsonString();
    }
}

static class FormsLookup
{
    public static async Task<List<PublishedTo>> PublicationsAsync(HttpContext http, IHttpClientFactory httpFactory, IConfiguration configuration)
    {
        using var document = await Peer.GetAsync(http, httpFactory, Peer.Url(configuration, "FORMS_URL", "http://forms:5105"), "/internal/publications");
        return document.RootElement.EnumerateArray().Select(row => new PublishedTo(
            row.GetProperty("organizationId").GetGuid(),
            row.GetProperty("formId").GetGuid(),
            row.GetProperty("modelId").GetGuid(),
            row.GetProperty("address").GetString() ?? "",
            row.TryGetProperty("frozenByProcessId", out var frozen) && frozen.ValueKind != JsonValueKind.Null ? frozen.GetGuid() : null,
            row.TryGetProperty("frozenMode", out var mode) && mode.ValueKind == JsonValueKind.String ? mode.GetString() : null)).ToList();
    }

    public static async Task<PublishedTo?> CurrentAsync(HttpContext http, IHttpClientFactory httpFactory, IConfiguration configuration, Guid organizationId, Guid modelId) =>
        (await PublicationsAsync(http, httpFactory, configuration)).FirstOrDefault(row => row.OrganizationId == organizationId && row.ModelId == modelId);

    public static async Task<Dictionary<Guid, string>> OrganizationsAsync(HttpContext http, IHttpClientFactory httpFactory, IConfiguration configuration)
    {
        using var document = await Peer.GetAsync(http, httpFactory, Peer.Url(configuration, "IDENTITY_URL", "http://identity:5101"), "/organizations");
        return document.RootElement.EnumerateArray().ToDictionary(row => row.GetProperty("id").GetGuid(), row => row.GetProperty("name").GetString() ?? "");
    }

    public static async Task<string[]> RequiredAsync(HttpContext http, IHttpClientFactory httpFactory, IConfiguration configuration, Guid organizationId)
    {
        using var document = await Peer.GetAsync(http, httpFactory, Peer.Url(configuration, "IDENTITY_URL", "http://identity:5101"), "/organizations");
        foreach (var row in document.RootElement.EnumerateArray())
        {
            if (row.GetProperty("id").GetGuid() != organizationId) continue;
            var json = row.TryGetProperty("requiredPropertiesJson", out var required) ? required.GetString() : "[]";
            return JsonSerializer.Deserialize<string[]>(string.IsNullOrWhiteSpace(json) ? "[]" : json) ?? [];
        }
        return [];
    }

    public static async Task<Dictionary<Guid, FormRuntime>> RuntimesAsync(HttpContext http, IHttpClientFactory httpFactory, IConfiguration configuration, IEnumerable<Guid> modelIds)
    {
        var ids = modelIds.Distinct().ToArray();
        if (ids.Length == 0) return [];
        using var document = await Peer.GetAsync(http, httpFactory, Peer.Url(configuration, "FORMS_URL", "http://forms:5105"), "/internal/models?ids=" + string.Join(',', ids));
        return document.RootElement.EnumerateArray().ToDictionary(
            row => row.GetProperty("id").GetGuid(),
            row => FormRuntime.Parse(
                row.GetProperty("modelJson").GetString() ?? "{}",
                row.GetProperty("lists").EnumerateArray().Select(list => (list.GetProperty("id").GetGuid().ToString(), list.GetProperty("isComplete").GetBoolean(), list.GetProperty("choicesJson").GetString() ?? "[]"))));
    }

    public static async Task<FormRuntime> RuntimeAsync(HttpContext http, IHttpClientFactory httpFactory, IConfiguration configuration, Guid modelId) =>
        (await RuntimesAsync(http, httpFactory, configuration, [modelId])).GetValueOrDefault(modelId) ?? FormRuntime.Parse("""{"types":[]}""", []);
}

static class InstanceShape
{
    public static JsonElement? Parse(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public static Dictionary<string, string?> Values(string? json)
    {
        try
        {
            using var document = JsonDocument.Parse(string.IsNullOrWhiteSpace(json) ? "{}" : json);
            return document.RootElement.ValueKind == JsonValueKind.Object
                ? document.RootElement.EnumerateObject().ToDictionary(property => property.Name, property => (string?)Text(property.Value), StringComparer.OrdinalIgnoreCase)
                : new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        }
        catch (JsonException)
        {
            return new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// The values of the type's own and inherited properties, under the property's own name. Values for
    /// properties the type does not have, and empty values, are left out.
    /// </summary>
    public static Dictionary<string, string?> Clean(FormRuntime runtime, string typeName, string? subclassName, JsonElement values)
    {
        var properties = runtime.PropertiesOf(typeName, subclassName).ToDictionary(property => property.Name, StringComparer.OrdinalIgnoreCase);
        var clean = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in values.EnumerateObject())
        {
            if (!properties.TryGetValue(item.Name, out var property)) continue;
            var text = Text(item.Value)?.Trim();
            if (string.IsNullOrEmpty(text)) continue;
            clean[property.Name] = text.Length > 4000 ? text[..4000] : text;
        }
        return clean;
    }

    public static string Serialize(IReadOnlyDictionary<string, string?> values) =>
        JsonSerializer.Serialize(values.Where(pair => pair.Value is not null).ToDictionary(pair => pair.Key, pair => pair.Value));

    private static string? Text(JsonElement value) => value.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => null,
        JsonValueKind.String => value.GetString(),
        _ => value.GetRawText()
    };

    private static object Property(FormProperty property) => new
    {
        name = property.Name,
        description = property.Description,
        kind = property.Kind,
        required = property.Required && property.ShownWhen.Length == 0,
        limits = property.Limits,
        shownWhen = property.ShownWhen,
        pageLabel = property.Controls.Select(control => control.PageText).FirstOrDefault(text => text.Length > 0) ?? "",
        options = property.Choices.Select(choice => choice.Text).Where(text => text.Length > 0).Distinct().ToArray(),
        incomplete = property.ChoiceListId is not null && !property.ChoiceListComplete
    };

    /// <summary>The fields of one record: its type's properties with the inherited ones, ignored ones left out.</summary>
    public static object[] Properties(FormRuntime runtime, string typeName, string? subclassName) =>
        runtime.PropertiesOf(typeName, subclassName).Where(property => !property.Ignored).Select(Property).ToArray();

    /// <summary>Every type a record can have, each with its own and inherited properties.</summary>
    public static object[] Types(FormRuntime runtime) =>
        runtime.Types.Select(type => (object)new
        {
            name = type.Name,
            subclassOf = type.SubclassOf,
            properties = Properties(runtime, type.Name, null)
        }).ToArray();
}

sealed record InstanceBody(string? Label, JsonElement Values);
sealed record NewInstanceBody(Guid OrganizationId, Guid ModelId, string? TypeName, string? SubclassName, string? Label, JsonElement Values);
