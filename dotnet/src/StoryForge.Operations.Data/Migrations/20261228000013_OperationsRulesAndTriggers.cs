using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Operations.Data.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("20261228000013_OperationsRulesAndTriggers")]
public sealed class OperationsRulesAndTriggers : Migration
{
    public const string MigrationId = "20261228000013_OperationsRulesAndTriggers";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""

            CREATE TABLE IF NOT EXISTS rules (
                rule_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                owner_user_id TEXT NULL,
                name TEXT NOT NULL,
                description TEXT NULL,
                status TEXT NOT NULL CHECK (status IN ('enabled', 'disabled')),
                current_version INTEGER NOT NULL CHECK (current_version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS rules_org_updated
                ON rules (organization_id, updated_at DESC, rule_id);

            CREATE TABLE IF NOT EXISTS rule_versions (
                organization_id TEXT NOT NULL,
                rule_id TEXT NOT NULL,
                version INTEGER NOT NULL CHECK (version > 0),
                name TEXT NOT NULL,
                description TEXT NULL,
                trigger_json TEXT NOT NULL,
                conditions_json TEXT NOT NULL,
                actions_json TEXT NOT NULL,
                automation_identity_id TEXT NOT NULL,
                catalogue_version TEXT NOT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, rule_id, version)
            );
            CREATE TRIGGER IF NOT EXISTS rule_versions_immutable
            BEFORE UPDATE ON rule_versions
            BEGIN
                SELECT RAISE(ABORT, 'rule version is immutable');
            END;
            CREATE TRIGGER IF NOT EXISTS rule_versions_append_only
            BEFORE DELETE ON rule_versions
            WHEN NOT EXISTS (
                SELECT 1 FROM business_event_maintenance WHERE singleton = 1)
            BEGIN
                SELECT RAISE(ABORT, 'rule version is immutable');
            END;

            CREATE TABLE IF NOT EXISTS triggers (
                trigger_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                rule_id TEXT NOT NULL,
                rule_version INTEGER NOT NULL CHECK (rule_version > 0),
                kind TEXT NOT NULL CHECK (kind IN ('event', 'time')),
                enabled INTEGER NOT NULL DEFAULT 0 CHECK (enabled IN (0, 1)),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                UNIQUE (organization_id, rule_id, rule_version)
            );
            CREATE INDEX IF NOT EXISTS triggers_org_rule
                ON triggers (organization_id, rule_id, rule_version);
            CREATE INDEX IF NOT EXISTS triggers_org_enabled
                ON triggers (organization_id, enabled, trigger_id);
            INSERT OR IGNORE INTO schema_migrations (version, name, applied_at)
            VALUES (8, 'operations_rules_and_triggers', '2026-12-28T00:00:00.0000000+00:00');

            """);
    }
}
