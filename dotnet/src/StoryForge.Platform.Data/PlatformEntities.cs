namespace StoryForge.Platform.Data;

internal sealed class DataRegionEntity
{
    public string RegionId { get; set; } = string.Empty;
    public string Provider { get; set; } = string.Empty;
    public string Location { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string ResidencyLabel { get; set; } = string.Empty;
    public bool IsDefault { get; set; }
}

internal sealed class PlatformOperatorEntity
{
    public string OperatorId { get; set; } = string.Empty;
    public string Issuer { get; set; } = string.Empty;
    public string Subject { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string Email { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public bool MfaRequired { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? LastSeenAt { get; set; }
    public int RowVersion { get; set; }
}

internal sealed class PlatformRoleAssignmentEntity
{
    public string AssignmentId { get; set; } = string.Empty;
    public string OperatorId { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public string GrantedByOperatorId { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public string? Reason { get; set; }
}

internal sealed class CustomerAccountEntity
{
    public string AccountId { get; set; } = string.Empty;
    public string DisplayName { get; set; } = string.Empty;
    public string? LegalName { get; set; }
    public string Slug { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string IsolationTier { get; set; } = string.Empty;
    public string DataRegion { get; set; } = string.Empty;
    public string BillingContactEmail { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? ActivatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? TerminatedAt { get; set; }
    public int RowVersion { get; set; }
}

internal sealed class AccountMemberEntity
{
    public string AccountMemberId { get; set; } = string.Empty;
    public string AccountId { get; set; } = string.Empty;
    public string UserId { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? AcceptedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
}

internal sealed class AccountRoleAssignmentEntity
{
    public string AssignmentId { get; set; } = string.Empty;
    public string AccountId { get; set; } = string.Empty;
    public string AccountMemberId { get; set; } = string.Empty;
    public string Role { get; set; } = string.Empty;
    public string? GrantedByAccountMemberId { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public string? Reason { get; set; }
}

internal sealed class AccountOrganizationEntity
{
    public string AccountOrganizationId { get; set; } = string.Empty;
    public string AccountId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string Relationship { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public int RowVersion { get; set; }
}

internal sealed class AccountOwnershipTransferEntity
{
    public string TransferId { get; set; } = string.Empty;
    public string AccountId { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string? OrganizationId { get; set; }
    public string? TargetAccountId { get; set; }
    public string RequestedByActorType { get; set; } = string.Empty;
    public string RequestedByActorId { get; set; } = string.Empty;
    public string? CurrentOwnerMemberId { get; set; }
    public string? ProposedNewOwnerUserId { get; set; }
    public string? ProposedNewOwnerMemberId { get; set; }
    public string? OrganizationOwnerMemberId { get; set; }
    public DateTimeOffset? CurrentOwnerConsentAt { get; set; }
    public DateTimeOffset? ProposedOwnerConsentAt { get; set; }
    public DateTimeOffset? OrganizationOwnerConsentAt { get; set; }
    public DateTimeOffset? TargetAccountOwnerConsentAt { get; set; }
    public string? ApprovedByOperatorId { get; set; }
    public string? Reason { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset UpdatedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public int RowVersion { get; set; }
}

internal sealed class ProvisioningJobEntity
{
    public string JobId { get; set; } = string.Empty;
    public string IdempotencyKey { get; set; } = string.Empty;
    public string? AccountId { get; set; }
    public string? OrganizationId { get; set; }
    public string? OrganizationDisplayName { get; set; }
    public string Kind { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public int Attempt { get; set; }
    public string? RequestedByOperatorId { get; set; }
    public string? RequestedByUserId { get; set; }
    public string? CurrentStep { get; set; }
    public string? ErrorCode { get; set; }
    public string? ErrorSummary { get; set; }
    public string? LeaseOwner { get; set; }
    public DateTimeOffset? LeaseExpiresAt { get; set; }
    public DateTimeOffset? AvailableAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? FinishedAt { get; set; }
    public int RowVersion { get; set; }
}

internal sealed class TenantLifecycleEventEntity
{
    public string EventId { get; set; } = string.Empty;
    public string AccountId { get; set; } = string.Empty;
    public string? OrganizationId { get; set; }
    public string EventType { get; set; } = string.Empty;
    public string FromStatus { get; set; } = string.Empty;
    public string ToStatus { get; set; } = string.Empty;
    public string ActorType { get; set; } = string.Empty;
    public string ActorId { get; set; } = string.Empty;
    public string? Reason { get; set; }
    public DateTimeOffset OccurredAt { get; set; }
    public string? MetadataJson { get; set; }
}

internal sealed class SupportAccessGrantEntity
{
    public string GrantId { get; set; } = string.Empty;
    public string AccountId { get; set; } = string.Empty;
    public string? OrganizationId { get; set; }
    public string Scope { get; set; } = string.Empty;
    public string Reason { get; set; } = string.Empty;
    public string RequestedByOperatorId { get; set; } = string.Empty;
    public string? ApprovedByOperatorId { get; set; }
    public string? CustomerConsentByUserId { get; set; }
    public string? ConsentReference { get; set; }
    public string Status { get; set; } = string.Empty;
    public DateTimeOffset? StartsAt { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? RevokedAt { get; set; }
    public int RowVersion { get; set; }
}

internal sealed class DataExportJobEntity
{
    public string ExportId { get; set; } = string.Empty;
    public string AccountId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string? RequestedByUserId { get; set; }
    public string? RequestedByOperatorId { get; set; }
    public string? SupportGrantId { get; set; }
    public string Status { get; set; } = string.Empty;
    public int FormatVersion { get; set; }
    public string? ObjectKey { get; set; }
    public long? SizeBytes { get; set; }
    public string? Sha256 { get; set; }
    public string? EncryptionKeyRef { get; set; }
    public DateTimeOffset? ExpiresAt { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public string? ErrorCode { get; set; }
    public int RowVersion { get; set; }
}

internal sealed class DeletionJobEntity
{
    public string DeletionId { get; set; } = string.Empty;
    public string AccountId { get; set; } = string.Empty;
    public string OrganizationId { get; set; } = string.Empty;
    public string Kind { get; set; } = string.Empty;
    public string Status { get; set; } = string.Empty;
    public string RequestedByActorType { get; set; } = string.Empty;
    public string RequestedByActorId { get; set; } = string.Empty;
    public DateTimeOffset? ScheduledFor { get; set; }
    public DateTimeOffset CreatedAt { get; set; }
    public DateTimeOffset? StartedAt { get; set; }
    public DateTimeOffset? CompletedAt { get; set; }
    public string? CertificateObjectKey { get; set; }
    public string? CertificateSha256 { get; set; }
    public string? ErrorCode { get; set; }
    public int RowVersion { get; set; }
}

internal sealed class PlatformAuditEventEntity
{
    public string AuditId { get; set; } = string.Empty;
    public DateTimeOffset OccurredAt { get; set; }
    public string ActorType { get; set; } = string.Empty;
    public string ActorId { get; set; } = string.Empty;
    public string Action { get; set; } = string.Empty;
    public string? AccountId { get; set; }
    public string? OrganizationId { get; set; }
    public string TargetType { get; set; } = string.Empty;
    public string TargetId { get; set; } = string.Empty;
    public string Outcome { get; set; } = string.Empty;
    public string? Reason { get; set; }
    public string? MetadataJson { get; set; }
}
