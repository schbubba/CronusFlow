using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Platform.Data;

public sealed partial class PlatformStore :
    IPlatformOperatorRepository,
    IAccountRepository,
    IOwnershipTransferRepository,
    ITenantLifecycleRepository,
    IProvisioningJobRepository,
    IProvisioningOperations,
    ISupportAccessGrantRepository,
    IDataExportJobRepository,
    IDeletionJobRepository,
    IPlatformHealthQuery,
    IPlatformAuditQuery
{
    private readonly string _databasePath;
    private readonly TrustedDataScopeSource _trustedScopes;
    private readonly IPlatformClock _clock;

    public PlatformStore(
        string databasePath,
        TrustedDataScopeSource? trustedScopes = null,
        IPlatformClock? clock = null)
    {
        if (string.IsNullOrWhiteSpace(databasePath))
        {
            throw new ArgumentException("A platform database path is required.", nameof(databasePath));
        }

        _databasePath = Path.GetFullPath(databasePath);
        _trustedScopes = trustedScopes ?? PlatformModuleDatabase.CreatePlatformTrustedScopeSource();
        _clock = clock ?? new SystemPlatformClock();
    }

    private PlatformDbContext CreateContext()
    {
        var context = PlatformModuleDatabase.CreateDbContext(_databasePath);
        context.UseScope(_trustedScopes.CreateScope(PlatformModuleDatabase.TrustedScopeName));
        return context;
    }

    private static void AddAudit(PlatformDbContext context, PlatformAuditEventRecord audit)
    {
        context.PlatformAuditEvents.Add(new PlatformAuditEventEntity
        {
            AuditId = audit.AuditId,
            OccurredAt = audit.OccurredAt,
            ActorType = audit.ActorType,
            ActorId = audit.ActorId,
            Action = audit.Action,
            AccountId = audit.AccountId,
            OrganizationId = audit.OrganizationId,
            TargetType = audit.TargetType,
            TargetId = audit.TargetId,
            Outcome = audit.Outcome,
            Reason = audit.Reason,
            MetadataJson = audit.MetadataJson,
        });
    }

    private static async Task SaveAsync(
        PlatformDbContext context,
        CancellationToken cancellationToken,
        string? uniqueMessage = null,
        string uniqueCode = PlatformErrorCodes.Duplicate,
        string? concurrencyMessage = null)
    {
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            context.ChangeTracker.Clear();
            throw;
        }
        catch (DbUpdateConcurrencyException)
        {
            context.ChangeTracker.Clear();
            throw new PlatformConflictException(
                concurrencyMessage ?? "The platform record changed since it was read.",
                PlatformErrorCodes.RowVersionConflict);
        }
        catch (DbUpdateException exception) when (exception.InnerException is SqliteException { SqliteErrorCode: 19 } sqlite)
        {
            context.ChangeTracker.Clear();
            if (sqlite.Message.Contains("UNIQUE", StringComparison.OrdinalIgnoreCase))
            {
                throw new PlatformConflictException(
                    uniqueMessage ?? "A conflicting platform record exists.",
                    uniqueCode);
            }

            if (sqlite.Message.Contains("CHECK", StringComparison.OrdinalIgnoreCase))
            {
                throw new PlatformValidationException("The platform record violates a schema check constraint.");
            }

            if (sqlite.Message.Contains("FOREIGN KEY", StringComparison.OrdinalIgnoreCase))
            {
                throw new PlatformValidationException("The platform record references a missing record.");
            }

            throw new PlatformValidationException("The platform record violates a schema constraint.");
        }
    }

    private static async Task<TEntity> RequireEntityAsync<TEntity>(
        DbSet<TEntity> set,
        System.Linq.Expressions.Expression<Func<TEntity, bool>> predicate,
        string message) where TEntity : class =>
        await set.FirstOrDefaultAsync(predicate) is { } entity
            ? entity
            : throw new PlatformNotFoundException(message);

    private static DataRegionRecord ToRecord(DataRegionEntity entity) =>
        new(entity.RegionId, entity.Provider, entity.Location, entity.Status, entity.ResidencyLabel, entity.IsDefault);

    private static PlatformOperatorRecord ToRecord(PlatformOperatorEntity entity) =>
        new(entity.OperatorId, entity.Issuer, entity.Subject, entity.DisplayName, entity.Email,
            entity.Status, entity.MfaRequired, entity.CreatedAt, entity.UpdatedAt, entity.LastSeenAt, entity.RowVersion);

    private static PlatformRoleAssignmentRecord ToRecord(PlatformRoleAssignmentEntity entity) =>
        new(entity.AssignmentId, entity.OperatorId, entity.Role, entity.GrantedByOperatorId,
            entity.CreatedAt, entity.RevokedAt, entity.Reason);

    private static CustomerAccountRecord ToRecord(CustomerAccountEntity entity) =>
        new(entity.AccountId, entity.DisplayName, entity.LegalName, entity.Slug, entity.Status,
            entity.IsolationTier, entity.DataRegion, entity.BillingContactEmail, entity.CreatedAt,
            entity.ActivatedAt, entity.UpdatedAt, entity.TerminatedAt, entity.RowVersion);

    private static AccountMemberRecord ToRecord(AccountMemberEntity entity) =>
        new(entity.AccountMemberId, entity.AccountId, entity.UserId, entity.Status,
            entity.CreatedAt, entity.AcceptedAt, entity.UpdatedAt);

    private static AccountRoleAssignmentRecord ToRecord(AccountRoleAssignmentEntity entity) =>
        new(entity.AssignmentId, entity.AccountId, entity.AccountMemberId, entity.Role,
            entity.GrantedByAccountMemberId, entity.CreatedAt, entity.RevokedAt, entity.Reason);

    private static AccountOrganizationRecord ToRecord(AccountOrganizationEntity entity) =>
        new(entity.AccountOrganizationId, entity.AccountId, entity.OrganizationId,
            entity.Relationship, entity.Status, entity.CreatedAt, entity.UpdatedAt, entity.RowVersion);

    private static AccountOwnershipTransferRecord ToRecord(AccountOwnershipTransferEntity entity) =>
        new(entity.TransferId, entity.AccountId, entity.Kind, entity.Status, entity.OrganizationId,
            entity.TargetAccountId, entity.RequestedByActorType, entity.RequestedByActorId,
            entity.CurrentOwnerMemberId, entity.ProposedNewOwnerUserId, entity.ProposedNewOwnerMemberId,
            entity.OrganizationOwnerMemberId,
            entity.CurrentOwnerConsentAt, entity.ProposedOwnerConsentAt, entity.OrganizationOwnerConsentAt,
            entity.TargetAccountOwnerConsentAt, entity.ApprovedByOperatorId, entity.Reason,
            entity.CreatedAt, entity.UpdatedAt, entity.CompletedAt, entity.RowVersion);

    private static ProvisioningJobRecord ToRecord(ProvisioningJobEntity entity) =>
        new(entity.JobId, entity.IdempotencyKey, entity.AccountId, entity.OrganizationId,
            entity.OrganizationDisplayName, entity.Kind, entity.Status, entity.Attempt,
            entity.RequestedByOperatorId, entity.RequestedByUserId, entity.CurrentStep,
            entity.ErrorCode, entity.ErrorSummary, entity.LeaseOwner, entity.LeaseExpiresAt,
            entity.AvailableAt, entity.CreatedAt, entity.StartedAt, entity.FinishedAt, entity.RowVersion);

    private static TenantLifecycleEventRecord ToRecord(TenantLifecycleEventEntity entity) =>
        new(entity.EventId, entity.AccountId, entity.OrganizationId, entity.EventType,
            entity.FromStatus, entity.ToStatus, entity.ActorType, entity.ActorId, entity.Reason,
            entity.OccurredAt, entity.MetadataJson);

    private static SupportAccessGrantRecord ToRecord(SupportAccessGrantEntity entity) =>
        new(entity.GrantId, entity.AccountId, entity.OrganizationId, entity.Scope, entity.Reason,
            entity.RequestedByOperatorId, entity.ApprovedByOperatorId, entity.CustomerConsentByUserId,
            entity.ConsentReference, entity.Status, entity.StartsAt, entity.ExpiresAt,
            entity.CreatedAt, entity.RevokedAt, entity.RowVersion);

    private static DataExportJobRecord ToRecord(DataExportJobEntity entity) =>
        new(entity.ExportId, entity.AccountId, entity.OrganizationId, entity.RequestedByUserId,
            entity.RequestedByOperatorId, entity.SupportGrantId, entity.Status, entity.FormatVersion,
            entity.ObjectKey, entity.SizeBytes, entity.Sha256, entity.EncryptionKeyRef,
            entity.ExpiresAt, entity.CreatedAt, entity.StartedAt, entity.CompletedAt,
            entity.ErrorCode, entity.RowVersion);

    private static DeletionJobRecord ToRecord(DeletionJobEntity entity) =>
        new(entity.DeletionId, entity.AccountId, entity.OrganizationId, entity.Kind, entity.Status,
            entity.RequestedByActorType, entity.RequestedByActorId, entity.ScheduledFor,
            entity.StartedAt, entity.CompletedAt, entity.CertificateObjectKey,
            entity.CertificateSha256, entity.ErrorCode, entity.RowVersion);

    private static PlatformAuditEventRecord ToRecord(PlatformAuditEventEntity entity) =>
        new(entity.AuditId, entity.OccurredAt, entity.ActorType, entity.ActorId, entity.Action,
            entity.AccountId, entity.OrganizationId, entity.TargetType, entity.TargetId,
            entity.Outcome, entity.Reason, entity.MetadataJson);
}
