using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Reporting.Audit;

namespace CronusFlow.Reporting.Data;

internal sealed partial class ReportingRepository
{
    public async Task<int> RecoverExpiredGenerationLeasesAsync(
        string organizationId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        await using var transaction = await BeginIfNeededAsync(cancellationToken).ConfigureAwait(false);
        var recovered = await RecoverExpiredWithinAsync(organizationId, now, cancellationToken)
            .ConfigureAwait(false);
        await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
        return recovered.Count;
    }

    public async Task<IReadOnlyList<ReportGenerationJobRecord>> RecoverExpiredGenerationJobsAsync(
        string organizationId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        await using var transaction = await BeginIfNeededAsync(cancellationToken).ConfigureAwait(false);
        var recovered = await RecoverExpiredWithinAsync(organizationId, now, cancellationToken)
            .ConfigureAwait(false);
        await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
        return recovered;
    }

    private async Task<IReadOnlyList<ReportGenerationJobRecord>> RecoverExpiredWithinAsync(
        string organizationId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var timestamp = Timestamp(now)!;
        var expiry = Timestamp(now.AddDays(_limits.SnapshotRetentionDays))!;
        var running = await _context.GenerationJobs
            .Where(item => item.OrganizationId == organizationId
                && item.State == ReportingGenerationJobStates.Running
                && item.LeaseExpiresAt != null)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var expired = running
            .Where(item => ParseTimestamp(item.LeaseExpiresAt!) <= now
                && (item.CancellationRequested == 1 || item.Attempts >= item.MaxAttempts))
            .ToList();
        if (expired.Count == 0)
        {
            return [];
        }

        foreach (var job in expired)
        {
            if (job.CancellationRequested == 1)
            {
                job.State = ReportingGenerationJobStates.Cancelled;
                job.ErrorCode = "report.generation.cancelled";
            }
            else
            {
                job.State = ReportingGenerationJobStates.Failed;
                job.ErrorCode ??= "report.lease_expired";
            }

            job.LeaseOwner = null;
            job.LeaseExpiresAt = null;
            job.NextAttemptAt = null;
            job.UpdatedAt = timestamp;
            job.TerminalAt ??= timestamp;
            job.SnapshotExpiresAt ??= expiry;
            job.RowVersion += 1;
        }

        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        var snapshots = await _context.Snapshots
            .Where(item => item.OrganizationId == organizationId
                && item.ExpiresAt == null
                && item.DeletedAt == null)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var terminalIds = await _context.GenerationJobs.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && item.TerminalAt != null)
            .Select(item => item.GenerationId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var terminalSet = terminalIds.ToHashSet(StringComparer.Ordinal);
        foreach (var snapshot in snapshots.Where(item => terminalSet.Contains(item.GenerationId)))
        {
            snapshot.ExpiresAt = expiry;
        }

        var recovered = new List<ReportGenerationJobRecord>();
        foreach (var job in expired)
        {
            var record = ToJobRecord(job);
            recovered.Add(record);
            EnqueueRecoveredGenerationAudit(organizationId, record, now);
        }

        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        return recovered;
    }

    private void EnqueueRecoveredGenerationAudit(
        string organizationId,
        ReportGenerationJobRecord job,
        DateTimeOffset now)
    {
        if (!ReportingGenerationJobStates.IsTerminal(job.State))
        {
            return;
        }

        var scopeKind = job.ProjectId is null ? ReportScopeKinds.Organization : ReportScopeKinds.Project;
        if (string.Equals(job.State, ReportingGenerationJobStates.Cancelled, StringComparison.Ordinal))
        {
            var cancelledMetadata = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["generationId"] = job.GenerationId,
                ["reportKey"] = job.ReportKey,
                ["reportVersion"] = job.DefinitionVersion,
                ["scopeKind"] = scopeKind,
                ["outcome"] = "cancelled",
                ["format"] = job.Format,
                ["templateKey"] = job.TemplateKey,
                ["templateVersion"] = job.TemplateVersion,
                ["reasonCode"] = "lease_expired",
            };
            if (job.ProjectId is not null)
            {
                cancelledMetadata["projectId"] = job.ProjectId;
            }

            EnqueueGenerationAudit(organizationId, job.GenerationId,
                new ReportGenerationAuditRequest(
                    ReportingAuditEvents.GenerationCancelled,
                    "cancel",
                    ReportingAuditContract.SuccessOutcome,
                    cancelledMetadata),
                now);
            return;
        }

        var failedMetadata = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["generationId"] = job.GenerationId,
            ["reportKey"] = job.ReportKey,
            ["reportVersion"] = job.DefinitionVersion,
            ["templateKey"] = job.TemplateKey,
            ["templateVersion"] = job.TemplateVersion,
            ["format"] = job.Format,
            ["scopeKind"] = scopeKind,
            ["errorCode"] = job.ErrorCode ?? "report.lease_expired",
        };
        if (job.ProjectId is not null)
        {
            failedMetadata["projectId"] = job.ProjectId;
        }

        if (job.RendererId is not null && job.RendererVersion is not null)
        {
            failedMetadata["rendererId"] = job.RendererId;
            failedMetadata["rendererVersion"] = job.RendererVersion;
        }

        EnqueueGenerationAudit(organizationId, job.GenerationId,
            new ReportGenerationAuditRequest(
                ReportingAuditEvents.GenerationFailed,
                "fail",
                ReportingAuditContract.FailureOutcome,
                failedMetadata),
            now);
    }

    public async Task<bool> RenewGenerationLeaseAsync(
        string organizationId,
        string generationId,
        string leaseOwner,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        RequireOptionalId(generationId, nameof(generationId));
        var owner = RequireSafeText(leaseOwner, 128, nameof(leaseOwner));
        if (leaseDuration <= TimeSpan.Zero
            || leaseDuration > TimeSpan.FromSeconds(ReportingJobPolicies.MaxLeaseSeconds))
        {
            throw new ReportingValidationException(
                $"Lease duration must be between 1 and {ReportingJobPolicies.MaxLeaseSeconds} seconds.",
                "report.job.invalid");
        }

        var timestamp = Timestamp(now)!;
        var expiry = Timestamp(now.Add(leaseDuration))!;
        await using var transaction = await BeginIfNeededAsync(cancellationToken).ConfigureAwait(false);
        var job = await _context.GenerationJobs
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId
                && item.GenerationId == generationId, cancellationToken).ConfigureAwait(false);
        if (job is null
            || job.State != ReportingGenerationJobStates.Running
            || !string.Equals(job.LeaseOwner, owner, StringComparison.Ordinal)
            || job.CancellationRequested != 0
            || job.LeaseExpiresAt is null
            || ParseTimestamp(job.LeaseExpiresAt) <= now)
        {
            await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
            return false;
        }

        job.LeaseExpiresAt = expiry;
        job.UpdatedAt = timestamp;
        job.RowVersion += 1;
        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
        return true;
    }
}
