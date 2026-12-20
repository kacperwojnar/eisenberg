using Eisenberg.Contracts;
using Eisenberg.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Eisenberg.Tests;

public class RebuildsTests
{
    [Fact]
    public void Publishing_to_organizations_asks_for_one_rebuild_per_organization()
    {
        var form = Guid.NewGuid();
        var model = Guid.NewGuid();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        var requests = Rebuilds.Requests(form, model, [first, second, first]);

        Assert.Equal(new[] { first, second }, requests.Select(r => r.OrganizationId).ToArray());
        Assert.All(requests, r => Assert.Equal((form, model), (r.FormId, r.ModelId)));
        Assert.Equal(2, requests.Select(r => r.RequestId).Distinct().Count());
    }

    [Fact]
    public void A_request_for_a_model_that_was_replaced_or_unpublished_is_stale()
    {
        var request = new OrganizationRecordsRebuildRequested(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        Assert.False(Rebuilds.IsStale(request, request.ModelId, organizationReceivesForm: true));
        Assert.True(Rebuilds.IsStale(request, Guid.NewGuid(), organizationReceivesForm: true));
        Assert.True(Rebuilds.IsStale(request, null, organizationReceivesForm: true));
        Assert.True(Rebuilds.IsStale(request, request.ModelId, organizationReceivesForm: false));
    }

    [Fact]
    public void Only_a_done_or_skipped_request_counts_as_finished()
    {
        Assert.False(Rebuilds.AlreadyFinished(null));
        Assert.False(Rebuilds.AlreadyFinished(new RecordRebuild { Status = RebuildStatus.Failed }));
        Assert.True(Rebuilds.AlreadyFinished(new RecordRebuild { Status = RebuildStatus.Done }));
        Assert.True(Rebuilds.AlreadyFinished(new RecordRebuild { Status = RebuildStatus.Skipped }));
    }

    [Fact]
    public void The_schema_has_the_outbox_inbox_saga_and_migration_tables()
    {
        var options = new DbContextOptionsBuilder<EisenbergDb>().UseNpgsql("Host=localhost;Database=none").Options;
        using var db = new EisenbergDb(options);
        var script = db.Database.GenerateCreateScript();

        foreach (var table in new[] { "messaging.\"OutboxMessage\"", "messaging.\"OutboxState\"", "messaging.\"InboxState\"", "forms.\"Reinterpretations\"", "forms.\"RecordMigrations\"", "records.\"RecordRebuilds\"", "activity.\"AdminNotices\"", "records.\"RecordsChanges\"", "activity.\"AuditEntries\"", "messaging.\"KafkaOutbox\"", "messaging.\"ProcessedKafkaEvents\"" })
            Assert.Contains($"CREATE TABLE {table}", script);
        Assert.Contains("\"FillFrozenByProcessId\" uuid", script);

        var version = db.Model.FindEntityType(typeof(RecordRebuild))!.FindProperty(nameof(RecordRebuild.Version))!;
        Assert.True(version.IsConcurrencyToken);
    }

    [Fact]
    public void The_migrations_match_the_model()
    {
        // A changed entity without a new migration would leave the database behind. Add one with
        // dotnet ef migrations add <Name> --project data --startup-project data.
        var options = new DbContextOptionsBuilder<EisenbergDb>().UseNpgsql("Host=design-time").Options;
        using var db = new EisenbergDb(options);
        Assert.False(db.Database.HasPendingModelChanges());
    }
}
