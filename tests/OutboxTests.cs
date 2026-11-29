using Eisenberg.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Eisenberg.Tests;

public class OutboxTests
{
    private static readonly DateTimeOffset Now = new(2026, 11, 29, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Publishing_to_organizations_writes_one_rebuild_per_organization()
    {
        var form = Guid.NewGuid();
        var model = Guid.NewGuid();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();

        var rows = Outbox.RecordsRebuilds(form, model, [first, second, first], Now);

        Assert.Equal(2, rows.Count);
        Assert.All(rows, row =>
        {
            Assert.Equal(Outbox.RecordsRebuildQueue, row.Queue);
            Assert.Null(row.SentAt);
            Assert.Equal(Now, row.NextAttemptAt);
            Assert.Equal(0, row.Attempts);
        });
        var requests = rows.Select(row => Outbox.ParseRecordsRebuild(row.PayloadJson)).ToList();
        Assert.Equal(new[] { first, second }, requests.Select(r => r.OrganizationId).ToArray());
        Assert.All(requests, r => Assert.Equal((form, model), (r.FormId, r.ModelId)));
        Assert.Equal(2, requests.Select(r => r.RequestId).Distinct().Count());
        Assert.Equal(2, rows.Select(r => r.Id).Distinct().Count());
    }

    [Fact]
    public void A_retry_keeps_the_request_id_so_the_worker_rebuilds_it_once()
    {
        var request = new RecordsRebuildRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
        var original = Outbox.RecordsRebuild(request, Now);
        var retry = Outbox.RecordsRebuild(request, Now, Now.AddMinutes(2));

        Assert.NotEqual(original.Id, retry.Id);
        Assert.Equal(request, Outbox.ParseRecordsRebuild(retry.PayloadJson));
        Assert.Equal(Now.AddMinutes(2), retry.NextAttemptAt);
    }

    [Fact]
    public void A_payload_without_a_request_id_is_rejected()
    {
        Assert.Throws<FormatException>(() => Outbox.ParseRecordsRebuild("""{"organizationId":"6f1c1b7e-0d55-4c43-9f53-3a9d8fd1e6a1"}"""));
    }

    [Fact]
    public void Sending_backs_off_and_never_waits_more_than_five_minutes()
    {
        Assert.Equal(TimeSpan.FromSeconds(2), Outbox.SendDelay(1));
        Assert.Equal(TimeSpan.FromSeconds(8), Outbox.SendDelay(3));
        Assert.Equal(TimeSpan.FromMinutes(5), Outbox.SendDelay(9));
        Assert.Equal(TimeSpan.FromMinutes(5), Outbox.SendDelay(1000));
    }

    [Fact]
    public void A_failed_rebuild_waits_longer_each_time()
    {
        Assert.Equal(TimeSpan.FromMinutes(1), Outbox.RebuildRetryDelay(1));
        Assert.Equal(TimeSpan.FromMinutes(2), Outbox.RebuildRetryDelay(2));
        Assert.Equal(TimeSpan.FromMinutes(8), Outbox.RebuildRetryDelay(4));
    }

    [Fact]
    public void A_request_for_a_model_that_was_replaced_or_unpublished_is_stale()
    {
        var request = new RecordsRebuildRequest(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());

        Assert.False(Outbox.IsStale(request, request.ModelId, organizationReceivesForm: true));
        Assert.True(Outbox.IsStale(request, Guid.NewGuid(), organizationReceivesForm: true));
        Assert.True(Outbox.IsStale(request, null, organizationReceivesForm: true));
        Assert.True(Outbox.IsStale(request, request.ModelId, organizationReceivesForm: false));
    }

    [Fact]
    public void Only_a_done_or_skipped_request_counts_as_finished()
    {
        Assert.False(Outbox.AlreadyFinished(null));
        Assert.False(Outbox.AlreadyFinished(new RecordRebuild { Status = RebuildStatus.Failed }));
        Assert.True(Outbox.AlreadyFinished(new RecordRebuild { Status = RebuildStatus.Done }));
        Assert.True(Outbox.AlreadyFinished(new RecordRebuild { Status = RebuildStatus.Skipped }));
    }

    [Fact]
    public void The_schema_has_the_outbox_and_rebuild_tables()
    {
        var options = new DbContextOptionsBuilder<EisenbergDb>().UseNpgsql("Host=localhost;Database=none").Options;
        using var db = new EisenbergDb(options);
        var script = db.Database.GenerateCreateScript();

        Assert.Contains("CREATE TABLE \"OutboxMessages\"", script);
        Assert.Contains("CREATE TABLE \"RecordRebuilds\"", script);
        Assert.Contains("\"PayloadJson\" jsonb", script);

        var version = db.Model.FindEntityType(typeof(RecordRebuild))!.FindProperty(nameof(RecordRebuild.Version))!;
        Assert.True(version.IsConcurrencyToken);
    }
}
