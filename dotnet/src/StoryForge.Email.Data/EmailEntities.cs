using StoryForge.Data;

namespace StoryForge.Email.Data;

internal sealed class EmailConnectionEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string ConnectionId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string ProviderKind { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string ConfigJson { get; set; } = string.Empty;
    public string SecretReference { get; set; } = string.Empty;
    public string GrantedScopesJson { get; set; } = string.Empty;
    public string CapabilitiesJson { get; set; } = string.Empty;
    public string? AccountLabel { get; set; }
    public int Version { get; set; }
    public DateTimeOffset? VerifiedAt { get; set; }
    public DateTimeOffset? LastVerifiedAt { get; set; }
    public string? LastErrorCode { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

internal sealed class EmailConnectionGrantEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string GrantId { get; set; } = string.Empty;
    public string ConnectionId { get; set; } = string.Empty;
    public string ProjectId { get; set; } = string.Empty;
    public string OperationsJson { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public int Version { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
}

internal sealed class EmailIdempotencyEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string Route { get; set; } = string.Empty;
    public string IdempotencyKey { get; set; } = string.Empty;
    public string RequestFingerprint { get; set; } = string.Empty;
    public int ResponseStatus { get; set; }
    public string ResponseContentType { get; set; } = string.Empty;
    public string? ResponseLocation { get; set; }
    public string? ResponseBody { get; set; }
    public string? ResourceId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

internal sealed class EmailDraftEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string DraftId { get; set; } = string.Empty;
    public string ProjectId { get; set; } = string.Empty;
    public string ConnectionId { get; set; } = string.Empty;
    public string? RunId { get; set; }
    public string? StepId { get; set; }
    public string? OperationId { get; set; }
    public string? WorkItemId { get; set; }
    public string Status { get; set; } = string.Empty;
    public int CurrentVersion { get; set; }
    public string CurrentContentHash { get; set; } = string.Empty;
    public int Version { get; set; }
    public string CreatedByUserId { get; set; } = string.Empty;
    public string? CreatedByServiceIdentityId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
    public DateTimeOffset? ContentPurgedAt { get; set; }
}

internal sealed class EmailDraftVersionEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string DraftId { get; set; } = string.Empty;
    public int DraftVersion { get; set; }
    public string ConnectionId { get; set; } = string.Empty;
    public string SenderIdentity { get; set; } = string.Empty;
    public string? RunId { get; set; }
    public string? StepId { get; set; }
    public string? OperationId { get; set; }
    public string? WorkItemId { get; set; }
    public string Subject { get; set; } = string.Empty;
    public string BodyText { get; set; } = string.Empty;
    public string ToJson { get; set; } = string.Empty;
    public string CcJson { get; set; } = string.Empty;
    public string BccJson { get; set; } = string.Empty;
    public string AttachmentsJson { get; set; } = string.Empty;
    public string ContentHash { get; set; } = string.Empty;
    public string CreatedByUserId { get; set; } = string.Empty;
    public string? CreatedByServiceIdentityId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
}

internal sealed class EmailDraftApprovalEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string ApprovalId { get; set; } = string.Empty;
    public string DraftId { get; set; } = string.Empty;
    public int DraftVersion { get; set; }
    public string ContentHash { get; set; } = string.Empty;
    public string Decision { get; set; } = string.Empty;
    public string ActorUserId { get; set; } = string.Empty;
    public string? Note { get; set; }
    public DateTimeOffset DecidedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

internal sealed class EmailSendEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string SendId { get; set; } = string.Empty;
    public string DraftId { get; set; } = string.Empty;
    public int DraftVersion { get; set; }
    public string ContentHash { get; set; } = string.Empty;
    public string ConnectionId { get; set; } = string.Empty;
    public string IdempotencyKey { get; set; } = string.Empty;
    public string ApprovalId { get; set; } = string.Empty;
    public string ApproverUserId { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string HandoffPhase { get; set; } = string.Empty;
    public DateTimeOffset? HandoffStartedAt { get; set; }
    public int Attempts { get; set; }
    public int MaxAttempts { get; set; }
    public string? LeaseOwner { get; set; }
    public DateTimeOffset? LeaseExpiresAt { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; }
    public string? LastErrorCode { get; set; }
    public string? LastError { get; set; }
    public string? ProviderMessageId { get; set; }
    public string? ProviderThreadId { get; set; }
    public string? RfcMessageId { get; set; }
    public string SentMarker { get; set; } = string.Empty;
    public DateTimeOffset? AcceptedAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset? FailureEnteredAt { get; set; }
}

internal sealed class EmailSendExceptionEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string ExceptionId { get; set; } = string.Empty;
    public string SendId { get; set; } = string.Empty;
    public string ConnectionId { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string ReasonCode { get; set; } = string.Empty;
    public string? Detail { get; set; }
    public int Retryable { get; set; }
    public string? ResolutionNote { get; set; }
    public string? ResolvedByUserId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? ResolvedAt { get; set; }
}

internal sealed class EmailInboundBindingEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string BindingId { get; set; } = string.Empty;
    public string ConnectionId { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public string ProjectId { get; set; } = string.Empty;
    public string WorkflowId { get; set; } = string.Empty;
    public string WorkflowVersion { get; set; } = string.Empty;
    public string ServiceIdentityId { get; set; } = string.Empty;
    public string MappingJson { get; set; } = string.Empty;
    public string SenderAllowlistJson { get; set; } = string.Empty;
    public string SenderAuthPolicy { get; set; } = string.Empty;
    public int MaxMessageBytes { get; set; }
    public int MaxMessagesPerPoll { get; set; }
    public int ProcessingIntervalSeconds { get; set; }
    public string Status { get; set; } = string.Empty;
    public int Version { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class EmailInboundCursorEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string BindingId { get; set; } = string.Empty;
    public string ConnectionId { get; set; } = string.Empty;
    public string MailboxKey { get; set; } = string.Empty;
    public string ProviderCursorJson { get; set; } = string.Empty;
    public int UidValidity { get; set; }
    public int LastUid { get; set; }
    public DateTimeOffset? LastPollAt { get; set; }
    public DateTimeOffset? LastSuccessAt { get; set; }
    public string? LastErrorCode { get; set; }
    public int Version { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class EmailInboundReceiptEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string ReceiptId { get; set; } = string.Empty;
    public string ConnectionId { get; set; } = string.Empty;
    public string BindingId { get; set; } = string.Empty;
    public string MailboxKey { get; set; } = string.Empty;
    public string ProviderMessageId { get; set; } = string.Empty;
    public string? RfcMessageId { get; set; }
    public string PayloadHash { get; set; } = string.Empty;
    public string SenderAuthResult { get; set; } = string.Empty;
    public string SenderAuthEvidence { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string? ReasonCode { get; set; }
    public string? TriggerId { get; set; }
    public string? ReviewNote { get; set; }
    public string? ReviewedByUserId { get; set; }
    public DateTimeOffset? ReviewedAt { get; set; }
    public DateTimeOffset ReceivedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

internal sealed class EmailTriggerJobEntity : IOrganizationScopedEntity
{
    public string OrganizationId { get; set; } = string.Empty;
    public string TriggerId { get; set; } = string.Empty;
    public string ReceiptId { get; set; } = string.Empty;
    public string BindingId { get; set; } = string.Empty;
    public string ProjectId { get; set; } = string.Empty;
    public string WorkflowId { get; set; } = string.Empty;
    public string WorkflowVersion { get; set; } = string.Empty;
    public string ServiceIdentityId { get; set; } = string.Empty;
    public string RequestKey { get; set; } = string.Empty;
    public string MappedInputsJson { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public int Attempts { get; set; }
    public int MaxAttempts { get; set; }
    public string? LeaseOwner { get; set; }
    public DateTimeOffset? LeaseExpiresAt { get; set; }
    public DateTimeOffset NextAttemptAt { get; set; }
    public string? RunId { get; set; }
    public string? LastErrorCode { get; set; }
    public string? LastError { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public DateTimeOffset ExpiresAt { get; set; }
}

internal sealed class EmailMigrationEntity
{
    public int Version { get; set; }
    public string Name { get; set; } = string.Empty;
    public DateTimeOffset AppliedAt { get; set; }
}

