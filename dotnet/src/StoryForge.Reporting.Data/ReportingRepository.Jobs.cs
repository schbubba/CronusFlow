using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StoryForge.Reporting.Audit;

namespace StoryForge.Reporting.Data;

internal sealed partial class ReportingRepository
{
    public async Task<ReportGenerationCreateResult> CreateGenerationJobAsync(
        ReportGenerationJobRequest request,
        ReportGenerationRequestInput? requestInput,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        if (requestInput is not null)
        {
            ValidateRequestInput(requestInput);
        }

        ArgumentNullException.ThrowIfNull(request);
        RequireOrganization(request.OrganizationId);
        RequireOptionalId(request.ProjectId, nameof(request.ProjectId));
        ReportingIdentifiers.Validate(request.ReportKey, nameof(request.ReportKey));
        ReportingIdentifiers.ValidateVersion(request.DefinitionVersion, nameof(request.DefinitionVersion));
        ReportingIdentifiers.Validate(request.TemplateKey, nameof(request.TemplateKey));
        ReportingIdentifiers.ValidateVersion(request.TemplateVersion, nameof(request.TemplateVersion));
        if (!ReportFormats.IsValid(request.Format))
        {
            throw new ReportingValidationException("format must be xlsx, docx or pdf.", "report.format.invalid");
        }

        RequireIdempotencyKey(request.IdempotencyKey);
        var fingerprint = RequireFingerprint(request.RequestFingerprint);
        if (request.MaxAttempts < 1 || request.MaxAttempts > ReportingJobPolicies.MaxAttempts)
        {
            throw new ReportingValidationException(
                $"maxAttempts must be between 1 and {ReportingJobPolicies.MaxAttempts}.",
                "report.job.invalid");
        }

        var timestamp = Timestamp(now)!;
        await using var transaction = await BeginIfNeededAsync(cancellationToken).ConfigureAwait(false);
        var existing = await FindGenerationByIdempotencyAsync(
            request.OrganizationId, request.IdempotencyKey, cancellationToken).ConfigureAwait(false);
        if (existing is not null)
        {
            if (!string.Equals(existing.RequestFingerprint, fingerprint, StringComparison.Ordinal))
            {
                throw new ReportingConflictException(
                    "The idempotency key was already used with a different request.",
                    "report.idempotency.conflict");
            }

            await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
            return new ReportGenerationCreateResult(ToJobRecord(existing), Created: false);
        }

        var definitionEntity = await _context.DefinitionVersions.AsNoTracking()
            .SingleOrDefaultAsync(item => item.OrganizationId == request.OrganizationId
                && item.ReportKey == request.ReportKey
                && item.Version == request.DefinitionVersion, cancellationToken).ConfigureAwait(false);
        if (definitionEntity is null)
        {
            throw new ReportingNotFoundException(
                "Report definition version was not found.", "report.version.not_found");
        }

        var templateEntity = await _context.TemplateVersions.AsNoTracking()
            .SingleOrDefaultAsync(item => item.OrganizationId == request.OrganizationId
                && item.TemplateKey == request.TemplateKey
                && item.Version == request.TemplateVersion, cancellationToken).ConfigureAwait(false);
        if (templateEntity is null)
        {
            throw new ReportingNotFoundException(
                "Report template version was not found.", "report.version.not_found");
        }

        var definition = ToDefinitionRecord(definitionEntity);
        var template = ToTemplateRecord(templateEntity);
        if (definition.Definition.Scope is null || !ReportScopeKinds.IsValid(definition.Definition.Scope.Kind))
        {
            throw new ReportingCorruptionException(
                "The report definition has an invalid scope.", "report.definition.corrupt");
        }

        if (!string.Equals(definition.Definition.Status, ReportDefinitionStatuses.Published, StringComparison.Ordinal))
        {
            throw new ReportingValidationException(
                "Report definition version must be published.", "report.version.not_published");
        }

        if (!string.Equals(template.Template.Status, ReportDefinitionStatuses.Published, StringComparison.Ordinal))
        {
            throw new ReportingValidationException(
                "Report template version must be published.", "report.version.not_published");
        }

        var projectScoped = string.Equals(
            definition.Definition.Scope.Kind, ReportScopeKinds.Project, StringComparison.Ordinal);
        if (projectScoped != !string.IsNullOrEmpty(request.ProjectId))
        {
            throw new ReportingValidationException(
                projectScoped
                    ? "A project-scoped report generation requires a project id."
                    : "An organization-scoped report generation must not have a project id.",
                "report.scope.invalid");
        }

        if (!string.Equals(template.Template.OrganizationId, request.OrganizationId, StringComparison.Ordinal))
        {
            throw new ReportingNotFoundException(
                "Report template version was not found.", "report.version.not_found");
        }

        var generationId = $"rg_{Guid.NewGuid():N}";
        var job = new ReportGenerationJobEntity
        {
            OrganizationId = request.OrganizationId,
            GenerationId = generationId,
            ProjectId = request.ProjectId,
            ReportKey = request.ReportKey,
            DefinitionVersion = request.DefinitionVersion,
            TemplateKey = request.TemplateKey,
            TemplateVersion = request.TemplateVersion,
            Format = request.Format,
            IdempotencyKey = request.IdempotencyKey,
            RequestFingerprint = fingerprint,
            ReviewPolicy = definition.Definition.ReviewPolicy,
            State = ReportingGenerationJobStates.Queued,
            Attempts = 0,
            MaxAttempts = request.MaxAttempts,
            CancellationRequested = 0,
            CreatedAt = timestamp,
            UpdatedAt = timestamp,
            SnapshotExpired = 0,
            RowVersion = 0,
        };
        _context.GenerationJobs.Add(job);
        if (requestInput is not null)
        {
            _context.GenerationRequests.Add(BuildGenerationRequestEntity(
                request.OrganizationId, generationId, requestInput, timestamp));
        }

        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
        return new ReportGenerationCreateResult(ToJobRecord(job), Created: true);
    }

    public async Task<ReportGenerationJobRecord?> GetGenerationJobAsync(
        string organizationId,
        string generationId,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        RequireOptionalId(generationId, nameof(generationId));
        var job = await _context.GenerationJobs.AsNoTracking()
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId
                && item.GenerationId == generationId, cancellationToken).ConfigureAwait(false);
        return job is null ? null : ToJobRecord(job);
    }

    public async Task<IReadOnlyList<ReportGenerationJobRecord>> ListGenerationJobsAsync(
        string organizationId,
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        RequireListLimit(limit);
        var jobs = await _context.GenerationJobs.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId)
            .OrderByDescending(item => item.CreatedAt)
            .ThenByDescending(item => item.GenerationId)
            .Take(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return jobs.Select(ToJobRecord).ToArray();
    }

    public async Task<ReportGenerationJobRecord?> ClaimGenerationJobAsync(
        string organizationId,
        string leaseOwner,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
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
        _ = await RecoverExpiredWithinAsync(organizationId, now, cancellationToken).ConfigureAwait(false);
        var jobs = await _context.GenerationJobs.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.CancellationRequested == 0
                && item.Attempts < item.MaxAttempts)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        var candidate = jobs
            .Where(item =>
                (item.State == ReportingGenerationJobStates.Queued
                    && (item.NextAttemptAt is null || ParseTimestamp(item.NextAttemptAt) <= now))
                || (item.State == ReportingGenerationJobStates.Running
                    && item.LeaseExpiresAt is not null
                    && ParseTimestamp(item.LeaseExpiresAt) <= now))
            .OrderBy(item => ParseTimestamp(item.CreatedAt))
            .ThenBy(item => item.GenerationId, StringComparer.Ordinal)
            .FirstOrDefault();
        if (candidate is null)
        {
            await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
            return null;
        }

        var tracked = await _context.GenerationJobs
            .SingleAsync(item => item.OrganizationId == organizationId
                && item.GenerationId == candidate.GenerationId, cancellationToken).ConfigureAwait(false);
        tracked.State = ReportingGenerationJobStates.Running;
        tracked.Attempts += 1;
        tracked.LeaseOwner = owner;
        tracked.LeaseExpiresAt = expiry;
        tracked.NextAttemptAt = null;
        tracked.StartedAt ??= timestamp;
        tracked.UpdatedAt = timestamp;
        tracked.RowVersion += 1;
        try
        {
            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateConcurrencyException)
        {
            throw new ReportingConflictException(
                "The generation job could not be claimed.", "report.generation.claim-conflict");
        }

        await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
        return ToJobRecord(tracked);
    }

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

    public async Task<ReportGenerationJobRecord?> CompleteGenerationJobAsync(
        string organizationId,
        string generationId,
        string leaseOwner,
        DateTimeOffset now,
        string? rendererId = null,
        string? rendererVersion = null,
        string? outputArtifactId = null,
        int? outputArtifactVersion = null,
        string? outputSha256 = null,
        ReportGenerationAuditRequest? audit = null,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        RequireOptionalId(generationId, nameof(generationId));
        var owner = RequireSafeText(leaseOwner, 128, nameof(leaseOwner));
        if ((rendererId is null) != (rendererVersion is null))
        {
            throw new ReportingValidationException(
                "rendererId and rendererVersion must be supplied together.", "report.job.invalid");
        }

        if (rendererId is not null)
        {
            ReportingIdentifiers.Validate(rendererId, nameof(rendererId));
            ReportingIdentifiers.ValidateVersionToken(rendererVersion, nameof(rendererVersion));
        }

        if ((outputArtifactId is null) != (outputArtifactVersion is null))
        {
            throw new ReportingValidationException(
                "outputArtifactId and outputArtifactVersion must be supplied together.",
                "report.job.invalid");
        }

        if (outputArtifactId is not null)
        {
            RequireSafeText(outputArtifactId, 256, nameof(outputArtifactId));
            ReportingIdentifiers.ValidateVersion(outputArtifactVersion!.Value, nameof(outputArtifactVersion));
        }

        var hash = NormalizeSha256(outputSha256);
        var timestamp = Timestamp(now)!;
        var expiry = Timestamp(now.AddDays(_limits.SnapshotRetentionDays))!;
        await using var transaction = await BeginIfNeededAsync(cancellationToken).ConfigureAwait(false);
        var job = await _context.GenerationJobs
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId
                && item.GenerationId == generationId, cancellationToken).ConfigureAwait(false);
        if (job is null)
        {
            await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
            return null;
        }

        if (job.State != ReportingGenerationJobStates.Running
            || !string.Equals(job.LeaseOwner, owner, StringComparison.Ordinal)
            || job.CancellationRequested != 0
            || job.LeaseExpiresAt is null
            || ParseTimestamp(job.LeaseExpiresAt) <= now)
        {
            throw new ReportingConflictException(
                "The generation job was cancelled or its lease was lost.",
                "report.generation.lease-lost");
        }

        job.State = ReportingGenerationJobStates.Completed;
        job.ErrorCode = null;
        job.LeaseOwner = null;
        job.LeaseExpiresAt = null;
        job.NextAttemptAt = null;
        job.RendererId = rendererId;
        job.RendererVersion = rendererVersion;
        job.OutputArtifactId = outputArtifactId;
        job.OutputArtifactVersion = outputArtifactVersion;
        job.OutputSha256 = hash;
        job.UpdatedAt = timestamp;
        job.CompletedAt = timestamp;
        job.TerminalAt = timestamp;
        job.SnapshotExpiresAt = expiry;
        job.RowVersion += 1;
        await SetSnapshotExpiryAsync(organizationId, generationId, expiry, cancellationToken)
            .ConfigureAwait(false);
        if (audit is not null)
        {
            EnqueueGenerationAudit(organizationId, generationId, audit, now);
        }

        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
        return ToJobRecord(job);
    }

    public async Task<ReportGenerationJobRecord?> FailGenerationJobAsync(
        string organizationId,
        string generationId,
        string leaseOwner,
        DateTimeOffset now,
        string errorCode,
        bool retryable,
        TimeSpan? retryDelay = null,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        RequireOptionalId(generationId, nameof(generationId));
        var owner = RequireSafeText(leaseOwner, 128, nameof(leaseOwner));
        if (!ReportingIdentifiers.IsValid(errorCode))
        {
            throw new ReportingValidationException(
                "errorCode must be a stable reporting error code.", "report.job.invalid");
        }

        var delay = retryDelay ?? TimeSpan.Zero;
        if (delay < TimeSpan.Zero || delay > TimeSpan.FromSeconds(ReportingJobPolicies.MaxRetryDelaySeconds))
        {
            throw new ReportingValidationException(
                "retryDelay is outside the allowed range.", "report.job.invalid");
        }

        var timestamp = Timestamp(now)!;
        var expiry = Timestamp(now.AddDays(_limits.SnapshotRetentionDays))!;
        await using var transaction = await BeginIfNeededAsync(cancellationToken).ConfigureAwait(false);
        var job = await _context.GenerationJobs
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId
                && item.GenerationId == generationId, cancellationToken).ConfigureAwait(false);
        if (job is null)
        {
            await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
            return null;
        }

        if (job.State != ReportingGenerationJobStates.Running
            || !string.Equals(job.LeaseOwner, owner, StringComparison.Ordinal)
            || job.LeaseExpiresAt is null
            || ParseTimestamp(job.LeaseExpiresAt) <= now)
        {
            throw new ReportingConflictException(
                "The generation job lease was lost.", "report.generation.lease-lost");
        }

        var cancel = job.CancellationRequested == 1;
        var finalFailure = cancel || !retryable || job.Attempts >= job.MaxAttempts;
        if (finalFailure)
        {
            job.State = cancel ? ReportingGenerationJobStates.Cancelled : ReportingGenerationJobStates.Failed;
            job.ErrorCode = cancel ? "report.generation.cancelled" : errorCode;
            job.LeaseOwner = null;
            job.LeaseExpiresAt = null;
            job.NextAttemptAt = null;
            job.UpdatedAt = timestamp;
            job.TerminalAt = timestamp;
            job.SnapshotExpiresAt = expiry;
            await SetSnapshotExpiryAsync(organizationId, generationId, expiry, cancellationToken)
                .ConfigureAwait(false);
        }
        else
        {
            job.State = ReportingGenerationJobStates.Queued;
            job.ErrorCode = errorCode;
            job.LeaseOwner = null;
            job.LeaseExpiresAt = null;
            job.NextAttemptAt = Timestamp(now.Add(delay));
            job.UpdatedAt = timestamp;
        }

        job.RowVersion += 1;
        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
        return ToJobRecord(job);
    }

    public async Task<ReportGenerationJobRecord?> RequestGenerationCancellationAsync(
        string organizationId,
        string generationId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        RequireOptionalId(generationId, nameof(generationId));
        var timestamp = Timestamp(now)!;
        var expiry = Timestamp(now.AddDays(_limits.SnapshotRetentionDays))!;
        await using var transaction = await BeginIfNeededAsync(cancellationToken).ConfigureAwait(false);
        var job = await _context.GenerationJobs
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId
                && item.GenerationId == generationId, cancellationToken).ConfigureAwait(false);
        if (job is null)
        {
            await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
            return null;
        }

        if (ReportingGenerationJobStates.IsTerminal(job.State))
        {
            await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
            return ToJobRecord(job);
        }

        if (string.Equals(job.State, ReportingGenerationJobStates.Queued, StringComparison.Ordinal))
        {
            job.State = ReportingGenerationJobStates.Cancelled;
            job.CancellationRequested = 1;
            job.ErrorCode = "report.generation.cancelled";
            job.UpdatedAt = timestamp;
            job.TerminalAt = timestamp;
            job.SnapshotExpiresAt = expiry;
            await SetSnapshotExpiryAsync(organizationId, generationId, expiry, cancellationToken)
                .ConfigureAwait(false);
        }
        else if (string.Equals(job.State, ReportingGenerationJobStates.Running, StringComparison.Ordinal))
        {
            job.CancellationRequested = 1;
            job.UpdatedAt = timestamp;
        }

        job.RowVersion += 1;
        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
        return ToJobRecord(job);
    }

    public async Task<ReportGenerationJobRecord?> AcknowledgeGenerationCancellationAsync(
        string organizationId,
        string generationId,
        string leaseOwner,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        RequireOptionalId(generationId, nameof(generationId));
        var owner = RequireSafeText(leaseOwner, 128, nameof(leaseOwner));
        var timestamp = Timestamp(now)!;
        var expiry = Timestamp(now.AddDays(_limits.SnapshotRetentionDays))!;
        await using var transaction = await BeginIfNeededAsync(cancellationToken).ConfigureAwait(false);
        var job = await _context.GenerationJobs
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId
                && item.GenerationId == generationId, cancellationToken).ConfigureAwait(false);
        if (job is null)
        {
            await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
            return null;
        }

        if (string.Equals(job.State, ReportingGenerationJobStates.Cancelled, StringComparison.Ordinal))
        {
            await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
            return ToJobRecord(job);
        }

        if (job.State != ReportingGenerationJobStates.Running
            || !string.Equals(job.LeaseOwner, owner, StringComparison.Ordinal)
            || job.CancellationRequested == 0
            || job.LeaseExpiresAt is null
            || ParseTimestamp(job.LeaseExpiresAt) <= now)
        {
            throw new ReportingConflictException(
                "The generation job cannot acknowledge cancellation with this lease.",
                "report.generation.lease-lost");
        }

        job.State = ReportingGenerationJobStates.Cancelled;
        job.ErrorCode = "report.generation.cancelled";
        job.LeaseOwner = null;
        job.LeaseExpiresAt = null;
        job.NextAttemptAt = null;
        job.UpdatedAt = timestamp;
        job.TerminalAt = timestamp;
        job.SnapshotExpiresAt = expiry;
        job.RowVersion += 1;
        await SetSnapshotExpiryAsync(organizationId, generationId, expiry, cancellationToken)
            .ConfigureAwait(false);
        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
        return ToJobRecord(job);
    }

    public async Task<ReportGenerationRequestRecord?> GetGenerationRequestAsync(
        string organizationId,
        string generationId,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        RequireOptionalId(generationId, nameof(generationId));
        var entity = await _context.GenerationRequests.AsNoTracking()
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId
                && item.GenerationId == generationId, cancellationToken).ConfigureAwait(false);
        if (entity is null)
        {
            return null;
        }

        Dictionary<string, string?> parameters;
        try
        {
            parameters = JsonSerializer.Deserialize<Dictionary<string, string?>>(
                    entity.ParametersJson, RequestJson)
                ?? throw new ReportingCorruptionException(
                    "The generation request record is not valid.", "report.generation.corrupt");
        }
        catch (JsonException)
        {
            throw new ReportingCorruptionException(
                "The generation request record is not valid.", "report.generation.corrupt");
        }

        return new ReportGenerationRequestRecord(
            entity.OrganizationId,
            entity.GenerationId,
            entity.InitiatorType,
            entity.InitiatorId,
            entity.InitiatorName,
            entity.InitiatorOrganizationId,
            parameters,
            ParseTimestamp(entity.AsOf),
            entity.TimeZone,
            entity.Locale,
            entity.RequestKind,
            entity.PreviousGenerationId);
    }

    public async Task<IReadOnlyList<ReportGenerationJobRecord>> ListGenerationJobsForProjectAsync(
        string organizationId,
        string projectId,
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        RequireOptionalId(projectId, nameof(projectId));
        RequireListLimit(limit);
        var jobs = await _context.GenerationJobs.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && item.ProjectId == projectId)
            .OrderByDescending(item => item.CreatedAt)
            .ThenByDescending(item => item.GenerationId)
            .Take(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return jobs.Select(ToJobRecord).ToArray();
    }

    public async Task<IReadOnlyList<ReportGenerationJobRecord>> ListOrganizationGenerationJobsAsync(
        string organizationId,
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        RequireListLimit(limit);
        var jobs = await _context.GenerationJobs.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && item.ProjectId == null)
            .OrderByDescending(item => item.CreatedAt)
            .ThenByDescending(item => item.GenerationId)
            .Take(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return jobs.Select(ToJobRecord).ToArray();
    }

    public async Task<IReadOnlyList<string>> ListGenerationOrganizationsWithRunnableJobsAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var jobs = await _context.GenerationJobs.AsNoTracking()
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return jobs
            .Where(item =>
                (item.State == ReportingGenerationJobStates.Queued
                    && item.CancellationRequested == 0
                    && item.Attempts < item.MaxAttempts
                    && (item.NextAttemptAt is null || ParseTimestamp(item.NextAttemptAt) <= now))
                || (item.State == ReportingGenerationJobStates.Running
                    && item.LeaseExpiresAt is not null
                    && ParseTimestamp(item.LeaseExpiresAt) <= now))
            .Select(item => item.OrganizationId)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(item => item, StringComparer.Ordinal)
            .ToArray();
    }

    private async Task SetSnapshotExpiryAsync(
        string organizationId,
        string generationId,
        string expiry,
        CancellationToken cancellationToken)
    {
        var snapshot = await _context.Snapshots
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId
                && item.GenerationId == generationId, cancellationToken).ConfigureAwait(false);
        if (snapshot is not null && snapshot.ExpiresAt is null && snapshot.DeletedAt is null)
        {
            snapshot.ExpiresAt = expiry;
        }
    }

    private async Task<ReportGenerationJobEntity?> FindGenerationByIdempotencyAsync(
        string organizationId,
        string idempotencyKey,
        CancellationToken cancellationToken) =>
        await _context.GenerationJobs.AsNoTracking()
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId
                && item.IdempotencyKey == idempotencyKey, cancellationToken).ConfigureAwait(false);

    private static ReportGenerationJobRecord ToJobRecord(ReportGenerationJobEntity entity)
    {
        var snapshotExpiresAt = entity.SnapshotExpiresAt is null
            ? (DateTimeOffset?)null
            : ParseTimestamp(entity.SnapshotExpiresAt);
        var snapshotExpired = entity.SnapshotExpired == 1
            || (snapshotExpiresAt is { } expiresAt && expiresAt <= DateTimeOffset.UtcNow);
        return new ReportGenerationJobRecord(
            entity.GenerationId,
            entity.OrganizationId,
            entity.ProjectId,
            entity.ReportKey,
            entity.DefinitionVersion,
            entity.TemplateKey,
            entity.TemplateVersion,
            entity.Format,
            entity.IdempotencyKey,
            entity.RequestFingerprint,
            entity.ReviewPolicy,
            entity.State,
            entity.Attempts,
            entity.MaxAttempts,
            entity.LeaseOwner,
            entity.LeaseExpiresAt is null ? null : ParseTimestamp(entity.LeaseExpiresAt),
            entity.NextAttemptAt is null ? null : ParseTimestamp(entity.NextAttemptAt),
            entity.ErrorCode,
            entity.CancellationRequested == 1,
            entity.RendererId,
            entity.RendererVersion,
            entity.OutputArtifactId,
            entity.OutputArtifactVersion,
            entity.OutputSha256,
            ParseTimestamp(entity.CreatedAt),
            ParseTimestamp(entity.UpdatedAt),
            entity.StartedAt is null ? null : ParseTimestamp(entity.StartedAt),
            entity.CompletedAt is null ? null : ParseTimestamp(entity.CompletedAt),
            entity.TerminalAt is null ? null : ParseTimestamp(entity.TerminalAt),
            snapshotExpiresAt,
            snapshotExpired,
            entity.RowVersion);
    }

    private static ReportGenerationRequestEntity BuildGenerationRequestEntity(
        string organizationId,
        string generationId,
        ReportGenerationRequestInput input,
        string timestamp)
    {
        var parameters = (input.Parameters ?? new Dictionary<string, string?>(StringComparer.Ordinal))
            .OrderBy(pair => pair.Key, StringComparer.Ordinal)
            .ToDictionary(pair => pair.Key, pair => pair.Value, StringComparer.Ordinal);
        return new ReportGenerationRequestEntity
        {
            OrganizationId = organizationId,
            GenerationId = generationId,
            InitiatorType = input.InitiatorType,
            InitiatorId = input.InitiatorId,
            InitiatorName = input.InitiatorName,
            InitiatorOrganizationId = input.InitiatorOrganizationId,
            ParametersJson = JsonSerializer.Serialize(parameters, RequestJson),
            AsOf = Timestamp(input.AsOf)!,
            TimeZone = input.TimeZone,
            Locale = input.Locale,
            RequestKind = input.RequestKind,
            PreviousGenerationId = input.PreviousGenerationId,
            CreatedAt = timestamp,
        };
    }

    private static void ValidateRequestInput(ReportGenerationRequestInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ReportingIdentifiers.Validate(input.InitiatorType, nameof(input.InitiatorType));
        RequireSafeText(input.InitiatorId, 128, nameof(input.InitiatorId));
        RequireSafeText(input.InitiatorName, 128, nameof(input.InitiatorName));
        RequireOptionalId(input.InitiatorOrganizationId, nameof(input.InitiatorOrganizationId));
        if (!ReportGenerationRequestKinds.IsValid(input.RequestKind))
        {
            throw new ReportingValidationException("requestKind is not valid.", "report.job.invalid");
        }

        if (input.PreviousGenerationId is not null)
        {
            RequireOptionalId(input.PreviousGenerationId, nameof(input.PreviousGenerationId));
        }

        if (input.AsOf == default)
        {
            throw new ReportingValidationException("asOf is not valid.", "report.job.invalid");
        }

        ReportValidationHelpers.RequireTimeZone(input.TimeZone, "timeZone");
        ReportValidationHelpers.RequireLocale(input.Locale, "locale");
        var parameters = input.Parameters ?? new Dictionary<string, string?>(StringComparer.Ordinal);
        if (parameters.Count > ReportingLimits.MaxParameters)
        {
            throw new ReportingValidationException(
                "The report request has too many parameters.", "report.parameter.invalid");
        }

        foreach (var (key, value) in parameters)
        {
            ReportingIdentifiers.Validate(key, "parameter.key", "report.parameter.invalid");
            if (value is not null)
            {
                ReportValidationHelpers.OptionalText(
                    value, 500, $"parameter '{key}'", "report.parameter.invalid");
            }
        }
    }
}
