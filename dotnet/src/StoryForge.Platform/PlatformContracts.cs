namespace StoryForge.Platform;

public interface IPlatformClock
{
    DateTimeOffset UtcNow { get; }
}

public sealed class SystemPlatformClock : IPlatformClock
{
    public DateTimeOffset UtcNow => DateTimeOffset.UtcNow;
}

public interface IPlatformOperatorRepository
{
    Task<int> CountOperatorsAsync(CancellationToken cancellationToken);

    Task<PlatformOperatorRecord?> GetOperatorAsync(string operatorId, CancellationToken cancellationToken);

    Task<IReadOnlyList<PlatformOperatorRecord>> ListOperatorsAsync(int limit, CancellationToken cancellationToken);

    Task CreateOperatorAsync(
        PlatformOperatorRecord operatorRecord,
        PlatformRoleAssignmentRecord ownerAssignment,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken);

    Task UpdateOperatorAsync(PlatformOperatorRecord operatorRecord, int expectedRowVersion, CancellationToken cancellationToken);

    Task<IReadOnlyList<PlatformRoleAssignmentRecord>> ListActiveRolesAsync(
        string operatorId,
        CancellationToken cancellationToken);

    Task<PlatformRoleAssignmentRecord> AssignRoleAsync(
        PlatformRoleAssignmentRecord assignment,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken);

    Task<PlatformRoleAssignmentRecord> RevokeRoleAsync(
        string assignmentId,
        DateTimeOffset revokedAt,
        string actorOperatorId,
        string? reason,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken);

    Task RecordAuditAsync(PlatformAuditEventRecord audit, CancellationToken cancellationToken);
}

public interface IAccountRepository
{
    Task CreateAccountAsync(
        CustomerAccountRecord account,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken);

    Task<CustomerAccountRecord?> GetAccountAsync(string accountId, CancellationToken cancellationToken);

    Task<IReadOnlyList<CustomerAccountRecord>> ListAccountsAsync(int limit, CancellationToken cancellationToken);

    Task<CustomerAccountRecord> UpdateAccountProfileAsync(
        string accountId,
        string displayName,
        string? legalName,
        string billingContactEmail,
        int expectedRowVersion,
        DateTimeOffset updatedAt,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken);

    Task<AccountMemberRecord?> GetMemberAsync(string accountMemberId, CancellationToken cancellationToken);

    Task<IReadOnlyList<AccountMemberRecord>> ListMembersAsync(string accountId, CancellationToken cancellationToken);

    Task<AccountMemberRecord> AddMemberAsync(
        AccountMemberRecord member,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken);

    Task<AccountMemberRecord> AcceptMemberAsync(
        string accountMemberId,
        DateTimeOffset acceptedAt,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken);

    Task<AccountRoleAssignmentRecord> GrantRoleAsync(
        AccountRoleAssignmentRecord assignment,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken);

    Task<AccountRoleAssignmentRecord> RevokeAccountRoleAsync(
        string assignmentId,
        DateTimeOffset revokedAt,
        string actorId,
        string? reason,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken);

    Task<AccountRoleAssignmentRecord?> GetRoleAssignmentAsync(
        string assignmentId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<AccountRoleAssignmentRecord>> ListRoleAssignmentsAsync(
        string accountId,
        string? accountMemberId,
        CancellationToken cancellationToken);

    Task<AccountOrganizationRecord> LinkOrganizationAsync(
        AccountOrganizationRecord link,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken);

    Task<AccountOrganizationRecord?> GetOrganizationLinkAsync(
        string accountOrganizationId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<AccountOrganizationRecord>> ListOrganizationLinksAsync(
        string accountId,
        CancellationToken cancellationToken);

    Task<AccountOrganizationRecord?> FindActiveOrganizationLinkAsync(
        string accountId,
        string organizationId,
        CancellationToken cancellationToken);
}

public sealed record BootstrapOperatorRequest(
    string? OperatorId,
    string Issuer,
    string Subject,
    string DisplayName,
    string Email,
    string? RequestedByOperatorId = null);

public sealed record AssignPlatformRoleRequest(
    string ActorOperatorId,
    string OperatorId,
    string Role,
    string? Reason = null);

public sealed record RevokePlatformRoleRequest(
    string ActorOperatorId,
    string AssignmentId,
    string? Reason = null);

public sealed record UpdateAccountProfileRequest(
    PlatformActor Actor,
    string AccountId,
    string DisplayName,
    string? LegalName,
    string BillingContactEmail,
    int ExpectedRowVersion);

public sealed record CreateCustomerAccountRequest(
    PlatformActor Actor,
    string AccountId,
    string DisplayName,
    string? LegalName,
    string Slug,
    string IsolationTier,
    string DataRegion,
    string BillingContactEmail);

public sealed record AddAccountMemberRequest(
    PlatformActor Actor,
    string AccountId,
    string AccountMemberId,
    string UserId);

public sealed record AcceptAccountMembershipRequest(
    PlatformActor Actor,
    string AccountId,
    string AccountMemberId);

public sealed record GrantAccountRoleRequest(
    PlatformActor Actor,
    string AccountId,
    string AccountMemberId,
    string Role,
    string? Reason = null);

public sealed record RevokeAccountRoleRequest(
    PlatformActor Actor,
    string AccountId,
    string AssignmentId,
    string? Reason = null);

public sealed record LinkOrganizationRequest(
    PlatformActor Actor,
    string AccountId,
    string OrganizationId,
    string Relationship);

public sealed record RequestOwnershipTransferRequest(
    PlatformActor Actor,
    string TransferId,
    string AccountId,
    string Kind,
    string? OrganizationId,
    string? TargetAccountId,
    string? CurrentOwnerMemberId,
    string? ProposedNewOwnerUserId,
    string? ProposedNewOwnerMemberId,
    string? Reason = null,
    string? OrganizationOwnerMemberId = null);

public sealed record TransferConsentKind
{
    public const string CurrentOwner = "current_owner";
    public const string ProposedOwner = "proposed_owner";
    public const string OrganizationOwner = "organization_owner";
    public const string TargetAccountOwner = "target_account_owner";
    public static readonly string[] All = [CurrentOwner, ProposedOwner, OrganizationOwner, TargetAccountOwner];
}

public sealed record RecordOwnershipTransferConsentRequest(
    PlatformActor Actor,
    string TransferId,
    string ConsentKind);

public sealed record ApproveOwnershipTransferRequest(
    PlatformActor Actor,
    string TransferId,
    string? Note = null);

public sealed record CompleteOwnershipTransferRequest(
    PlatformActor Actor,
    string TransferId);

public sealed record CancelOwnershipTransferRequest(
    PlatformActor Actor,
    string TransferId,
    string? Reason = null);

public interface IOwnershipTransferRepository
{
    Task<AccountOwnershipTransferRecord> CreateAsync(
        AccountOwnershipTransferRecord transfer,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken);

    Task<AccountOwnershipTransferRecord?> GetTransferAsync(string transferId, CancellationToken cancellationToken);

    Task<IReadOnlyList<AccountOwnershipTransferRecord>> ListForAccountAsync(
        string accountId,
        CancellationToken cancellationToken);

    Task<AccountOwnershipTransferRecord> RecordConsentAsync(
        string transferId,
        string consentKind,
        PlatformActor actor,
        DateTimeOffset consentedAt,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken);

    Task<AccountOwnershipTransferRecord> ApproveAsync(
        string transferId,
        string operatorId,
        DateTimeOffset approvedAt,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken);

    Task<AccountOwnershipTransferRecord> CompleteAsync(
        string transferId,
        PlatformActor actor,
        DateTimeOffset completedAt,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken);

    Task<AccountOwnershipTransferRecord> CloseAsync(
        string transferId,
        string terminalStatus,
        DateTimeOffset closedAt,
        string? reason,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken);
}

public static class TenantLifecycleEventTypes
{
    public const string AccountActivated = "account_activated";
    public const string AccountGraceStarted = "account_grace_started";
    public const string AccountSuspended = "account_suspended";
    public const string AccountResumed = "account_resumed";
    public const string AccountTerminationRequested = "account_termination_requested";
    public const string AccountTerminated = "account_terminated";
    public const string AccountDeleted = "account_deleted";
    public const string OrganizationDisabled = "organization_disabled";
    public const string OrganizationEnabled = "organization_enabled";
}

public sealed record TenantLifecycleResult(
    string AccountId,
    string? OrganizationId,
    string Action,
    string FromStatus,
    string ToStatus,
    bool Changed,
    TenantLifecycleEventRecord? Event);

public sealed record AccountTransitionRequest(
    string AccountId,
    string Action,
    PlatformActor Actor,
    string? Reason = null);

public sealed record OrganizationTransitionRequest(
    string AccountId,
    string OrganizationId,
    string Action,
    PlatformActor Actor,
    string? Reason = null);

public sealed record AccountTransitionPlan(
    string Action,
    string EventType,
    IReadOnlyDictionary<string, string> AllowedFrom,
    string? FixedToStatus = null,
    string DefaultToStatus = "",
    bool SetActivatedAt = false,
    bool SetTerminatedAt = false);

public interface ITenantLifecycleRepository
{
    Task<TenantLifecycleResult> TransitionAccountAsync(
        string accountId,
        AccountTransitionPlan plan,
        PlatformActor actor,
        string? reason,
        string eventId,
        string auditId,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<TenantLifecycleResult> TransitionOrganizationAsync(
        string accountId,
        string organizationId,
        AccountTransitionPlan plan,
        PlatformActor actor,
        string? reason,
        string eventId,
        string auditId,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<TenantLifecycleEventRecord>> ListAccountEventsAsync(
        string accountId,
        CancellationToken cancellationToken);

    Task<IReadOnlyList<TenantLifecycleEventRecord>> ListOrganizationEventsAsync(
        string organizationId,
        CancellationToken cancellationToken);
}

public interface ITenantLifecycleService
{
    Task<TenantLifecycleResult> TransitionAccountAsync(
        AccountTransitionRequest request,
        CancellationToken cancellationToken);

    Task<TenantLifecycleResult> TransitionOrganizationAsync(
        OrganizationTransitionRequest request,
        CancellationToken cancellationToken);
}

public sealed record OrganizationProvisioningRequest(
    string OrganizationId,
    string DisplayName,
    string OwnerUserId,
    string IdempotencyKey);

public sealed record OrganizationProvisioningResult(
    string OrganizationId,
    string DisplayName,
    bool Created);

public interface IOrganizationProvisioningPort
{
    Task<OrganizationProvisioningResult> EnsureOrganizationAsync(
        OrganizationProvisioningRequest request,
        CancellationToken cancellationToken);
}

public sealed record ProvisioningAccountSnapshot(
    string AccountId,
    string Status,
    string OwnerUserId,
    string OwnerMemberId,
    string OwnerRoleAssignmentId,
    string? PrimaryOrganizationId,
    bool OrganizationLinked);

public sealed record EnqueueCreateAccountRequest(
    PlatformActor Actor,
    string IdempotencyKey,
    string? JobId,
    string AccountId,
    string OrganizationId,
    string OrganizationDisplayName,
    string DisplayName,
    string? LegalName,
    string Slug,
    string IsolationTier,
    string DataRegion,
    string BillingContactEmail,
    string OwnerUserId);

public sealed record EnqueueCreateOrganizationRequest(
    PlatformActor Actor,
    string IdempotencyKey,
    string? JobId,
    string AccountId,
    string OrganizationId,
    string OrganizationDisplayName);

public sealed record EnqueueTransitionJobRequest(
    PlatformActor Actor,
    string IdempotencyKey,
    string? JobId,
    string AccountId,
    string Action);

public interface IProvisioningJobRepository
{
    Task<ProvisioningJobRecord> EnqueueCreateAccountAsync(
        EnqueueCreateAccountRequest request,
        CancellationToken cancellationToken);

    Task<ProvisioningJobRecord> EnqueueCreateOrganizationAsync(
        EnqueueCreateOrganizationRequest request,
        CancellationToken cancellationToken);

    Task<ProvisioningJobRecord> EnqueueTransitionAsync(
        EnqueueTransitionJobRequest request,
        CancellationToken cancellationToken);

    Task<ProvisioningJobRecord?> GetJobAsync(string jobId, CancellationToken cancellationToken);

    Task<ProvisioningJobRecord?> GetByIdempotencyKeyAsync(string idempotencyKey, CancellationToken cancellationToken);

    Task<IReadOnlyList<ProvisioningJobRecord>> ListJobsAsync(int limit, CancellationToken cancellationToken);

    Task<ProvisioningJobRecord?> ClaimNextAsync(
        string workerId,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        int maxAttempts,
        CancellationToken cancellationToken);

    Task<bool> RenewLeaseAsync(
        string jobId,
        string workerId,
        DateTimeOffset now,
        DateTimeOffset leaseExpiresAt,
        CancellationToken cancellationToken);

    Task<bool> MarkStepAsync(
        string jobId,
        string workerId,
        string step,
        CancellationToken cancellationToken);

    Task<ProvisioningJobRecord> CompleteAsync(
        string jobId,
        string workerId,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    Task<ProvisioningJobRecord> FailAsync(
        string jobId,
        string workerId,
        DateTimeOffset now,
        string errorCode,
        string errorSummary,
        DateTimeOffset? retryAt,
        bool terminal,
        CancellationToken cancellationToken);

    Task<ProvisioningJobRecord> CancelAsync(
        string jobId,
        PlatformActor actor,
        string? reason,
        DateTimeOffset now,
        CancellationToken cancellationToken);
}

public interface IProvisioningOperations
{
    Task<ProvisioningAccountSnapshot> EnsureAccountReadyAsync(
        ProvisioningJobRecord job,
        CancellationToken cancellationToken);

    Task<ProvisioningAccountSnapshot> GetAccountSnapshotAsync(
        string accountId,
        CancellationToken cancellationToken);

    Task EnsureOrganizationLinkAsync(
        ProvisioningJobRecord job,
        string ownerUserId,
        CancellationToken cancellationToken);
}

public interface IProvisioningJobHandler
{
    Task<ProvisioningJobRecord> ExecuteAsync(
        ProvisioningJobRecord job,
        string workerId,
        CancellationToken cancellationToken);
}

public interface IDurableJobRunner
{
    Task<ProvisioningJobRecord?> RunOnceAsync(string workerId, CancellationToken cancellationToken);
}

public sealed record RequestSupportAccessRequest(
    PlatformActor Actor,
    string? GrantId,
    string AccountId,
    string? OrganizationId,
    string Scope,
    string Reason,
    string? CustomerConsentByUserId = null,
    string? ConsentReference = null,
    DateTimeOffset? StartsAt = null,
    DateTimeOffset? ExpiresAt = null);

public sealed record SupportAccessActionRequest(
    PlatformActor Actor,
    string GrantId,
    string? Reason = null);

public sealed record ActivateSupportAccessRequest(
    PlatformActor Actor,
    string GrantId,
    DateTimeOffset ExpiresAt);

public sealed record SupportAccessGrantTransition(
    string GrantId,
    string ExpectedStatus,
    string TargetStatus,
    string? ApprovedByOperatorId = null,
    DateTimeOffset? StartsAt = null,
    DateTimeOffset? ExpiresAt = null,
    DateTimeOffset? RevokedAt = null,
    PlatformActor? Actor = null,
    string? Reason = null);

public interface ISupportAccessGrantRepository
{
    Task<SupportAccessGrantRecord> CreateAsync(
        SupportAccessGrantRecord grant,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken);

    Task<SupportAccessGrantRecord?> GetGrantAsync(string grantId, CancellationToken cancellationToken);

    Task<IReadOnlyList<SupportAccessGrantRecord>> ListForAccountAsync(
        string accountId,
        int limit,
        CancellationToken cancellationToken);

    Task<SupportAccessGrantRecord> UpdateAsync(
        SupportAccessGrantRecord grant,
        int expectedRowVersion,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken);
}

public sealed record CreateDataExportJobRequest(
    PlatformActor Actor,
    string? ExportId,
    string AccountId,
    string OrganizationId,
    string? SupportGrantId = null,
    int FormatVersion = 1);

public sealed record DataExportJobActionRequest(
    PlatformActor Actor,
    string ExportId,
    string? Reason = null);

public sealed record CompleteDataExportJobRequest(
    PlatformActor Actor,
    string ExportId,
    string ObjectKey,
    long SizeBytes,
    string Sha256,
    DateTimeOffset ExpiresAt,
    string? EncryptionKeyRef = null);

public sealed record FailDataExportJobRequest(
    PlatformActor Actor,
    string ExportId,
    string ErrorCode,
    string? Reason = null);

public interface IDataExportJobRepository
{
    Task<DataExportJobRecord> CreateAsync(
        DataExportJobRecord job,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken);

    Task<DataExportJobRecord?> GetExportAsync(string exportId, CancellationToken cancellationToken);

    Task<IReadOnlyList<DataExportJobRecord>> ListExportsForOrganizationAsync(
        string organizationId,
        int limit,
        CancellationToken cancellationToken);

    Task<DataExportJobRecord> UpdateAsync(
        DataExportJobRecord job,
        int expectedRowVersion,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken);
}

public sealed record CreateDeletionJobRequest(
    PlatformActor Actor,
    string? DeletionId,
    string AccountId,
    string OrganizationId,
    string Kind,
    DateTimeOffset? ScheduledFor = null,
    string? Reason = null);

public sealed record DeletionJobActionRequest(
    PlatformActor Actor,
    string DeletionId,
    string? Reason = null);

public sealed record CompleteDeletionJobRequest(
    PlatformActor Actor,
    string DeletionId,
    string CertificateObjectKey,
    string CertificateSha256);

public sealed record FailDeletionJobRequest(
    PlatformActor Actor,
    string DeletionId,
    string ErrorCode,
    string? Reason = null);

public interface IDeletionJobRepository
{
    Task<DeletionJobRecord> CreateAsync(
        DeletionJobRecord job,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken);

    Task<DeletionJobRecord?> GetDeletionAsync(string deletionId, CancellationToken cancellationToken);

    Task<IReadOnlyList<DeletionJobRecord>> ListDeletionsForOrganizationAsync(
        string organizationId,
        int limit,
        CancellationToken cancellationToken);

    Task<DeletionJobRecord> UpdateAsync(
        DeletionJobRecord job,
        int expectedRowVersion,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken);
}

public sealed record PlatformModuleScope(string AccountId, string OrganizationId);

public static class PlatformModuleNames
{
    public const string Organization = "organization";
    public const string Workforce = "workforce";
    public const string Projects = "projects";
    public const string Workflows = "workflows";
    public const string Runs = "runs";
    public const string Artifacts = "artifacts";
    public const string Operations = "operations";
    public const string Databases = "databases";
    public const string Reporting = "reporting";
    public const string Calendar = "calendar";
    public const string Email = "email";
    public const string Webhooks = "webhooks";
    public static readonly string[] All =
    [
        Organization, Workforce, Projects, Workflows, Runs, Artifacts,
        Operations, Databases, Reporting, Calendar, Email, Webhooks,
    ];
}

public sealed record PlatformModuleOperationEvidence(
    string ModuleName,
    string Operation,
    PlatformModuleScope Scope,
    string IdempotencyKey,
    bool Succeeded,
    long RecordsProcessed,
    string? FailureCode = null,
    string? FailureMessage = null);

public sealed record PlatformModuleOperationReport(
    string Operation,
    PlatformModuleScope Scope,
    string IdempotencyKey,
    bool Succeeded,
    IReadOnlyList<PlatformModuleOperationEvidence> Evidence,
    IReadOnlyList<string> FailedModules,
    IReadOnlyList<string> PendingModules,
    bool Complete = false);

public interface IPlatformModuleHook
{
    string ModuleName { get; }

    Task<PlatformModuleOperationEvidence> ProvisionAsync(
        PlatformModuleScope scope,
        string idempotencyKey,
        CancellationToken cancellationToken);

    Task<PlatformModuleOperationEvidence> PurgeAsync(
        PlatformModuleScope scope,
        string idempotencyKey,
        CancellationToken cancellationToken);
}

public enum ObjectStorageRetentionClass
{
    Export = 1,
    Certificate = 2,
    Diagnostic = 3,
    Temporary = 4,
}

public sealed record ObjectStorageScope(string AccountId, string OrganizationId);

public sealed record ObjectStoragePutRequest(
    ObjectStorageScope Scope,
    string RelativeKey,
    byte[] Content,
    string ContentType,
    ObjectStorageRetentionClass RetentionClass,
    DateTimeOffset? ExpiresAt = null,
    IReadOnlyDictionary<string, string>? Metadata = null);

public sealed record ObjectStorageObject(
    string ScopeAccountId,
    string ScopeOrganizationId,
    string RelativeKey,
    string Key,
    long SizeBytes,
    string Sha256,
    string ContentType,
    ObjectStorageRetentionClass RetentionClass,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ExpiresAt,
    IReadOnlyDictionary<string, string> Metadata);

public sealed record ObjectStorageRead(ObjectStorageObject Info, byte[] Content);

public interface IObjectStorage
{
    Task<ObjectStorageObject> PutAsync(
        ObjectStoragePutRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken);

    Task<ObjectStorageObject?> GetMetadataAsync(
        ObjectStorageScope scope,
        string relativeKey,
        CancellationToken cancellationToken);

    Task<ObjectStorageRead?> GetAsync(
        ObjectStorageScope scope,
        string relativeKey,
        CancellationToken cancellationToken);

    Task<bool> DeleteAsync(
        ObjectStorageScope scope,
        string relativeKey,
        CancellationToken cancellationToken);
}
