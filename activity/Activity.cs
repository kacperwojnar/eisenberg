using Eisenberg.Data;
using Microsoft.EntityFrameworkCore;

/// <summary>The admin overview of waiting work, and the audit log of record rebuilds.</summary>
static class ActivityEndpoints
{
    public static void MapActivity(this WebApplication app)
    {
        app.MapGet("/admin/attention", async (HttpContext http, ActivityDb db, IHttpClientFactory httpFactory, IConfiguration configuration) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            using var forms = await Peer.GetAsync(http, httpFactory, Peer.Url(configuration, "FORMS_URL", "http://forms:5105"), "/internal/attention");
            using var mismatches = await Peer.GetAsync(http, httpFactory, Peer.Url(configuration, "IDENTITY_URL", "http://identity:5101"), "/admin/mismatches");
            using var files = await Peer.GetAsync(http, httpFactory, Peer.Url(configuration, "DOCUMENTS_URL", "http://documents:5102"), "/internal/failed-files");
            var settings = mismatches.RootElement.EnumerateArray().Where(item => !item.GetProperty("handled").GetBoolean()).Select(item => new
            {
                id = item.GetProperty("id").GetGuid(),
                organizationId = item.GetProperty("organizationId").GetGuid(),
                organizationName = item.GetProperty("organizationName").GetString(),
                userEmail = item.GetProperty("userEmail").GetString(),
                createdAt = item.GetProperty("createdAt").GetDateTimeOffset(),
                text = item.GetProperty("text").GetString()
            });
            var notices = await db.AdminNotices.AsNoTracking().Where(n => n.ReadAt == null).OrderByDescending(n => n.CreatedAt).Take(20)
                .Select(n => new { n.Id, n.Kind, n.Text, n.FormId, n.CreatedAt }).ToListAsync();
            return Results.Json(new
            {
                waiting = forms.RootElement.GetProperty("waiting"),
                failed = forms.RootElement.GetProperty("failed"),
                settings,
                formChanges = forms.RootElement.GetProperty("formChanges"),
                processes = forms.RootElement.GetProperty("processes"),
                notices,
                failedFiles = files.RootElement.GetProperty("failedFiles").GetInt32()
            });
        });

        app.MapGet("/admin/notices", async (HttpContext http, ActivityDb db) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var notices = await db.AdminNotices.AsNoTracking().Where(n => n.ReadAt == null).OrderByDescending(n => n.CreatedAt).Take(50).ToListAsync();
            return Results.Json(notices.Select(n => new { n.Id, n.Kind, n.Text, n.FormId, n.RunId, n.ProcessId, n.CreatedAt }));
        });

        app.MapPost("/admin/notices/{id:guid}/read", async (Guid id, HttpContext http, ActivityDb db) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var notice = await db.AdminNotices.SingleOrDefaultAsync(n => n.Id == id);
            if (notice is null) return Results.NotFound();
            notice.ReadAt ??= DateTimeOffset.UtcNow;
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        app.MapGet("/admin/audit.csv", async (HttpContext http, ActivityDb db) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var rows = await db.AuditEntries.AsNoTracking().OrderByDescending(entry => entry.At).Take(2000).ToListAsync();
            var csv = new System.Text.StringBuilder("at,kind,text\n");
            foreach (var row in rows)
                csv.Append(row.At.UtcDateTime.ToString("O")).Append(',').Append(Csv(row.Kind)).Append(',').Append(Csv(row.Text)).Append('\n');
            return Results.Text(csv.ToString(), "text/csv");
        });

        app.MapGet("/admin/usage", async (HttpContext http, ActivityDb db, IHttpClientFactory httpFactory, IConfiguration configuration) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var since = DateTimeOffset.UtcNow.AddDays(-30);
            var rows = await db.UsageEvents.AsNoTracking().Where(e => e.At >= since).ToListAsync();
            using var orgs = await Peer.GetAsync(http, httpFactory, Peer.Url(configuration, "IDENTITY_URL", "http://identity:5101"), "/organizations");
            var names = orgs.RootElement.EnumerateArray().ToDictionary(row => row.GetProperty("id").GetGuid(), row => row.GetProperty("name").GetString() ?? "");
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

        app.MapGet("/admin/audit", async (int? take, HttpContext http, ActivityDb db, IHttpClientFactory httpFactory, IConfiguration configuration) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var count = Math.Clamp(take ?? 200, 1, 1000);
            using var orgs = await Peer.GetAsync(http, httpFactory, Peer.Url(configuration, "IDENTITY_URL", "http://identity:5101"), "/organizations");
            using var forms = await Peer.GetAsync(http, httpFactory, Peer.Url(configuration, "FORMS_URL", "http://forms:5105"), "/internal/form-addresses");
            var names = orgs.RootElement.EnumerateArray().ToDictionary(row => row.GetProperty("id").GetGuid(), row => row.GetProperty("name").GetString() ?? "");
            var addresses = forms.RootElement.EnumerateObject().ToDictionary(row => Guid.Parse(row.Name), row => row.Value.GetString() ?? "");
            var rows = await db.AuditEntries.AsNoTracking().OrderByDescending(entry => entry.At).Take(count).ToListAsync();
            return Results.Json(rows.Select(entry => new
            {
                entry.Id,
                entry.At,
                entry.Kind,
                entry.Text,
                entry.OrganizationId,
                organizationName = entry.OrganizationId is Guid org ? names.GetValueOrDefault(org) ?? "" : "",
                entry.FormId,
                address = entry.FormId is Guid form ? addresses.GetValueOrDefault(form) ?? "" : ""
            }));
        });

        app.MapPost("/internal/usage", async (UsageBody body, HttpContext http, ActivityDb db) =>
        {
            var user = Auth.Current(http);
            Usage.Record(db, body.Kind ?? "", body.OrganizationId, user.Id);
            await db.SaveChangesAsync();
            return Results.NoContent();
        });
    }

    private static string Csv(string value) => "\"" + value.Replace("\"", "\"\"") + "\"";
}

sealed record UsageBody(string? Kind, Guid? OrganizationId);
