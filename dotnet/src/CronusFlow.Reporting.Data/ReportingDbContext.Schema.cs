using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Reporting.Data;

public sealed partial class ReportingDbContext
{
    partial void ConfigureSchema(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<ReportBrandingEntity>(entity =>
        {
        });

        modelBuilder.Entity<ReportDefinitionVersionEntity>(entity =>
        {
            entity.ToTable("report_definition_versions", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_report_definition_versions_1", "version > 0");
                tableBuilder.HasCheckConstraint("ck_report_definition_versions_2", "status IN ('draft', 'published', 'archived')");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.ReportKey, e.Status, e.Version }).HasDatabaseName("report_definition_versions_org_status");
        });

        modelBuilder.Entity<ReportDefinitionEntity>(entity =>
        {
        });

        modelBuilder.Entity<ReportGenerationAuditOutboxEntity>(entity =>
        {
            entity.HasIndex(e => new { e.CreatedAt, e.OrganizationId, e.EventId }).HasDatabaseName("report_generation_audit_outbox_pending");
        });

        modelBuilder.Entity<ReportGenerationJobEntity>(entity =>
        {
            entity.Property(e => e.Attempts).HasDefaultValueSql("0");
            entity.Property(e => e.CancellationRequested).HasDefaultValueSql("0");
            entity.Property(e => e.RowVersion).HasDefaultValueSql("0");
            entity.Property(e => e.SnapshotExpired).HasDefaultValueSql("0");
            entity.ToTable("report_generation_jobs", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_report_generation_jobs_1", "definition_version > 0");
                tableBuilder.HasCheckConstraint("ck_report_generation_jobs_2", "template_version > 0");
                tableBuilder.HasCheckConstraint("ck_report_generation_jobs_3", "format IN ('xlsx', 'docx', 'pdf')");
                tableBuilder.HasCheckConstraint("ck_report_generation_jobs_4", "review_policy IN ('none', 'artifact_review_required')");
                tableBuilder.HasCheckConstraint("ck_report_generation_jobs_5", "state IN ('queued', 'running', 'completed', 'failed', 'cancelled')");
                tableBuilder.HasCheckConstraint("ck_report_generation_jobs_6", "attempts >= 0");
                tableBuilder.HasCheckConstraint("ck_report_generation_jobs_7", "max_attempts BETWEEN 1 AND 5");
                tableBuilder.HasCheckConstraint("ck_report_generation_jobs_8", "cancellation_requested IN (0, 1)");
                tableBuilder.HasCheckConstraint("ck_report_generation_jobs_9", "snapshot_expired IN (0, 1)");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.IdempotencyKey });
            entity.HasIndex(e => new { e.OrganizationId, e.State, e.LeaseExpiresAt, e.NextAttemptAt }).HasDatabaseName("report_generation_jobs_lease");
            entity.HasIndex(e => new { e.OrganizationId, e.State, e.CreatedAt, e.GenerationId }).HasDatabaseName("report_generation_jobs_org_state");
        });

        modelBuilder.Entity<ReportGenerationRequestEntity>(entity =>
        {
            entity.ToTable("report_generation_requests", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_report_generation_requests_1", "request_kind IN ('generate', 'refresh', 'regenerate')");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.PreviousGenerationId }).HasDatabaseName("report_generation_requests_previous");
        });

        modelBuilder.Entity<ReportGenerationTriggerEntity>(entity =>
        {
            entity.ToTable("report_generation_triggers", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_report_generation_triggers_1", "trigger_kind IN ('operations_rule', 'workflow_step')");
                tableBuilder.HasCheckConstraint("ck_report_generation_triggers_2", "source_type IN ('operations_rule', 'workflow_run')");
                tableBuilder.HasCheckConstraint("ck_report_generation_triggers_3", "scope_kind IN ('organization', 'project')");
                tableBuilder.HasCheckConstraint("ck_report_generation_triggers_4", "definition_version > 0");
                tableBuilder.HasCheckConstraint("ck_report_generation_triggers_5", "template_version > 0");
                tableBuilder.HasCheckConstraint("ck_report_generation_triggers_6", "format IN ('xlsx', 'docx', 'pdf')");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.TriggerKey });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.GenerationId });
            entity.HasIndex(e => new { e.OrganizationId, e.ProjectId, e.CreatedAt, e.TriggerRecordId }).HasDatabaseName("report_generation_triggers_project").IsDescending(false, false, true, false);
            entity.HasIndex(e => new { e.OrganizationId, e.ReportKey, e.CreatedAt, e.TriggerRecordId }).HasDatabaseName("report_generation_triggers_report").IsDescending(false, false, true, false);
            entity.HasIndex(e => new { e.OrganizationId, e.SourceType, e.SourceId, e.CreatedAt, e.TriggerRecordId }).HasDatabaseName("report_generation_triggers_source");
        });

        modelBuilder.Entity<ReportProjectTemplateOverrideEntity>(entity =>
        {
            entity.ToTable("report_project_template_overrides", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_report_project_template_overrides_1", "template_version > 0");
            });
        });

        modelBuilder.Entity<ReportSnapshotEntity>(entity =>
        {
            entity.Property(e => e.Expired).HasDefaultValueSql("0");
            entity.ToTable("report_snapshots", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_report_snapshots_1", "byte_length > 0");
                tableBuilder.HasCheckConstraint("ck_report_snapshots_2", "highest_sensitivity IN ('public', 'internal', 'confidential')");
                tableBuilder.HasCheckConstraint("ck_report_snapshots_3", "expired IN (0, 1)");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.SnapshotId });
            entity.HasIndex(e => new { e.Expired, e.ExpiresAt, e.OrganizationId, e.GenerationId }).HasDatabaseName("report_snapshots_expiry");
        });

        modelBuilder.Entity<ReportSourceReferenceEntity>(entity =>
        {
            entity.HasIndex(e => new { e.OrganizationId, e.GenerationId, e.CreatedAt, e.ReferenceId }).HasDatabaseName("report_source_references_generation");
        });

        modelBuilder.Entity<ReportTemplateVersionEntity>(entity =>
        {
            entity.ToTable("report_template_versions", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_report_template_versions_1", "version > 0");
                tableBuilder.HasCheckConstraint("ck_report_template_versions_2", "status IN ('draft', 'published', 'archived')");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.TemplateKey, e.Status, e.Version }).HasDatabaseName("report_template_versions_org_status");
        });

        modelBuilder.Entity<ReportTemplateEntity>(entity =>
        {
        });

        modelBuilder.Entity<ReportTriggerRejectedAuditOutboxEntity>(entity =>
        {
            entity.HasIndex(e => new { e.CreatedAt, e.OrganizationId, e.EventId }).HasDatabaseName("report_trigger_rejected_audit_pending");
        });

        modelBuilder.Entity<ReportingCleanupStateEntity>(entity =>
        {
            entity.ToTable("reporting_cleanup_state", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_reporting_cleanup_state_1", "id = 1");
            });
        });
    }

    internal static readonly string[] SqliteSchemaExtensions =
    [
        "CREATE TRIGGER report_definition_versions_draft_insert\nBEFORE INSERT ON report_definition_versions\nWHEN NEW.status <> 'draft' OR NEW.published_at IS NOT NULL\nBEGIN\n    SELECT RAISE(ABORT, 'new report definition versions must start as drafts');\nEND",
        "CREATE TRIGGER report_definition_versions_no_draft_rollback\nBEFORE UPDATE OF status ON report_definition_versions\nWHEN NEW.status = 'draft' AND OLD.status <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'published report definition version cannot return to draft');\nEND",
        "CREATE TRIGGER report_definition_versions_published_delete\nBEFORE DELETE ON report_definition_versions\nWHEN OLD.published_at IS NOT NULL\nBEGIN\n    SELECT RAISE(ABORT, 'published report definition version is immutable');\nEND",
        "CREATE TRIGGER report_definition_versions_published_immutable\nBEFORE UPDATE OF organization_id, report_key, version, definition_json\nON report_definition_versions\nWHEN OLD.published_at IS NOT NULL\nBEGIN\n    SELECT RAISE(ABORT, 'published report definition version is immutable');\nEND",
        "CREATE TRIGGER report_template_versions_draft_insert\nBEFORE INSERT ON report_template_versions\nWHEN NEW.status <> 'draft' OR NEW.published_at IS NOT NULL\nBEGIN\n    SELECT RAISE(ABORT, 'new report template versions must start as drafts');\nEND",
        "CREATE TRIGGER report_template_versions_no_draft_rollback\nBEFORE UPDATE OF status ON report_template_versions\nWHEN NEW.status = 'draft' AND OLD.status <> 'draft'\nBEGIN\n    SELECT RAISE(ABORT, 'published report template version cannot return to draft');\nEND",
        "CREATE TRIGGER report_template_versions_published_delete\nBEFORE DELETE ON report_template_versions\nWHEN OLD.published_at IS NOT NULL\nBEGIN\n    SELECT RAISE(ABORT, 'published report template version is immutable');\nEND",
        "CREATE TRIGGER report_template_versions_published_immutable\nBEFORE UPDATE OF organization_id, template_key, version, template_json\nON report_template_versions\nWHEN OLD.published_at IS NOT NULL\nBEGIN\n    SELECT RAISE(ABORT, 'published report template version is immutable');\nEND",
    ];
}
