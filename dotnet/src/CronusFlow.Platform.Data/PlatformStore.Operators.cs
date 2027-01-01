using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Platform.Data;

public sealed partial class PlatformStore
{
    public async Task<int> CountOperatorsAsync(CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        return await context.Operators.AsNoTracking().CountAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<PlatformOperatorRecord?> GetOperatorAsync(
        string operatorId,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var entity = await context.Operators.AsNoTracking()
            .SingleOrDefaultAsync(item => item.OperatorId == operatorId, cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<IReadOnlyList<PlatformOperatorRecord>> ListOperatorsAsync(
        int limit,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var rows = await context.Operators.AsNoTracking()
            .OrderBy(item => item.CreatedAt).ThenBy(item => item.OperatorId)
            .Take(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(ToRecord).ToArray();
    }

    public async Task CreateOperatorAsync(
        PlatformOperatorRecord operatorRecord,
        PlatformRoleAssignmentRecord ownerAssignment,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        context.Operators.Add(new PlatformOperatorEntity
        {
            OperatorId = operatorRecord.OperatorId,
            Issuer = operatorRecord.Issuer,
            Subject = operatorRecord.Subject,
            DisplayName = operatorRecord.DisplayName,
            Email = operatorRecord.Email,
            Status = operatorRecord.Status,
            MfaRequired = operatorRecord.MfaRequired,
            CreatedAt = operatorRecord.CreatedAt,
            UpdatedAt = operatorRecord.UpdatedAt,
            LastSeenAt = operatorRecord.LastSeenAt,
            RowVersion = operatorRecord.RowVersion,
        });
        context.PlatformRoleAssignments.Add(new PlatformRoleAssignmentEntity
        {
            AssignmentId = ownerAssignment.AssignmentId,
            OperatorId = ownerAssignment.OperatorId,
            Role = ownerAssignment.Role,
            GrantedByOperatorId = ownerAssignment.GrantedByOperatorId,
            CreatedAt = ownerAssignment.CreatedAt,
            RevokedAt = ownerAssignment.RevokedAt,
            Reason = ownerAssignment.Reason,
        });
        AddAudit(context, audit);
        await SaveAsync(
            context,
            cancellationToken,
            "A platform operator with this identity already exists.").ConfigureAwait(false);
    }

    public async Task UpdateOperatorAsync(
        PlatformOperatorRecord operatorRecord,
        int expectedRowVersion,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var entity = await context.Operators
            .SingleOrDefaultAsync(item => item.OperatorId == operatorRecord.OperatorId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Platform operator was not found.");
        if (entity.RowVersion != expectedRowVersion)
        {
            throw new PlatformConflictException(
                "The platform operator changed since it was read.",
                PlatformErrorCodes.RowVersionConflict);
        }

        entity.DisplayName = operatorRecord.DisplayName;
        entity.Email = operatorRecord.Email;
        entity.Status = operatorRecord.Status;
        entity.UpdatedAt = operatorRecord.UpdatedAt;
        entity.LastSeenAt = operatorRecord.LastSeenAt;
        entity.RowVersion = expectedRowVersion + 1;
        await SaveAsync(
            context,
            cancellationToken,
            concurrencyMessage: "The platform operator changed since it was read.").ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<PlatformRoleAssignmentRecord>> ListActiveRolesAsync(
        string operatorId,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var rows = await context.PlatformRoleAssignments.AsNoTracking()
            .Where(item => item.OperatorId == operatorId && item.RevokedAt == null)
            .OrderBy(item => item.CreatedAt).ThenBy(item => item.AssignmentId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(ToRecord).ToArray();
    }

    public async Task<PlatformRoleAssignmentRecord> AssignRoleAsync(
        PlatformRoleAssignmentRecord assignment,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        context.PlatformRoleAssignments.Add(new PlatformRoleAssignmentEntity
        {
            AssignmentId = assignment.AssignmentId,
            OperatorId = assignment.OperatorId,
            Role = assignment.Role,
            GrantedByOperatorId = assignment.GrantedByOperatorId,
            CreatedAt = assignment.CreatedAt,
            RevokedAt = null,
            Reason = assignment.Reason,
        });
        AddAudit(context, audit);
        await SaveAsync(
            context,
            cancellationToken,
            "The platform operator already has this active platform role.",
            PlatformErrorCodes.Duplicate).ConfigureAwait(false);
        return assignment;
    }

    public async Task<PlatformRoleAssignmentRecord> RevokeRoleAsync(
        string assignmentId,
        DateTimeOffset revokedAt,
        string actorOperatorId,
        string? reason,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var entity = await context.PlatformRoleAssignments
            .SingleOrDefaultAsync(item => item.AssignmentId == assignmentId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Platform role assignment was not found.");
        if (entity.RevokedAt is not null)
        {
            return ToRecord(entity);
        }

        entity.RevokedAt = revokedAt;
        entity.Reason = reason ?? entity.Reason;
        AddAudit(context, audit);
        await SaveAsync(context, cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task RecordAuditAsync(
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        AddAudit(context, audit);
        await SaveAsync(context, cancellationToken).ConfigureAwait(false);
    }

    public async Task<PlatformHealthReport> GetHealthAsync(CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var operatorCount = await context.Operators.AsNoTracking().CountAsync(cancellationToken).ConfigureAwait(false);
        var accountCount = await context.CustomerAccounts.AsNoTracking().CountAsync(cancellationToken).ConfigureAwait(false);
        var activeCount = await context.CustomerAccounts.AsNoTracking()
            .CountAsync(item => item.Status == AccountStatuses.Active, cancellationToken).ConfigureAwait(false);
        var pendingJobs = await context.ProvisioningJobs.AsNoTracking()
            .CountAsync(item => item.Status == ProvisioningJobStatuses.Pending, cancellationToken).ConfigureAwait(false);
        var defaultRegion = await context.DataRegions.AsNoTracking()
            .Where(item => item.IsDefault)
            .Select(item => item.RegionId)
            .SingleOrDefaultAsync(cancellationToken).ConfigureAwait(false)
            ?? string.Empty;
        return new PlatformHealthReport(
            PlatformModuleDatabase.ModuleName,
            PlatformModuleDatabase.SchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
            SchemaReady: true,
            operatorCount,
            accountCount,
            activeCount,
            pendingJobs,
            defaultRegion,
            SharedOrgLocalExposed: false,
            HostedTrafficEnabled: false,
            BillingEnabled: false);
    }

    public async Task<IReadOnlyList<PlatformAuditEventRecord>> ListAuditEventsAsync(
        int limit,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var rows = await context.PlatformAuditEvents.AsNoTracking()
            .OrderByDescending(item => item.OccurredAt).ThenByDescending(item => item.AuditId)
            .Take(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(ToRecord).ToArray();
    }
}
