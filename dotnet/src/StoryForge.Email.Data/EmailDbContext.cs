using Microsoft.EntityFrameworkCore;
using StoryForge.Data;

namespace StoryForge.Email.Data;

public sealed class EmailDbContext : StoryForgeModuleDbContext
{
    public EmailDbContext(DbContextOptions options)
        : base(options)
    {
    }

    internal DbSet<EmailConnectionEntity> Connections => Set<EmailConnectionEntity>();
    internal DbSet<EmailConnectionGrantEntity> ConnectionGrants => Set<EmailConnectionGrantEntity>();
    internal DbSet<EmailIdempotencyEntity> IdempotencyKeys => Set<EmailIdempotencyEntity>();
    internal DbSet<EmailDraftEntity> Drafts => Set<EmailDraftEntity>();
    internal DbSet<EmailDraftVersionEntity> DraftVersions => Set<EmailDraftVersionEntity>();
    internal DbSet<EmailDraftApprovalEntity> DraftApprovals => Set<EmailDraftApprovalEntity>();
    internal DbSet<EmailSendEntity> Sends => Set<EmailSendEntity>();
    internal DbSet<EmailSendExceptionEntity> SendExceptions => Set<EmailSendExceptionEntity>();
    internal DbSet<EmailInboundBindingEntity> InboundBindings => Set<EmailInboundBindingEntity>();
    internal DbSet<EmailInboundCursorEntity> InboundCursors => Set<EmailInboundCursorEntity>();
    internal DbSet<EmailInboundReceiptEntity> InboundReceipts => Set<EmailInboundReceiptEntity>();
    internal DbSet<EmailTriggerJobEntity> TriggerJobs => Set<EmailTriggerJobEntity>();
    internal DbSet<EmailMigrationEntity> Migrations => Set<EmailMigrationEntity>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);

        modelBuilder.Entity<EmailConnectionEntity>(entity =>
        {
            entity.ToTable("email_connections");
            entity.HasKey(item => new { item.OrganizationId, item.ConnectionId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id");
            entity.Property(item => item.ConnectionId).HasColumnName("connection_id");
            entity.Property(item => item.Name).HasColumnName("name").IsRequired();
            entity.Property(item => item.ProviderKind).HasColumnName("provider_kind").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.ConfigJson).HasColumnName("config_json").IsRequired();
            entity.Property(item => item.SecretReference).HasColumnName("secret_reference").IsRequired();
            entity.Property(item => item.GrantedScopesJson).HasColumnName("granted_scopes_json").IsRequired();
            entity.Property(item => item.CapabilitiesJson).HasColumnName("capabilities_json").IsRequired();
            entity.Property(item => item.AccountLabel).HasColumnName("account_label");
            entity.Property(item => item.Version).HasColumnName("version").IsConcurrencyToken();
            entity.Property(item => item.VerifiedAt).HasColumnName("verified_at").HasUtcTimestampConversion();
            entity.Property(item => item.LastVerifiedAt).HasColumnName("last_verified_at").HasUtcTimestampConversion();
            entity.Property(item => item.LastErrorCode).HasColumnName("last_error_code");
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.RevokedAt).HasColumnName("revoked_at").HasUtcTimestampConversion();
        });

        modelBuilder.Entity<EmailConnectionGrantEntity>(entity =>
        {
            entity.ToTable("email_connection_grants");
            entity.HasKey(item => new { item.OrganizationId, item.GrantId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id");
            entity.Property(item => item.GrantId).HasColumnName("grant_id");
            entity.Property(item => item.ConnectionId).HasColumnName("connection_id").IsRequired();
            entity.Property(item => item.ProjectId).HasColumnName("project_id").IsRequired();
            entity.Property(item => item.OperationsJson).HasColumnName("operations_json").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.Version).HasColumnName("version").IsConcurrencyToken();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.RevokedAt).HasColumnName("revoked_at").HasUtcTimestampConversion();
        });

        modelBuilder.Entity<EmailIdempotencyEntity>(entity =>
        {
            entity.ToTable("email_idempotency");
            entity.HasKey(item => new { item.OrganizationId, item.Route, item.IdempotencyKey });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id");
            entity.Property(item => item.Route).HasColumnName("route");
            entity.Property(item => item.IdempotencyKey).HasColumnName("idempotency_key");
            entity.Property(item => item.RequestFingerprint).HasColumnName("request_fingerprint").IsRequired();
            entity.Property(item => item.ResponseStatus).HasColumnName("response_status");
            entity.Property(item => item.ResponseContentType).HasColumnName("response_content_type").IsRequired();
            entity.Property(item => item.ResponseLocation).HasColumnName("response_location");
            entity.Property(item => item.ResponseBody).HasColumnName("response_body");
            entity.Property(item => item.ResourceId).HasColumnName("resource_id");
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.ExpiresAt).HasColumnName("expires_at").HasUtcTimestampConversion().IsRequired();
        });

        modelBuilder.Entity<EmailDraftEntity>(entity =>
        {
            entity.ToTable("email_drafts");
            entity.HasKey(item => new { item.OrganizationId, item.DraftId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id");
            entity.Property(item => item.DraftId).HasColumnName("draft_id");
            entity.Property(item => item.ProjectId).HasColumnName("project_id").IsRequired();
            entity.Property(item => item.ConnectionId).HasColumnName("connection_id").IsRequired();
            entity.Property(item => item.RunId).HasColumnName("run_id");
            entity.Property(item => item.StepId).HasColumnName("step_id");
            entity.Property(item => item.OperationId).HasColumnName("operation_id");
            entity.Property(item => item.WorkItemId).HasColumnName("work_item_id");
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.CurrentVersion).HasColumnName("current_version");
            entity.Property(item => item.CurrentContentHash).HasColumnName("current_content_hash").IsRequired();
            entity.Property(item => item.Version).HasColumnName("version").IsConcurrencyToken();
            entity.Property(item => item.CreatedByUserId).HasColumnName("created_by_user_id").IsRequired();
            entity.Property(item => item.CreatedByServiceIdentityId).HasColumnName("created_by_service_identity_id");
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.ExpiresAt).HasColumnName("expires_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.ContentPurgedAt).HasColumnName("content_purged_at").HasUtcTimestampConversion();
        });

        modelBuilder.Entity<EmailDraftVersionEntity>(entity =>
        {
            entity.ToTable("email_draft_versions");
            entity.HasKey(item => new { item.OrganizationId, item.DraftId, item.DraftVersion });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id");
            entity.Property(item => item.DraftId).HasColumnName("draft_id");
            entity.Property(item => item.DraftVersion).HasColumnName("draft_version");
            entity.Property(item => item.ConnectionId).HasColumnName("connection_id").IsRequired();
            entity.Property(item => item.SenderIdentity).HasColumnName("sender_identity").IsRequired();
            entity.Property(item => item.RunId).HasColumnName("run_id");
            entity.Property(item => item.StepId).HasColumnName("step_id");
            entity.Property(item => item.OperationId).HasColumnName("operation_id");
            entity.Property(item => item.WorkItemId).HasColumnName("work_item_id");
            entity.Property(item => item.Subject).HasColumnName("subject").IsRequired();
            entity.Property(item => item.BodyText).HasColumnName("body_text").IsRequired();
            entity.Property(item => item.ToJson).HasColumnName("to_json").IsRequired();
            entity.Property(item => item.CcJson).HasColumnName("cc_json").IsRequired();
            entity.Property(item => item.BccJson).HasColumnName("bcc_json").IsRequired();
            entity.Property(item => item.AttachmentsJson).HasColumnName("attachments_json").IsRequired();
            entity.Property(item => item.ContentHash).HasColumnName("content_hash").IsRequired();
            entity.Property(item => item.CreatedByUserId).HasColumnName("created_by_user_id").IsRequired();
            entity.Property(item => item.CreatedByServiceIdentityId).HasColumnName("created_by_service_identity_id");
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").HasUtcTimestampConversion().IsRequired();
        });

        modelBuilder.Entity<EmailDraftApprovalEntity>(entity =>
        {
            entity.ToTable("email_draft_approvals");
            entity.HasKey(item => new { item.OrganizationId, item.ApprovalId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id");
            entity.Property(item => item.ApprovalId).HasColumnName("approval_id");
            entity.Property(item => item.DraftId).HasColumnName("draft_id").IsRequired();
            entity.Property(item => item.DraftVersion).HasColumnName("draft_version");
            entity.Property(item => item.ContentHash).HasColumnName("content_hash").IsRequired();
            entity.Property(item => item.Decision).HasColumnName("decision").IsRequired();
            entity.Property(item => item.ActorUserId).HasColumnName("actor_user_id").IsRequired();
            entity.Property(item => item.Note).HasColumnName("note");
            entity.Property(item => item.DecidedAt).HasColumnName("decided_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.ExpiresAt).HasColumnName("expires_at").HasUtcTimestampConversion().IsRequired();
        });

        modelBuilder.Entity<EmailSendEntity>(entity =>
        {
            entity.ToTable("email_send_outbox");
            entity.HasKey(item => new { item.OrganizationId, item.SendId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id");
            entity.Property(item => item.SendId).HasColumnName("send_id");
            entity.Property(item => item.DraftId).HasColumnName("draft_id").IsRequired();
            entity.Property(item => item.DraftVersion).HasColumnName("draft_version");
            entity.Property(item => item.ContentHash).HasColumnName("content_hash").IsRequired();
            entity.Property(item => item.ConnectionId).HasColumnName("connection_id").IsRequired();
            entity.Property(item => item.IdempotencyKey).HasColumnName("idempotency_key").IsRequired();
            entity.Property(item => item.ApprovalId).HasColumnName("approval_id").IsRequired();
            entity.Property(item => item.ApproverUserId).HasColumnName("approver_user_id").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.HandoffPhase).HasColumnName("handoff_phase").IsRequired();
            entity.Property(item => item.HandoffStartedAt).HasColumnName("handoff_started_at").HasUtcTimestampConversion();
            entity.Property(item => item.Attempts).HasColumnName("attempts");
            entity.Property(item => item.MaxAttempts).HasColumnName("max_attempts");
            entity.Property(item => item.LeaseOwner).HasColumnName("lease_owner");
            entity.Property(item => item.LeaseExpiresAt).HasColumnName("lease_expires_at").HasUtcTimestampConversion();
            entity.Property(item => item.NextAttemptAt).HasColumnName("next_attempt_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.LastErrorCode).HasColumnName("last_error_code");
            entity.Property(item => item.LastError).HasColumnName("last_error");
            entity.Property(item => item.ProviderMessageId).HasColumnName("provider_message_id");
            entity.Property(item => item.ProviderThreadId).HasColumnName("provider_thread_id");
            entity.Property(item => item.RfcMessageId).HasColumnName("rfc_message_id");
            entity.Property(item => item.SentMarker).HasColumnName("sent_marker").IsRequired();
            entity.Property(item => item.AcceptedAt).HasColumnName("accepted_at").HasUtcTimestampConversion();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.CompletedAt).HasColumnName("completed_at").HasUtcTimestampConversion();
            entity.Property(item => item.FailureEnteredAt).HasColumnName("failure_entered_at").HasUtcTimestampConversion();
        });

        modelBuilder.Entity<EmailSendExceptionEntity>(entity =>
        {
            entity.ToTable("email_send_exceptions");
            entity.HasKey(item => new { item.OrganizationId, item.ExceptionId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id");
            entity.Property(item => item.ExceptionId).HasColumnName("exception_id");
            entity.Property(item => item.SendId).HasColumnName("send_id").IsRequired();
            entity.Property(item => item.ConnectionId).HasColumnName("connection_id").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.ReasonCode).HasColumnName("reason_code").IsRequired();
            entity.Property(item => item.Detail).HasColumnName("detail");
            entity.Property(item => item.Retryable).HasColumnName("retryable");
            entity.Property(item => item.ResolutionNote).HasColumnName("resolution_note");
            entity.Property(item => item.ResolvedByUserId).HasColumnName("resolved_by_user_id");
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.ResolvedAt).HasColumnName("resolved_at").HasUtcTimestampConversion();
        });

        modelBuilder.Entity<EmailInboundBindingEntity>(entity =>
        {
            entity.ToTable("email_inbound_bindings");
            entity.HasKey(item => new { item.OrganizationId, item.BindingId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id");
            entity.Property(item => item.BindingId).HasColumnName("binding_id");
            entity.Property(item => item.ConnectionId).HasColumnName("connection_id").IsRequired();
            entity.Property(item => item.Name).HasColumnName("name").IsRequired();
            entity.Property(item => item.ProjectId).HasColumnName("project_id").IsRequired();
            entity.Property(item => item.WorkflowId).HasColumnName("workflow_id").IsRequired();
            entity.Property(item => item.WorkflowVersion).HasColumnName("workflow_version").IsRequired();
            entity.Property(item => item.ServiceIdentityId).HasColumnName("service_identity_id").IsRequired();
            entity.Property(item => item.MappingJson).HasColumnName("mapping_json").IsRequired();
            entity.Property(item => item.SenderAllowlistJson).HasColumnName("sender_allowlist_json").IsRequired();
            entity.Property(item => item.SenderAuthPolicy).HasColumnName("sender_auth_policy").IsRequired();
            entity.Property(item => item.MaxMessageBytes).HasColumnName("max_message_bytes");
            entity.Property(item => item.MaxMessagesPerPoll).HasColumnName("max_messages_per_poll");
            entity.Property(item => item.ProcessingIntervalSeconds).HasColumnName("processing_interval_seconds");
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.Version).HasColumnName("version").IsConcurrencyToken();
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").HasUtcTimestampConversion().IsRequired();
        });

        modelBuilder.Entity<EmailInboundCursorEntity>(entity =>
        {
            entity.ToTable("email_inbound_cursors");
            entity.HasKey(item => new { item.OrganizationId, item.BindingId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id");
            entity.Property(item => item.BindingId).HasColumnName("binding_id");
            entity.Property(item => item.ConnectionId).HasColumnName("connection_id").IsRequired();
            entity.Property(item => item.MailboxKey).HasColumnName("mailbox_key").IsRequired();
            entity.Property(item => item.ProviderCursorJson).HasColumnName("provider_cursor_json").IsRequired();
            entity.Property(item => item.UidValidity).HasColumnName("uid_validity");
            entity.Property(item => item.LastUid).HasColumnName("last_uid");
            entity.Property(item => item.LastPollAt).HasColumnName("last_poll_at").HasUtcTimestampConversion();
            entity.Property(item => item.LastSuccessAt).HasColumnName("last_success_at").HasUtcTimestampConversion();
            entity.Property(item => item.LastErrorCode).HasColumnName("last_error_code");
            entity.Property(item => item.Version).HasColumnName("version").IsConcurrencyToken();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").HasUtcTimestampConversion().IsRequired();
        });

        modelBuilder.Entity<EmailInboundReceiptEntity>(entity =>
        {
            entity.ToTable("email_inbound_receipts");
            entity.HasKey(item => new { item.OrganizationId, item.ReceiptId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id");
            entity.Property(item => item.ReceiptId).HasColumnName("receipt_id");
            entity.Property(item => item.ConnectionId).HasColumnName("connection_id").IsRequired();
            entity.Property(item => item.BindingId).HasColumnName("binding_id").IsRequired();
            entity.Property(item => item.MailboxKey).HasColumnName("mailbox_key").IsRequired();
            entity.Property(item => item.ProviderMessageId).HasColumnName("provider_message_id").IsRequired();
            entity.Property(item => item.RfcMessageId).HasColumnName("rfc_message_id");
            entity.Property(item => item.PayloadHash).HasColumnName("payload_hash").IsRequired();
            entity.Property(item => item.SenderAuthResult).HasColumnName("sender_auth_result").IsRequired();
            entity.Property(item => item.SenderAuthEvidence).HasColumnName("sender_auth_evidence").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.ReasonCode).HasColumnName("reason_code");
            entity.Property(item => item.TriggerId).HasColumnName("trigger_id");
            entity.Property(item => item.ReviewNote).HasColumnName("review_note");
            entity.Property(item => item.ReviewedByUserId).HasColumnName("reviewed_by_user_id");
            entity.Property(item => item.ReviewedAt).HasColumnName("reviewed_at").HasUtcTimestampConversion();
            entity.Property(item => item.ReceivedAt).HasColumnName("received_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.ExpiresAt).HasColumnName("expires_at").HasUtcTimestampConversion().IsRequired();
        });

        modelBuilder.Entity<EmailTriggerJobEntity>(entity =>
        {
            entity.ToTable("email_trigger_jobs");
            entity.HasKey(item => new { item.OrganizationId, item.TriggerId });
            entity.Property(item => item.OrganizationId).HasColumnName("organization_id");
            entity.Property(item => item.TriggerId).HasColumnName("trigger_id");
            entity.Property(item => item.ReceiptId).HasColumnName("receipt_id").IsRequired();
            entity.Property(item => item.BindingId).HasColumnName("binding_id").IsRequired();
            entity.Property(item => item.ProjectId).HasColumnName("project_id").IsRequired();
            entity.Property(item => item.WorkflowId).HasColumnName("workflow_id").IsRequired();
            entity.Property(item => item.WorkflowVersion).HasColumnName("workflow_version").IsRequired();
            entity.Property(item => item.ServiceIdentityId).HasColumnName("service_identity_id").IsRequired();
            entity.Property(item => item.RequestKey).HasColumnName("request_key").IsRequired();
            entity.Property(item => item.MappedInputsJson).HasColumnName("mapped_inputs_json").IsRequired();
            entity.Property(item => item.Status).HasColumnName("status").IsRequired();
            entity.Property(item => item.Attempts).HasColumnName("attempts");
            entity.Property(item => item.MaxAttempts).HasColumnName("max_attempts");
            entity.Property(item => item.LeaseOwner).HasColumnName("lease_owner");
            entity.Property(item => item.LeaseExpiresAt).HasColumnName("lease_expires_at").HasUtcTimestampConversion();
            entity.Property(item => item.NextAttemptAt).HasColumnName("next_attempt_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.RunId).HasColumnName("run_id");
            entity.Property(item => item.LastErrorCode).HasColumnName("last_error_code");
            entity.Property(item => item.LastError).HasColumnName("last_error");
            entity.Property(item => item.CreatedAt).HasColumnName("created_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.UpdatedAt).HasColumnName("updated_at").HasUtcTimestampConversion().IsRequired();
            entity.Property(item => item.CompletedAt).HasColumnName("completed_at").HasUtcTimestampConversion();
            entity.Property(item => item.ExpiresAt).HasColumnName("expires_at").HasUtcTimestampConversion().IsRequired();
        });

        modelBuilder.Entity<EmailMigrationEntity>(entity =>
        {
            entity.ToTable("schema_migrations");
            entity.HasKey(item => item.Version);
            entity.Property(item => item.Version).HasColumnName("version").IsConcurrencyToken();
            entity.Property(item => item.Name).HasColumnName("name").IsRequired();
            entity.Property(item => item.AppliedAt).HasColumnName("applied_at").HasUtcTimestampConversion().IsRequired();
        });

        StoryForgeQueryFilters.ApplyOrganizationScope<EmailConnectionEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<EmailConnectionGrantEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<EmailIdempotencyEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<EmailDraftEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<EmailDraftVersionEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<EmailDraftApprovalEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<EmailSendEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<EmailSendExceptionEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<EmailInboundBindingEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<EmailInboundCursorEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<EmailInboundReceiptEntity>(modelBuilder, this, entity => entity.OrganizationId);
        StoryForgeQueryFilters.ApplyOrganizationScope<EmailTriggerJobEntity>(modelBuilder, this, entity => entity.OrganizationId);

        base.OnModelCreating(modelBuilder);
    }
}
