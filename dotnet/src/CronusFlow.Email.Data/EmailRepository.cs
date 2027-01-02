using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;
using CronusFlow.Email;

namespace CronusFlow.Email.Data;

/// <summary>EF Core repository for email.db compatibility operations and read models.</summary>
internal sealed partial class EmailRepository :
    IEmailStore,
    IEmailConnectionRepository,
    IEmailWorkflowRepository,
    IEmailInboundRepository,
    IEmailIdempotencyRepository,
    IEmailReadQueries
{
    private static readonly string[] OrganizationTables =
    [
        "email_trigger_jobs",
        "email_inbound_receipts",
        "email_inbound_cursors",
        "email_inbound_bindings",
        "email_send_exceptions",
        "email_send_outbox",
        "email_draft_approvals",
        "email_draft_versions",
        "email_drafts",
        "email_idempotency",
        "email_connection_grants",
        "email_connections",
    ];

    private readonly string _databasePath;
    private readonly TrustedDataScopeSource _trustedScopes;
    private readonly object _gate = new();

    public EmailRepository(string databasePath, TrustedDataScopeSource? trustedScopes = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _databasePath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
        _trustedScopes = trustedScopes ?? EmailModuleDatabase.CreateHostTrustedScopeSource();
    }

    public string DatabasePath => _databasePath;

    public int SchemaVersion => EmailModuleDatabase.SchemaVersion;

    private EmailDbContext Open(string organizationId)
    {
        var context = EmailModuleDatabase.CreateDbContext(_databasePath);
        context.UseScope(DataScope.ForOrganization(organizationId));
        return context;
    }

    private EmailDbContext OpenTrusted(string purpose = "background-worker", string? organizationId = null)
    {
        var context = EmailModuleDatabase.CreateDbContext(_databasePath);
        context.UseScope(_trustedScopes.CreateScope(purpose, organizationId));
        return context;
    }


    public void Initialize()
    {
        var directory = Path.GetDirectoryName(_databasePath)!;
        var coordinator = new CronusFlowSchemaCoordinator(
            new CronusFlowDataOptions(CronusFlowDataProvider.Sqlite, directory));
        coordinator.InitializeAsync([EmailModuleDatabase.CreateDescriptor()], CancellationToken.None)
            .ConfigureAwait(false).GetAwaiter().GetResult();
    }

    public int PurgeOrganization(string organizationId)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        lock (_gate)
        {
            using var context = OpenTrusted("organization-purge", organizationId);
            using var transaction = context.Database.BeginTransaction();
            var removed = 0;
            removed += context.TriggerJobs.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
            removed += context.InboundReceipts.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
            removed += context.InboundCursors.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
            removed += context.InboundBindings.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
            removed += context.SendExceptions.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
            removed += context.Sends.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
            removed += context.DraftApprovals.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
            removed += context.DraftVersions.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
            removed += context.Drafts.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
            removed += context.IdempotencyKeys.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
            removed += context.ConnectionGrants.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
            removed += context.Connections.Where(item => item.OrganizationId == organizationId).ExecuteDelete();
            transaction.Commit();
            return removed;
        }
    }

    public int PurgeAllData()
    {
        lock (_gate)
        {
            using var context = OpenTrusted("organization-purge");
            using var transaction = context.Database.BeginTransaction();
            var removed = 0;
            removed += context.TriggerJobs.ExecuteDelete();
            removed += context.InboundReceipts.ExecuteDelete();
            removed += context.InboundCursors.ExecuteDelete();
            removed += context.InboundBindings.ExecuteDelete();
            removed += context.SendExceptions.ExecuteDelete();
            removed += context.Sends.ExecuteDelete();
            removed += context.DraftApprovals.ExecuteDelete();
            removed += context.DraftVersions.ExecuteDelete();
            removed += context.Drafts.ExecuteDelete();
            removed += context.IdempotencyKeys.ExecuteDelete();
            removed += context.ConnectionGrants.ExecuteDelete();
            removed += context.Connections.ExecuteDelete();
            transaction.Commit();
            return removed;
        }
    }

    public int DisableAllForRestore(DateTimeOffset now)
    {
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = OpenTrusted("restore");
            return context.Connections
                .Where(item => item.Status != EmailConnectionStatuses.Revoked)
                .ExecuteUpdate(setters => setters
                    .SetProperty(item => item.Status, EmailConnectionStatuses.Disabled)
                    .SetProperty(item => item.VerifiedAt, (DateTimeOffset?)null)
                    .SetProperty(item => item.LastVerifiedAt, (DateTimeOffset?)null)
                    .SetProperty(item => item.LastErrorCode, (string?)null)
                    .SetProperty(item => item.Version, item => item.Version + 1)
                    .SetProperty(item => item.UpdatedAt, nowUtc));
        }
    }


    public bool TryGetIdempotency(
        string organizationId,
        string route,
        string idempotencyKey,
        out EmailIdempotencyRecord record,
        DateTimeOffset? now = null)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        route = RequireRoute(route);
        idempotencyKey = RequireIdempotencyKey(idempotencyKey);
        var cutoff = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            var entity = context.IdempotencyKeys.AsNoTracking().SingleOrDefault(
                item => item.OrganizationId == organizationId
                    && item.Route == route
                    && item.IdempotencyKey == idempotencyKey);
            if (entity is null)
            {
                record = null!;
                return false;
            }

            if (entity.ExpiresAt <= cutoff)
            {
                context.IdempotencyKeys
                    .Where(item => item.OrganizationId == organizationId
                        && item.Route == route
                        && item.IdempotencyKey == idempotencyKey)
                    .ExecuteDelete();
                record = null!;
                return false;
            }

            record = ToIdempotency(entity);
            return true;
        }
    }

    public void SaveIdempotency(EmailIdempotencyRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var organizationId = EmailValidation.RequireSafeId(record.OrganizationId, "organizationId");
        var route = RequireRoute(record.Route);
        var key = RequireIdempotencyKey(record.IdempotencyKey);
        var fingerprint = record.RequestFingerprint;
        if (string.IsNullOrEmpty(fingerprint) || fingerprint.Length != 64
            || fingerprint.Any(character => !char.IsAsciiHexDigit(character)))
        {
            throw new EmailValidationException("requestFingerprint must be 64 hexadecimal characters.");
        }

        fingerprint = fingerprint.ToLowerInvariant();
        var createdAt = record.CreatedAt.ToUniversalTime();
        var expiresAt = createdAt.AddHours(EmailLimits.IdempotencyRetentionHours);
        lock (_gate)
        {
            using var context = Open(organizationId);
            context.IdempotencyKeys.Add(new EmailIdempotencyEntity
            {
                OrganizationId = organizationId,
                Route = route,
                IdempotencyKey = key,
                RequestFingerprint = fingerprint,
                ResponseStatus = record.ResponseStatus,
                ResponseContentType = record.ResponseContentType,
                ResponseLocation = record.ResponseLocation,
                ResponseBody = record.ResponseBody,
                ResourceId = record.ResourceId,
                CreatedAt = createdAt,
                ExpiresAt = expiresAt,
            });
            try
            {
                context.SaveChanges();
            }
            catch (DbUpdateException exception) when (IsUnique(exception))
            {
                throw new EmailConflictException("An idempotency record with this key already exists.");
            }
        }
    }

    public int PurgeIdempotencyBefore(string organizationId, DateTimeOffset cutoff)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        var cutoffUtc = cutoff.ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            return context.IdempotencyKeys
                .Where(item => item.OrganizationId == organizationId && item.CreatedAt < cutoffUtc)
                .ExecuteDelete();
        }
    }

    public int PurgeAllIdempotencyBefore(DateTimeOffset cutoff)
    {
        var cutoffUtc = cutoff.ToUniversalTime();
        lock (_gate)
        {
            using var context = OpenTrusted("organization-purge");
            return context.IdempotencyKeys.Where(item => item.CreatedAt < cutoffUtc).ExecuteDelete();
        }
    }

    public void RestoreConnection(EmailConnectionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        lock (_gate)
        {
            using var context = OpenTrusted("recovery", record.OrganizationId);
            using var transaction = context.Database.BeginTransaction();
            context.Connections
                .Where(item => item.OrganizationId == record.OrganizationId
                    && item.ConnectionId == record.ConnectionId)
                .ExecuteDelete();
            context.Connections.Add(ToEntity(record));
            context.SaveChanges();
            transaction.Commit();
        }
    }

    public void DeleteConnectionForRollback(string organizationId, string connectionId)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        connectionId = EmailValidation.RequireSafeId(connectionId, "connectionId");
        lock (_gate)
        {
            using var context = OpenTrusted("recovery", organizationId);
            using var transaction = context.Database.BeginTransaction();
            context.ConnectionGrants
                .Where(item => item.OrganizationId == organizationId && item.ConnectionId == connectionId)
                .ExecuteDelete();
            context.Connections
                .Where(item => item.OrganizationId == organizationId && item.ConnectionId == connectionId)
                .ExecuteDelete();
            transaction.Commit();
        }
    }

    public void RestoreGrant(EmailConnectionGrantRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        lock (_gate)
        {
            using var context = OpenTrusted("recovery", record.OrganizationId);
            using var transaction = context.Database.BeginTransaction();
            context.ConnectionGrants
                .Where(item => item.OrganizationId == record.OrganizationId
                    && ((item.ConnectionId == record.ConnectionId && item.ProjectId == record.ProjectId)
                        || item.GrantId == record.GrantId))
                .ExecuteDelete();
            context.ConnectionGrants.Add(new EmailConnectionGrantEntity
            {
                OrganizationId = record.OrganizationId,
                GrantId = record.GrantId,
                ConnectionId = record.ConnectionId,
                ProjectId = record.ProjectId,
                OperationsJson = JsonSerializer.Serialize(record.Operations),
                Status = record.Status,
                Version = record.Version,
                CreatedAt = record.CreatedAt.ToUniversalTime(),
                UpdatedAt = record.UpdatedAt.ToUniversalTime(),
                RevokedAt = record.RevokedAt?.ToUniversalTime(),
            });
            context.SaveChanges();
            transaction.Commit();
        }
    }

    public void DeleteGrantForRollback(
        string organizationId,
        string connectionId,
        string projectId,
        string? grantId = null)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        connectionId = EmailValidation.RequireSafeId(connectionId, "connectionId");
        projectId = EmailValidation.RequireSafeId(projectId, "projectId");
        lock (_gate)
        {
            using var context = OpenTrusted("recovery", organizationId);
            if (grantId is null)
            {
                context.ConnectionGrants
                    .Where(item => item.OrganizationId == organizationId
                        && item.ConnectionId == connectionId
                        && item.ProjectId == projectId)
                    .ExecuteDelete();
            }
            else
            {
                context.ConnectionGrants
                    .Where(item => item.OrganizationId == organizationId && item.GrantId == grantId)
                    .ExecuteDelete();
            }
        }
    }

    public void RollbackDecision(string organizationId, string draftId, string approvalId, int originalVersion, DateTimeOffset now)
    {
        organizationId = EmailValidation.RequireSafeId(organizationId, "organizationId");
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            context.Sends
                .Where(item => item.OrganizationId == organizationId && item.ApprovalId == approvalId)
                .ExecuteDelete();
            context.DraftApprovals
                .Where(item => item.OrganizationId == organizationId && item.ApprovalId == approvalId)
                .ExecuteDelete();
            context.Drafts
                .Where(item => item.OrganizationId == organizationId && item.DraftId == draftId)
                .ExecuteUpdate(setters => setters
                    .SetProperty(item => item.Status, EmailDraftStatuses.PendingApproval)
                    .SetProperty(item => item.Version, originalVersion)
                    .SetProperty(item => item.UpdatedAt, nowUtc));
            transaction.Commit();
        }
    }
}
