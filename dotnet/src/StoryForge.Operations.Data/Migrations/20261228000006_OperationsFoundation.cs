using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Operations.Data.Migrations;

[DbContext(typeof(OperationsDbContext))]
[Migration("20261228000006_OperationsFoundation")]
public sealed class OperationsFoundation : Migration
{
    public const string MigrationId = "20261228000006_OperationsFoundation";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""

            CREATE TABLE IF NOT EXISTS schema_migrations (
                version INTEGER PRIMARY KEY,
                name TEXT NOT NULL,
                applied_at TEXT NOT NULL
            );

            CREATE TABLE IF NOT EXISTS operations_idempotency_keys (
                organization_id TEXT NOT NULL,
                idempotency_key TEXT NOT NULL,
                request_fingerprint TEXT NOT NULL,
                response_status INTEGER NOT NULL,
                response_content_type TEXT NULL,
                response_location TEXT NULL,
                response_body TEXT NULL,
                resource_id TEXT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, idempotency_key)
            );
            CREATE INDEX IF NOT EXISTS operations_idempotency_keys_created_at
                ON operations_idempotency_keys (created_at);
            INSERT OR IGNORE INTO schema_migrations (version, name, applied_at)
            VALUES (1, 'operations_foundation', '2026-12-28T00:00:00.0000000+00:00');

            """);
    }
}
