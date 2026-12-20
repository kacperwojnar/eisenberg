using MassTransit;
using MassTransit.EntityFrameworkCoreIntegration;
using Microsoft.EntityFrameworkCore;

namespace Eisenberg.Data;

/// <summary>Tables and outbox mapping shared by every owned context. Migrations stay on <see cref="EisenbergDb"/>.</summary>
public static class OwnedModel
{
    public static void Messaging(ModelBuilder modelBuilder)
    {
        modelBuilder.AddInboxStateEntity();
        modelBuilder.AddOutboxMessageEntity();
        modelBuilder.AddOutboxStateEntity();
        modelBuilder.Entity<InboxState>().ToTable("InboxState", "messaging");
        modelBuilder.Entity<OutboxMessage>().ToTable("OutboxMessage", "messaging");
        modelBuilder.Entity<OutboxState>().ToTable("OutboxState", "messaging");
        modelBuilder.Entity<KafkaOutboxMessage>().ToTable("KafkaOutbox", "messaging");
        modelBuilder.Entity<KafkaOutboxMessage>().Property(m => m.PayloadJson).HasColumnType("jsonb");
        modelBuilder.Entity<KafkaOutboxMessage>().Property(m => m.TraceParent).HasMaxLength(128);
        modelBuilder.Entity<KafkaOutboxMessage>().HasIndex(m => m.PublishedAt);
        modelBuilder.Entity<ProcessedKafkaEvent>().ToTable("ProcessedKafkaEvents", "messaging");
    }
}

public sealed class IdentityDb(DbContextOptions<IdentityDb> options) : DbContext(options)
{
    public DbSet<Organization> Organizations => Set<Organization>();
    public DbSet<AppUser> Users => Set<AppUser>();
    public DbSet<Membership> Memberships => Set<Membership>();
    public DbSet<SettingsMismatch> SettingsMismatches => Set<SettingsMismatch>();
    public DbSet<GlobalContentUnderstanding> GlobalContentUnderstanding => Set<GlobalContentUnderstanding>();
    public DbSet<KafkaOutboxMessage> KafkaOutbox => Set<KafkaOutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        OwnedModel.Messaging(modelBuilder);
        modelBuilder.Entity<Organization>().ToTable("Organizations", "identity");
        modelBuilder.Entity<Organization>().Property(o => o.RequiredPropertiesJson).HasColumnType("jsonb");
        modelBuilder.Entity<AppUser>().ToTable("Users", "identity");
        modelBuilder.Entity<Membership>().ToTable("Memberships", "identity");
        modelBuilder.Entity<Membership>().HasKey(m => new { m.UserId, m.OrganizationId });
        modelBuilder.Entity<Membership>().HasOne(m => m.User).WithMany(u => u.Memberships).HasForeignKey(m => m.UserId);
        modelBuilder.Entity<Membership>().HasOne(m => m.Organization).WithMany(o => o.Memberships).HasForeignKey(m => m.OrganizationId);
        modelBuilder.Entity<SettingsMismatch>().ToTable("SettingsMismatches", "identity");
        modelBuilder.Entity<GlobalContentUnderstanding>().ToTable("GlobalContentUnderstanding", "identity");
    }
}

public sealed class DocumentsDb(DbContextOptions<DocumentsDb> options) : DbContext(options)
{
    public DbSet<StoredFile> Files => Set<StoredFile>();
    public DbSet<KafkaOutboxMessage> KafkaOutbox => Set<KafkaOutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        OwnedModel.Messaging(modelBuilder);
        modelBuilder.Entity<StoredFile>().ToTable("Files", "documents");
        modelBuilder.Entity<StoredFile>().Ignore(f => f.Organization);
        modelBuilder.Entity<StoredFile>().HasIndex(f => new { f.UploadedByUserId, f.OrganizationId, f.ContentSha256 });
    }
}

public sealed class FormsDb(DbContextOptions<FormsDb> options) : DbContext(options)
{
    public DbSet<FormDefinition> Forms => Set<FormDefinition>();
    public DbSet<InterpretationRun> InterpretationRuns => Set<InterpretationRun>();
    public DbSet<FormModelVersion> ModelVersions => Set<FormModelVersion>();
    public DbSet<ChoiceList> ChoiceLists => Set<ChoiceList>();
    public DbSet<FormPublication> FormPublications => Set<FormPublication>();
    public DbSet<RunArtifact> RunArtifacts => Set<RunArtifact>();
    public DbSet<FormChangeReport> FormChangeReports => Set<FormChangeReport>();
    public DbSet<ReinterpretationState> Reinterpretations => Set<ReinterpretationState>();
    public DbSet<RecordMigration> RecordMigrations => Set<RecordMigration>();
    public DbSet<KafkaOutboxMessage> KafkaOutbox => Set<KafkaOutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        OwnedModel.Messaging(modelBuilder);
        modelBuilder.Entity<FormDefinition>().ToTable("Forms", "forms");
        modelBuilder.Entity<FormDefinition>().HasIndex(f => f.ArchivedAt);
        modelBuilder.Entity<InterpretationRun>().ToTable("InterpretationRuns", "forms");
        modelBuilder.Entity<InterpretationRun>().HasOne(r => r.Form).WithMany(f => f.Runs).HasForeignKey(r => r.FormId);
        modelBuilder.Entity<InterpretationRun>().Property(r => r.ReportJson).HasColumnType("jsonb");
        modelBuilder.Entity<FormModelVersion>().ToTable("ModelVersions", "forms");
        modelBuilder.Entity<FormModelVersion>().Property(m => m.ModelJson).HasColumnType("jsonb");
        modelBuilder.Entity<FormModelVersion>().HasIndex(m => new { m.FormId, m.Number }).IsUnique();
        modelBuilder.Entity<FormModelVersion>().HasOne<FormDefinition>().WithMany().HasForeignKey(m => m.FormId);
        modelBuilder.Entity<FormModelVersion>().HasOne<InterpretationRun>().WithMany().HasForeignKey(m => m.RunId);
        modelBuilder.Entity<ChoiceList>().ToTable("ChoiceLists", "forms");
        modelBuilder.Entity<ChoiceList>().Property(c => c.DependsOnJson).HasColumnType("jsonb");
        modelBuilder.Entity<ChoiceList>().Property(c => c.ChoicesJson).HasColumnType("jsonb");
        modelBuilder.Entity<ChoiceList>().HasOne<FormModelVersion>().WithMany().HasForeignKey(c => c.ModelId);
        modelBuilder.Entity<FormPublication>().ToTable("FormPublications", "forms");
        modelBuilder.Entity<FormPublication>().HasKey(p => new { p.FormId, p.OrganizationId });
        modelBuilder.Entity<FormPublication>().HasOne<FormDefinition>().WithMany(f => f.Publications).HasForeignKey(p => p.FormId);
        modelBuilder.Entity<RunArtifact>().ToTable("RunArtifacts", "forms");
        modelBuilder.Entity<RunArtifact>().HasIndex(a => new { a.RunId, a.Sequence });
        modelBuilder.Entity<RunArtifact>().HasOne<InterpretationRun>().WithMany().HasForeignKey(a => a.RunId);
        modelBuilder.Entity<FormChangeReport>().ToTable("FormChangeReports", "forms");
        modelBuilder.Entity<FormChangeReport>().HasIndex(r => r.HandledAt);
        modelBuilder.Entity<ReinterpretationState>().ToTable("Reinterpretations", "forms");
        modelBuilder.Entity<ReinterpretationState>().HasKey(r => r.CorrelationId);
        modelBuilder.Entity<ReinterpretationState>().Property(r => r.CurrentState).HasMaxLength(64);
        modelBuilder.Entity<ReinterpretationState>().Property(r => r.SkipOrganizationIdsJson).HasColumnType("jsonb");
        modelBuilder.Entity<ReinterpretationState>().HasIndex(r => r.FormId);
        modelBuilder.Entity<RecordMigration>().ToTable("RecordMigrations", "forms");
        modelBuilder.Entity<RecordMigration>().Property(m => m.BeforeJson).HasColumnType("jsonb");
        modelBuilder.Entity<RecordMigration>().Property(m => m.AfterJson).HasColumnType("jsonb");
        modelBuilder.Entity<RecordMigration>().Property(m => m.ProblemsJson).HasColumnType("jsonb");
        modelBuilder.Entity<RecordMigration>().HasIndex(m => new { m.ProcessId, m.OrganizationId }).IsUnique();
    }
}

public sealed class RecordsDb(DbContextOptions<RecordsDb> options) : DbContext(options)
{
    public DbSet<FormInstance> Instances => Set<FormInstance>();
    public DbSet<RecordRebuild> RecordRebuilds => Set<RecordRebuild>();
    public DbSet<RecordsChange> RecordsChanges => Set<RecordsChange>();
    public DbSet<KafkaOutboxMessage> KafkaOutbox => Set<KafkaOutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        OwnedModel.Messaging(modelBuilder);
        modelBuilder.Entity<FormInstance>().ToTable("Instances", "records");
        modelBuilder.Entity<FormInstance>().Property(i => i.ValuesJson).HasColumnType("jsonb");
        modelBuilder.Entity<FormInstance>().Property(i => i.SourcesJson).HasColumnType("jsonb");
        modelBuilder.Entity<FormInstance>().Property(i => i.ReviewJson).HasColumnType("jsonb");
        modelBuilder.Entity<FormInstance>().HasIndex(i => new { i.OrganizationId, i.ModelId });
        modelBuilder.Entity<RecordRebuild>().ToTable("RecordRebuilds", "records");
        modelBuilder.Entity<RecordRebuild>().HasKey(r => r.RequestId);
        modelBuilder.Entity<RecordRebuild>().Property(r => r.Version).IsConcurrencyToken();
        modelBuilder.Entity<RecordRebuild>().HasIndex(r => new { r.OrganizationId, r.ModelId });
        modelBuilder.Entity<RecordsChange>().ToTable("RecordsChanges", "records");
        modelBuilder.Entity<RecordsChange>().HasIndex(c => new { c.OrganizationId, c.Id });
    }
}

public sealed class FillDb(DbContextOptions<FillDb> options) : DbContext(options)
{
    public DbSet<FilledFormInfo> FilledForms => Set<FilledFormInfo>();
    public DbSet<FillSession> FillSessions => Set<FillSession>();
    public DbSet<KafkaOutboxMessage> KafkaOutbox => Set<KafkaOutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        OwnedModel.Messaging(modelBuilder);
        modelBuilder.Entity<FilledFormInfo>().ToTable("FilledForms", "fill");
        modelBuilder.Entity<FillSession>().ToTable("FillSessions", "fill");
        modelBuilder.Entity<FillSession>().HasIndex(s => new { s.UserId, s.InstanceId }).IsUnique();
    }
}

public sealed class ActivityDb(DbContextOptions<ActivityDb> options) : DbContext(options)
{
    public DbSet<AdminNoticeRow> AdminNotices => Set<AdminNoticeRow>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<UsageEvent> UsageEvents => Set<UsageEvent>();
    public DbSet<KafkaOutboxMessage> KafkaOutbox => Set<KafkaOutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        OwnedModel.Messaging(modelBuilder);
        modelBuilder.Entity<AdminNoticeRow>().ToTable("AdminNotices", "activity");
        modelBuilder.Entity<AdminNoticeRow>().HasIndex(n => n.CreatedAt);
        modelBuilder.Entity<AuditEntry>().ToTable("AuditEntries", "activity");
        modelBuilder.Entity<AuditEntry>().HasIndex(a => a.At);
        modelBuilder.Entity<UsageEvent>().ToTable("UsageEvents", "activity");
        modelBuilder.Entity<UsageEvent>().HasIndex(e => e.At);
        modelBuilder.Entity<UsageEvent>().HasIndex(e => new { e.OrganizationId, e.Kind });
    }
}

public sealed class NotifyDb(DbContextOptions<NotifyDb> options) : DbContext(options)
{
    public DbSet<LiveNotice> LiveNotices => Set<LiveNotice>();
    public DbSet<ProcessedKafkaEvent> ProcessedKafkaEvents => Set<ProcessedKafkaEvent>();
    public DbSet<KafkaOutboxMessage> KafkaOutbox => Set<KafkaOutboxMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        OwnedModel.Messaging(modelBuilder);
        modelBuilder.Entity<LiveNotice>().ToTable("LiveNotices", "notify");
        modelBuilder.Entity<LiveNotice>().HasIndex(n => new { n.OrganizationId, n.Id });
        modelBuilder.Entity<LiveNotice>().HasIndex(n => n.EventId);
    }
}
