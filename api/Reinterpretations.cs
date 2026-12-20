using System.Text.Json;
using Eisenberg.Contracts;
using Eisenberg.Data;
using Eisenberg.Data.Messaging;
using MassTransit;
using Microsoft.EntityFrameworkCore;

/// <summary>
/// The admin's side of the reinterpretation process. Each endpoint checks the state the process is in
/// and publishes one event through the outbox; the state machine in the worker decides what happens.
/// </summary>
static class ReinterpretationEndpoints
{
    public static void MapReinterpretations(this WebApplication app)
    {
        // Start from a form-change report: freeze fill, queue the run, and start the process in one save.
        app.MapPost("/admin/form-changes/{id:guid}/run", async (Guid id, StartBody? body, HttpContext http, EisenbergDb db, IPublishEndpoint bus) =>
        {
            if (!IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var report = await db.FormChangeReports.SingleOrDefaultAsync(item => item.Id == id);
            if (report is null) return Results.NotFound();
            var form = await db.Forms.SingleOrDefaultAsync(item => item.Id == report.FormId);
            if (form is null) return Results.NotFound();
            if (form.FillFrozenByProcessId is not null)
                return Results.Conflict("A reinterpretation process already holds this form.");
            if (await db.InterpretationRuns.AnyAsync(r => r.FormId == form.Id &&
                    (r.Status == RunStatus.Queued || r.Status == RunStatus.Running || r.Status == RunStatus.WaitingForSignIn ||
                     r.Status == RunStatus.BuildingModel || r.Status == RunStatus.Checking)))
                return Results.Conflict("A run for this form is still in progress.");

            var now = DateTimeOffset.UtcNow;
            var processId = NewId.NextGuid();
            var mode = FreezeMode.Normalize(body?.FreezeMode);
            var run = new InterpretationRun
            {
                Id = Guid.NewGuid(),
                FormId = form.Id,
                Description = form.Description,
                Status = RunStatus.Queued,
                StatusText = "Waiting for the worker.",
                CreatedAt = now
            };
            db.InterpretationRuns.Add(run);
            form.FillFrozenByProcessId = processId;
            form.FillFrozenAt = now;
            form.FillFrozenMode = mode;
            await bus.Publish(new ReinterpretationStarted(processId, form.Id, report.Id, run.Id, form.PublishedModelId, mode));
            await bus.Publish(new InterpretationRequested(run.Id));
            await db.SaveChangesAsync();
            return Results.Json(new { runId = run.Id, formId = form.Id, processId });
        });

        app.MapGet("/admin/reinterpretations", async (Guid? formId, HttpContext http, EisenbergDb db) =>
        {
            if (!IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var query = db.Reinterpretations.AsNoTracking();
            if (formId is Guid id) query = query.Where(p => p.FormId == id);
            var rows = await query.OrderByDescending(p => p.CreatedAt).Take(50).ToListAsync();
            return Results.Json(rows.Select(Summary));
        });

        app.MapGet("/admin/reinterpretations/{id:guid}", async (Guid id, HttpContext http, EisenbergDb db) =>
        {
            if (!IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var process = await db.Reinterpretations.AsNoTracking().SingleOrDefaultAsync(p => p.CorrelationId == id);
            if (process is null) return Results.NotFound();
            var migrations = await db.RecordMigrations.AsNoTracking().Where(m => m.ProcessId == id).ToListAsync();
            var names = await db.Organizations.ToDictionaryAsync(o => o.Id, o => o.Name);
            return Results.Json(new
            {
                process = Summary(process),
                migrations = migrations.OrderBy(m => names.GetValueOrDefault(m.OrganizationId)).Select(m => new
                {
                    m.Id,
                    m.OrganizationId,
                    organizationName = names.GetValueOrDefault(m.OrganizationId) ?? "",
                    m.Status,
                    m.KeptCount,
                    m.DroppedCount,
                    problems = JsonDocument.Parse(m.ProblemsJson).RootElement.Clone(),
                    m.AppliedAt
                })
            });
        });

        app.MapPost("/admin/reinterpretations/{id:guid}/accept-draft", async (Guid id, HttpContext http, EisenbergDb db, IPublishEndpoint bus) =>
        {
            if (!IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var process = await db.Reinterpretations.AsNoTracking().SingleOrDefaultAsync(p => p.CorrelationId == id);
            if (process is null) return Results.NotFound();
            if (process.CurrentState != nameof(ReinterpretationStateMachine.AwaitingReview))
                return Results.Conflict("The process is not waiting for a draft review.");
            await bus.Publish(new DraftAccepted(id));
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        app.MapPost("/admin/reinterpretations/{id:guid}/accept-migration", async (Guid id, AcceptMigrationBody? body, HttpContext http, EisenbergDb db, IPublishEndpoint bus) =>
        {
            if (!IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var process = await db.Reinterpretations.AsNoTracking().SingleOrDefaultAsync(p => p.CorrelationId == id);
            if (process is null) return Results.NotFound();
            if (process.CurrentState != nameof(ReinterpretationStateMachine.AwaitingMigrationReview))
                return Results.Conflict("The process is not waiting for a migration review.");
            var skip = (body?.SkipOrganizationIds ?? []).Distinct().ToArray();
            await bus.Publish(new MigrationAccepted(id, skip));
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        app.MapPost("/admin/reinterpretations/{id:guid}/reject", async (Guid id, RejectBody? body, HttpContext http, EisenbergDb db, IPublishEndpoint bus) =>
        {
            if (!IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var process = await db.Reinterpretations.AsNoTracking().SingleOrDefaultAsync(p => p.CorrelationId == id);
            if (process is null) return Results.NotFound();
            if (process.CurrentState == nameof(ReinterpretationStateMachine.Publishing))
                return Results.Conflict("The new model is being published and can no longer be rejected.");
            if (!ReinterpretationStateMachine.ActiveStates.Contains(process.CurrentState))
                return Results.Conflict("The process has already ended.");
            var reason = string.IsNullOrWhiteSpace(body?.Reason) ? "the admin stopped the process" : body!.Reason!.Trim();
            await bus.Publish(new ReinterpretationRejected(id, reason));
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        app.MapGet("/admin/notices", async (HttpContext http, EisenbergDb db) =>
        {
            if (!IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var notices = await db.AdminNotices.AsNoTracking().Where(n => n.ReadAt == null).OrderByDescending(n => n.CreatedAt).Take(50).ToListAsync();
            return Results.Json(notices.Select(n => new { n.Id, n.Kind, n.Text, n.FormId, n.RunId, n.ProcessId, n.CreatedAt }));
        });

        app.MapPost("/admin/notices/{id:guid}/read", async (Guid id, HttpContext http, EisenbergDb db) =>
        {
            if (!IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var notice = await db.AdminNotices.SingleOrDefaultAsync(n => n.Id == id);
            if (notice is null) return Results.NotFound();
            notice.ReadAt ??= DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        app.MapGet("/admin/rebuilds", async (Guid? formId, HttpContext http, EisenbergDb db) =>
        {
            if (!IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var query = db.RecordRebuilds.AsNoTracking();
            if (formId is Guid id) query = query.Where(r => r.FormId == id);
            var rows = await query.OrderByDescending(r => r.UpdatedAt).Take(100).ToListAsync();
            var names = await db.Organizations.ToDictionaryAsync(o => o.Id, o => o.Name);
            return Results.Json(rows.Select(r => new { r.RequestId, r.OrganizationId, organizationName = names.GetValueOrDefault(r.OrganizationId) ?? "", r.FormId, r.ModelId, r.Status, r.Attempts, r.Error, r.UpdatedAt }));
        });

        app.MapPost("/admin/rebuilds/{requestId:guid}/retry", async (Guid requestId, HttpContext http, EisenbergDb db, MassTransit.IPublishEndpoint bus) =>
        {
            if (!IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var row = await db.RecordRebuilds.SingleOrDefaultAsync(item => item.RequestId == requestId);
            if (row is null) return Results.NotFound();
            if (row.Status != RebuildStatus.Failed) return Results.Conflict("Only a failed rebuild can be tried again.");
            var next = new OrganizationRecordsRebuildRequested(Guid.NewGuid(), row.OrganizationId, row.FormId, row.ModelId);
            await bus.Publish(next);
            await db.SaveChangesAsync();
            return Results.Json(new { next.RequestId });
        });

        // The records page and the extension poll this to know when to refresh.
        app.MapGet("/records-changes", async (long? after, HttpContext http, EisenbergDb db) =>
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

        // The records page listens here instead of asking every few seconds. The website proxy streams this response.
        app.MapGet("/records-changes/stream", async (HttpContext http, EisenbergDb db, CancellationToken cancellationToken) =>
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

    private static object Summary(ReinterpretationState p) => new
    {
        id = p.CorrelationId,
        p.FormId,
        p.ReportId,
        p.RunId,
        state = p.CurrentState,
        active = ReinterpretationStateMachine.ActiveStates.Contains(p.CurrentState),
        p.PreviousModelId,
        p.DraftModelId,
        freezeMode = p.FreezeMode,
        p.FailureReason,
        p.CreatedAt,
        p.UpdatedAt
    };

    private static bool IsAdmin(HttpContext http) => Auth.IsAdmin(http);
}

sealed record StartBody(string? FreezeMode);
sealed record AcceptMigrationBody(Guid[]? SkipOrganizationIds);
sealed record RejectBody(string? Reason);
