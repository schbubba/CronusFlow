namespace StoryForge.Email;

public sealed partial class EmailStore
{
    private sealed record Migration(int Version, string Name, string Sql);

    private static readonly Migration[] Migrations =
    [
        new(
            1,
            "email_foundation",
            """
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
            """),
        new(
            2,
            "email_drafts_approvals_outbox",
            """
            CREATE TABLE IF NOT EXISTS email_drafts (
                organization_id TEXT NOT NULL CHECK (length(organization_id) BETWEEN 1 AND 128),
                draft_id TEXT NOT NULL CHECK (length(draft_id) BETWEEN 1 AND 128),
                project_id TEXT NOT NULL CHECK (length(project_id) BETWEEN 1 AND 128),
                connection_id TEXT NOT NULL CHECK (length(connection_id) BETWEEN 1 AND 128),
                run_id TEXT NULL,
                step_id TEXT NULL,
                operation_id TEXT NULL,
                work_item_id TEXT NULL,
                status TEXT NOT NULL CHECK (status IN (
                    'draft', 'pending_approval', 'approved', 'queued', 'sending',
                    'sent', 'failed', 'rejected', 'cancelled', 'expired', 'unknown')),
                current_version INTEGER NOT NULL CHECK (current_version > 0),
                current_content_hash TEXT NOT NULL CHECK (
                    length(current_content_hash) = 64
                    AND current_content_hash NOT GLOB '*[^0-9a-f]*'),
                version INTEGER NOT NULL CHECK (version > 0),
                created_by_user_id TEXT NOT NULL CHECK (length(created_by_user_id) BETWEEN 1 AND 128),
                created_by_service_identity_id TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                expires_at TEXT NOT NULL,
                content_purged_at TEXT NULL,
                PRIMARY KEY (organization_id, draft_id),
                FOREIGN KEY (organization_id, connection_id)
                    REFERENCES email_connections (organization_id, connection_id)
            );
            CREATE INDEX IF NOT EXISTS email_drafts_org_project_status
                ON email_drafts (organization_id, project_id, status, updated_at, draft_id);
            CREATE INDEX IF NOT EXISTS email_drafts_org_connection
                ON email_drafts (organization_id, connection_id, status);

            CREATE TABLE IF NOT EXISTS email_draft_versions (
                organization_id TEXT NOT NULL,
                draft_id TEXT NOT NULL,
                draft_version INTEGER NOT NULL CHECK (draft_version > 0),
                connection_id TEXT NOT NULL,
                sender_identity TEXT NOT NULL CHECK (length(sender_identity) BETWEEN 1 AND 320),
                run_id TEXT NULL,
                step_id TEXT NULL,
                operation_id TEXT NULL,
                work_item_id TEXT NULL,
                subject TEXT NOT NULL CHECK (length(subject) BETWEEN 1 AND 200),
                body_text TEXT NOT NULL CHECK (
                    length(CAST(body_text AS BLOB)) BETWEEN 1 AND 65536),
                to_json TEXT NOT NULL CHECK (length(to_json) <= 8192),
                cc_json TEXT NOT NULL CHECK (length(cc_json) <= 8192),
                bcc_json TEXT NOT NULL CHECK (length(bcc_json) <= 8192),
                attachments_json TEXT NOT NULL CHECK (length(attachments_json) <= 32768),
                content_hash TEXT NOT NULL CHECK (
                    length(content_hash) = 64
                    AND content_hash NOT GLOB '*[^0-9a-f]*'),
                created_by_user_id TEXT NOT NULL CHECK (length(created_by_user_id) BETWEEN 1 AND 128),
                created_by_service_identity_id TEXT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, draft_id, draft_version),
                FOREIGN KEY (organization_id, draft_id)
                    REFERENCES email_drafts (organization_id, draft_id)
            );

            CREATE TABLE IF NOT EXISTS email_draft_approvals (
                organization_id TEXT NOT NULL,
                approval_id TEXT NOT NULL CHECK (length(approval_id) BETWEEN 1 AND 128),
                draft_id TEXT NOT NULL,
                draft_version INTEGER NOT NULL CHECK (draft_version > 0),
                content_hash TEXT NOT NULL CHECK (
                    length(content_hash) = 64
                    AND content_hash NOT GLOB '*[^0-9a-f]*'),
                decision TEXT NOT NULL CHECK (decision IN ('approved', 'rejected')),
                actor_user_id TEXT NOT NULL CHECK (length(actor_user_id) BETWEEN 1 AND 128),
                note TEXT NULL CHECK (note IS NULL OR length(note) <= 500),
                decided_at TEXT NOT NULL,
                expires_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, approval_id),
                UNIQUE (organization_id, draft_id, draft_version),
                FOREIGN KEY (organization_id, draft_id)
                    REFERENCES email_drafts (organization_id, draft_id)
            );

            CREATE TABLE IF NOT EXISTS email_send_outbox (
                organization_id TEXT NOT NULL,
                send_id TEXT NOT NULL CHECK (length(send_id) BETWEEN 1 AND 128),
                draft_id TEXT NOT NULL,
                draft_version INTEGER NOT NULL CHECK (draft_version > 0),
                content_hash TEXT NOT NULL CHECK (
                    length(content_hash) = 64
                    AND content_hash NOT GLOB '*[^0-9a-f]*'),
                connection_id TEXT NOT NULL,
                idempotency_key TEXT NOT NULL CHECK (length(idempotency_key) BETWEEN 1 AND 256),
                approval_id TEXT NOT NULL,
                approver_user_id TEXT NOT NULL CHECK (length(approver_user_id) BETWEEN 1 AND 128),
                status TEXT NOT NULL CHECK (status IN (
                    'pending', 'dispatching', 'succeeded', 'failed', 'unknown', 'cancelled')),
                handoff_phase TEXT NOT NULL CHECK (handoff_phase IN (
                    'none', 'handoff_started', 'provider_accepted', 'provider_rejected')),
                handoff_started_at TEXT NULL,
                attempts INTEGER NOT NULL CHECK (attempts >= 0),
                max_attempts INTEGER NOT NULL CHECK (max_attempts BETWEEN 1 AND 20),
                lease_owner TEXT NULL,
                lease_expires_at TEXT NULL,
                next_attempt_at TEXT NOT NULL,
                last_error_code TEXT NULL CHECK (
                    last_error_code IS NULL OR length(last_error_code) BETWEEN 1 AND 64),
                last_error TEXT NULL CHECK (last_error IS NULL OR length(last_error) <= 500),
                provider_message_id TEXT NULL CHECK (
                    provider_message_id IS NULL OR length(provider_message_id) <= 256),
                provider_thread_id TEXT NULL CHECK (
                    provider_thread_id IS NULL OR length(provider_thread_id) <= 256),
                rfc_message_id TEXT NULL CHECK (
                    rfc_message_id IS NULL OR length(rfc_message_id) <= 512),
                sent_marker TEXT NOT NULL CHECK (length(sent_marker) BETWEEN 1 AND 160),
                accepted_at TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                completed_at TEXT NULL,
                failure_entered_at TEXT NULL,
                PRIMARY KEY (organization_id, send_id),
                UNIQUE (organization_id, connection_id, idempotency_key),
                FOREIGN KEY (organization_id, draft_id)
                    REFERENCES email_drafts (organization_id, draft_id),
                FOREIGN KEY (organization_id, approval_id)
                    REFERENCES email_draft_approvals (organization_id, approval_id)
            );
            CREATE INDEX IF NOT EXISTS email_send_outbox_org_status
                ON email_send_outbox (organization_id, status, next_attempt_at, send_id);
            CREATE INDEX IF NOT EXISTS email_send_outbox_org_draft
                ON email_send_outbox (organization_id, draft_id, status);

            CREATE TABLE IF NOT EXISTS email_send_exceptions (
                organization_id TEXT NOT NULL,
                exception_id TEXT NOT NULL CHECK (length(exception_id) BETWEEN 1 AND 128),
                send_id TEXT NOT NULL,
                connection_id TEXT NOT NULL,
                status TEXT NOT NULL CHECK (status IN ('open', 'resolved')),
                reason_code TEXT NOT NULL CHECK (length(reason_code) BETWEEN 1 AND 64),
                detail TEXT NULL CHECK (detail IS NULL OR length(detail) <= 500),
                retryable INTEGER NOT NULL CHECK (retryable IN (0, 1)),
                resolution_note TEXT NULL CHECK (resolution_note IS NULL OR length(resolution_note) <= 500),
                resolved_by_user_id TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                resolved_at TEXT NULL,
                PRIMARY KEY (organization_id, exception_id),
                FOREIGN KEY (organization_id, send_id)
                    REFERENCES email_send_outbox (organization_id, send_id),
                CHECK (
                    (status = 'resolved' AND resolved_at IS NOT NULL)
                    OR (status = 'open' AND resolved_at IS NULL))
            );
            CREATE UNIQUE INDEX IF NOT EXISTS email_send_exceptions_open_unique
                ON email_send_exceptions (organization_id, send_id)
                WHERE status = 'open';
            CREATE INDEX IF NOT EXISTS email_send_exceptions_org_status
                ON email_send_exceptions (organization_id, status, created_at, exception_id);
            """),
    ];
}
