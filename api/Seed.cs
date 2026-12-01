using Eisenberg.Data;
using Microsoft.EntityFrameworkCore;

/// <summary>
/// Creates the schema and the rows the application needs before anyone signs in: the global reading
/// switch; the admins named in ADMIN_EMAILS, so a deployment with Entra has someone who can add the
/// rest; and, while development login is on, two organizations with the seeded admin and user.
/// </summary>
static class Seed
{
    public const string AdminEmail = "admin@eisenberg.local";
    public const string UserEmail = "user@eisenberg.local";

    public static async Task EnsureAsync(IServiceProvider services, IConfiguration configuration)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<EisenbergDb>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Eisenberg.Seed");
        await Schema.EnsureAsync(db);
        if (!await db.GlobalContentUnderstanding.AnyAsync())
            db.GlobalContentUnderstanding.Add(new GlobalContentUnderstanding { Id = 1, Enabled = false });

        foreach (var email in (configuration["ADMIN_EMAILS"] ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries).Select(Auth.NormalizeEmail).Distinct())
        {
            var existing = await db.Users.SingleOrDefaultAsync(u => u.Email.ToLower() == email);
            if (existing is null)
            {
                db.Users.Add(new AppUser { Id = Guid.NewGuid(), Email = email, Role = "admin" });
                logger.LogInformation("Added the admin {Email} from ADMIN_EMAILS", email);
            }
            else if (existing.Role != "admin")
            {
                logger.LogWarning("{Email} is in ADMIN_EMAILS but is a user account. Its role was not changed.", email);
            }
        }

        if (Auth.DevelopmentEnabled(configuration))
        {
            var organizations = await db.Organizations.OrderBy(o => o.Name).ToListAsync();
            if (organizations.Count == 0)
            {
                organizations = [new Organization { Id = Guid.NewGuid(), Name = "North" }, new Organization { Id = Guid.NewGuid(), Name = "South" }];
                db.Organizations.AddRange(organizations);
            }
            if (!await db.Users.AnyAsync(u => u.Email == AdminEmail))
            {
                var admin = new AppUser { Id = Guid.NewGuid(), Email = AdminEmail, Role = "admin" };
                admin.Memberships.Add(new Membership { UserId = admin.Id, OrganizationId = organizations[0].Id });
                db.Users.Add(admin);
            }
            if (!await db.Users.AnyAsync(u => u.Email == UserEmail))
            {
                var user = new AppUser { Id = Guid.NewGuid(), Email = UserEmail, Role = "user" };
                foreach (var organization in organizations.Take(2))
                    user.Memberships.Add(new Membership { UserId = user.Id, OrganizationId = organization.Id });
                db.Users.Add(user);
            }
        }
        await db.SaveChangesAsync();
    }
}
