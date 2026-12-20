using Eisenberg.Data;
using Microsoft.EntityFrameworkCore;

/// <summary>
/// Applies the EF Core migrations (data/Migrations), then adds the rows the application needs before
/// anyone signs in: the global reading switch, and the admins named in ADMIN_EMAILS, so someone can
/// sign in and add the rest. The worker applies the same migrations; EF Core's migration lock lets
/// whichever service starts first do it.
/// </summary>
public static class Seed
{
    public static async Task EnsureAsync(IServiceProvider services, IConfiguration configuration)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<EisenbergDb>();
        var logger = scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Eisenberg.Seed");
        await db.Database.MigrateAsync();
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
        await db.SaveChangesAsync();
    }
}
