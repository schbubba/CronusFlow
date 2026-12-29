using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Operations.Data.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("20261228000007_OperationsDefinitionsAndCore")]
public sealed class OperationsDefinitionsAndCore : Migration
{
    public const string MigrationId = "20261228000007_OperationsDefinitionsAndCore";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""

            CREATE TABLE IF NOT EXISTS operation_type_versions (
                organization_id TEXT NOT NULL,
                type_key TEXT NOT NULL,
                version INTEGER NOT NULL CHECK (version > 0),
                label TEXT NOT NULL,
                description TEXT NULL,
                schema_json TEXT NOT NULL,
                state TEXT NOT NULL CHECK (state IN ('draft', 'published', 'disabled')),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                published_at TEXT NULL,
                disabled_at TEXT NULL,
                PRIMARY KEY (organization_id, type_key, version)
            );
            CREATE INDEX IF NOT EXISTS operation_type_versions_org_state
                ON operation_type_versions (organization_id, state, type_key, version);
            CREATE TRIGGER IF NOT EXISTS operation_type_versions_published_immutable
            BEFORE UPDATE OF label, description, schema_json ON operation_type_versions
            WHEN OLD.published_at IS NOT NULL
            BEGIN
                SELECT RAISE(ABORT, 'published operation type version is immutable');
            END;

            CREATE TABLE IF NOT EXISTS record_type_versions (
                organization_id TEXT NOT NULL,
                type_key TEXT NOT NULL,
                version INTEGER NOT NULL CHECK (version > 0),
                label TEXT NOT NULL,
                description TEXT NULL,
                schema_json TEXT NOT NULL,
                state TEXT NOT NULL CHECK (state IN ('draft', 'published', 'disabled')),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                published_at TEXT NULL,
                disabled_at TEXT NULL,
                PRIMARY KEY (organization_id, type_key, version)
            );
            CREATE INDEX IF NOT EXISTS record_type_versions_org_state
                ON record_type_versions (organization_id, state, type_key, version);
            CREATE TRIGGER IF NOT EXISTS record_type_versions_published_immutable
            BEFORE UPDATE OF label, description, schema_json ON record_type_versions
            WHEN OLD.published_at IS NOT NULL
            BEGIN
                SELECT RAISE(ABORT, 'published record type version is immutable');
            END;

            CREATE TABLE IF NOT EXISTS operations (
                operation_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                operation_type_key TEXT NOT NULL,
                operation_type_version INTEGER NOT NULL,
                title TEXT NOT NULL,
                description TEXT NULL,
                state TEXT NOT NULL,
                priority TEXT NOT NULL,
                coordinator_user_id TEXT NULL,
                party_id TEXT NULL,
                fields_json TEXT NOT NULL,
                outcome_code TEXT NULL,
                cancellation_reason_code TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                closed_at TEXT NULL,
                cancelled_at TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS operations_org_updated
                ON operations (organization_id, updated_at DESC, operation_id);
            CREATE INDEX IF NOT EXISTS operations_org_state
                ON operations (organization_id, state, operation_type_key);

            CREATE TABLE IF NOT EXISTS operation_links (
                organization_id TEXT NOT NULL,
                link_id TEXT NOT NULL,
                operation_id TEXT NOT NULL,
                source_type TEXT NOT NULL,
                source_id TEXT NOT NULL,
                target_type TEXT NOT NULL,
                target_id TEXT NOT NULL,
                relation TEXT NOT NULL,
                created_by_user_id TEXT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, link_id),
                UNIQUE (organization_id, operation_id, target_type, target_id, relation)
            );
            CREATE INDEX IF NOT EXISTS operation_links_org_operation
                ON operation_links (organization_id, operation_id, created_at, link_id);

            CREATE TABLE IF NOT EXISTS operation_timeline (
                sequence INTEGER PRIMARY KEY AUTOINCREMENT,
                timeline_id TEXT NOT NULL UNIQUE,
                organization_id TEXT NOT NULL,
                operation_id TEXT NULL,
                entity_type TEXT NOT NULL,
                entity_id TEXT NOT NULL,
                event_type TEXT NOT NULL,
                actor_type TEXT NOT NULL,
                actor_id TEXT NULL,
                summary_code TEXT NOT NULL,
                metadata_json TEXT NOT NULL,
                occurred_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS operation_timeline_org_operation
                ON operation_timeline (organization_id, operation_id, sequence);

            CREATE TABLE IF NOT EXISTS parties (
                party_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                display_name TEXT NOT NULL,
                kind TEXT NOT NULL CHECK (kind IN ('person', 'organization')),
                contact_reference TEXT NULL,
                linked_record_id TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS parties_org_name
                ON parties (organization_id, display_name, party_id);

            CREATE TABLE IF NOT EXISTS records (
                record_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                record_type_key TEXT NOT NULL,
                record_type_version INTEGER NOT NULL,
                operation_id TEXT NOT NULL,
                state TEXT NOT NULL,
                fields_json TEXT NOT NULL,
                owner_user_id TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS records_org_operation
                ON records (organization_id, operation_id, updated_at DESC, record_id);
            CREATE INDEX IF NOT EXISTS records_org_type
                ON records (organization_id, record_type_key, record_type_version);

            CREATE TABLE IF NOT EXISTS record_relations (
                organization_id TEXT NOT NULL,
                record_id TEXT NOT NULL,
                relation_name TEXT NOT NULL,
                target_type TEXT NOT NULL,
                target_id TEXT NOT NULL,
                target_type_key TEXT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, record_id, relation_name, target_type, target_id)
            );
            CREATE INDEX IF NOT EXISTS record_relations_org_target
                ON record_relations (organization_id, target_type, target_id);

            CREATE TABLE IF NOT EXISTS record_index (
                organization_id TEXT NOT NULL,
                record_id TEXT NOT NULL,
                field_name TEXT NOT NULL,
                value_text TEXT NOT NULL,
                PRIMARY KEY (organization_id, record_id, field_name)
            );
            CREATE INDEX IF NOT EXISTS record_index_org_field
                ON record_index (organization_id, field_name, value_text, record_id);

            CREATE TABLE IF NOT EXISTS commitments (
                commitment_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                operation_id TEXT NOT NULL,
                kind TEXT NOT NULL,
                title TEXT NULL,
                due_at TEXT NULL,
                service_window_start TEXT NULL,
                service_window_end TEXT NULL,
                time_zone TEXT NOT NULL,
                responsible_party_id TEXT NULL,
                state TEXT NOT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                fulfilled_at TEXT NULL,
                cancelled_at TEXT NULL,
                cancellation_reason_code TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS commitments_org_operation
                ON commitments (organization_id, operation_id, created_at, commitment_id);
            CREATE INDEX IF NOT EXISTS commitments_org_state
                ON commitments (organization_id, state, due_at);
            INSERT OR IGNORE INTO schema_migrations (version, name, applied_at)
            VALUES (2, 'operations_definitions_and_core', '2026-12-28T00:00:00.0000000+00:00');

            """);
    }
}
