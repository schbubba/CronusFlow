using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Email.Data;

public sealed partial class EmailDbContext
{
    partial void ConfigureSchema(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<EmailConnectionGrantEntity>(entity =>
        {
            entity.ToTable("email_connection_grants", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_email_connection_grants_1", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_email_connection_grants_2", "length(grant_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_email_connection_grants_3", "length(project_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_email_connection_grants_4", "length(operations_json) > 2 AND length(operations_json) <= 256");
                tableBuilder.HasCheckConstraint("ck_email_connection_grants_5", "status IN ('active', 'revoked')");
                tableBuilder.HasCheckConstraint("ck_email_connection_grants_6", "version > 0");
                tableBuilder.HasCheckConstraint("ck_email_connection_grants_7", "(status = 'revoked' AND revoked_at IS NOT NULL) OR (status <> 'revoked' AND revoked_at IS NULL)");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.ConnectionId, e.ProjectId }).HasDatabaseName("email_connection_grants_active_unique").IsUnique().HasFilter("status = 'active'");
            entity.HasIndex(e => new { e.OrganizationId, e.ConnectionId, e.Status, e.UpdatedAt }).HasDatabaseName("email_connection_grants_org_connection");
        });

        modelBuilder.Entity<EmailConnectionEntity>(entity =>
        {
            entity.ToTable("email_connections", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_email_connections_1", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_email_connections_2", "length(connection_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_email_connections_3", "length(name) BETWEEN 1 AND 120");
                tableBuilder.HasCheckConstraint("ck_email_connections_4", "provider_kind IN ('local_smtp_imap', 'gmail', 'microsoft_graph')");
                tableBuilder.HasCheckConstraint("ck_email_connections_5", "status IN ('pending', 'active', 'needs_reauth', 'disabled', 'revoked')");
                tableBuilder.HasCheckConstraint("ck_email_connections_6", "length(config_json) > 0 AND length(CAST(config_json AS BLOB)) <= 8192");
                tableBuilder.HasCheckConstraint("ck_email_connections_7", "secret_reference LIKE 'vault://email/%'");
                tableBuilder.HasCheckConstraint("ck_email_connections_8", "length(granted_scopes_json) <= 4096");
                tableBuilder.HasCheckConstraint("ck_email_connections_9", "length(capabilities_json) <= 4096");
                tableBuilder.HasCheckConstraint("ck_email_connections_10", "account_label IS NULL OR length(account_label) BETWEEN 1 AND 200");
                tableBuilder.HasCheckConstraint("ck_email_connections_11", "version > 0");
                tableBuilder.HasCheckConstraint("ck_email_connections_12", "last_error_code IS NULL OR ( length(last_error_code) BETWEEN 1 AND 64 AND last_error_code NOT GLOB '*[^a-zA-Z0-9_.:-]*')");
                tableBuilder.HasCheckConstraint("ck_email_connections_13", "(status = 'revoked' AND revoked_at IS NOT NULL) OR (status <> 'revoked' AND revoked_at IS NULL)");
                tableBuilder.HasCheckConstraint("ck_email_connections_14", "status <> 'active' OR verified_at IS NOT NULL");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.Status, e.UpdatedAt, e.ConnectionId }).HasDatabaseName("email_connections_org_status");
        });

        modelBuilder.Entity<EmailDraftApprovalEntity>(entity =>
        {
            entity.ToTable("email_draft_approvals", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_email_draft_approvals_1", "length(approval_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_email_draft_approvals_2", "draft_version > 0");
                tableBuilder.HasCheckConstraint("ck_email_draft_approvals_3", "length(content_hash) = 64 AND content_hash NOT GLOB '*[^0-9a-f]*'");
                tableBuilder.HasCheckConstraint("ck_email_draft_approvals_4", "decision IN ('approved', 'rejected')");
                tableBuilder.HasCheckConstraint("ck_email_draft_approvals_5", "length(actor_user_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_email_draft_approvals_6", "note IS NULL OR length(note) <= 500");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.DraftId, e.DraftVersion });
            entity.HasOne<EmailDraftEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.DraftId }).OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<EmailDraftVersionEntity>(entity =>
        {
            entity.ToTable("email_draft_versions", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_email_draft_versions_1", "draft_version > 0");
                tableBuilder.HasCheckConstraint("ck_email_draft_versions_2", "length(sender_identity) BETWEEN 1 AND 320");
                tableBuilder.HasCheckConstraint("ck_email_draft_versions_3", "length(subject) BETWEEN 1 AND 200");
                tableBuilder.HasCheckConstraint("ck_email_draft_versions_4", "length(CAST(body_text AS BLOB)) BETWEEN 1 AND 65536");
                tableBuilder.HasCheckConstraint("ck_email_draft_versions_5", "length(to_json) <= 8192");
                tableBuilder.HasCheckConstraint("ck_email_draft_versions_6", "length(cc_json) <= 8192");
                tableBuilder.HasCheckConstraint("ck_email_draft_versions_7", "length(bcc_json) <= 8192");
                tableBuilder.HasCheckConstraint("ck_email_draft_versions_8", "length(attachments_json) <= 32768");
                tableBuilder.HasCheckConstraint("ck_email_draft_versions_9", "length(content_hash) = 64 AND content_hash NOT GLOB '*[^0-9a-f]*'");
                tableBuilder.HasCheckConstraint("ck_email_draft_versions_10", "length(created_by_user_id) BETWEEN 1 AND 128");
            });
            entity.HasOne<EmailDraftEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.DraftId }).OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<EmailDraftEntity>(entity =>
        {
            entity.ToTable("email_drafts", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_email_drafts_1", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_email_drafts_2", "length(draft_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_email_drafts_3", "length(project_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_email_drafts_4", "length(connection_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_email_drafts_5", "status IN ( 'draft', 'pending_approval', 'approved', 'queued', 'sending', 'sent', 'failed', 'rejected', 'cancelled', 'expired', 'unknown')");
                tableBuilder.HasCheckConstraint("ck_email_drafts_6", "current_version > 0");
                tableBuilder.HasCheckConstraint("ck_email_drafts_7", "length(current_content_hash) = 64 AND current_content_hash NOT GLOB '*[^0-9a-f]*'");
                tableBuilder.HasCheckConstraint("ck_email_drafts_8", "version > 0");
                tableBuilder.HasCheckConstraint("ck_email_drafts_9", "length(created_by_user_id) BETWEEN 1 AND 128");
            });
            entity.HasOne<EmailConnectionEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.ConnectionId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => new { e.OrganizationId, e.ConnectionId, e.Status }).HasDatabaseName("email_drafts_org_connection");
            entity.HasIndex(e => new { e.OrganizationId, e.ProjectId, e.Status, e.UpdatedAt, e.DraftId }).HasDatabaseName("email_drafts_org_project_status");
        });

        modelBuilder.Entity<EmailIdempotencyEntity>(entity =>
        {
            entity.ToTable("email_idempotency", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_email_idempotency_1", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_email_idempotency_2", "length(route) BETWEEN 1 AND 256");
                tableBuilder.HasCheckConstraint("ck_email_idempotency_3", "length(idempotency_key) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_email_idempotency_4", "length(request_fingerprint) = 64 AND request_fingerprint NOT GLOB '*[^0-9a-f]*'");
                tableBuilder.HasCheckConstraint("ck_email_idempotency_5", "response_status BETWEEN 100 AND 599");
                tableBuilder.HasCheckConstraint("ck_email_idempotency_6", "length(response_content_type) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_email_idempotency_7", "response_body IS NULL OR length(CAST(response_body AS BLOB)) <= 131072");
            });
            entity.HasIndex(e => e.ExpiresAt).HasDatabaseName("email_idempotency_expires");
            entity.HasIndex(e => new { e.OrganizationId, e.CreatedAt }).HasDatabaseName("email_idempotency_org_created");
        });

        modelBuilder.Entity<EmailInboundBindingEntity>(entity =>
        {
            entity.ToTable("email_inbound_bindings", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_email_inbound_bindings_1", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_email_inbound_bindings_2", "length(binding_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_email_inbound_bindings_3", "length(connection_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_email_inbound_bindings_4", "length(name) BETWEEN 1 AND 120");
                tableBuilder.HasCheckConstraint("ck_email_inbound_bindings_5", "length(project_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_email_inbound_bindings_6", "length(workflow_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_email_inbound_bindings_7", "length(workflow_version) BETWEEN 1 AND 64");
                tableBuilder.HasCheckConstraint("ck_email_inbound_bindings_8", "length(service_identity_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_email_inbound_bindings_9", "length(mapping_json) > 2 AND length(CAST(mapping_json AS BLOB)) <= 16384");
                tableBuilder.HasCheckConstraint("ck_email_inbound_bindings_10", "length(sender_allowlist_json) > 2 AND length(sender_allowlist_json) <= 8192");
                tableBuilder.HasCheckConstraint("ck_email_inbound_bindings_11", "length(sender_auth_policy) BETWEEN 1 AND 64");
                tableBuilder.HasCheckConstraint("ck_email_inbound_bindings_12", "max_message_bytes BETWEEN 262144 AND 1048576");
                tableBuilder.HasCheckConstraint("ck_email_inbound_bindings_13", "max_messages_per_poll BETWEEN 1 AND 50");
                tableBuilder.HasCheckConstraint("ck_email_inbound_bindings_14", "processing_interval_seconds BETWEEN 60 AND 3600");
                tableBuilder.HasCheckConstraint("ck_email_inbound_bindings_15", "status IN ('active', 'disabled')");
                tableBuilder.HasCheckConstraint("ck_email_inbound_bindings_16", "version > 0");
            });
            entity.HasOne<EmailConnectionEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.ConnectionId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => new { e.OrganizationId, e.ConnectionId }).HasDatabaseName("email_inbound_bindings_active_unique").IsUnique().HasFilter("status = 'active'");
            entity.HasIndex(e => new { e.OrganizationId, e.Status, e.UpdatedAt }).HasDatabaseName("email_inbound_bindings_org_status");
        });

        modelBuilder.Entity<EmailInboundCursorEntity>(entity =>
        {
            entity.Property(e => e.LastUid).HasDefaultValueSql("0");
            entity.Property(e => e.UidValidity).HasDefaultValueSql("0");
            entity.ToTable("email_inbound_cursors", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_email_inbound_cursors_1", "length(mailbox_key) BETWEEN 1 AND 256");
                tableBuilder.HasCheckConstraint("ck_email_inbound_cursors_2", "length(provider_cursor_json) <= 8192");
                tableBuilder.HasCheckConstraint("ck_email_inbound_cursors_3", "uid_validity >= 0");
                tableBuilder.HasCheckConstraint("ck_email_inbound_cursors_4", "last_uid >= 0");
                tableBuilder.HasCheckConstraint("ck_email_inbound_cursors_5", "last_error_code IS NULL OR length(last_error_code) <= 64");
                tableBuilder.HasCheckConstraint("ck_email_inbound_cursors_6", "version > 0");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.ConnectionId, e.MailboxKey });
            entity.HasOne<EmailInboundBindingEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.BindingId }).OnDelete(DeleteBehavior.NoAction);
        });

        modelBuilder.Entity<EmailInboundReceiptEntity>(entity =>
        {
            entity.ToTable("email_inbound_receipts", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_email_inbound_receipts_1", "length(receipt_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_email_inbound_receipts_2", "length(provider_message_id) BETWEEN 1 AND 512");
                tableBuilder.HasCheckConstraint("ck_email_inbound_receipts_3", "rfc_message_id IS NULL OR length(rfc_message_id) <= 512");
                tableBuilder.HasCheckConstraint("ck_email_inbound_receipts_4", "length(payload_hash) = 64 AND payload_hash NOT GLOB '*[^0-9a-f]*'");
                tableBuilder.HasCheckConstraint("ck_email_inbound_receipts_5", "sender_auth_result IN ('pass', 'fail', 'unavailable')");
                tableBuilder.HasCheckConstraint("ck_email_inbound_receipts_6", "length(sender_auth_evidence) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_email_inbound_receipts_7", "status IN ('accepted', 'duplicate', 'rejected', 'quarantined')");
                tableBuilder.HasCheckConstraint("ck_email_inbound_receipts_8", "reason_code IS NULL OR length(reason_code) <= 64");
                tableBuilder.HasCheckConstraint("ck_email_inbound_receipts_9", "review_note IS NULL OR length(review_note) <= 500");
                tableBuilder.HasCheckConstraint("ck_email_inbound_receipts_10", "reviewed_by_user_id IS NULL OR length(reviewed_by_user_id) <= 128");
            });
            entity.HasOne<EmailInboundBindingEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.BindingId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => e.ExpiresAt).HasDatabaseName("email_inbound_receipts_expires");
            entity.HasIndex(e => new { e.OrganizationId, e.ConnectionId, e.MailboxKey, e.ProviderMessageId, e.ReceivedAt }).HasDatabaseName("email_inbound_receipts_identity").IsDescending(false, false, false, false, true);
            entity.HasIndex(e => new { e.OrganizationId, e.Status, e.ReceivedAt, e.ReceiptId }).HasDatabaseName("email_inbound_receipts_org_status").IsDescending(false, false, true, false);
            entity.HasIndex(e => new { e.OrganizationId, e.ConnectionId, e.RfcMessageId, e.PayloadHash }).HasDatabaseName("email_inbound_receipts_rfc");
        });

        modelBuilder.Entity<EmailSendExceptionEntity>(entity =>
        {
            entity.ToTable("email_send_exceptions", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_email_send_exceptions_1", "length(exception_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_email_send_exceptions_2", "status IN ('open', 'resolved')");
                tableBuilder.HasCheckConstraint("ck_email_send_exceptions_3", "length(reason_code) BETWEEN 1 AND 64");
                tableBuilder.HasCheckConstraint("ck_email_send_exceptions_4", "detail IS NULL OR length(detail) <= 500");
                tableBuilder.HasCheckConstraint("ck_email_send_exceptions_5", "retryable IN (0, 1)");
                tableBuilder.HasCheckConstraint("ck_email_send_exceptions_6", "resolution_note IS NULL OR length(resolution_note) <= 500");
                tableBuilder.HasCheckConstraint("ck_email_send_exceptions_7", "(status = 'resolved' AND resolved_at IS NOT NULL) OR (status = 'open' AND resolved_at IS NULL)");
            });
            entity.HasOne<EmailSendEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.SendId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => new { e.OrganizationId, e.SendId }).HasDatabaseName("email_send_exceptions_open_unique").IsUnique().HasFilter("status = 'open'");
            entity.HasIndex(e => new { e.OrganizationId, e.Status, e.CreatedAt, e.ExceptionId }).HasDatabaseName("email_send_exceptions_org_status");
        });

        modelBuilder.Entity<EmailSendEntity>(entity =>
        {
            entity.ToTable("email_send_outbox", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_email_send_outbox_1", "length(send_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_email_send_outbox_2", "draft_version > 0");
                tableBuilder.HasCheckConstraint("ck_email_send_outbox_3", "length(content_hash) = 64 AND content_hash NOT GLOB '*[^0-9a-f]*'");
                tableBuilder.HasCheckConstraint("ck_email_send_outbox_4", "length(idempotency_key) BETWEEN 1 AND 256");
                tableBuilder.HasCheckConstraint("ck_email_send_outbox_5", "length(approver_user_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_email_send_outbox_6", "status IN ( 'pending', 'dispatching', 'succeeded', 'failed', 'unknown', 'cancelled')");
                tableBuilder.HasCheckConstraint("ck_email_send_outbox_7", "handoff_phase IN ( 'none', 'handoff_started', 'provider_accepted', 'provider_rejected')");
                tableBuilder.HasCheckConstraint("ck_email_send_outbox_8", "attempts >= 0");
                tableBuilder.HasCheckConstraint("ck_email_send_outbox_9", "max_attempts BETWEEN 1 AND 20");
                tableBuilder.HasCheckConstraint("ck_email_send_outbox_10", "last_error_code IS NULL OR length(last_error_code) BETWEEN 1 AND 64");
                tableBuilder.HasCheckConstraint("ck_email_send_outbox_11", "last_error IS NULL OR length(last_error) <= 500");
                tableBuilder.HasCheckConstraint("ck_email_send_outbox_12", "provider_message_id IS NULL OR length(provider_message_id) <= 256");
                tableBuilder.HasCheckConstraint("ck_email_send_outbox_13", "provider_thread_id IS NULL OR length(provider_thread_id) <= 256");
                tableBuilder.HasCheckConstraint("ck_email_send_outbox_14", "rfc_message_id IS NULL OR length(rfc_message_id) <= 512");
                tableBuilder.HasCheckConstraint("ck_email_send_outbox_15", "length(sent_marker) BETWEEN 1 AND 160");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.ConnectionId, e.IdempotencyKey });
            entity.HasOne<EmailDraftEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.DraftId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<EmailDraftApprovalEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.ApprovalId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => new { e.OrganizationId, e.DraftId, e.Status }).HasDatabaseName("email_send_outbox_org_draft");
            entity.HasIndex(e => new { e.OrganizationId, e.Status, e.NextAttemptAt, e.SendId }).HasDatabaseName("email_send_outbox_org_status");
        });

        modelBuilder.Entity<EmailTriggerJobEntity>(entity =>
        {
            entity.ToTable("email_trigger_jobs", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_email_trigger_jobs_1", "length(trigger_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_email_trigger_jobs_2", "length(request_key) BETWEEN 1 AND 200");
                tableBuilder.HasCheckConstraint("ck_email_trigger_jobs_3", "length(mapped_inputs_json) > 1 AND length(CAST(mapped_inputs_json AS BLOB)) <= 16384");
                tableBuilder.HasCheckConstraint("ck_email_trigger_jobs_4", "status IN ('pending', 'dispatching', 'succeeded', 'failed')");
                tableBuilder.HasCheckConstraint("ck_email_trigger_jobs_5", "attempts >= 0");
                tableBuilder.HasCheckConstraint("ck_email_trigger_jobs_6", "max_attempts BETWEEN 1 AND 5");
                tableBuilder.HasCheckConstraint("ck_email_trigger_jobs_7", "last_error_code IS NULL OR length(last_error_code) <= 64");
                tableBuilder.HasCheckConstraint("ck_email_trigger_jobs_8", "last_error IS NULL OR length(last_error) <= 500");
            });
            entity.HasAlternateKey(e => new { e.OrganizationId, e.RequestKey });
            entity.HasOne<EmailInboundReceiptEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.ReceiptId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasOne<EmailInboundBindingEntity>().WithMany().HasForeignKey(e => new { e.OrganizationId, e.BindingId }).OnDelete(DeleteBehavior.NoAction);
            entity.HasIndex(e => e.ExpiresAt).HasDatabaseName("email_trigger_jobs_expires");
            entity.HasIndex(e => new { e.OrganizationId, e.Status, e.NextAttemptAt, e.TriggerId }).HasDatabaseName("email_trigger_jobs_org_status");
        });
    }

    internal static readonly string[] SqliteSchemaExtensions =
    [
        "CREATE UNIQUE INDEX email_connections_org_name\n    ON email_connections (organization_id, name COLLATE NOCASE)",
        "CREATE UNIQUE INDEX IF NOT EXISTS email_inbound_bindings_uniq_collate_1 ON email_inbound_bindings (organization_id, name COLLATE NOCASE)",
    ];
}
