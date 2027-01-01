namespace StoryForge.Platform;

public sealed class PlatformValidationException : Exception
{
    public PlatformValidationException(string message, string code = PlatformErrorCodes.ValidationFailed)
        : base(message)
    {
        Code = code;
    }

    public string Code { get; }
}

public sealed class PlatformConflictException : Exception
{
    public PlatformConflictException(string message, string code = PlatformErrorCodes.Conflict)
        : base(message)
    {
        Code = code;
    }

    public string Code { get; }
}

public sealed class PlatformNotFoundException : Exception
{
    public PlatformNotFoundException(string message, string code = PlatformErrorCodes.NotFound)
        : base(message)
    {
        Code = code;
    }

    public string Code { get; }
}

public sealed class PlatformAccessDeniedException : Exception
{
    public PlatformAccessDeniedException(string message, string code = PlatformErrorCodes.AccessDenied)
        : base(message)
    {
        Code = code;
    }

    public string Code { get; }
}

public sealed class PlatformInvalidTransitionException : Exception
{
    public PlatformInvalidTransitionException(
        string message,
        string fromStatus,
        string toStatus,
        string code = PlatformErrorCodes.InvalidTransition)
        : base(message)
    {
        FromStatus = fromStatus;
        ToStatus = toStatus;
        Code = code;
    }

    public string FromStatus { get; }

    public string ToStatus { get; }

    public string Code { get; }
}

public static class PlatformErrorCodes
{
    public const string ValidationFailed = "platform.validation_failed";
    public const string Conflict = "platform.conflict";
    public const string NotFound = "platform.not_found";
    public const string AccessDenied = "platform.access_denied";
    public const string InvalidTransition = "platform.invalid_transition";
    public const string RowVersionConflict = "platform.row_version_conflict";
    public const string Duplicate = "platform.duplicate";
    public const string LastOwner = "platform.last_owner";
    public const string DuplicateRequest = "platform.duplicate_request";
    public const string LeaseLost = "platform.lease_lost";
    public const string StepFailed = "platform.step_failed";
    public const string InvalidScope = "platform.invalid_scope";
    public const string UnsupportedOperation = "platform.unsupported_operation";
    public const string HostedBoundary = "platform.hosted_boundary";
}

public static class PlatformLimits
{
    public const int MaxIdLength = 128;
    public const int MaxListLimit = 500;
    public const int DefaultJobMaxAttempts = 5;
    public const int DefaultLeaseSeconds = 60;
    public const int DefaultRetryBaseSeconds = 5;
    public const int MaxReasonLength = 1000;
    public const int MaxErrorSummaryLength = 500;
    public const int MaxMetadataJsonLength = 4000;
}

public static class PlatformOperatorStatuses
{
    public const string Active = "active";
    public const string Suspended = "suspended";
    public const string Disabled = "disabled";
    public static readonly string[] All = [Active, Suspended, Disabled];
}

public static class PlatformRoles
{
    public const string PlatformOwner = "platform_owner";
    public const string PlatformAdmin = "platform_admin";
    public const string PlatformSupport = "platform_support";
    public const string PlatformBilling = "platform_billing";
    public const string PlatformReadonly = "platform_readonly";
    public static readonly string[] All =
        [PlatformOwner, PlatformAdmin, PlatformSupport, PlatformBilling, PlatformReadonly];
}

public static class AccountStatuses
{
    public const string Pending = "pending";
    public const string Active = "active";
    public const string Grace = "grace";
    public const string Suspended = "suspended";
    public const string Terminating = "terminating";
    public const string Terminated = "terminated";
    public const string Deleted = "deleted";
    public static readonly string[] All =
        [Pending, Active, Grace, Suspended, Terminating, Terminated, Deleted];
}

public static class AccountRoles
{
    public const string AccountOwner = "account_owner";
    public const string AccountAdmin = "account_admin";
    public const string AccountBilling = "account_billing";
    public const string AccountMember = "account_member";
    public static readonly string[] All = [AccountOwner, AccountAdmin, AccountBilling, AccountMember];
}

public static class AccountMemberStatuses
{
    public const string Invited = "invited";
    public const string Active = "active";
    public const string Suspended = "suspended";
    public const string Removed = "removed";
    public static readonly string[] All = [Invited, Active, Suspended, Removed];
}

public static class IsolationTiers
{
    public const string Pooled = "pooled";
    public const string DatabasePerOrganization = "database_per_organization";
    public const string Dedicated = "dedicated";
    public static readonly string[] All = [Pooled, DatabasePerOrganization, Dedicated];
}

public static class AccountOrganizationRelationships
{
    public const string Primary = "primary";
    public const string Subordinate = "subordinate";
    public static readonly string[] All = [Primary, Subordinate];
}

public static class AccountOrganizationStatuses
{
    public const string Active = "active";
    public const string Disabled = "disabled";
    public const string Removed = "removed";
    public static readonly string[] All = [Active, Disabled, Removed];
}

public static class ProvisioningJobKinds
{
    public const string CreateAccount = "create_account";
    public const string CreateOrganization = "create_organization";
    public const string Suspend = "suspend";
    public const string Resume = "resume";
    public const string Terminate = "terminate";
    public static readonly string[] All = [CreateAccount, CreateOrganization, Suspend, Resume, Terminate];
}

public static class ProvisioningJobStatuses
{
    public const string Pending = "pending";
    public const string Running = "running";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public const string Cancelled = "cancelled";
    public static readonly string[] All = [Pending, Running, Succeeded, Failed, Cancelled];
}

public static class PlatformActorTypes
{
    public const string Customer = "customer";
    public const string PlatformOperator = "platform_operator";
    public const string System = "system";
    public static readonly string[] All = [Customer, PlatformOperator, System];
}

public static class TenantLifecycleActions
{
    public const string ActivateAccount = "activate_account";
    public const string StartGrace = "start_grace";
    public const string SuspendAccount = "suspend_account";
    public const string ResumeAccount = "resume_account";
    public const string RequestTermination = "request_termination";
    public const string CompleteTermination = "complete_termination";
    public const string CompleteDeletion = "complete_deletion";
    public const string DisableOrganization = "disable_organization";
    public const string EnableOrganization = "enable_organization";
    public static readonly string[] All =
    [
        ActivateAccount, StartGrace, SuspendAccount, ResumeAccount,
        RequestTermination, CompleteTermination, CompleteDeletion,
        DisableOrganization, EnableOrganization,
    ];
}

public static class SupportAccessScopes
{
    public const string AccountMetadata = "account_metadata";
    public const string OrganizationRead = "organization_read";
    public const string OrganizationWrite = "organization_write";
    public const string DiagnosticBundle = "diagnostic_bundle";
    public static readonly string[] All = [AccountMetadata, OrganizationRead, OrganizationWrite, DiagnosticBundle];
}

public static class SupportAccessGrantStatuses
{
    public const string Requested = "requested";
    public const string Approved = "approved";
    public const string Active = "active";
    public const string Expired = "expired";
    public const string Revoked = "revoked";
    public const string Denied = "denied";
    public static readonly string[] All = [Requested, Approved, Active, Expired, Revoked, Denied];
}

public static class DataExportJobStatuses
{
    public const string Queued = "queued";
    public const string Running = "running";
    public const string Ready = "ready";
    public const string Failed = "failed";
    public const string Expired = "expired";
    public const string Cancelled = "cancelled";
    public static readonly string[] All = [Queued, Running, Ready, Failed, Expired, Cancelled];
}

public static class DeletionJobKinds
{
    public const string OrganizationHardDelete = "organization_hard_delete";
    public const string AccountDelete = "account_delete";
    public const string RetentionPurge = "retention_purge";
    public static readonly string[] All = [OrganizationHardDelete, AccountDelete, RetentionPurge];
}

public static class DeletionJobStatuses
{
    public const string Queued = "queued";
    public const string Running = "running";
    public const string Verifying = "verifying";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public static readonly string[] All = [Queued, Running, Verifying, Succeeded, Failed];
}

public static class OwnershipTransferKinds
{
    public const string AccountOwner = "account_owner";
    public const string OrganizationMove = "organization_move";
    public static readonly string[] All = [AccountOwner, OrganizationMove];
}

public static class OwnershipTransferStatuses
{
    public const string Requested = "requested";
    public const string Consented = "consented";
    public const string Approved = "approved";
    public const string Completed = "completed";
    public const string Cancelled = "cancelled";
    public const string Rejected = "rejected";
    public static readonly string[] All = [Requested, Consented, Approved, Completed, Cancelled, Rejected];
}

public static class PlatformAuditOutcomes
{
    public const string Succeeded = "succeeded";
    public const string Denied = "denied";
    public const string Failed = "failed";
    public static readonly string[] All = [Succeeded, Denied, Failed];
}

public sealed record PlatformActor(string ActorType, string ActorId)
{
    public static PlatformActor Operator(string operatorId) => new(PlatformActorTypes.PlatformOperator, operatorId);

    public static PlatformActor Customer(string actorId) => new(PlatformActorTypes.Customer, actorId);

    public static PlatformActor System(string actorId) => new(PlatformActorTypes.System, actorId);
}

public sealed record PlatformOperatorRecord(
    string OperatorId,
    string Issuer,
    string Subject,
    string DisplayName,
    string Email,
    string Status,
    bool MfaRequired,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? LastSeenAt,
    int RowVersion);

public sealed record PlatformRoleAssignmentRecord(
    string AssignmentId,
    string OperatorId,
    string Role,
    string GrantedByOperatorId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? RevokedAt,
    string? Reason);

public sealed record CustomerAccountRecord(
    string AccountId,
    string DisplayName,
    string? LegalName,
    string Slug,
    string Status,
    string IsolationTier,
    string DataRegion,
    string BillingContactEmail,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ActivatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? TerminatedAt,
    int RowVersion);

public sealed record AccountMemberRecord(
    string AccountMemberId,
    string AccountId,
    string UserId,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? AcceptedAt,
    DateTimeOffset UpdatedAt);

public sealed record AccountRoleAssignmentRecord(
    string AssignmentId,
    string AccountId,
    string AccountMemberId,
    string Role,
    string? GrantedByAccountMemberId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? RevokedAt,
    string? Reason);

public sealed record AccountOrganizationRecord(
    string AccountOrganizationId,
    string AccountId,
    string OrganizationId,
    string Relationship,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    int RowVersion);

public sealed record AccountOwnershipTransferRecord(
    string TransferId,
    string AccountId,
    string Kind,
    string Status,
    string? OrganizationId,
    string? TargetAccountId,
    string RequestedByActorType,
    string RequestedByActorId,
    string? CurrentOwnerMemberId,
    string? ProposedNewOwnerUserId,
    string? ProposedNewOwnerMemberId,
    string? OrganizationOwnerMemberId,
    DateTimeOffset? CurrentOwnerConsentAt,
    DateTimeOffset? ProposedOwnerConsentAt,
    DateTimeOffset? OrganizationOwnerConsentAt,
    DateTimeOffset? TargetAccountOwnerConsentAt,
    string? ApprovedByOperatorId,
    string? Reason,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CompletedAt,
    int RowVersion);

public sealed record ProvisioningJobRecord(
    string JobId,
    string IdempotencyKey,
    string? AccountId,
    string? OrganizationId,
    string? OrganizationDisplayName,
    string Kind,
    string Status,
    int Attempt,
    string? RequestedByOperatorId,
    string? RequestedByUserId,
    string? CurrentStep,
    string? ErrorCode,
    string? ErrorSummary,
    string? LeaseOwner,
    DateTimeOffset? LeaseExpiresAt,
    DateTimeOffset? AvailableAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? FinishedAt,
    int RowVersion);

public sealed record TenantLifecycleEventRecord(
    string EventId,
    string AccountId,
    string? OrganizationId,
    string EventType,
    string FromStatus,
    string ToStatus,
    string ActorType,
    string ActorId,
    string? Reason,
    DateTimeOffset OccurredAt,
    string? MetadataJson);

public sealed record SupportAccessGrantRecord(
    string GrantId,
    string AccountId,
    string? OrganizationId,
    string Scope,
    string Reason,
    string RequestedByOperatorId,
    string? ApprovedByOperatorId,
    string? CustomerConsentByUserId,
    string? ConsentReference,
    string Status,
    DateTimeOffset? StartsAt,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset? RevokedAt,
    int RowVersion);

public sealed record DataExportJobRecord(
    string ExportId,
    string AccountId,
    string OrganizationId,
    string? RequestedByUserId,
    string? RequestedByOperatorId,
    string? SupportGrantId,
    string Status,
    int FormatVersion,
    string? ObjectKey,
    long? SizeBytes,
    string? Sha256,
    string? EncryptionKeyRef,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    string? ErrorCode,
    int RowVersion);

public sealed record DeletionJobRecord(
    string DeletionId,
    string AccountId,
    string OrganizationId,
    string Kind,
    string Status,
    string RequestedByActorType,
    string RequestedByActorId,
    DateTimeOffset? ScheduledFor,
    DateTimeOffset? StartedAt,
    DateTimeOffset? CompletedAt,
    string? CertificateObjectKey,
    string? CertificateSha256,
    string? ErrorCode,
    int RowVersion);

public sealed record DataRegionRecord(
    string RegionId,
    string Provider,
    string Location,
    string Status,
    string ResidencyLabel,
    bool IsDefault);

public sealed record PlatformAuditEventRecord(
    string AuditId,
    DateTimeOffset OccurredAt,
    string ActorType,
    string ActorId,
    string Action,
    string? AccountId,
    string? OrganizationId,
    string TargetType,
    string TargetId,
    string Outcome,
    string? Reason,
    string? MetadataJson);

public sealed record PlatformHealthReport(
    string Module,
    string SchemaVersion,
    bool SchemaReady,
    int OperatorCount,
    int AccountCount,
    int ActiveAccountCount,
    int PendingProvisioningJobCount,
    string DefaultRegion,
    bool SharedOrgLocalExposed,
    bool HostedTrafficEnabled,
    bool BillingEnabled);
