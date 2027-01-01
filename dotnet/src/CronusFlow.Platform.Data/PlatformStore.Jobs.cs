using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Platform.Data;

public sealed partial class PlatformStore
{
    public async Task<SupportAccessGrantRecord> CreateAsync(
        SupportAccessGrantRecord grant,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        context.SupportAccessGrants.Add(new SupportAccessGrantEntity
        {
            GrantId = grant.GrantId,
            AccountId = grant.AccountId,
            OrganizationId = grant.OrganizationId,
            Scope = grant.Scope,
            Reason = grant.Reason,
            RequestedByOperatorId = grant.RequestedByOperatorId,
            ApprovedByOperatorId = grant.ApprovedByOperatorId,
            CustomerConsentByUserId = grant.CustomerConsentByUserId,
            ConsentReference = grant.ConsentReference,
            Status = grant.Status,
            StartsAt = grant.StartsAt,
            ExpiresAt = grant.ExpiresAt,
            CreatedAt = grant.CreatedAt,
            RevokedAt = grant.RevokedAt,
            RowVersion = grant.RowVersion,
        });
        AddAudit(context, audit);
        await SaveAsync(
            context,
            cancellationToken,
            "An active support access grant already exists for this scope.").ConfigureAwait(false);
        return grant;
    }

    public async Task<SupportAccessGrantRecord?> GetGrantAsync(
        string grantId,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var entity = await context.SupportAccessGrants.AsNoTracking()
            .SingleOrDefaultAsync(item => item.GrantId == grantId, cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<IReadOnlyList<SupportAccessGrantRecord>> ListForAccountAsync(
        string accountId,
        int limit,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var rows = await context.SupportAccessGrants.AsNoTracking()
            .Where(item => item.AccountId == accountId)
            .OrderByDescending(item => item.CreatedAt).ThenByDescending(item => item.GrantId)
            .Take(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(ToRecord).ToArray();
    }

    public async Task<SupportAccessGrantRecord> UpdateAsync(
        SupportAccessGrantRecord grant,
        int expectedRowVersion,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var entity = await context.SupportAccessGrants
            .SingleOrDefaultAsync(item => item.GrantId == grant.GrantId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Support access grant was not found.");
        if (entity.RowVersion != expectedRowVersion)
        {
            throw new PlatformConflictException(
                "The support access grant changed since it was read.",
                PlatformErrorCodes.RowVersionConflict);
        }

        entity.OrganizationId = grant.OrganizationId;
        entity.Scope = grant.Scope;
        entity.Reason = grant.Reason;
        entity.ApprovedByOperatorId = grant.ApprovedByOperatorId;
        entity.CustomerConsentByUserId = grant.CustomerConsentByUserId;
        entity.ConsentReference = grant.ConsentReference;
        entity.Status = grant.Status;
        entity.StartsAt = grant.StartsAt;
        entity.ExpiresAt = grant.ExpiresAt;
        entity.RevokedAt = grant.RevokedAt;
        entity.RowVersion = expectedRowVersion + 1;
        AddAudit(context, audit);
        await SaveAsync(
            context,
            cancellationToken,
            "An active support access grant already exists for this scope.",
            concurrencyMessage: "The support access grant changed since it was read.").ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<DataExportJobRecord> CreateAsync(
        DataExportJobRecord job,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        context.DataExportJobs.Add(new DataExportJobEntity
        {
            ExportId = job.ExportId,
            AccountId = job.AccountId,
            OrganizationId = job.OrganizationId,
            RequestedByUserId = job.RequestedByUserId,
            RequestedByOperatorId = job.RequestedByOperatorId,
            SupportGrantId = job.SupportGrantId,
            Status = job.Status,
            FormatVersion = job.FormatVersion,
            ObjectKey = job.ObjectKey,
            SizeBytes = job.SizeBytes,
            Sha256 = job.Sha256,
            EncryptionKeyRef = job.EncryptionKeyRef,
            ExpiresAt = job.ExpiresAt,
            CreatedAt = job.CreatedAt,
            StartedAt = job.StartedAt,
            CompletedAt = job.CompletedAt,
            ErrorCode = job.ErrorCode,
            RowVersion = job.RowVersion,
        });
        AddAudit(context, audit);
        await SaveAsync(
            context,
            cancellationToken,
            "A data export job with this id already exists.").ConfigureAwait(false);
        return job;
    }

    public async Task<DataExportJobRecord?> GetExportAsync(
        string exportId,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var entity = await context.DataExportJobs.AsNoTracking()
            .SingleOrDefaultAsync(item => item.ExportId == exportId, cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<IReadOnlyList<DataExportJobRecord>> ListExportsForOrganizationAsync(
        string organizationId,
        int limit,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var rows = await context.DataExportJobs.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId)
            .OrderByDescending(item => item.CreatedAt).ThenByDescending(item => item.ExportId)
            .Take(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(ToRecord).ToArray();
    }

    public async Task<DataExportJobRecord> UpdateAsync(
        DataExportJobRecord job,
        int expectedRowVersion,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var entity = await context.DataExportJobs
            .SingleOrDefaultAsync(item => item.ExportId == job.ExportId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Data export job was not found.");
        if (entity.RowVersion != expectedRowVersion)
        {
            throw new PlatformConflictException(
                "The data export job changed since it was read.",
                PlatformErrorCodes.RowVersionConflict);
        }

        entity.SupportGrantId = job.SupportGrantId;
        entity.Status = job.Status;
        entity.FormatVersion = job.FormatVersion;
        entity.ObjectKey = job.ObjectKey;
        entity.SizeBytes = job.SizeBytes;
        entity.Sha256 = job.Sha256;
        entity.EncryptionKeyRef = job.EncryptionKeyRef;
        entity.ExpiresAt = job.ExpiresAt;
        entity.StartedAt = job.StartedAt;
        entity.CompletedAt = job.CompletedAt;
        entity.ErrorCode = job.ErrorCode;
        entity.RowVersion = expectedRowVersion + 1;
        AddAudit(context, audit);
        await SaveAsync(
            context,
            cancellationToken,
            concurrencyMessage: "The data export job changed since it was read.").ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<DeletionJobRecord> CreateAsync(
        DeletionJobRecord job,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        context.DeletionJobs.Add(new DeletionJobEntity
        {
            DeletionId = job.DeletionId,
            AccountId = job.AccountId,
            OrganizationId = job.OrganizationId,
            Kind = job.Kind,
            Status = job.Status,
            RequestedByActorType = job.RequestedByActorType,
            RequestedByActorId = job.RequestedByActorId,
            ScheduledFor = job.ScheduledFor,
            CreatedAt = audit.OccurredAt,
            StartedAt = job.StartedAt,
            CompletedAt = job.CompletedAt,
            CertificateObjectKey = job.CertificateObjectKey,
            CertificateSha256 = job.CertificateSha256,
            ErrorCode = job.ErrorCode,
            RowVersion = job.RowVersion,
        });
        AddAudit(context, audit);
        await SaveAsync(
            context,
            cancellationToken,
            "A deletion job with this id already exists.").ConfigureAwait(false);
        return job;
    }

    public async Task<DeletionJobRecord?> GetDeletionAsync(
        string deletionId,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var entity = await context.DeletionJobs.AsNoTracking()
            .SingleOrDefaultAsync(item => item.DeletionId == deletionId, cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<IReadOnlyList<DeletionJobRecord>> ListDeletionsForOrganizationAsync(
        string organizationId,
        int limit,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var rows = await context.DeletionJobs.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId)
            .OrderByDescending(item => item.CreatedAt).ThenByDescending(item => item.DeletionId)
            .Take(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(ToRecord).ToArray();
    }

    public async Task<DeletionJobRecord> UpdateAsync(
        DeletionJobRecord job,
        int expectedRowVersion,
        PlatformAuditEventRecord audit,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var entity = await context.DeletionJobs
            .SingleOrDefaultAsync(item => item.DeletionId == job.DeletionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Deletion job was not found.");
        if (entity.RowVersion != expectedRowVersion)
        {
            throw new PlatformConflictException(
                "The deletion job changed since it was read.",
                PlatformErrorCodes.RowVersionConflict);
        }

        entity.Status = job.Status;
        entity.ScheduledFor = job.ScheduledFor;
        entity.StartedAt = job.StartedAt;
        entity.CompletedAt = job.CompletedAt;
        entity.CertificateObjectKey = job.CertificateObjectKey;
        entity.CertificateSha256 = job.CertificateSha256;
        entity.ErrorCode = job.ErrorCode;
        entity.RowVersion = expectedRowVersion + 1;
        AddAudit(context, audit);
        await SaveAsync(
            context,
            cancellationToken,
            concurrencyMessage: "The deletion job changed since it was read.").ConfigureAwait(false);
        return ToRecord(entity);
    }
}
