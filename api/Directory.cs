using Eisenberg.Contracts;
using Eisenberg.Data;
using MassTransit;
using Microsoft.EntityFrameworkCore;

/// <summary>Organizations, users, memberships, settings text and settings reports, and the reading switches.</summary>
static class DirectoryEndpoints
{
    public static void MapDirectory(this WebApplication app)
    {
        // An admin sees every organization. A user sees only the organizations they belong to.
        app.MapGet("/organizations", async (HttpContext http, EisenbergDb db) =>
        {
            var query = db.Organizations.AsNoTracking();
            if (!Auth.IsAdmin(http))
            {
                var mine = Auth.Current(http).Memberships.Select(m => m.OrganizationId).ToArray();
                query = query.Where(o => mine.Contains(o.Id));
            }
            return Results.Json(await query.OrderBy(o => o.Name).Select(o => new { o.Id, o.Name, o.SettingsText, o.RequiredPropertiesJson }).ToListAsync());
        });

        app.MapPost("/organizations", async (NameBody body, HttpContext http, EisenbergDb db) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var name = body.Name?.Trim() ?? "";
            if (name.Length == 0) return Results.BadRequest("The name is required.");
            if (name.Length > 200) return Results.BadRequest("The name is longer than 200 characters.");
            if (await db.Organizations.AnyAsync(o => o.Name.ToLower() == name.ToLower()))
                return Results.Conflict("An organization with that name already exists.");
            var organization = new Organization { Id = Guid.NewGuid(), Name = name };
            db.Organizations.Add(organization);
            await db.SaveChangesAsync();
            return Results.Json(new { organization.Id, organization.Name });
        });

        app.MapPut("/organizations/{id:guid}", async (Guid id, NameBody body, HttpContext http, EisenbergDb db) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var organization = await db.Organizations.SingleOrDefaultAsync(o => o.Id == id);
            if (organization is null) return Results.NotFound();
            var name = body.Name?.Trim() ?? "";
            if (name.Length == 0) return Results.BadRequest("The name is required.");
            if (name.Length > 200) return Results.BadRequest("The name is longer than 200 characters.");
            if (await db.Organizations.AnyAsync(o => o.Id != id && o.Name.ToLower() == name.ToLower()))
                return Results.Conflict("An organization with that name already exists.");
            organization.Name = name;
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        app.MapPut("/organizations/{id:guid}/settings", async (Guid id, TextBody body, HttpContext http, EisenbergDb db) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var organization = await db.Organizations.SingleOrDefaultAsync(o => o.Id == id);
            if (organization is null) return Results.NotFound();
            organization.SettingsText = body.Text?.Trim() ?? "";
            var openReports = await db.SettingsMismatches.Where(item => item.OrganizationId == id && item.HandledAt == null).ToListAsync();
            var handledAt = DateTimeOffset.UtcNow;
            foreach (var report in openReports)
                report.HandledAt = handledAt;
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        app.MapPut("/organizations/{id:guid}/required-properties", async (Guid id, RequiredPropertiesBody body, HttpContext http, EisenbergDb db) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var organization = await db.Organizations.SingleOrDefaultAsync(o => o.Id == id);
            if (organization is null) return Results.NotFound();
            var names = (body.Properties ?? []).Select(name => name.Trim()).Where(name => name.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Take(40).ToArray();
            organization.RequiredPropertiesJson = System.Text.Json.JsonSerializer.Serialize(names);
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        app.MapGet("/users", async (HttpContext http, EisenbergDb db) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var users = await db.Users.AsNoTracking().Include(u => u.Memberships).OrderBy(u => u.Email).ToListAsync();
            return Results.Json(users.Select(u => new
            {
                u.Id,
                u.Email,
                u.Role,
                u.Disabled,
                u.ContentUnderstandingEnabled,
                organizationIds = u.Memberships.Select(m => m.OrganizationId),
                memberships = u.Memberships.Select(m => new { m.OrganizationId, m.CanUpload, m.CanEdit, m.CanFill })
            }));
        });

        app.MapPost("/users", async (CreateUserBody body, HttpContext http, EisenbergDb db) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var email = Auth.NormalizeEmail(body.Email);
            if (email.Length == 0 || email.Length > 320 || !email.Contains('@') || email.StartsWith('@') || email.EndsWith('@'))
                return Results.BadRequest("Enter a valid email address.");
            if (body.Role is not ("admin" or "user")) return Results.BadRequest("Role must be admin or user.");
            var organizationIds = (body.OrganizationIds ?? []).Distinct().ToArray();
            if (organizationIds.Length == 0) return Results.BadRequest("At least one organization is required.");
            if (await db.Organizations.CountAsync(o => organizationIds.Contains(o.Id)) != organizationIds.Length)
                return Results.BadRequest("An organization does not exist.");
            if (await db.Users.AnyAsync(u => u.Email.ToLower() == email))
                return Results.Conflict("A user with that email already exists.");
            var user = new AppUser
            {
                Id = Guid.NewGuid(),
                Email = email,
                Role = body.Role
            };
            foreach (var organizationId in organizationIds)
                user.Memberships.Add(new Membership { UserId = user.Id, OrganizationId = organizationId });
            db.Users.Add(user);
            await db.SaveChangesAsync();
            return Results.Json(new { user.Id, user.Email, user.Role });
        });

        app.MapPost("/users/{id:guid}/organizations", async (Guid id, OrganizationIdBody body, HttpContext http, EisenbergDb db) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (!await db.Users.AnyAsync(u => u.Id == id)) return Results.NotFound("The user does not exist.");
            if (!await db.Organizations.AnyAsync(o => o.Id == body.OrganizationId)) return Results.NotFound("The organization does not exist.");
            if (await db.Memberships.AnyAsync(m => m.UserId == id && m.OrganizationId == body.OrganizationId))
                return Results.NoContent();
            db.Memberships.Add(new Membership { UserId = id, OrganizationId = body.OrganizationId });
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        app.MapDelete("/users/{id:guid}/organizations/{organizationId:guid}", async (Guid id, Guid organizationId, HttpContext http, EisenbergDb db) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var membership = await db.Memberships.SingleOrDefaultAsync(m => m.UserId == id && m.OrganizationId == organizationId);
            if (membership is null) return Results.NotFound();
            db.Memberships.Remove(membership);
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        app.MapPut("/users/{id:guid}/organizations/{organizationId:guid}", async (Guid id, Guid organizationId, AccessBody body, HttpContext http, EisenbergDb db) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var membership = await db.Memberships.SingleOrDefaultAsync(m => m.UserId == id && m.OrganizationId == organizationId);
            if (membership is null) return Results.NotFound();
            membership.CanUpload = body.CanUpload;
            membership.CanEdit = body.CanEdit;
            membership.CanFill = body.CanFill;
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        app.MapPut("/users/{id:guid}/disabled", async (Guid id, DisabledBody body, HttpContext http, EisenbergDb db) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var user = await db.Users.SingleOrDefaultAsync(u => u.Id == id);
            if (user is null) return Results.NotFound();
            if (body.Disabled && user.Id == Auth.Current(http).Id)
                return Results.BadRequest("You cannot disable your own account.");
            if (body.Disabled && user.Role == "admin" && await db.Users.CountAsync(u => u.Role == "admin" && !u.Disabled) <= 1)
                return Results.Conflict("The last enabled admin cannot be disabled.");
            user.Disabled = body.Disabled;
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        app.MapGet("/admin/mismatches", async (HttpContext http, EisenbergDb db) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var rows = await db.SettingsMismatches.AsNoTracking().OrderByDescending(m => m.CreatedAt).Take(500).ToListAsync();
            var orgs = await db.Organizations.ToDictionaryAsync(o => o.Id, o => o.Name);
            var users = await db.Users.ToDictionaryAsync(u => u.Id, u => u.Email);
            return Results.Json(rows.Select(m => new
            {
                m.Id,
                m.OrganizationId,
                organizationName = orgs.GetValueOrDefault(m.OrganizationId) ?? "",
                userEmail = users.GetValueOrDefault(m.UserId) ?? "",
                m.CreatedAt,
                m.Text,
                handled = m.HandledAt != null
            }));
        });

        app.MapPost("/settings-mismatches", async (MismatchBody body, HttpContext http, EisenbergDb db) =>
        {
            var user = Auth.Current(http);
            if (user.Role != "user") return Results.StatusCode(StatusCodes.Status403Forbidden);
            if (!user.Memberships.Any(m => m.OrganizationId == body.OrganizationId))
                return Results.StatusCode(StatusCodes.Status403Forbidden);
            var text = body.Text?.Trim() ?? "";
            if (text.Length == 0) return Results.BadRequest("Say what does not match.");
            if (text.Length > 8000) return Results.BadRequest("The report is longer than 8000 characters.");
            db.SettingsMismatches.Add(new SettingsMismatch
            {
                Id = Guid.NewGuid(),
                OrganizationId = body.OrganizationId,
                UserId = user.Id,
                CreatedAt = DateTimeOffset.UtcNow,
                Text = text
            });
            await db.SaveChangesAsync();
            return Results.NoContent();
        });

        app.MapGet("/content-understanding", async (HttpContext http, EisenbergDb db) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var global = await db.GlobalContentUnderstanding.SingleAsync();
            return Results.Json(new { global.Enabled });
        });

        // Changing a switch reads again every file it may now allow. A file that already has a reading keeps it.
        app.MapPut("/content-understanding", async (EnabledBody body, HttpContext http, EisenbergDb db, IPublishEndpoint bus) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var global = await db.GlobalContentUnderstanding.SingleAsync();
            var changed = global.Enabled != body.Enabled;
            global.Enabled = body.Enabled;
            var queued = changed && body.Enabled ? await QueueUnreadAsync(db, bus, db.Files) : 0;
            await db.SaveChangesAsync();
            return Results.Json(new { queued });
        });

        app.MapPut("/users/{id:guid}/content-understanding", async (Guid id, OptionalEnabledBody body, HttpContext http, EisenbergDb db, IPublishEndpoint bus) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var user = await db.Users.SingleOrDefaultAsync(u => u.Id == id);
            if (user is null) return Results.NotFound();
            user.ContentUnderstandingEnabled = body.Enabled;
            var queued = body.Enabled != false ? await QueueUnreadAsync(db, bus, db.Files.Where(f => f.UploadedByUserId == id)) : 0;
            await db.SaveChangesAsync();
            return Results.Json(new { queued });
        });

        app.MapGet("/admin/files", async (HttpContext http, EisenbergDb db) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var orgs = await db.Organizations.ToDictionaryAsync(o => o.Id, o => o.Name);
            var users = await db.Users.ToDictionaryAsync(u => u.Id, u => u.Email);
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

        app.MapPut("/files/{id:guid}/content-understanding", async (Guid id, OptionalEnabledBody body, HttpContext http, EisenbergDb db, IPublishEndpoint bus) =>
        {
            if (!Auth.IsAdmin(http)) return Results.StatusCode(StatusCodes.Status403Forbidden);
            var file = await db.Files.SingleOrDefaultAsync(f => f.Id == id);
            if (file is null) return Results.NotFound();
            file.ContentUnderstandingEnabled = body.Enabled;
            var queued = body.Enabled != false ? await QueueUnreadAsync(db, bus, db.Files.Where(f => f.Id == id)) : 0;
            await db.SaveChangesAsync();
            return Results.Json(new { queued });
        });

        // Drops the stored reading and reads the file again, for example after every retry of a read failed.
        app.MapPost("/admin/files/{id:guid}/read", async (Guid id, HttpContext http, EisenbergDb db, IPublishEndpoint bus) =>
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
    }

    private static async Task<int> QueueUnreadAsync(EisenbergDb db, IPublishEndpoint bus, IQueryable<StoredFile> files)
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

sealed record NameBody(string? Name);
sealed record CreateUserBody(string? Email, string? Role, Guid[]? OrganizationIds);
sealed record OrganizationIdBody(Guid OrganizationId);
sealed record TextBody(string? Text);
sealed record EnabledBody(bool Enabled);
sealed record OptionalEnabledBody(bool? Enabled);
sealed record DisabledBody(bool Disabled);
sealed record AccessBody(bool CanUpload, bool CanEdit, bool CanFill);
sealed record MismatchBody(Guid OrganizationId, string? Text);
sealed record RequiredPropertiesBody(string[]? Properties);
