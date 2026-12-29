using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Email.Data.Migrations;

[DbContext(typeof(EmailDbContext))]
[Migration("20261228000031_EmailFoundation")]
public sealed class EmailFoundation : Migration
{
    public const string MigrationId = "20261228000031_EmailFoundation";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE IF NOT EXISTS schema_migrations (
                version INTEGER PRIMARY KEY,
                name TEXT NOT NULL,
                applied_at TEXT NOT NULL
            );

            INSERT OR IGNORE INTO schema_migrations (version, name, applied_at)
            VALUES (1, 'email_foundation', strftime('%Y-%m-%dT%H:%M:%fZ', 'now'));

            CREATE TABLE IF NOT EXISTS email_connections (
                organization_id TEXT NOT NULL CHECK (length(organization_id) BETWEEN 1 AND 128),
                connection_id TEXT NOT NULL CHECK (length(connection_id) BETWEEN 1 AND 128),
                name TEXT NOT NULL CHECK (length(name) BETWEEN 1 AND 120),
                provider_kind TEXT NOT NULL CHECK (
                    provider_kind IN ('local_smtp_imap', 'gmail', 'microsoft_graph')),
                status TEXT NOT NULL CHECK (
                    status IN ('pending', 'active', 'needs_reauth', 'disabled', 'revoked')),
                config_json TEXT NOT NULL CHECK (
                    length(config_json) > 0
                    AND length(CAST(config_json AS BLOB)) <= 8192),
                secret_reference TEXT NOT NULL CHECK (
                    secret_reference LIKE 'vault://email/%'),
                granted_scopes_json TEXT NOT NULL CHECK (
                    length(granted_scopes_json) <= 4096),
                capabilities_json TEXT NOT NULL CHECK (
                    length(capabilities_json) <= 4096),
                account_label TEXT NULL CHECK (
                    account_label IS NULL OR length(account_label) BETWEEN 1 AND 200),
                version INTEGER NOT NULL CHECK (version > 0),
                verified_at TEXT NULL,
                last_verified_at TEXT NULL,
                last_error_code TEXT NULL CHECK (
                    last_error_code IS NULL OR (
                        length(last_error_code) BETWEEN 1 AND 64
                        AND last_error_code NOT GLOB '*[^a-zA-Z0-9_.:-]*')),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                revoked_at TEXT NULL,
                PRIMARY KEY (organization_id, connection_id),
                CHECK (
                    (status = 'revoked' AND revoked_at IS NOT NULL)
                    OR (status <> 'revoked' AND revoked_at IS NULL)),
                CHECK (status <> 'active' OR verified_at IS NOT NULL)
            );
            CREATE UNIQUE INDEX IF NOT EXISTS email_connections_org_name
                ON email_connections (organization_id, name COLLATE NOCASE);
            CREATE INDEX IF NOT EXISTS email_connections_org_status
                ON email_connections (organization_id, status, updated_at, connection_id);

            CREATE TABLE IF NOT EXISTS email_connection_grants (
                organization_id TEXT NOT NULL CHECK (length(organization_id) BETWEEN 1 AND 128),
                grant_id TEXT NOT NULL CHECK (length(grant_id) BETWEEN 1 AND 128),
                connection_id TEXT NOT NULL,
                project_id TEXT NOT NULL CHECK (length(project_id) BETWEEN 1 AND 128),
                operations_json TEXT NOT NULL CHECK (
                    length(operations_json) > 2 AND length(operations_json) <= 256),
                status TEXT NOT NULL CHECK (status IN ('active', 'revoked')),
                version INTEGER NOT NULL CHECK (version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                revoked_at TEXT NULL,
                PRIMARY KEY (organization_id, grant_id),
                CHECK (
                    (status = 'revoked' AND revoked_at IS NOT NULL)
                    OR (status <> 'revoked' AND revoked_at IS NULL))
            );
            CREATE UNIQUE INDEX IF NOT EXISTS email_connection_grants_active_unique
                ON email_connection_grants (organization_id, connection_id, project_id)
                WHERE status = 'active';
            CREATE INDEX IF NOT EXISTS email_connection_grants_org_connection
                ON email_connection_grants (organization_id, connection_id, status, updated_at);

            CREATE TABLE IF NOT EXISTS email_idempotency (
                organization_id TEXT NOT NULL CHECK (length(organization_id) BETWEEN 1 AND 128),
                route TEXT NOT NULL CHECK (length(route) BETWEEN 1 AND 256),
                idempotency_key TEXT NOT NULL CHECK (length(idempotency_key) BETWEEN 1 AND 128),
                request_fingerprint TEXT NOT NULL CHECK (
                    length(request_fingerprint) = 64
                    AND request_fingerprint NOT GLOB '*[^0-9a-f]*'),
                response_status INTEGER NOT NULL CHECK (response_status BETWEEN 100 AND 599),
                response_content_type TEXT NOT NULL CHECK (
                    length(response_content_type) BETWEEN 1 AND 128),
                response_location TEXT NULL,
                response_body TEXT NULL CHECK (
                    response_body IS NULL OR length(CAST(response_body AS BLOB)) <= 131072),
                resource_id TEXT NULL,
                created_at TEXT NOT NULL,
                expires_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, route, idempotency_key)
            );
            CREATE INDEX IF NOT EXISTS email_idempotency_expires
                ON email_idempotency (expires_at);
            CREATE INDEX IF NOT EXISTS email_idempotency_org_created
                ON email_idempotency (organization_id, created_at);
            
            """);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("StoryForge EF Core migrations are forward-only.");

    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        // Runtime migrations execute the reviewed SQL above. The context model
        // is defined by EmailDbContext configurations.
    }
}
