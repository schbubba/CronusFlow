using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace StoryForge.Email.Data.Migrations;

[DbContext(typeof(EmailDbContext))]
[Migration("20261228000033_EmailInboundIngestion")]
public sealed class EmailInboundIngestion : Migration
{
    public const string MigrationId = "20261228000033_EmailInboundIngestion";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            INSERT OR IGNORE INTO schema_migrations (version, name, applied_at)
            VALUES (3, 'email_inbound_ingestion', strftime('%Y-%m-%dT%H:%M:%fZ', 'now'));

            CREATE TABLE IF NOT EXISTS email_inbound_bindings (
                organization_id TEXT NOT NULL CHECK (length(organization_id) BETWEEN 1 AND 128),
                binding_id TEXT NOT NULL CHECK (length(binding_id) BETWEEN 1 AND 128),
                connection_id TEXT NOT NULL CHECK (length(connection_id) BETWEEN 1 AND 128),
                name TEXT NOT NULL CHECK (length(name) BETWEEN 1 AND 120),
                project_id TEXT NOT NULL CHECK (length(project_id) BETWEEN 1 AND 128),
                workflow_id TEXT NOT NULL CHECK (length(workflow_id) BETWEEN 1 AND 128),
                workflow_version TEXT NOT NULL CHECK (length(workflow_version) BETWEEN 1 AND 64),
                service_identity_id TEXT NOT NULL CHECK (length(service_identity_id) BETWEEN 1 AND 128),
                mapping_json TEXT NOT NULL CHECK (
                    length(mapping_json) > 2 AND length(CAST(mapping_json AS BLOB)) <= 16384),
                sender_allowlist_json TEXT NOT NULL CHECK (
                    length(sender_allowlist_json) > 2 AND length(sender_allowlist_json) <= 8192),
                sender_auth_policy TEXT NOT NULL CHECK (length(sender_auth_policy) BETWEEN 1 AND 64),
                max_message_bytes INTEGER NOT NULL CHECK (
                    max_message_bytes BETWEEN 262144 AND 1048576),
                max_messages_per_poll INTEGER NOT NULL CHECK (max_messages_per_poll BETWEEN 1 AND 50),
                processing_interval_seconds INTEGER NOT NULL CHECK (
                    processing_interval_seconds BETWEEN 60 AND 3600),
                status TEXT NOT NULL CHECK (status IN ('active', 'disabled')),
                version INTEGER NOT NULL CHECK (version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, binding_id),
                UNIQUE (organization_id, name COLLATE NOCASE),
                FOREIGN KEY (organization_id, connection_id)
                    REFERENCES email_connections (organization_id, connection_id)
            );
            CREATE UNIQUE INDEX IF NOT EXISTS email_inbound_bindings_active_unique
                ON email_inbound_bindings (organization_id, connection_id)
                WHERE status = 'active';
            CREATE INDEX IF NOT EXISTS email_inbound_bindings_org_status
                ON email_inbound_bindings (organization_id, status, updated_at);

            CREATE TABLE IF NOT EXISTS email_inbound_cursors (
                organization_id TEXT NOT NULL,
                binding_id TEXT NOT NULL,
                connection_id TEXT NOT NULL,
                mailbox_key TEXT NOT NULL CHECK (length(mailbox_key) BETWEEN 1 AND 256),
                provider_cursor_json TEXT NOT NULL CHECK (
                    length(provider_cursor_json) <= 8192),
                uid_validity INTEGER NOT NULL DEFAULT 0 CHECK (uid_validity >= 0),
                last_uid INTEGER NOT NULL DEFAULT 0 CHECK (last_uid >= 0),
                last_poll_at TEXT NULL,
                last_success_at TEXT NULL,
                last_error_code TEXT NULL CHECK (
                    last_error_code IS NULL OR length(last_error_code) <= 64),
                version INTEGER NOT NULL CHECK (version > 0),
                updated_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, binding_id),
                UNIQUE (organization_id, connection_id, mailbox_key),
                FOREIGN KEY (organization_id, binding_id)
                    REFERENCES email_inbound_bindings (organization_id, binding_id)
            );

            CREATE TABLE IF NOT EXISTS email_inbound_receipts (
                organization_id TEXT NOT NULL,
                receipt_id TEXT NOT NULL CHECK (length(receipt_id) BETWEEN 1 AND 128),
                connection_id TEXT NOT NULL,
                binding_id TEXT NOT NULL,
                mailbox_key TEXT NOT NULL,
                provider_message_id TEXT NOT NULL CHECK (length(provider_message_id) BETWEEN 1 AND 512),
                rfc_message_id TEXT NULL CHECK (
                    rfc_message_id IS NULL OR length(rfc_message_id) <= 512),
                payload_hash TEXT NOT NULL CHECK (
                    length(payload_hash) = 64
                    AND payload_hash NOT GLOB '*[^0-9a-f]*'),
                sender_auth_result TEXT NOT NULL CHECK (
                    sender_auth_result IN ('pass', 'fail', 'unavailable')),
                sender_auth_evidence TEXT NOT NULL CHECK (
                    length(sender_auth_evidence) BETWEEN 1 AND 128),
                status TEXT NOT NULL CHECK (
                    status IN ('accepted', 'duplicate', 'rejected', 'quarantined')),
                reason_code TEXT NULL CHECK (
                    reason_code IS NULL OR length(reason_code) <= 64),
                trigger_id TEXT NULL,
                review_note TEXT NULL CHECK (
                    review_note IS NULL OR length(review_note) <= 500),
                reviewed_by_user_id TEXT NULL CHECK (
                    reviewed_by_user_id IS NULL OR length(reviewed_by_user_id) <= 128),
                reviewed_at TEXT NULL,
                received_at TEXT NOT NULL,
                expires_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, receipt_id),
                FOREIGN KEY (organization_id, binding_id)
                    REFERENCES email_inbound_bindings (organization_id, binding_id)
            );
            CREATE INDEX IF NOT EXISTS email_inbound_receipts_org_status
                ON email_inbound_receipts (organization_id, status, received_at DESC, receipt_id);
            CREATE INDEX IF NOT EXISTS email_inbound_receipts_identity
                ON email_inbound_receipts (organization_id, connection_id, mailbox_key, provider_message_id, received_at DESC);
            CREATE INDEX IF NOT EXISTS email_inbound_receipts_rfc
                ON email_inbound_receipts (organization_id, connection_id, rfc_message_id, payload_hash);
            CREATE INDEX IF NOT EXISTS email_inbound_receipts_expires
                ON email_inbound_receipts (expires_at);

            CREATE TABLE IF NOT EXISTS email_trigger_jobs (
                organization_id TEXT NOT NULL,
                trigger_id TEXT NOT NULL CHECK (length(trigger_id) BETWEEN 1 AND 128),
                receipt_id TEXT NOT NULL,
                binding_id TEXT NOT NULL,
                project_id TEXT NOT NULL,
                workflow_id TEXT NOT NULL,
                workflow_version TEXT NOT NULL,
                service_identity_id TEXT NOT NULL,
                request_key TEXT NOT NULL CHECK (length(request_key) BETWEEN 1 AND 200),
                mapped_inputs_json TEXT NOT NULL CHECK (
                    length(mapped_inputs_json) > 1 AND length(CAST(mapped_inputs_json AS BLOB)) <= 16384),
                status TEXT NOT NULL CHECK (status IN ('pending', 'dispatching', 'succeeded', 'failed')),
                attempts INTEGER NOT NULL CHECK (attempts >= 0),
                max_attempts INTEGER NOT NULL CHECK (max_attempts BETWEEN 1 AND 5),
                lease_owner TEXT NULL,
                lease_expires_at TEXT NULL,
                next_attempt_at TEXT NOT NULL,
                run_id TEXT NULL,
                last_error_code TEXT NULL CHECK (
                    last_error_code IS NULL OR length(last_error_code) <= 64),
                last_error TEXT NULL CHECK (last_error IS NULL OR length(last_error) <= 500),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                completed_at TEXT NULL,
                expires_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, trigger_id),
                UNIQUE (organization_id, request_key),
                FOREIGN KEY (organization_id, receipt_id)
                    REFERENCES email_inbound_receipts (organization_id, receipt_id),
                FOREIGN KEY (organization_id, binding_id)
                    REFERENCES email_inbound_bindings (organization_id, binding_id)
            );
            CREATE INDEX IF NOT EXISTS email_trigger_jobs_org_status
                ON email_trigger_jobs (organization_id, status, next_attempt_at, trigger_id);
            CREATE INDEX IF NOT EXISTS email_trigger_jobs_expires
                ON email_trigger_jobs (expires_at);
            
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
