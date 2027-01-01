using System.Security.Cryptography;
using System.Text;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Reporting.Audit;

namespace CronusFlow.Reporting.Data;

internal sealed partial class ReportingRepository
{
    internal async Task<ReportTriggerCreateResult> CreateTriggeredGenerationAsync(
        ReportTriggerRequest trigger,
        ReportGenerationRequestInput requestInput,
        ReportGenerationJobRequest job,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        ArgumentNullException.ThrowIfNull(requestInput);
        ArgumentNullException.ThrowIfNull(job);
        ValidateRequestInput(requestInput);
        ValidateTriggeredRequest(trigger, requestInput, job);
        var timestamp = Timestamp(now)!;
        await using var transaction = await BeginIfNeededAsync(cancellationToken).ConfigureAwait(false);
        var existingTrigger = await FindTriggerByKeyAsync(
            trigger.OrganizationId, trigger.TriggerKey, cancellationToken).ConfigureAwait(false);
        if (existingTrigger is not null)
        {
            if (!string.Equals(existingTrigger.RequestFingerprint, job.RequestFingerprint, StringComparison.Ordinal))
            {
                throw new ReportingConflictException(
                    "The trigger key was already used with a different request.",
                    "report.idempotency.conflict");
            }

            var existingJob = await _context.GenerationJobs.AsNoTracking()
                .SingleOrDefaultAsync(item => item.OrganizationId == existingTrigger.OrganizationId
                    && item.GenerationId == existingTrigger.GenerationId, cancellationToken)
                .ConfigureAwait(false);
            if (existingJob is null)
            {
                throw new ReportingCorruptionException(
                    "The trigger references a missing generation job.", "report.generation.corrupt");
            }

            await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
            return new ReportTriggerCreateResult(
                ToJobRecord(existingJob), ToTriggerRecord(existingTrigger), Created: false);
        }

        var existingGeneration = await FindGenerationByIdempotencyAsync(
            trigger.OrganizationId, trigger.TriggerKey, cancellationToken).ConfigureAwait(false);
        if (existingGeneration is not null)
        {
            throw new ReportingConflictException(
                "The trigger key conflicts with an existing generation.",
                "report.idempotency.conflict");
        }

        var definitionEntity = await _context.DefinitionVersions.AsNoTracking()
            .SingleOrDefaultAsync(item => item.OrganizationId == trigger.OrganizationId
                && item.ReportKey == job.ReportKey
                && item.Version == job.DefinitionVersion, cancellationToken).ConfigureAwait(false);
        var templateEntity = await _context.TemplateVersions.AsNoTracking()
            .SingleOrDefaultAsync(item => item.OrganizationId == trigger.OrganizationId
                && item.TemplateKey == job.TemplateKey
                && item.Version == job.TemplateVersion, cancellationToken).ConfigureAwait(false);
        if (definitionEntity is null || templateEntity is null)
        {
            throw new ReportingNotFoundException(
                "Report definition version was not found.", "report.version.not_found");
        }

        var definition = ToDefinitionRecord(definitionEntity);
        var template = ToTemplateRecord(templateEntity);
        if (definition.Definition.Scope is null
            || !ReportScopeKinds.IsValid(definition.Definition.Scope.Kind))
        {
            throw new ReportingCorruptionException(
                "The report definition has an invalid scope.", "report.definition.corrupt");
        }

        if (!string.Equals(definition.Definition.Status, ReportDefinitionStatuses.Published, StringComparison.Ordinal)
            || !string.Equals(template.Template.Status, ReportDefinitionStatuses.Published, StringComparison.Ordinal))
        {
            throw new ReportingValidationException(
                "Report definition and template versions must be published.",
                "report.version.not_published");
        }

        var projectScoped = string.Equals(
            definition.Definition.Scope.Kind, ReportScopeKinds.Project, StringComparison.Ordinal);
        if (projectScoped != !string.IsNullOrEmpty(job.ProjectId))
        {
            throw new ReportingValidationException(
                projectScoped
                    ? "A project-scoped report generation requires a project id."
                    : "An organization-scoped report generation must not have a project id.",
                "report.scope.invalid");
        }

        var scopeKind = projectScoped ? ReportScopeKinds.Project : ReportScopeKinds.Organization;
        var generationId = $"rg_{Guid.NewGuid():N}";
        var triggerRecordId = $"rtr_{Guid.NewGuid():N}";
        var jobEntity = new ReportGenerationJobEntity
        {
            OrganizationId = job.OrganizationId,
            GenerationId = generationId,
            ProjectId = job.ProjectId,
            ReportKey = job.ReportKey,
            DefinitionVersion = job.DefinitionVersion,
            TemplateKey = job.TemplateKey,
            TemplateVersion = job.TemplateVersion,
            Format = job.Format,
            IdempotencyKey = job.IdempotencyKey,
            RequestFingerprint = job.RequestFingerprint,
            ReviewPolicy = definition.Definition.ReviewPolicy,
            State = ReportingGenerationJobStates.Queued,
            Attempts = 0,
            MaxAttempts = job.MaxAttempts,
            CancellationRequested = 0,
            CreatedAt = timestamp,
            UpdatedAt = timestamp,
            SnapshotExpired = 0,
            RowVersion = 0,
        };
        _context.GenerationJobs.Add(jobEntity);
        _context.GenerationRequests.Add(BuildGenerationRequestEntity(
            trigger.OrganizationId, generationId, requestInput, timestamp));
        var triggerEntity = new ReportGenerationTriggerEntity
        {
            OrganizationId = trigger.OrganizationId,
            TriggerRecordId = triggerRecordId,
            TriggerKey = trigger.TriggerKey,
            TriggerKind = trigger.TriggerKind,
            SourceType = trigger.SourceType,
            SourceId = trigger.SourceId,
            SourceVersion = trigger.SourceVersion,
            SourceActionIndex = trigger.SourceActionIndex,
            GenerationId = generationId,
            ProjectId = job.ProjectId,
            ScopeKind = scopeKind,
            ReportKey = job.ReportKey,
            DefinitionVersion = job.DefinitionVersion,
            TemplateKey = job.TemplateKey,
            TemplateVersion = job.TemplateVersion,
            Format = job.Format,
            AuthorityUserId = trigger.AuthorityUserId,
            AuthorityOrganizationId = trigger.AuthorityOrganizationId,
            TriggeredAt = Timestamp(trigger.TriggeredAt)!,
            RequestFingerprint = job.RequestFingerprint,
            CreatedAt = timestamp,
        };
        _context.GenerationTriggers.Add(triggerEntity);

        var acceptedMetadata = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["generationId"] = generationId,
            ["reportKey"] = job.ReportKey,
            ["reportVersion"] = job.DefinitionVersion,
            ["templateKey"] = job.TemplateKey,
            ["templateVersion"] = job.TemplateVersion,
            ["format"] = job.Format,
            ["scopeKind"] = scopeKind,
            ["idempotencyKey"] = trigger.TriggerKey,
            ["triggerId"] = triggerRecordId,
            ["triggerKey"] = trigger.TriggerKey,
            ["triggerKind"] = trigger.TriggerKind,
            ["sourceType"] = trigger.SourceType,
            ["sourceId"] = trigger.SourceId,
            ["authorityUserId"] = trigger.AuthorityUserId,
        };
        if (job.ProjectId is not null)
        {
            acceptedMetadata["projectId"] = job.ProjectId;
        }

        if (trigger.SourceVersion is not null)
        {
            acceptedMetadata["sourceVersion"] = trigger.SourceVersion;
        }

        EnqueueGenerationAudit(
            trigger.OrganizationId,
            generationId,
            new ReportGenerationAuditRequest(
                ReportingAuditEvents.GenerationRequested,
                "trigger",
                ReportingAuditContract.SuccessOutcome,
                acceptedMetadata),
            now);
        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
        return new ReportTriggerCreateResult(
            ToJobRecord(jobEntity), ToTriggerRecord(triggerEntity), Created: true);
    }

    internal async Task<ReportTriggerRecord?> GetTriggerAsync(
        string organizationId,
        string triggerRecordId,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        RequireOptionalId(triggerRecordId, nameof(triggerRecordId));
        var entity = await _context.GenerationTriggers.AsNoTracking()
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId
                && item.TriggerRecordId == triggerRecordId, cancellationToken).ConfigureAwait(false);
        return entity is null ? null : ToTriggerRecord(entity);
    }

    internal async Task<ReportTriggerRecord?> GetTriggerByKeyAsync(
        string organizationId,
        string triggerKey,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        RequireIdempotencyKey(triggerKey);
        var entity = await FindTriggerByKeyAsync(organizationId, triggerKey, cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToTriggerRecord(entity);
    }

    public async Task<IReadOnlyList<ReportTriggerRecord>> ListTriggersAsync(
        string organizationId,
        string? projectId = null,
        string? reportKey = null,
        string? triggerKind = null,
        int limit = 50,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        RequireOptionalId(projectId, nameof(projectId));
        if (reportKey is not null)
        {
            ReportingIdentifiers.Validate(reportKey, nameof(reportKey));
        }

        if (triggerKind is not null && !ReportTriggerKinds.IsValid(triggerKind))
        {
            throw new ReportingValidationException("triggerKind is not valid.", "report.job.invalid");
        }

        RequireListLimit(limit);
        var query = _context.GenerationTriggers.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (projectId is not null)
        {
            query = query.Where(item => item.ProjectId == projectId);
        }

        if (reportKey is not null)
        {
            query = query.Where(item => item.ReportKey == reportKey);
        }

        if (triggerKind is not null)
        {
            query = query.Where(item => item.TriggerKind == triggerKind);
        }

        var rows = await query
            .OrderByDescending(item => item.CreatedAt)
            .ThenByDescending(item => item.TriggerRecordId)
            .Take(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(ToTriggerRecord).ToArray();
    }

    public Task<IReadOnlyList<ReportTriggerRecord>> ListTriggersForProjectAsync(
        string organizationId,
        string projectId,
        int limit = 50,
        CancellationToken cancellationToken = default) =>
        ListTriggersAsync(organizationId, projectId, limit: limit, cancellationToken: cancellationToken);

    public async Task<IReadOnlyList<ReportTriggerRecord>> ListTriggersForGenerationAsync(
        string organizationId,
        string generationId,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        RequireOptionalId(generationId, nameof(generationId));
        var rows = await _context.GenerationTriggers.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.GenerationId == generationId)
            .OrderByDescending(item => item.CreatedAt)
            .ThenByDescending(item => item.TriggerRecordId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(ToTriggerRecord).ToArray();
    }

    internal async Task<string> RecordRejectedTriggerAuditAsync(
        ReportTriggerRejectionAudit rejection,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(rejection);
        RequireOrganization(rejection.OrganizationId);
        RequireIdempotencyKey(rejection.TriggerKey);
        if (!ReportTriggerKinds.IsValid(rejection.TriggerKind)
            || !ReportTriggerSourceTypes.IsValid(rejection.SourceType)
            || !ReportScopeKinds.IsValid(rejection.ScopeKind))
        {
            throw new ReportingValidationException(
                "The trigger rejection metadata is not valid.", "report.job.invalid");
        }

        ReportingIdentifiers.ValidateSourceId(rejection.SourceId, nameof(rejection.SourceId));
        ReportingIdentifiers.ValidateSafeToken(
            rejection.ErrorCode, nameof(rejection.ErrorCode), maxLength: 100);
        var metadata = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["triggerKind"] = rejection.TriggerKind,
            ["triggerKey"] = rejection.TriggerKey,
            ["sourceType"] = rejection.SourceType,
            ["sourceId"] = rejection.SourceId,
            ["scopeKind"] = rejection.ScopeKind,
            ["errorCode"] = rejection.ErrorCode,
            ["outcome"] = ReportingAuditContract.FailureOutcome,
        };
        if (rejection.ProjectId is not null)
        {
            RequireOptionalId(rejection.ProjectId, nameof(rejection.ProjectId));
            metadata["projectId"] = rejection.ProjectId;
        }

        if (rejection.ReportKey is not null)
        {
            ReportingIdentifiers.Validate(rejection.ReportKey, nameof(rejection.ReportKey));
            metadata["reportKey"] = rejection.ReportKey;
        }

        if (rejection.SourceVersion is not null)
        {
            metadata["sourceVersion"] = ReportingIdentifiers.ValidateSafeToken(
                rejection.SourceVersion,
                nameof(rejection.SourceVersion),
                "report.version.invalid",
                maxLength: 64);
        }

        if (rejection.AuthorityUserId is not null)
        {
            metadata["authorityUserId"] = ReportingIdentifiers.ValidateSafeToken(
                rejection.AuthorityUserId, nameof(rejection.AuthorityUserId));
        }

        await using var transaction = await BeginIfNeededAsync(cancellationToken).ConfigureAwait(false);
        var eventId = EnqueueOperationAudit(
            rejection.OrganizationId,
            "report_trigger",
            rejection.TriggerKey,
            ReportingAuditEvents.TriggerRejected,
            "reject",
            ReportingAuditContract.FailureOutcome,
            metadata,
            now,
            seed: null);
        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
        return eventId;
    }

    internal async Task<IReadOnlyList<ReportOperationAuditOutboxRecord>> ListPendingOperationAuditsAsync(
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        RequireListLimit(limit);
        var rows = await _context.OperationAuditOutbox.AsNoTracking()
            .OrderBy(item => item.CreatedAt)
            .ThenBy(item => item.OrganizationId)
            .ThenBy(item => item.EventId)
            .Take(limit)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(item => new ReportOperationAuditOutboxRecord(
            item.OrganizationId,
            item.EventId,
            item.TargetType,
            item.TargetId,
            item.EventType,
            item.Action,
            item.Outcome,
            item.MetadataJson,
            ParseTimestamp(item.OccurredAt),
            ParseTimestamp(item.CreatedAt))).ToArray();
    }

    internal async Task<bool> DeleteOperationAuditAsync(
        string organizationId,
        string eventId,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        RequireSafeText(eventId, 64, nameof(eventId));
        await using var transaction = await BeginIfNeededAsync(cancellationToken).ConfigureAwait(false);
        var entity = await _context.OperationAuditOutbox
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId
                && item.EventId == eventId, cancellationToken).ConfigureAwait(false);
        if (entity is null)
        {
            await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
            return false;
        }

        _context.OperationAuditOutbox.Remove(entity);
        await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
        return true;
    }

    internal async Task<DateTimeOffset?> GetLastCleanupAtAsync(
        CancellationToken cancellationToken = default)
    {
        var entity = await _context.CleanupState.AsNoTracking()
            .SingleOrDefaultAsync(item => item.Id == 1, cancellationToken).ConfigureAwait(false);
        return entity is null ? null : ParseTimestamp(entity.LastCleanupAt);
    }

    internal async Task<int> PurgeAllDataAsync(CancellationToken cancellationToken = default)
    {
        await using var transaction = await BeginIfNeededAsync(cancellationToken).ConfigureAwait(false);
        await _context.TemplateVersions.ExecuteUpdateAsync(
            setters => setters.SetProperty(item => item.PublishedAt, (string?)null),
            cancellationToken).ConfigureAwait(false);
        await _context.DefinitionVersions.ExecuteUpdateAsync(
            setters => setters.SetProperty(item => item.PublishedAt, (string?)null),
            cancellationToken).ConfigureAwait(false);
        var deleted = 0;
        deleted += await _context.GenerationTriggers.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        deleted += await _context.OperationAuditOutbox.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        deleted += await _context.GenerationAuditOutbox.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        deleted += await _context.Snapshots.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        deleted += await _context.SourceReferences.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        deleted += await _context.GenerationRequests.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        deleted += await _context.GenerationJobs.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        deleted += await _context.ProjectTemplateOverrides.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        deleted += await _context.Branding.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        deleted += await _context.TemplateVersions.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        deleted += await _context.Templates.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        deleted += await _context.DefinitionVersions.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        deleted += await _context.Definitions.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        deleted += await _context.CleanupState.ExecuteDeleteAsync(cancellationToken).ConfigureAwait(false);
        await CommitIfOwnedAsync(transaction, cancellationToken).ConfigureAwait(false);
        return deleted;
    }

    private string EnqueueOperationAudit(
        string organizationId,
        string targetType,
        string targetId,
        string eventType,
        string action,
        string outcome,
        IReadOnlyDictionary<string, object?> metadata,
        DateTimeOffset now,
        string? seed)
    {
        var normalized = ReportingAuditContract.Validate(new ReportingAuditEvent(
            eventType,
            organizationId,
            action,
            targetType,
            targetId,
            metadata));
        var timestamp = Timestamp(now)!;
        var eventId = OperationAuditEventId(organizationId, eventType, targetId, seed);
        _context.OperationAuditOutbox.Add(new ReportTriggerRejectedAuditOutboxEntity
        {
            OrganizationId = organizationId,
            EventId = eventId,
            TargetType = targetType,
            TargetId = targetId,
            EventType = eventType,
            Action = action,
            Outcome = outcome,
            MetadataJson = normalized.GetRawText(),
            OccurredAt = timestamp,
            CreatedAt = timestamp,
        });
        return eventId;
    }

    private static string OperationAuditEventId(
        string organizationId,
        string eventType,
        string targetId,
        string? seed)
    {
        var material = $"reporting-operation:{organizationId}:{eventType}:{targetId}:"
            + (seed ?? Guid.NewGuid().ToString("N"));
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(material));
        return "aud_" + Convert.ToHexString(digest).ToLowerInvariant()[..32];
    }

    private async Task<ReportGenerationTriggerEntity?> FindTriggerByKeyAsync(
        string organizationId,
        string triggerKey,
        CancellationToken cancellationToken) =>
        await _context.GenerationTriggers.AsNoTracking()
            .SingleOrDefaultAsync(item => item.OrganizationId == organizationId
                && item.TriggerKey == triggerKey, cancellationToken).ConfigureAwait(false);

    private static ReportTriggerRecord ToTriggerRecord(ReportGenerationTriggerEntity entity) =>
        new(
            entity.OrganizationId,
            entity.TriggerRecordId,
            entity.TriggerKey,
            entity.TriggerKind,
            entity.SourceType,
            entity.SourceId,
            entity.SourceVersion,
            entity.SourceActionIndex,
            entity.GenerationId,
            entity.ProjectId,
            entity.ScopeKind,
            entity.ReportKey,
            entity.DefinitionVersion,
            entity.TemplateKey,
            entity.TemplateVersion,
            entity.Format,
            entity.AuthorityUserId,
            entity.AuthorityOrganizationId,
            ParseTimestamp(entity.TriggeredAt),
            entity.RequestFingerprint,
            ParseTimestamp(entity.CreatedAt));

    private static void ValidateTriggeredRequest(
        ReportTriggerRequest trigger,
        ReportGenerationRequestInput requestInput,
        ReportGenerationJobRequest job)
    {
        RequireOrganization(trigger.OrganizationId);
        RequireOrganization(job.OrganizationId);
        RequireOptionalId(trigger.ProjectId, nameof(trigger.ProjectId));
        RequireOptionalId(job.ProjectId, nameof(job.ProjectId));
        ReportingIdentifiers.Validate(job.ReportKey, nameof(job.ReportKey));
        ReportingIdentifiers.ValidateVersion(job.DefinitionVersion, nameof(job.DefinitionVersion));
        ReportingIdentifiers.Validate(job.TemplateKey, nameof(job.TemplateKey));
        ReportingIdentifiers.ValidateVersion(job.TemplateVersion, nameof(job.TemplateVersion));
        if (!ReportFormats.IsValid(job.Format))
        {
            throw new ReportingValidationException("format must be xlsx, docx or pdf.", "report.format.invalid");
        }

        RequireIdempotencyKey(trigger.TriggerKey);
        RequireIdempotencyKey(job.IdempotencyKey);
        var fingerprint = RequireFingerprint(job.RequestFingerprint);
        if (job.MaxAttempts < 1 || job.MaxAttempts > ReportingJobPolicies.MaxAttempts)
        {
            throw new ReportingValidationException(
                $"maxAttempts must be between 1 and {ReportingJobPolicies.MaxAttempts}.",
                "report.job.invalid");
        }

        if (!string.Equals(trigger.OrganizationId, job.OrganizationId, StringComparison.Ordinal)
            || !string.Equals(trigger.OrganizationId, requestInput.InitiatorOrganizationId, StringComparison.Ordinal)
            || !string.Equals(trigger.TriggerKey, job.IdempotencyKey, StringComparison.Ordinal)
            || !string.Equals(trigger.ProjectId, job.ProjectId, StringComparison.Ordinal))
        {
            throw new ReportingValidationException(
                "The trigger, request and job scope must match.", "report.job.invalid");
        }

        if (!ReportTriggerKinds.IsValid(trigger.TriggerKind)
            || !ReportTriggerSourceTypes.IsValid(trigger.SourceType))
        {
            throw new ReportingValidationException(
                "triggerKind or sourceType is not valid.", "report.job.invalid");
        }

        var expectedSourceType = string.Equals(
            trigger.TriggerKind, ReportTriggerKinds.OperationsRule, StringComparison.Ordinal)
            ? ReportTriggerSourceTypes.OperationsRule
            : ReportTriggerSourceTypes.WorkflowRun;
        if (!string.Equals(trigger.SourceType, expectedSourceType, StringComparison.Ordinal))
        {
            throw new ReportingValidationException(
                "triggerKind and sourceType do not match.", "report.job.invalid");
        }

        if (string.Equals(trigger.TriggerKind, ReportTriggerKinds.OperationsRule, StringComparison.Ordinal)
            && trigger.SourceActionIndex is null or < 0)
        {
            throw new ReportingValidationException(
                "Operations rule triggers require sourceActionIndex.", "report.job.invalid");
        }

        if (string.Equals(trigger.TriggerKind, ReportTriggerKinds.WorkflowStep, StringComparison.Ordinal)
            && trigger.SourceActionIndex is not null)
        {
            throw new ReportingValidationException(
                "Workflow step triggers must not have sourceActionIndex.", "report.job.invalid");
        }

        ReportingIdentifiers.ValidateSourceId(trigger.SourceId, nameof(trigger.SourceId));
        if (trigger.SourceVersion is not null)
        {
            ReportingIdentifiers.ValidateSafeToken(
                trigger.SourceVersion,
                nameof(trigger.SourceVersion),
                "report.version.invalid",
                maxLength: 64);
        }

        ReportingIdentifiers.ValidateSafeToken(trigger.AuthorityUserId, nameof(trigger.AuthorityUserId));
        ReportingIdentifiers.ValidateSafeToken(
            trigger.AuthorityOrganizationId, nameof(trigger.AuthorityOrganizationId));
        if (trigger.TriggeredAt == default)
        {
            throw new ReportingValidationException("triggeredAt is not valid.", "report.job.invalid");
        }

        if (!string.Equals(requestInput.InitiatorType, "user", StringComparison.Ordinal)
            || !string.Equals(requestInput.InitiatorId, trigger.AuthorityUserId, StringComparison.Ordinal)
            || !string.Equals(requestInput.InitiatorOrganizationId, trigger.AuthorityOrganizationId, StringComparison.Ordinal)
            || !string.Equals(requestInput.RequestKind, ReportGenerationRequestKinds.Generate, StringComparison.Ordinal)
            || requestInput.PreviousGenerationId is not null)
        {
            throw new ReportingValidationException(
                "Triggered reports require a human reporting authority and a generate request.",
                ReportingErrorCodes.GenerationForbidden);
        }

        _ = fingerprint;
    }
}
