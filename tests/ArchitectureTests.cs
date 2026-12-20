using Eisenberg.Contracts;
using Eisenberg.Data;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Eisenberg.Tests;

public class ArchitectureTests
{
    [Theory]
    [InlineData(null, "all")]
    [InlineData("", "all")]
    [InlineData("documents", "documents")]
    [InlineData("Records", "records")]
    public void Worker_role_defaults_to_every_role(string? value, string expected) =>
        Assert.Equal(expected, WorkerRole.Parse(value));

    [Fact]
    public void An_unknown_worker_role_is_refused() =>
        Assert.Throws<InvalidOperationException>(() => WorkerRole.Parse("billing"));

    [Fact]
    public void A_role_runs_only_its_own_work_unless_it_is_all()
    {
        Assert.True(WorkerRole.Runs(WorkerRole.All, WorkerRole.Documents));
        Assert.True(WorkerRole.Runs(WorkerRole.Records, WorkerRole.Records));
        Assert.False(WorkerRole.Runs(WorkerRole.Records, WorkerRole.Interpretation));
    }

    [Fact]
    public void Readings_past_the_budget_need_retrieval()
    {
        Assert.False(ReadingBudget.NeedsRetrieval(ReadingBudget.MaxCharacters));
        Assert.True(ReadingBudget.NeedsRetrieval(ReadingBudget.MaxCharacters + 1));
    }

    [Fact]
    public void The_retrieval_query_uses_type_and_property_names()
    {
        var query = ReadingBudget.QueryFromModel("""{"types":[{"name":"Vehicle","properties":[{"name":"power","description":"engine power"}]}]}""");
        Assert.Contains("Vehicle", query);
        Assert.Contains("power", query);
        Assert.Contains("engine power", query);
    }

    [Fact]
    public void The_rebuild_lock_is_stable_and_differs_by_organization()
    {
        var organization = Guid.NewGuid();
        var model = Guid.NewGuid();
        Assert.Equal(RebuildLock.Key(organization, model), RebuildLock.Key(organization, model));
        Assert.NotEqual(RebuildLock.Key(organization, model), RebuildLock.Key(Guid.NewGuid(), model));
    }

    [Fact]
    public void A_kafka_outbox_row_keeps_the_event_payload()
    {
        var options = new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<EisenbergDb>()
            .UseNpgsql("Host=localhost;Database=none").Options;
        using var db = new EisenbergDb(options);
        var organization = Guid.NewGuid();
        var row = KafkaOutbox.Enqueue(db, KafkaTopics.Documents, organization.ToString(), DomainEventTypes.DocumentRead, new DocumentRead(Guid.NewGuid(), organization));
        var restored = KafkaOutbox.ToEvent(row).Payload<DocumentRead>();
        Assert.Equal(organization, restored.OrganizationId);
        Assert.Equal(DomainEventTypes.DocumentRead, row.Type);
        TraceScope.CorrelationId = "corr-1";
        TraceScope.TraceParent = "00-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa-bbbbbbbbbbbbbbbb-01";
        var traced = KafkaOutbox.Enqueue(db, KafkaTopics.Documents, organization.ToString(), DomainEventTypes.DocumentRead, new DocumentRead(Guid.NewGuid(), organization));
        var envelope = KafkaOutbox.ToEvent(traced);
        Assert.Equal("corr-1", envelope.CorrelationId);
        Assert.Equal("00-aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa-bbbbbbbbbbbbbbbb-01", envelope.TraceParent);
        TraceScope.CorrelationId = null;
        TraceScope.TraceParent = null;
    }

    [Fact]
    public void Each_bounded_context_owns_a_schema()
    {
        var options = new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<EisenbergDb>()
            .UseNpgsql("Host=localhost;Database=none").Options;
        using var db = new EisenbergDb(options);
        Assert.Equal("identity", db.Model.FindEntityType(typeof(AppUser))!.GetSchema());
        Assert.Equal("documents", db.Model.FindEntityType(typeof(StoredFile))!.GetSchema());
        Assert.Equal("forms", db.Model.FindEntityType(typeof(FormDefinition))!.GetSchema());
        Assert.Equal("records", db.Model.FindEntityType(typeof(FormInstance))!.GetSchema());
        Assert.Equal("fill", db.Model.FindEntityType(typeof(FilledFormInfo))!.GetSchema());
        Assert.Equal("activity", db.Model.FindEntityType(typeof(AuditEntry))!.GetSchema());
        Assert.Equal("notify", db.Model.FindEntityType(typeof(LiveNotice))!.GetSchema());
        Assert.Equal("messaging", db.Model.FindEntityType(typeof(KafkaOutboxMessage))!.GetSchema());
    }

    [Fact]
    public void A_documents_context_does_not_map_users()
    {
        var options = new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<DocumentsDb>()
            .UseNpgsql("Host=localhost;Database=none").Options;
        using var db = new DocumentsDb(options);
        Assert.NotNull(db.Model.FindEntityType(typeof(StoredFile)));
        Assert.Null(db.Model.FindEntityType(typeof(AppUser)));
        Assert.Null(db.Model.FindEntityType(typeof(FormInstance)));
    }

    [Fact]
    public void A_notify_context_does_not_map_users()
    {
        var options = new Microsoft.EntityFrameworkCore.DbContextOptionsBuilder<NotifyDb>()
            .UseNpgsql("Host=localhost;Database=none").Options;
        using var db = new NotifyDb(options);
        Assert.NotNull(db.Model.FindEntityType(typeof(LiveNotice)));
        Assert.Null(db.Model.FindEntityType(typeof(AppUser)));
    }
}
