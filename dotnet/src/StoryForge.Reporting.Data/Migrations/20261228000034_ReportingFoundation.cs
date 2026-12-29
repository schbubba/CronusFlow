using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Reporting.Data.Migrations;

[DbContext(typeof(ReportingDbContext))]
[Migration("20261228000034_ReportingFoundation")]
public sealed class ReportingFoundation : Migration
{
    public const string MigrationId = "20261228000034_ReportingFoundation";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
        
            CREATE TABLE IF NOT EXISTS schema_migrations (
                version INTEGER PRIMARY KEY,
                name TEXT NOT NULL,
                applied_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS report_definitions (
                organization_id TEXT NOT NULL,
                report_key TEXT NOT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                archived_at TEXT NULL,
                PRIMARY KEY (organization_id, report_key)
            );
            CREATE TABLE IF NOT EXISTS report_definition_versions (
                organization_id TEXT NOT NULL,
                report_key TEXT NOT NULL,
                version INTEGER NOT NULL CHECK (version > 0),
                status TEXT NOT NULL CHECK (status IN ('draft', 'published', 'archived')),
                definition_json TEXT NOT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                published_at TEXT NULL,
                archived_at TEXT NULL,
                PRIMARY KEY (organization_id, report_key, version)
            );
            CREATE INDEX IF NOT EXISTS report_definition_versions_org_status
                ON report_definition_versions (organization_id, report_key, status, version);
            CREATE TRIGGER IF NOT EXISTS report_definition_versions_draft_insert
            BEFORE INSERT ON report_definition_versions
            WHEN NEW.status <> 'draft' OR NEW.published_at IS NOT NULL
            BEGIN
                SELECT RAISE(ABORT, 'new report definition versions must start as drafts');
            END;
            CREATE TRIGGER IF NOT EXISTS report_definition_versions_published_immutable
            BEFORE UPDATE OF organization_id, report_key, version, definition_json
            ON report_definition_versions
            WHEN OLD.published_at IS NOT NULL
            BEGIN
                SELECT RAISE(ABORT, 'published report definition version is immutable');
            END;
            CREATE TRIGGER IF NOT EXISTS report_definition_versions_no_draft_rollback
            BEFORE UPDATE OF status ON report_definition_versions
            WHEN NEW.status = 'draft' AND OLD.status <> 'draft'
            BEGIN
                SELECT RAISE(ABORT, 'published report definition version cannot return to draft');
            END;
            CREATE TRIGGER IF NOT EXISTS report_definition_versions_published_delete
            BEFORE DELETE ON report_definition_versions
            WHEN OLD.published_at IS NOT NULL
            BEGIN
                SELECT RAISE(ABORT, 'published report definition version is immutable');
            END;

            CREATE TABLE IF NOT EXISTS report_templates (
                organization_id TEXT NOT NULL,
                template_key TEXT NOT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                archived_at TEXT NULL,
                PRIMARY KEY (organization_id, template_key)
            );
            CREATE TABLE IF NOT EXISTS report_template_versions (
                organization_id TEXT NOT NULL,
                template_key TEXT NOT NULL,
                version INTEGER NOT NULL CHECK (version > 0),
                status TEXT NOT NULL CHECK (status IN ('draft', 'published', 'archived')),
                template_json TEXT NOT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                published_at TEXT NULL,
                archived_at TEXT NULL,
                PRIMARY KEY (organization_id, template_key, version)
            );
            CREATE INDEX IF NOT EXISTS report_template_versions_org_status
                ON report_template_versions (organization_id, template_key, status, version);
            CREATE TRIGGER IF NOT EXISTS report_template_versions_draft_insert
            BEFORE INSERT ON report_template_versions
            WHEN NEW.status <> 'draft' OR NEW.published_at IS NOT NULL
            BEGIN
                SELECT RAISE(ABORT, 'new report template versions must start as drafts');
            END;
            CREATE TRIGGER IF NOT EXISTS report_template_versions_published_immutable
            BEFORE UPDATE OF organization_id, template_key, version, template_json
            ON report_template_versions
            WHEN OLD.published_at IS NOT NULL
            BEGIN
                SELECT RAISE(ABORT, 'published report template version is immutable');
            END;
            CREATE TRIGGER IF NOT EXISTS report_template_versions_no_draft_rollback
            BEFORE UPDATE OF status ON report_template_versions
            WHEN NEW.status = 'draft' AND OLD.status <> 'draft'
            BEGIN
                SELECT RAISE(ABORT, 'published report template version cannot return to draft');
            END;
            CREATE TRIGGER IF NOT EXISTS report_template_versions_published_delete
            BEFORE DELETE ON report_template_versions
            WHEN OLD.published_at IS NOT NULL
            BEGIN
                SELECT RAISE(ABORT, 'published report template version is immutable');
            END;

            CREATE TABLE IF NOT EXISTS report_generation_jobs (
                organization_id TEXT NOT NULL,
                generation_id TEXT NOT NULL,
                project_id TEXT NULL,
                report_key TEXT NOT NULL,
                definition_version INTEGER NOT NULL CHECK (definition_version > 0),
                template_key TEXT NOT NULL,
                template_version INTEGER NOT NULL CHECK (template_version > 0),
                format TEXT NOT NULL CHECK (format IN ('xlsx', 'docx', 'pdf')),
                idempotency_key TEXT NOT NULL,
                request_fingerprint TEXT NOT NULL,
                review_policy TEXT NOT NULL
                    CHECK (review_policy IN ('none', 'artifact_review_required')),
                state TEXT NOT NULL
                    CHECK (state IN ('queued', 'running', 'completed', 'failed', 'cancelled')),
                attempts INTEGER NOT NULL DEFAULT 0 CHECK (attempts >= 0),
                max_attempts INTEGER NOT NULL CHECK (max_attempts BETWEEN 1 AND 5),
                lease_owner TEXT NULL,
                lease_expires_at TEXT NULL,
                next_attempt_at TEXT NULL,
                error_code TEXT NULL,
                cancellation_requested INTEGER NOT NULL DEFAULT 0
                    CHECK (cancellation_requested IN (0, 1)),
                renderer_id TEXT NULL,
                renderer_version TEXT NULL,
                output_artifact_id TEXT NULL,
                output_artifact_version INTEGER NULL,
                output_sha256 TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                started_at TEXT NULL,
                completed_at TEXT NULL,
                terminal_at TEXT NULL,
                snapshot_expires_at TEXT NULL,
                snapshot_expired INTEGER NOT NULL DEFAULT 0
                    CHECK (snapshot_expired IN (0, 1)),
                PRIMARY KEY (organization_id, generation_id),
                UNIQUE (organization_id, idempotency_key)
            );
            CREATE INDEX IF NOT EXISTS report_generation_jobs_org_state
                ON report_generation_jobs (organization_id, state, created_at, generation_id);
            CREATE INDEX IF NOT EXISTS report_generation_jobs_lease
                ON report_generation_jobs (
                    organization_id, state, lease_expires_at, next_attempt_at);

            CREATE TABLE IF NOT EXISTS report_snapshots (
                organization_id TEXT NOT NULL,
                generation_id TEXT NOT NULL,
                snapshot_id TEXT NOT NULL,
                snapshot_bytes BLOB NOT NULL,
                byte_length INTEGER NOT NULL CHECK (byte_length > 0),
                sha256 TEXT NOT NULL,
                highest_sensitivity TEXT NOT NULL
                    CHECK (highest_sensitivity IN ('public', 'internal', 'confidential')),
                created_at TEXT NOT NULL,
                expires_at TEXT NULL,
                deleted_at TEXT NULL,
                expired INTEGER NOT NULL DEFAULT 0 CHECK (expired IN (0, 1)),
                PRIMARY KEY (organization_id, generation_id),
                UNIQUE (organization_id, snapshot_id)
            );
            CREATE INDEX IF NOT EXISTS report_snapshots_expiry
                ON report_snapshots (expired, expires_at, organization_id, generation_id);

            CREATE TABLE IF NOT EXISTS report_source_references (
                organization_id TEXT NOT NULL,
                reference_id TEXT NOT NULL,
                generation_id TEXT NOT NULL,
                source_type TEXT NOT NULL,
                source_id TEXT NOT NULL,
                source_version TEXT NULL,
                source_hash TEXT NULL,
                binding_id TEXT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, reference_id)
            );
            CREATE INDEX IF NOT EXISTS report_source_references_generation
                ON report_source_references (
                    organization_id, generation_id, created_at, reference_id);

            INSERT OR IGNORE INTO schema_migrations (version, name, applied_at)
            VALUES (1, 'reporting_foundation', '2026-12-28T00:00:00.0000000+00:00');

            """);
    }
}
