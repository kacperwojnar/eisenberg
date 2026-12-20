using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;

namespace Eisenberg.Data;

/// <summary>
/// Lets dotnet ef build the model to add a migration. Adding a migration does not connect, so the
/// connection string only names the provider. The services apply migrations when they start.
/// </summary>
public sealed class DesignTimeDb : IDesignTimeDbContextFactory<EisenbergDb>
{
    public EisenbergDb CreateDbContext(string[] args) =>
        new(new DbContextOptionsBuilder<EisenbergDb>().UseNpgsql("Host=design-time").Options);
}
