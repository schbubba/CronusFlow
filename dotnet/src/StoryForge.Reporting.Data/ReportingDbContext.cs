using Microsoft.EntityFrameworkCore;
using StoryForge.Data;

namespace StoryForge.Reporting.Data;

public sealed class ReportingDbContext : StoryForgeModuleDbContext
{
    public ReportingDbContext(DbContextOptions options)
        : base(options)
    {
    }

    internal DbSet<ReportDefinitionEntity> Definitions => Set<ReportDefinitionEntity>();
    internal DbSet<ReportDefinitionVersionEntity> DefinitionVersions => Set<ReportDefinitionVersionEntity>();
    internal DbSet<ReportTemplateEntity> Templates => Set<ReportTemplateEntity>();
    internal DbSet<ReportTemplateVersionEntity> TemplateVersions => Set<ReportTemplateVersionEntity>();
    internal DbSet<ReportGenerationJobEntity> GenerationJobs => Set<ReportGenerationJobEntity>();
    internal DbSet<ReportSnapshotEntity> Snapshots => Set<ReportSnapshotEntity>();
    internal DbSet<ReportSourceReferenceEntity> SourceReferences => Set<ReportSourceReferenceEntity>();
    internal DbSet<ReportBrandingEntity> Branding => Set<ReportBrandingEntity>();
    internal DbSet<ReportProjectTemplateOverrideEntity> ProjectTemplateOverrides => Set<ReportProjectTemplateOverrideEntity>();
    internal DbSet<ReportGenerationRequestEntity> GenerationRequests => Set<ReportGenerationRequestEntity>();
    internal DbSet<ReportGenerationAuditOutboxEntity> GenerationAuditOutbox => Set<ReportGenerationAuditOutboxEntity>();
    internal DbSet<ReportGenerationTriggerEntity> GenerationTriggers => Set<ReportGenerationTriggerEntity>();
    internal DbSet<ReportTriggerRejectedAuditOutboxEntity> OperationAuditOutbox => Set<ReportTriggerRejectedAuditOutboxEntity>();
    internal DbSet<ReportingCleanupStateEntity> CleanupState => Set<ReportingCleanupStateEntity>();
    internal DbSet<ReportingMigrationEntity> Migrations => Set<ReportingMigrationEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<ReportDefinitionEntity>(entity =>
        {
            entity.ToTable("report_definitions");
            entity.HasKey(item => new { item.OrganizationId, item.ReportKey });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.ReportKey).HasColumnName("report_key").IsRequired();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.Property(item => item.ArchivedAt).HasColumnName("archived_at");
        });

        modelBuilder.Entity<ReportDefinitionVersionEntity>(entity =>
        {
            entity.ToTable("report_definition_versions");
            entity.HasKey(item => new { item.OrganizationId, item.ReportKey, item.Version });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.ReportKey).HasColumnName("report_key").IsRequired();
            entity.Property(item => item.Version).HasColumnName("version").ValueGeneratedNever();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.DefinitionJson).HasColumnName("definition_json").IsRequired();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.Property(item => item.PublishedAt).HasColumnName("published_at");
            entity.Property(item => item.ArchivedAt).HasColumnName("archived_at");
        });

        modelBuilder.Entity<ReportTemplateEntity>(entity =>
        {
            entity.ToTable("report_templates");
            entity.HasKey(item => new { item.OrganizationId, item.TemplateKey });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.TemplateKey).HasColumnName("template_key").IsRequired();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.Property(item => item.ArchivedAt).HasColumnName("archived_at");
        });

        modelBuilder.Entity<ReportTemplateVersionEntity>(entity =>
        {
            entity.ToTable("report_template_versions");
            entity.HasKey(item => new { item.OrganizationId, item.TemplateKey, item.Version });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.TemplateKey).HasColumnName("template_key").IsRequired();
            entity.Property(item => item.Version).HasColumnName("version").ValueGeneratedNever();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.TemplateJson).HasColumnName("template_json").IsRequired();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.Property(item => item.PublishedAt).HasColumnName("published_at");
            entity.Property(item => item.ArchivedAt).HasColumnName("archived_at");
        });

        modelBuilder.Entity<ReportGenerationJobEntity>(entity =>
        {
            entity.ToTable("report_generation_jobs");
            entity.HasKey(item => new { item.OrganizationId, item.GenerationId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.GenerationId).HasColumnName("generation_id").IsRequired();
            entity.Property(item => item.ProjectId).HasColumnName("project_id");
            entity.Property(item => item.ReportKey).HasColumnName("report_key").IsRequired();
            entity.Property(item => item.DefinitionVersion).HasColumnName("definition_version").ValueGeneratedNever();
            entity.Property(item => item.TemplateKey).HasColumnName("template_key").IsRequired();
            entity.Property(item => item.TemplateVersion).HasColumnName("template_version").ValueGeneratedNever();
            entity.Property(item => item.Format).HasColumnName("format").IsRequired();
            entity.Property(item => item.IdempotencyKey).HasColumnName("idempotency_key").IsRequired();
            entity.Property(item => item.RequestFingerprint).HasColumnName("request_fingerprint").IsRequired();
            entity.Property(item => item.ReviewPolicy).HasColumnName("review_policy").IsRequired();
            entity.Property(item => item.State).HasColumnName("state").IsRequired();
            entity.Property(item => item.Attempts).HasColumnName("attempts").ValueGeneratedNever();
            entity.Property(item => item.MaxAttempts).HasColumnName("max_attempts").ValueGeneratedNever();
            entity.Property(item => item.LeaseOwner).HasColumnName("lease_owner");
            entity.Property(item => item.LeaseExpiresAt).HasColumnName("lease_expires_at");
            entity.Property(item => item.NextAttemptAt).HasColumnName("next_attempt_at");
            entity.Property(item => item.ErrorCode).HasColumnName("error_code");
            entity.Property(item => item.CancellationRequested).HasColumnName("cancellation_requested").ValueGeneratedNever();
            entity.Property(item => item.RendererId).HasColumnName("renderer_id");
            entity.Property(item => item.RendererVersion).HasColumnName("renderer_version");
            entity.Property(item => item.OutputArtifactId).HasColumnName("output_artifact_id");
            entity.Property(item => item.OutputArtifactVersion).HasColumnName("output_artifact_version");
            entity.Property(item => item.OutputSha256).HasColumnName("output_sha256");
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
            entity.Property(item => item.StartedAt).HasColumnName("started_at");
            entity.Property(item => item.CompletedAt).HasColumnName("completed_at");
            entity.Property(item => item.TerminalAt).HasColumnName("terminal_at");
            entity.Property(item => item.SnapshotExpiresAt).HasColumnName("snapshot_expires_at");
            entity.Property(item => item.SnapshotExpired).HasColumnName("snapshot_expired").ValueGeneratedNever();
            entity.Property(item => item.RowVersion).HasColumnName("row_version").IsConcurrencyToken().ValueGeneratedNever();
        });

        modelBuilder.Entity<ReportSnapshotEntity>(entity =>
        {
            entity.ToTable("report_snapshots");
            entity.HasKey(item => new { item.OrganizationId, item.GenerationId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.GenerationId).HasColumnName("generation_id").IsRequired();
            entity.Property(item => item.SnapshotId).HasColumnName("snapshot_id").IsRequired();
            entity.Property(item => item.SnapshotBytes).HasColumnName("snapshot_bytes").IsRequired();
            entity.Property(item => item.ByteLength).HasColumnName("byte_length").ValueGeneratedNever();
            entity.Property(item => item.Sha256).HasColumnName("sha256").IsRequired();
            entity.Property(item => item.HighestSensitivity).HasColumnName("highest_sensitivity").IsRequired();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
            entity.Property(item => item.ExpiresAt).HasColumnName("expires_at");
            entity.Property(item => item.DeletedAt).HasColumnName("deleted_at");
            entity.Property(item => item.Expired).HasColumnName("expired").ValueGeneratedNever();
        });

        modelBuilder.Entity<ReportSourceReferenceEntity>(entity =>
        {
            entity.ToTable("report_source_references");
            entity.HasKey(item => new { item.OrganizationId, item.ReferenceId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.ReferenceId).HasColumnName("reference_id").IsRequired();
            entity.Property(item => item.GenerationId).HasColumnName("generation_id").IsRequired();
            entity.Property(item => item.SourceType).HasColumnName("source_type").IsRequired();
            entity.Property(item => item.SourceId).HasColumnName("source_id").IsRequired();
            entity.Property(item => item.SourceVersion).HasColumnName("source_version");
            entity.Property(item => item.SourceHash).HasColumnName("source_hash");
            entity.Property(item => item.BindingId).HasColumnName("binding_id");
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
        });

        modelBuilder.Entity<ReportBrandingEntity>(entity =>
        {
            entity.ToTable("report_branding");
            entity.HasKey(item => item.OrganizationId);
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.BrandingJson).HasColumnName("branding_json").IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
        });

        modelBuilder.Entity<ReportProjectTemplateOverrideEntity>(entity =>
        {
            entity.ToTable("report_project_template_overrides");
            entity.HasKey(item => new { item.OrganizationId, item.ProjectId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.ProjectId).HasColumnName("project_id").IsRequired();
            entity.Property(item => item.TemplateKey).HasColumnName("template_key").IsRequired();
            entity.Property(item => item.TemplateVersion).HasColumnName("template_version").ValueGeneratedNever();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").IsRequired();
        });

        modelBuilder.Entity<ReportGenerationRequestEntity>(entity =>
        {
            entity.ToTable("report_generation_requests");
            entity.HasKey(item => new { item.OrganizationId, item.GenerationId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.GenerationId).HasColumnName("generation_id").IsRequired();
            entity.Property(item => item.InitiatorType).HasColumnName("initiator_type").IsRequired();
            entity.Property(item => item.InitiatorId).HasColumnName("initiator_id").IsRequired();
            entity.Property(item => item.InitiatorName).HasColumnName("initiator_name").IsRequired();
            entity.Property(item => item.InitiatorOrganizationId).HasColumnName("initiator_organization_id");
            entity.Property(item => item.ParametersJson).HasColumnName("parameters_json").IsRequired();
            entity.Property(item => item.AsOf).HasColumnName("as_of").IsRequired();
            entity.Property(item => item.TimeZone).HasColumnName("time_zone").IsRequired();
            entity.Property(item => item.Locale).HasColumnName("locale").IsRequired();
            entity.Property(item => item.RequestKind).HasColumnName("request_kind").IsRequired();
            entity.Property(item => item.PreviousGenerationId).HasColumnName("previous_generation_id");
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
        });

        modelBuilder.Entity<ReportGenerationAuditOutboxEntity>(entity =>
        {
            entity.ToTable("report_generation_audit_outbox");
            entity.HasKey(item => new { item.OrganizationId, item.EventId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.EventId).HasColumnName("event_id").IsRequired();
            entity.Property(item => item.GenerationId).HasColumnName("generation_id").IsRequired();
            entity.Property(item => item.EventType).HasColumnName("event_type").IsRequired();
            entity.Property(item => item.Action).HasColumnName("action").IsRequired();
            entity.Property(item => item.Outcome).HasColumnName("outcome").IsRequired();
            entity.Property(item => item.MetadataJson).HasColumnName("metadata_json").IsRequired();
            entity.Property(item => item.OccurredAt).HasColumnName("occurred_at").IsRequired();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
        });

        modelBuilder.Entity<ReportGenerationTriggerEntity>(entity =>
        {
            entity.ToTable("report_generation_triggers");
            entity.HasKey(item => new { item.OrganizationId, item.TriggerRecordId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.TriggerRecordId).HasColumnName("trigger_record_id").IsRequired();
            entity.Property(item => item.TriggerKey).HasColumnName("trigger_key").IsRequired();
            entity.Property(item => item.TriggerKind).HasColumnName("trigger_kind").IsRequired();
            entity.Property(item => item.SourceType).HasColumnName("source_type").IsRequired();
            entity.Property(item => item.SourceId).HasColumnName("source_id").IsRequired();
            entity.Property(item => item.SourceVersion).HasColumnName("source_version");
            entity.Property(item => item.SourceActionIndex).HasColumnName("source_action_index");
            entity.Property(item => item.GenerationId).HasColumnName("generation_id").IsRequired();
            entity.Property(item => item.ProjectId).HasColumnName("project_id");
            entity.Property(item => item.ScopeKind).HasColumnName("scope_kind").IsRequired();
            entity.Property(item => item.ReportKey).HasColumnName("report_key").IsRequired();
            entity.Property(item => item.DefinitionVersion).HasColumnName("definition_version").ValueGeneratedNever();
            entity.Property(item => item.TemplateKey).HasColumnName("template_key").IsRequired();
            entity.Property(item => item.TemplateVersion).HasColumnName("template_version").ValueGeneratedNever();
            entity.Property(item => item.Format).HasColumnName("format").IsRequired();
            entity.Property(item => item.AuthorityUserId).HasColumnName("authority_user_id").IsRequired();
            entity.Property(item => item.AuthorityOrganizationId).HasColumnName("authority_organization_id").IsRequired();
            entity.Property(item => item.TriggeredAt).HasColumnName("triggered_at").IsRequired();
            entity.Property(item => item.RequestFingerprint).HasColumnName("request_fingerprint").IsRequired();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
        });

        modelBuilder.Entity<ReportTriggerRejectedAuditOutboxEntity>(entity =>
        {
            entity.ToTable("report_trigger_rejected_audit_outbox");
            entity.HasKey(item => new { item.OrganizationId, item.EventId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id").IsRequired();
            entity.Property(item => item.EventId).HasColumnName("event_id").IsRequired();
            entity.Property(item => item.TargetType).HasColumnName("target_type").IsRequired();
            entity.Property(item => item.TargetId).HasColumnName("target_id").IsRequired();
            entity.Property(item => item.EventType).HasColumnName("event_type").IsRequired();
            entity.Property(item => item.Action).HasColumnName("action").IsRequired();
            entity.Property(item => item.Outcome).HasColumnName("outcome").IsRequired();
            entity.Property(item => item.MetadataJson).HasColumnName("metadata_json").IsRequired();
            entity.Property(item => item.OccurredAt).HasColumnName("occurred_at").IsRequired();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").IsRequired();
        });

        modelBuilder.Entity<ReportingCleanupStateEntity>(entity =>
        {
            entity.ToTable("reporting_cleanup_state");
            entity.HasKey(item => item.Id);
            entity.Property(item => item.Id).HasColumnName("id").ValueGeneratedNever();
            entity.Property(item => item.LastCleanupAt).HasColumnName("last_cleanup_at").IsRequired();
        });

        modelBuilder.Entity<ReportingMigrationEntity>(entity =>
        {
            entity.ToTable("schema_migrations");
            entity.HasKey(item => item.Version);
            entity.Property(item => item.Version).HasColumnName("version").ValueGeneratedNever();
            entity.Property(item => item.Name).HasColumnName("name").IsRequired();
            entity.Property(item => item.AppliedAt).HasColumnName("applied_at").IsRequired();
        });

        StoryForgeQueryFilters.ApplyOrganizationScope<ReportDefinitionEntity>(modelBuilder, this, item => item.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<ReportDefinitionVersionEntity>(modelBuilder, this, item => item.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<ReportTemplateEntity>(modelBuilder, this, item => item.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<ReportTemplateVersionEntity>(modelBuilder, this, item => item.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<ReportGenerationJobEntity>(modelBuilder, this, item => item.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<ReportSnapshotEntity>(modelBuilder, this, item => item.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<ReportSourceReferenceEntity>(modelBuilder, this, item => item.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<ReportBrandingEntity>(modelBuilder, this, item => item.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<ReportProjectTemplateOverrideEntity>(modelBuilder, this, item => item.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<ReportGenerationRequestEntity>(modelBuilder, this, item => item.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<ReportGenerationAuditOutboxEntity>(modelBuilder, this, item => item.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<ReportGenerationTriggerEntity>(modelBuilder, this, item => item.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<ReportTriggerRejectedAuditOutboxEntity>(modelBuilder, this, item => item.OrganizationId);
    }
}
