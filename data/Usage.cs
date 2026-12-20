using Microsoft.EntityFrameworkCore;

namespace Eisenberg.Data;

public static class Usage
{
    public static void Record(DbContext db, string kind, Guid? organizationId, Guid? userId, int units = 1)
    {
        db.Set<UsageEvent>().Add(new UsageEvent
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            UserId = userId,
            Kind = kind,
            Units = units,
            At = DateTimeOffset.UtcNow
        });
    }
}
