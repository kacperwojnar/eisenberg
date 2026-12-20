using System.Text.Json;
using Eisenberg.Contracts;
using Eisenberg.Data;
using Eisenberg.Data.Messaging;
using MassTransit;
using Microsoft.EntityFrameworkCore;

static class FormEndpoints
{
    private const int MaxDescriptionLength = 20000;

    public static void MapForms(this WebApplication app)
    {
        app.MapGet("/admin/forms", async (HttpContext http, FormsDb db, IHttpClientFactory httpFactory, IConfiguration configuration) =>
        {
            if (!IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var forms = await db.Forms.Include(f => f.Publications).OrderByDescending(f => f.CreatedAt).ToListAsync();
            var formIds = forms.Select(f => f.Id).ToArray();
            var runs = await db.InterpretationRuns.Where(r => formIds.Contains(r.FormId))
                .OrderByDescending(r => r.CreatedAt).ToListAsync();
            var published = await db.ModelVersions.Where(m => formIds.Contains(m.FormId) && m.Status == ModelStatus.Published)
                .Select(m => new { m.Id, m.Number }).ToListAsync();
            var orgNames = await DirectoryLookup.OrganizationsAsync(http, httpFactory, configuration);
            return Results.Json(forms.Select(f =>
            {
                var last = runs.FirstOrDefault(r => r.FormId == f.Id);
                return new
                {
                    f.Id,
                    f.Address,
                    f.Description,
                    f.CreatedAt,
                    f.PublishedModelId,
                    archivedAt = f.ArchivedAt,
                    publishedModelNumber = published.FirstOrDefault(m => m.Id == f.PublishedModelId)?.Number,
                    organizationIds = f.Publications.Select(p => p.OrganizationId),
                    organizationNames = f.Publications.Select(p => orgNames.GetValueOrDefault(p.OrganizationId)).Where(name => name is not null),
                    lastRun = last is null ? null : new { last.Id, last.Status, last.StatusText, last.CreatedAt, last.LiveViewUrl }
                };
            }));
        });

        app.MapPost("/admin/forms", async (FormBody body, HttpContext http, FormsDb db, IPublishEndpoint bus) =>
        {
            if (!IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (!Uri.TryCreate(body.Address?.Trim(), UriKind.Absolute, out var address) || address.Scheme is not ("http" or "https"))
                return Results.BadRequest("The address must be an http or https URL.");
            var description = body.Description?.Trim() ?? "";
            if (description.Length > MaxDescriptionLength)
                return Results.BadRequest($"The description is longer than {MaxDescriptionLength} characters.");
            var form = new FormDefinition
            {
                Id = Guid.NewGuid(),
                Address = address.ToString(),
                Description = description,
                CreatedAt = DateTimeOffset.UtcNow
            };
            db.Forms.Add(form);
            var run = NewRun(form);
            db.InterpretationRuns.Add(run);
            await bus.Publish(new InterpretationRequested(run.Id));
            await db.SaveChangesAsync();
            return Results.Json(new { form.Id, runId = run.Id });
        });

        app.MapGet("/admin/forms/{id:guid}", async (Guid id, HttpContext http, FormsDb db) =>
        {
            if (!IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var form = await db.Forms.Include(f => f.Publications).SingleOrDefaultAsync(f => f.Id == id);
            if (form is null) return Results.NotFound();
            var runs = await db.InterpretationRuns.Where(r => r.FormId == id).OrderByDescending(r => r.CreatedAt)
                .Select(r => new { r.Id, r.Status, r.StatusText, r.CreatedAt, r.FinishedAt, r.ActionCount, r.StateCount })
                .ToListAsync();
            var models = await db.ModelVersions.Where(m => m.FormId == id).OrderByDescending(m => m.Number)
                .Select(m => new { m.Id, m.Number, m.Status, m.RunId, m.CreatedAt, m.PublishedAt })
                .ToListAsync();
            return Results.Json(new
            {
                form.Id,
                form.Address,
                form.Description,
                form.CreatedAt,
                form.PublishedModelId,
                archivedAt = form.ArchivedAt,
                organizationIds = form.Publications.Select(p => p.OrganizationId),
                fillFrozen = form.FillFrozenByProcessId is null ? null : new { processId = form.FillFrozenByProcessId, mode = FreezeMode.Normalize(form.FillFrozenMode), since = form.FillFrozenAt },
                runs,
                models
            });
        });

        app.MapPut("/admin/forms/{id:guid}", async (Guid id, DescriptionBody body, HttpContext http, FormsDb db) =>
        {
            if (!IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var form = await db.Forms.SingleOrDefaultAsync(f => f.Id == id);
            if (form is null) return Results.NotFound();
            var description = body.Description?.Trim() ?? "";
            if (description.Length > MaxDescriptionLength)
                return Results.BadRequest($"The description is longer than {MaxDescriptionLength} characters.");
            form.Description = description;
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        app.MapPost("/admin/forms/{id:guid}/archive", async (Guid id, HttpContext http, FormsDb db, IPublishEndpoint bus) =>
        {
            if (!IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var form = await db.Forms.SingleOrDefaultAsync(f => f.Id == id);
            if (form is null) return Results.NotFound();
            if (form.FillFrozenByProcessId is not null)
                return Results.Conflict("The form is being reinterpreted; archive it when the process ends.");
            if (form.ArchivedAt is not null) return Results.NoContent();
            var archivedAt = DateTimeOffset.UtcNow;
            form.ArchivedAt = archivedAt;
            form.PublishedModelId = null;
            var publications = await db.FormPublications.Where(p => p.FormId == form.Id).ToListAsync();
            db.FormPublications.RemoveRange(publications);
            await bus.Publish(new FormArchived(form.Id, archivedAt));
            KafkaOutbox.Enqueue(db, KafkaTopics.Forms, form.Id.ToString(), DomainEventTypes.FormArchived, new FormArchivedFact(form.Id, archivedAt));
            await db.SaveChangesAsync();
            return Results.Accepted();
        });

        app.MapPost("/admin/forms/{id:guid}/runs", async (Guid id, HttpContext http, FormsDb db, IPublishEndpoint bus) =>
        {
            if (!IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var form = await db.Forms.SingleOrDefaultAsync(f => f.Id == id);
            if (form is null) return Results.NotFound();
            if (await db.InterpretationRuns.AnyAsync(r => r.FormId == id &&
                    (r.Status == RunStatus.Queued || r.Status == RunStatus.Running || r.Status == RunStatus.WaitingForSignIn ||
                     r.Status == RunStatus.BuildingModel || r.Status == RunStatus.Checking)))
                return Results.Conflict("A run for this form is still in progress.");
            if (form.ArchivedAt is not null)
                return Results.Conflict("This form is archived.");
            if (form.FillFrozenByProcessId is not null)
                return Results.Conflict("A reinterpretation process holds this form. Finish or reject it first.");
            var run = NewRun(form);
            db.InterpretationRuns.Add(run);
            await bus.Publish(new InterpretationRequested(run.Id));
            await db.SaveChangesAsync();
            return Results.Json(new { runId = run.Id });
        });

        app.MapGet("/admin/form-changes", async (HttpContext http, FormsDb db, IHttpClientFactory httpFactory, IConfiguration configuration) =>
        {
            if (!IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var rows = await db.FormChangeReports.OrderByDescending(item => item.CreatedAt).ToListAsync();
            var forms = await db.Forms.ToDictionaryAsync(form => form.Id, form => form.Address);
            var users = await DirectoryLookup.UsersAsync(http, httpFactory, configuration);
            var orgs = await DirectoryLookup.OrganizationsAsync(http, httpFactory, configuration);
            return Results.Json(rows.Select(item => new
            {
                item.Id,
                item.FormId,
                address = forms.GetValueOrDefault(item.FormId) ?? "",
                item.OrganizationId,
                organizationName = orgs.GetValueOrDefault(item.OrganizationId) ?? "",
                userEmail = users.GetValueOrDefault(item.UserId) ?? "",
                item.CreatedAt,
                item.Text,
                handled = item.HandledAt is not null
            }));
        });

        app.MapGet("/admin/runs/{id:guid}", async (Guid id, HttpContext http, FormsDb db) =>
        {
            if (!IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var run = await db.InterpretationRuns.SingleOrDefaultAsync(r => r.Id == id);
            if (run is null) return Results.NotFound();
            var artifacts = await db.RunArtifacts.Where(a => a.RunId == id).OrderBy(a => a.Sequence)
                .Select(a => new { a.Id, a.Sequence, a.Kind, a.Caption, a.ContentType })
                .ToListAsync();
            var modelId = await db.ModelVersions.Where(m => m.RunId == id).Select(m => (Guid?)m.Id).FirstOrDefaultAsync();
            return Results.Json(new
            {
                run.Id,
                run.FormId,
                run.Status,
                run.StatusText,
                run.LiveViewUrl,
                run.SignInConfirmed,
                run.Description,
                run.CreatedAt,
                run.FinishedAt,
                run.ActionCount,
                run.StateCount,
                report = JsonOrNull(run.ReportJson),
                modelId,
                artifacts
            });
        });

        app.MapPost("/admin/runs/{id:guid}/signed-in", async (Guid id, HttpContext http, FormsDb db) =>
        {
            if (!IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var run = await db.InterpretationRuns.SingleOrDefaultAsync(r => r.Id == id);
            if (run is null) return Results.NotFound();
            if (run.Status != RunStatus.WaitingForSignIn) return Results.Conflict("The run is not waiting for signing in.");
            run.SignInConfirmed = true;
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        app.MapGet("/admin/artifacts/{id:guid}", async (Guid id, HttpContext http, FormsDb db, FileStore store, CancellationToken cancellationToken) =>
        {
            if (!IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var artifact = await db.RunArtifacts.AsNoTracking().SingleOrDefaultAsync(a => a.Id == id, cancellationToken);
            if (artifact is null) return Results.NotFound();
            var stream = await store.OpenAsync(artifact.StorageLocation, cancellationToken);
            return stream is null ? Results.NotFound() : Results.Stream(stream, artifact.ContentType);
        });

        app.MapGet("/admin/models/{id:guid}/diff", async (Guid id, Guid against, HttpContext http, FormsDb db) =>
        {
            if (!IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var model = await db.ModelVersions.AsNoTracking().SingleOrDefaultAsync(m => m.Id == id);
            var other = await db.ModelVersions.AsNoTracking().SingleOrDefaultAsync(m => m.Id == against);
            if (model is null || other is null) return Results.NotFound();
            if (model.FormId != other.FormId) return Results.BadRequest("Both models must belong to the same form.");
            return Results.Json(ModelDiff.Compare(other.ModelJson, model.ModelJson));
        });

        app.MapGet("/admin/models/{id:guid}", async (Guid id, HttpContext http, FormsDb db) =>
        {
            if (!IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var model = await db.ModelVersions.SingleOrDefaultAsync(m => m.Id == id);
            if (model is null) return Results.NotFound();
            var lists = await db.ChoiceLists.Where(c => c.ModelId == id).ToListAsync();
            return Results.Json(new
            {
                model.Id,
                model.FormId,
                model.RunId,
                model.Number,
                model.Status,
                model.CreatedAt,
                model.PublishedAt,
                model = JsonOrNull(model.ModelJson),
                choiceLists = lists.Select(c => new
                {
                    c.Id,
                    c.ControlKey,
                    c.IsComplete,
                    dependsOn = JsonOrNull(c.DependsOnJson),
                    choices = JsonOrNull(c.ChoicesJson)
                })
            });
        });

        app.MapPut("/admin/models/{id:guid}", async (Guid id, ModelBody body, HttpContext http, FormsDb db) =>
        {
            if (!IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var model = await db.ModelVersions.SingleOrDefaultAsync(m => m.Id == id);
            if (model is null) return Results.NotFound();
            if (model.Status != ModelStatus.Draft) return Results.Conflict("Only a draft can be edited. Start a new run for changes.");
            if (body.Model.ValueKind != JsonValueKind.Object ||
                !body.Model.TryGetProperty("types", out var types) || types.ValueKind != JsonValueKind.Array)
                return Results.BadRequest("The model must be an object with a types array.");
            if (ModelProblems(types) is { } problem)
                return Results.BadRequest(problem);
            model.ModelJson = body.Model.GetRawText();
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        app.MapPost("/admin/models/{id:guid}/publish", async (Guid id, PublishBody body, HttpContext http, FormsDb db, IPublishEndpoint bus, IHttpClientFactory httpFactory, IConfiguration configuration) =>
        {
            if (!IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var model = await db.ModelVersions.SingleOrDefaultAsync(m => m.Id == id);
            if (model is null) return Results.NotFound();
            var organizationIds = (body.OrganizationIds ?? []).Distinct().ToArray();
            if (organizationIds.Length == 0) return Results.BadRequest("Choose at least one organization.");
            var known = await DirectoryLookup.OrganizationsAsync(http, httpFactory, configuration);
            if (organizationIds.Any(organizationId => !known.ContainsKey(organizationId))) return Results.BadRequest("An organization does not exist.");
            var form = await db.Forms.Include(f => f.Publications).SingleAsync(f => f.Id == model.FormId);
            if (form.ArchivedAt is not null)
                return Results.Conflict("This form is archived.");
            if (form.FillFrozenByProcessId is not null)
                return Results.Conflict("A reinterpretation process holds this form. Publish through that process.");
            Publication.Apply(db, form, model, organizationIds, DateTimeOffset.UtcNow);
            KafkaOutbox.Enqueue(db, KafkaTopics.Forms, form.Id.ToString(), DomainEventTypes.ModelPublished, new ModelPublished(form.Id, model.Id, organizationIds));
            // The rebuild requests go to the outbox and commit with the publication, so a crash after this save cannot lose them.
            foreach (var request in Rebuilds.Requests(form.Id, model.Id, organizationIds))
                await bus.Publish(request);
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        app.MapGet("/internal/publications", async (HttpContext http, FormsDb db) =>
        {
            var user = Auth.Current(http);
            var organizationIds = user.Role == "admin"
                ? await db.FormPublications.Select(p => p.OrganizationId).Distinct().ToArrayAsync()
                : user.Memberships.Select(m => m.OrganizationId).ToArray();
            return Results.Json(await Publication.CurrentAsync(db, organizationIds));
        });

        app.MapGet("/internal/models", async (string? ids, HttpContext http, FormsDb db) =>
        {
            var modelIds = (ids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(Guid.Parse).ToArray();
            var versions = await db.ModelVersions.AsNoTracking().Where(model => modelIds.Contains(model.Id)).ToListAsync();
            var lists = await db.ChoiceLists.AsNoTracking().Where(list => modelIds.Contains(list.ModelId)).ToListAsync();
            return Results.Json(versions.Select(version => new
            {
                version.Id,
                version.ModelJson,
                lists = lists.Where(list => list.ModelId == version.Id).Select(list => new { list.Id, list.IsComplete, list.ChoicesJson })
            }));
        });

        app.MapGet("/internal/published-model-ids", async (HttpContext http, FormsDb db) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var published = await db.Forms.Where(f => f.PublishedModelId != null && f.ArchivedAt == null).Select(f => f.PublishedModelId!.Value).ToListAsync();
            return Results.Json(published);
        });

        app.MapGet("/internal/form-addresses", async (HttpContext http, FormsDb db) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            return Results.Json(await db.Forms.ToDictionaryAsync(form => form.Id, form => form.Address));
        });

        app.MapPost("/internal/form-changes", async (FormChangeBody body, HttpContext http, FormsDb db) =>
        {
            var user = Auth.Current(http);
            if (user.Role != "user") return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (!Access.CanFill(user, body.OrganizationId))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            var text = body.Text?.Trim() ?? "";
            if (text.Length == 0) return Results.BadRequest("Text is required.");
            if (await db.FormChangeReports.AnyAsync(item => item.FormId == body.FormId && item.OrganizationId == body.OrganizationId && item.HandledAt == null))
                return Results.Json(new { duplicate = true });
            db.FormChangeReports.Add(new FormChangeReport
            {
                Id = Guid.NewGuid(),
                OrganizationId = body.OrganizationId,
                UserId = user.Id,
                FormId = body.FormId,
                CreatedAt = DateTimeOffset.UtcNow,
                Text = text.Length > 8000 ? text[..8000] : text
            });
            await db.SaveChangesAsync();
            return Results.Json(new { duplicate = false });
        });

        app.MapGet("/internal/attention", async (HttpContext http, FormsDb db, IHttpClientFactory httpFactory, IConfiguration configuration) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var forms = await db.Forms.AsNoTracking().ToDictionaryAsync(form => form.Id);
            var orgs = await DirectoryLookup.OrganizationsAsync(http, httpFactory, configuration);
            var users = await DirectoryLookup.UsersAsync(http, httpFactory, configuration);
            var waiting = (await db.InterpretationRuns.AsNoTracking().Where(run => run.Status == RunStatus.WaitingForSignIn).OrderByDescending(run => run.CreatedAt).ToListAsync())
                .Select(run => new
                {
                    formId = run.FormId,
                    address = forms.GetValueOrDefault(run.FormId)?.Address ?? "",
                    runId = run.Id,
                    liveViewUrl = run.LiveViewUrl,
                    statusText = run.StatusText
                });
            var runs = await db.InterpretationRuns.AsNoTracking()
                .OrderByDescending(run => run.CreatedAt)
                .Select(run => new { run.Id, run.FormId, run.Status, run.StatusText, run.CreatedAt })
                .ToListAsync();
            var failed = runs.GroupBy(run => run.FormId).Select(group => group.First())
                .Where(run => run.Status == RunStatus.Failed)
                .Select(run => new
                {
                    formId = run.FormId,
                    address = forms.GetValueOrDefault(run.FormId)?.Address ?? "",
                    runId = run.Id,
                    run.Status,
                    run.StatusText
                });
            var changes = (await db.FormChangeReports.AsNoTracking().Where(item => item.HandledAt == null).OrderByDescending(item => item.CreatedAt).ToListAsync())
                .Select(item => new
                {
                    item.Id,
                    item.FormId,
                    address = forms.GetValueOrDefault(item.FormId)?.Address ?? "",
                    organizationName = orgs.GetValueOrDefault(item.OrganizationId) ?? "",
                    userEmail = users.GetValueOrDefault(item.UserId) ?? "",
                    item.CreatedAt,
                    item.Text
                });
            var active = ReinterpretationStateMachine.ActiveStates;
            var processes = (await db.Reinterpretations.AsNoTracking().Where(p => active.Contains(p.CurrentState)).OrderByDescending(p => p.CreatedAt).ToListAsync())
                .Select(p => new
                {
                    id = p.CorrelationId,
                    p.FormId,
                    address = forms.GetValueOrDefault(p.FormId)?.Address ?? "",
                    state = p.CurrentState,
                    freezeMode = p.FreezeMode,
                    p.CreatedAt
                });
            return Results.Json(new { waiting, failed, formChanges = changes, processes });
        });
    }

    /// <summary>Names records depend on: every type and property has one, and none repeats where it would clash.</summary>
    private static string? ModelProblems(JsonElement types)
    {
        var typeNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var type in types.EnumerateArray())
        {
            var name = type.ValueKind == JsonValueKind.Object && type.TryGetProperty("name", out var typeName) && typeName.ValueKind == JsonValueKind.String ? typeName.GetString()?.Trim() ?? "" : "";
            if (name.Length == 0) return "Every type needs a name.";
            if (!typeNames.Add(name)) return $"The type name {name} is used twice.";
            if (!type.TryGetProperty("properties", out var properties) || properties.ValueKind != JsonValueKind.Array) continue;
            var propertyNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in properties.EnumerateArray())
            {
                var propertyName = property.ValueKind == JsonValueKind.Object && property.TryGetProperty("name", out var nameNode) && nameNode.ValueKind == JsonValueKind.String ? nameNode.GetString()?.Trim() ?? "" : "";
                if (propertyName.Length == 0) return $"Every property of {name} needs a name.";
                if (!propertyNames.Add(propertyName)) return $"{name} has two properties named {propertyName}.";
            }
        }
        return null;
    }

    private static InterpretationRun NewRun(FormDefinition form) => new()
    {
        Id = Guid.NewGuid(),
        FormId = form.Id,
        Description = form.Description,
        Status = RunStatus.Queued,
        StatusText = "Waiting for the worker.",
        CreatedAt = DateTimeOffset.UtcNow
    };

    private static JsonElement? JsonOrNull(string? json)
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

    private static bool IsAdmin(HttpContext http) => Auth.IsAdmin(http);
}

sealed record FormBody(string? Address, string? Description);
sealed record DescriptionBody(string? Description);
sealed record ModelBody(JsonElement Model);
sealed record PublishBody(Guid[]? OrganizationIds);
sealed record FormChangeBody(Guid OrganizationId, Guid FormId, string? Text);

static class DirectoryLookup
{
    public static async Task<Dictionary<Guid, string>> OrganizationsAsync(HttpContext http, IHttpClientFactory httpFactory, IConfiguration configuration)
    {
        using var document = await Peer.GetAsync(http, httpFactory, Peer.Url(configuration, "IDENTITY_URL", "http://identity:5101"), "/organizations");
        return document.RootElement.EnumerateArray().ToDictionary(row => row.GetProperty("id").GetGuid(), row => row.GetProperty("name").GetString() ?? "");
    }

    public static async Task<Dictionary<Guid, string>> UsersAsync(HttpContext http, IHttpClientFactory httpFactory, IConfiguration configuration)
    {
        using var document = await Peer.GetAsync(http, httpFactory, Peer.Url(configuration, "IDENTITY_URL", "http://identity:5101"), "/users");
        return document.RootElement.EnumerateArray().ToDictionary(row => row.GetProperty("id").GetGuid(), row => row.GetProperty("email").GetString() ?? "");
    }
}
