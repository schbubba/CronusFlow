using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Operations.Data.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("20261228000016_OperationsCalendarsAndRisk")]
public sealed class OperationsCalendarsAndRisk : Migration
{
    public const string MigrationId = "20261228000016_OperationsCalendarsAndRisk";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""

            CREATE TABLE IF NOT EXISTS organization_time_zones (
                organization_id TEXT PRIMARY KEY,
                time_zone TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                updated_by_user_id TEXT NULL
            );
            CREATE TABLE IF NOT EXISTS calendars (
                calendar_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                name TEXT NOT NULL,
                description TEXT NULL,
                time_zone TEXT NOT NULL,
                weekly_windows_json TEXT NOT NULL,
                date_overrides_json TEXT NOT NULL DEFAULT '[]',
                dated_exceptions_json TEXT NOT NULL DEFAULT '[]',
                closures_json TEXT NOT NULL DEFAULT '[]',
                version INTEGER NOT NULL CHECK (version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS calendars_org_name
                ON calendars (organization_id, name COLLATE NOCASE, calendar_id);
            CREATE TABLE IF NOT EXISTS commitment_risk_policies (
                organization_id TEXT NOT NULL,
                operation_type_key TEXT NOT NULL,
                at_risk_lead_seconds INTEGER NOT NULL CHECK (at_risk_lead_seconds BETWEEN 0 AND 2592000),
                require_incomplete_work INTEGER NOT NULL CHECK (require_incomplete_work IN (0, 1)),
                updated_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, operation_type_key)
            );
            ALTER TABLE commitments ADD COLUMN calendar_id TEXT NULL;
            ALTER TABLE commitments ADD COLUMN deadline_kind TEXT NOT NULL DEFAULT 'fixed'
                CHECK (deadline_kind IN ('fixed', 'business_days', 'business_hours'));
            ALTER TABLE commitments ADD COLUMN deadline_amount INTEGER NULL
                CHECK (deadline_amount IS NULL OR deadline_amount > 0);
            ALTER TABLE commitments ADD COLUMN deadline_anchor_at TEXT NULL;
            CREATE INDEX IF NOT EXISTS commitments_org_calendar
                ON commitments (organization_id, calendar_id);
            CREATE TABLE IF NOT EXISTS commitment_breaches (
                commitment_id TEXT PRIMARY KEY,
                organization_id TEXT NOT NULL,
                operation_id TEXT NOT NULL,
                due_at TEXT NOT NULL,
                breached_at TEXT NOT NULL,
                reason_code TEXT NOT NULL,
                condition_key TEXT NOT NULL,
                created_at TEXT NOT NULL
            );
            CREATE INDEX IF NOT EXISTS commitment_breaches_org
                ON commitment_breaches (organization_id, breached_at, commitment_id);
            INSERT OR IGNORE INTO schema_migrations (version, name, applied_at)
            VALUES (11, 'operations_calendars_and_risk', '2026-12-28T00:00:00.0000000+00:00');

            """);
    }
}
