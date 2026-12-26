using Microsoft.EntityFrameworkCore;

namespace Baseport;

public sealed class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public static DbContextOptionsBuilder Configure(DbContextOptionsBuilder options, string connectionString) =>
        options.UseSqlite(connectionString).AddInterceptors(new SqlitePragmas(), new RecordChangeInterceptor());

    public static DbContextOptionsBuilder Configure(DbContextOptionsBuilder options, System.Data.Common.DbConnection connection) =>
        options.UseSqlite(connection).AddInterceptors(new SqlitePragmas(), new RecordChangeInterceptor());

    public static AppDbContext Open(string connectionString)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>();
        Configure(options, connectionString);
        return new AppDbContext(options.Options);
    }

    public DbSet<TableDefinition> Tables => Set<TableDefinition>();
    public DbSet<FieldDefinition> Fields => Set<FieldDefinition>();
    internal DbSet<FormRelease> FormReleases => Set<FormRelease>();
    internal DbSet<SubmissionReceipt> SubmissionReceipts => Set<SubmissionReceipt>();
    internal DbSet<OrderRevision> OrderRevisions => Set<OrderRevision>();
    internal DbSet<FormAttachment> FormAttachments => Set<FormAttachment>();
    public DbSet<FormConfig> FormConfigs => Set<FormConfig>();
    public DbSet<ActionDef> Actions => Set<ActionDef>();
    public DbSet<ActionVersion> ActionVersions => Set<ActionVersion>();
    internal DbSet<RequestReview> Reviews => Set<RequestReview>();
    public DbSet<ActionTrace> ActionTraces => Set<ActionTrace>();
    internal DbSet<PortalApp> PortalApps => Set<PortalApp>();
    internal DbSet<PortalRelease> PortalReleases => Set<PortalRelease>();
    internal DbSet<PortalPin> PortalPins => Set<PortalPin>();
    internal DbSet<PortalMember> PortalMembers => Set<PortalMember>();
    internal DbSet<FormApproval> FormApprovals => Set<FormApproval>();
    public DbSet<PendingActionRun> PendingActionRuns => Set<PendingActionRun>();
    public DbSet<Record> Records => Set<Record>();
    public DbSet<UserAccount> UserAccounts => Set<UserAccount>();
    public DbSet<UserSession> UserSessions => Set<UserSession>();
    public DbSet<AuditLog> AuditLogs => Set<AuditLog>();
    public DbSet<SavedQuery> SavedQueries => Set<SavedQuery>();
    public DbSet<AppSettings> AppSettings => Set<AppSettings>();
    public DbSet<JobConfig> JobConfigs => Set<JobConfig>();
    public DbSet<OidcProvider> OidcProviders => Set<OidcProvider>();
    public DbSet<Bucket> Buckets => Set<Bucket>();
    public DbSet<Secret> Secrets => Set<Secret>();
    public DbSet<Connection> Connections => Set<Connection>();
    public DbSet<ImportRun> ImportRuns => Set<ImportRun>();
    public DbSet<Clone> Clones => Set<Clone>();

    public Task<AppSettings?> SettingsAsync() =>
        AppSettings.OrderBy(s => s.Id).FirstOrDefaultAsync();

    // SQLite stores no zone. Without one, JSON readers take a UTC time for their own.
    private sealed class UtcConverter() : Microsoft.EntityFrameworkCore.Storage.ValueConversion.ValueConverter<DateTime, DateTime>(
        v => v, v => DateTime.SpecifyKind(v, DateTimeKind.Utc));

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder) =>
        configurationBuilder.Properties<DateTime>().HaveConversion<UtcConverter>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {

        modelBuilder.Entity<TableDefinition>().ToTable("_tables");
        modelBuilder.Entity<FieldDefinition>().ToTable("_fields");
        modelBuilder.Entity<Record>().ToTable("_records");
        modelBuilder.Entity<SubmissionReceipt>().ToTable("_form_receipts").HasIndex(r => r.KeyHash).IsUnique();
        modelBuilder.Entity<SubmissionReceipt>().HasIndex(r => new { r.FormId, r.PublishedRevision });
        modelBuilder.Entity<SubmissionReceipt>().HasIndex(r => new { r.FormId, r.CreatedAt });
        modelBuilder.Entity<OrderRevision>().ToTable("_order_revisions").HasIndex(r => new { r.RecordId, r.Revision }).IsUnique();
        modelBuilder.Entity<OrderRevision>().HasIndex(r => r.ReceiptId).IsUnique();
        modelBuilder.Entity<FormRelease>().ToTable("_form_releases").HasIndex(r => new { r.FormId, r.Version }).IsUnique();
        modelBuilder.Entity<FormRelease>().HasIndex(r => new { r.FormId, r.PublishedRevision }).IsUnique();
        modelBuilder.Entity<FormApproval>().ToTable("_form_approvals").HasIndex(a => new { a.FormId, a.EditRevision });
        modelBuilder.Entity<FormApproval>().Property(a => a.Status).IsConcurrencyToken();
        modelBuilder.Entity<PortalApp>().ToTable("_apps").Property(a => a.EditRevision).IsConcurrencyToken();
        modelBuilder.Entity<PortalRelease>().ToTable("_app_releases").HasIndex(r => new { r.AppId, r.Version }).IsUnique();
        modelBuilder.Entity<PortalPin>().ToTable("_app_pins").HasIndex(p => new { p.ReleaseId, p.PlacementId }).IsUnique();
        modelBuilder.Entity<PortalPin>().HasIndex(p => new { p.FormId, p.FormReleaseId });
        modelBuilder.Entity<PortalMember>().ToTable("_app_members").HasIndex(m => new { m.AppId, m.UserId }).IsUnique();
        modelBuilder.Entity<FormAttachment>().ToTable("_form_attachments")
            .HasOne<Record>().WithMany().HasForeignKey(a => a.RecordId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<FormConfig>().ToTable("_forms");
        modelBuilder.Entity<FormConfig>().Property(f => f.EditRevision).IsConcurrencyToken();
        modelBuilder.Entity<ActionDef>().ToTable("_actions");
        modelBuilder.Entity<PendingActionRun>().ToTable("_action_runs");
        modelBuilder.Entity<UserAccount>().ToTable("_users");
        modelBuilder.Entity<UserSession>().ToTable("_user_sessions");
        modelBuilder.Entity<AuditLog>().ToTable("_audit_log");
        modelBuilder.Entity<SavedQuery>().ToTable("_queries");
        modelBuilder.Entity<AppSettings>().ToTable("_settings");
        modelBuilder.Entity<JobConfig>().ToTable("_jobs");
        modelBuilder.Entity<OidcProvider>().ToTable("_oidc_providers");
        modelBuilder.Entity<Bucket>().ToTable("_buckets").HasIndex(b => b.Name).IsUnique();
        modelBuilder.Entity<Secret>().ToTable("_secrets").HasIndex(s => s.Name).IsUnique();
        modelBuilder.Entity<Connection>().ToTable("_connections").HasIndex(c => c.Name).IsUnique();
        modelBuilder.Entity<ImportRun>().ToTable("_import_runs").HasIndex(r => new { r.TableId, r.CreatedAt });
        modelBuilder.Entity<Clone>().ToTable("_clones").HasIndex(c => c.Name).IsUnique();

        modelBuilder.Entity<TableDefinition>()
            .HasMany(t => t.Fields)
            .WithOne()
            .HasForeignKey(f => f.TableId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<FormConfig>()
            .HasOne<TableDefinition>()
            .WithMany()
            .HasForeignKey(f => f.TableId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<ActionDef>()
            .HasOne<TableDefinition>()
            .WithMany()
            .HasForeignKey(a => a.TableId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<PendingActionRun>()
            .HasIndex(r => new { r.Status, r.NextAttemptAt });
        // One event, occurrence or click starts one run.
        modelBuilder.Entity<PendingActionRun>()
            .HasIndex(r => new { r.ActionDefId, r.TriggerKey }).IsUnique();
        modelBuilder.Entity<PendingActionRun>().Property(r => r.UpdatedAt).IsConcurrencyToken();
        modelBuilder.Entity<ActionVersion>().ToTable("_action_versions").HasIndex(v => new { v.ActionId, v.Version }).IsUnique();
        modelBuilder.Entity<ActionVersion>().HasOne<ActionDef>().WithMany().HasForeignKey(v => v.ActionId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<ActionTrace>().ToTable("_action_traces").HasIndex(t => new { t.RunId, t.CreatedAt });
        modelBuilder.Entity<ActionTrace>().HasOne<PendingActionRun>().WithMany().HasForeignKey(t => t.RunId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<RequestReview>().ToTable("_reviews").HasIndex(r => new { r.ActionId, r.StepId, r.RecordId }).IsUnique()
            .HasFilter($"\"Status\" IN ('{ReviewStatus.Pending}', '{ReviewStatus.Returned}')");
        modelBuilder.Entity<RequestReview>().HasIndex(r => new { r.AssigneeId, r.Status });
        modelBuilder.Entity<RequestReview>().HasIndex(r => r.RequesterId);
        modelBuilder.Entity<RequestReview>().HasOne<PendingActionRun>().WithMany().HasForeignKey(r => r.RunId).OnDelete(DeleteBehavior.Cascade);
        modelBuilder.Entity<RequestReview>().Property(r => r.Status).IsConcurrencyToken();
        modelBuilder.Entity<PendingActionRun>().Property(r => r.Status).IsConcurrencyToken();
        modelBuilder.Entity<PendingActionRun>().Property(r => r.NextStep).IsConcurrencyToken();
        modelBuilder.Entity<PendingActionRun>().Property(r => r.RequestHash).IsConcurrencyToken();

        modelBuilder.Entity<Record>()
            .Property(r => r.UpdatedAt)
            .IsConcurrencyToken();

        modelBuilder.Entity<Record>()
            .HasOne<TableDefinition>()
            .WithMany()
            .HasForeignKey(r => r.TableId)
            .OnDelete(DeleteBehavior.Cascade);

        modelBuilder.Entity<JobConfig>().HasKey(j => j.Key);

        foreach (var entity in new[]
                 {
                     modelBuilder.Entity<TableDefinition>().Metadata,
                     modelBuilder.Entity<FieldDefinition>().Metadata,
                     modelBuilder.Entity<FormConfig>().Metadata,
                     modelBuilder.Entity<FormRelease>().Metadata,
                     modelBuilder.Entity<FormApproval>().Metadata,
                     modelBuilder.Entity<PortalApp>().Metadata,
                     modelBuilder.Entity<PortalRelease>().Metadata,
                     modelBuilder.Entity<PortalPin>().Metadata,
                     modelBuilder.Entity<PortalMember>().Metadata,
                     modelBuilder.Entity<SubmissionReceipt>().Metadata,
                     modelBuilder.Entity<FormAttachment>().Metadata,
                     modelBuilder.Entity<OrderRevision>().Metadata,
                     modelBuilder.Entity<ActionDef>().Metadata,
                     modelBuilder.Entity<PendingActionRun>().Metadata,
                     modelBuilder.Entity<ActionVersion>().Metadata,
                     modelBuilder.Entity<ActionTrace>().Metadata,
                     modelBuilder.Entity<RequestReview>().Metadata,
                     modelBuilder.Entity<Record>().Metadata,
                     modelBuilder.Entity<UserAccount>().Metadata,
                     modelBuilder.Entity<UserSession>().Metadata,
                     modelBuilder.Entity<SavedQuery>().Metadata,
                     modelBuilder.Entity<AuditLog>().Metadata,
                     modelBuilder.Entity<OidcProvider>().Metadata
                 })
        {
            entity.FindProperty(nameof(TableDefinition.Id))!.ValueGenerated = Microsoft.EntityFrameworkCore.Metadata.ValueGenerated.Never;
        }

        modelBuilder.Entity<Record>()
            .HasIndex(r => new { r.TableId, r.CreatedAt, r.Id });

        modelBuilder.Entity<UserAccount>().HasIndex(u => u.Username).IsUnique();

        modelBuilder.Entity<UserAccount>()
            .HasIndex(u => u.ApiTokenHash)
            .IsUnique()
            .HasFilter("\"ApiTokenHash\" <> ''");

        modelBuilder.Entity<OidcProvider>().HasIndex(p => p.Slug).IsUnique();

        modelBuilder.Entity<UserAccount>()
            .HasIndex(u => new { u.OidcProviderId, u.OidcSubject })
            .IsUnique()
            .HasFilter("\"OidcSubject\" <> ''");

        modelBuilder.Entity<UserSession>().HasIndex(s => s.RefreshTokenHash).IsUnique();
        modelBuilder.Entity<UserSession>().HasIndex(s => s.UserId);

        modelBuilder.Entity<UserSession>()
            .HasOne<UserAccount>()
            .WithMany()
            .HasForeignKey(s => s.UserId)
            .OnDelete(DeleteBehavior.Cascade);
    }
}
