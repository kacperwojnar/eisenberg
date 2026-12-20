using Eisenberg.Data;
using Eisenberg.Data.Messaging;
using Microsoft.EntityFrameworkCore;

/// <summary>The admin overview of waiting work, and the audit log of record rebuilds.</summary>
static class ActivityEndpoints
{
    public static void MapActivity(this WebApplication app)
    {
        app.MapGet("/admin/attention", async (HttpContext http, EisenbergDb db) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var forms = await db.Forms.AsNoTracking().ToDictionaryAsync(form => form.Id);
            var orgs = await db.Organizations.ToDictionaryAsync(org => org.Id, org => org.Name);
            var users = await db.Users.ToDictionaryAsync(user => user.Id, user => user.Email);
            var waiting = (await db.InterpretationRuns.AsNoTracking().Where(run => run.Status == RunStatus.WaitingForSignIn).OrderByDescending(run => run.CreatedAt).ToListAsync())
                .Select(run => new
                {
                    formId = run.FormId,
                    address = forms.GetValueOrDefault(run.FormId)?.Address ?? "",
                    runId = run.Id,
                    liveViewUrl = run.LiveViewUrl,
                    statusText = run.StatusText
                });
            // The latest run of each form, when it failed or could not start.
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
            var settings = (await db.SettingsMismatches.AsNoTracking().Where(item => item.HandledAt == null).OrderByDescending(item => item.CreatedAt).ToListAsync()).Select(item => new
            {
                item.Id,
                item.OrganizationId,
                organizationName = orgs.GetValueOrDefault(item.OrganizationId) ?? "",
                userEmail = users.GetValueOrDefault(item.UserId) ?? "",
                item.CreatedAt,
                item.Text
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
            var notices = await db.AdminNotices.AsNoTracking().Where(n => n.ReadAt == null).OrderByDescending(n => n.CreatedAt).Take(20)
                .Select(n => new { n.Id, n.Kind, n.Text, n.FormId, n.CreatedAt }).ToListAsync();
            var failedFiles = await db.Files.AsNoTracking().Where(f => f.Status == "failed").CountAsync();
            return Results.Json(new { waiting, failed, settings, formChanges = changes, processes, notices, failedFiles });
        });

        // Records of a model that is no longer published are kept until an admin removes them.
        app.MapPost("/admin/records/retire", async (HttpContext http, EisenbergDb db) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var published = await db.Forms.Where(f => f.PublishedModelId != null && f.ArchivedAt == null).Select(f => f.PublishedModelId!.Value).ToListAsync();
            var old = await db.Instances.Where(instance => !published.Contains(instance.ModelId)).ToListAsync();
            db.Instances.RemoveRange(old);
            await db.SaveChangesAsync();
            return Results.Json(new { removed = old.Count });
        });

        app.MapGet("/admin/records", async (Guid? organizationId, HttpContext http, EisenbergDb db) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var query = db.Instances.AsNoTracking().AsQueryable();
            if (organizationId is Guid id) query = query.Where(instance => instance.OrganizationId == id);
            var rows = await query.OrderByDescending(instance => instance.UpdatedAt).Take(300).ToListAsync();
            var names = await db.Organizations.ToDictionaryAsync(o => o.Id, o => o.Name);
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

        app.MapGet("/admin/audit.csv", async (HttpContext http, EisenbergDb db) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var rows = await db.AuditEntries.AsNoTracking().OrderByDescending(entry => entry.At).Take(2000).ToListAsync();
            var csv = new System.Text.StringBuilder("at,kind,text\n");
            foreach (var row in rows)
                csv.Append(row.At.UtcDateTime.ToString("O")).Append(',').Append(Csv(row.Kind)).Append(',').Append(Csv(row.Text)).Append('\n');
            return Results.Text(csv.ToString(), "text/csv");
        });

        app.MapGet("/admin/usage", async (HttpContext http, EisenbergDb db) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var since = DateTimeOffset.UtcNow.AddDays(-30);
            var rows = await db.UsageEvents.AsNoTracking().Where(e => e.At >= since).ToListAsync();
            var names = await db.Organizations.ToDictionaryAsync(o => o.Id, o => o.Name);
            var grouped = rows
                .GroupBy(e => new { e.OrganizationId, e.Kind })
                .Select(group => new
                {
                    group.Key.OrganizationId,
                    organizationName = group.Key.OrganizationId is Guid id ? names.GetValueOrDefault(id) ?? "" : "",
                    group.Key.Kind,
                    units = group.Sum(e => e.Units)
                })
                .OrderBy(row => row.organizationName).ThenBy(row => row.Kind)
                .ToList();
            return Results.Json(grouped);
        });

        app.MapGet("/admin/audit", async (int? take, HttpContext http, EisenbergDb db) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var count = Math.Clamp(take ?? 200, 1, 1000);
            var orgs = await db.Organizations.ToDictionaryAsync(org => org.Id, org => org.Name);
            var forms = await db.Forms.ToDictionaryAsync(form => form.Id, form => form.Address);
            var rows = await db.AuditEntries.AsNoTracking().OrderByDescending(entry => entry.At).Take(count).ToListAsync();
            return Results.Json(rows.Select(entry => new
            {
                entry.Id,
                entry.At,
                entry.Kind,
                entry.Text,
                entry.OrganizationId,
                organizationName = entry.OrganizationId is Guid org ? orgs.GetValueOrDefault(org) ?? "" : "",
                entry.FormId,
                address = entry.FormId is Guid form ? forms.GetValueOrDefault(form) ?? "" : ""
            }));
        });
    }

    private static string Csv(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
}
