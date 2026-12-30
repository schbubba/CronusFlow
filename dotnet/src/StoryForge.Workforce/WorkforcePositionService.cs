namespace StoryForge.Workforce;

public sealed class WorkforcePositionService : IWorkforcePositionService
{
    private readonly IWorkforcePositionRepository _repository;
    private readonly IWorkforceUnitDirectory? _unitDirectory;
    private readonly IWorkforceJobRepository? _jobs;
    private readonly TimeProvider _clock;

    public WorkforcePositionService(
        IWorkforcePositionRepository repository,
        IWorkforceUnitDirectory? unitDirectory = null,
        IWorkforceJobRepository? jobs = null,
        TimeProvider? clock = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _unitDirectory = unitDirectory;
        _jobs = jobs;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<WorkforceChangeResult<PositionRecord>> CreatePositionAsync(
        PositionCreate create,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(create);
        var organizationId = WorkforceRules.RequireOrganizationId(create.OrganizationId);
        var unitId = WorkforceRules.RequireId(create.UnitId, "unitId");
        await RequireUnitAsync(organizationId, unitId, cancellationToken).ConfigureAwait(false);
        var jobDefinitionId = WorkforceRules.RequireId(
            create.JobDefinitionId,
            "jobDefinitionId");
        var jobVersionId = WorkforceRules.RequireId(create.JobVersionId, "jobVersionId");
        var effectiveFrom = WorkforceRules.RequireDate(create.EffectiveFrom, "effectiveFrom");
        var effectiveTo = create.EffectiveTo is { } to
            ? WorkforceRules.RequireDate(to, "effectiveTo")
            : (DateOnly?)null;
        WorkforceRules.RequireDateRange(
            effectiveFrom,
            effectiveTo,
            WorkforceErrorCodes.PositionJobInvalid,
            inclusive: false);
        await RequireJobVersionAsync(
                organizationId,
                jobDefinitionId,
                jobVersionId,
                effectiveFrom,
                cancellationToken)
            .ConfigureAwait(false);
        var code = WorkforceRules.RequireCode(create.Code);
        var status = string.IsNullOrWhiteSpace(create.Status)
            ? PositionStatuses.Approved
            : WorkforceRules.RequireOneOf(create.Status, "status", PositionStatuses.IsValid);
        if (status == PositionStatuses.Closed)
        {
            throw new WorkforceValidationException(
                "A position cannot be created with closed status.");
        }

        var headcount = WorkforceRules.RequirePositive(create.Headcount, "headcount");
        var titleOverride = WorkforceRules.NormalizeText(
            create.TitleOverride,
            "titleOverride",
            WorkforceLimits.MaxNameLength);
        var levelOverride = WorkforceRules.NormalizeText(
            create.LevelOverride,
            "levelOverride",
            WorkforceLimits.MaxNameLength);
        var engagementTypes = WorkforceRules.NormalizeText(
            create.EngagementTypesAllowed,
            "engagementTypesAllowed",
            WorkforceLimits.MaxNameLength);
        var actor = WorkforceRules.RequirePrincipalId(create.ActorPrincipalId);
        var sourceTemplateVersionId = string.IsNullOrWhiteSpace(create.SourceTemplateVersionId)
            ? null
            : WorkforceRules.RequireId(
                create.SourceTemplateVersionId.Trim(),
                "sourceTemplateVersionId");
        var sourceTemplateElementKey = WorkforceRules.NormalizeText(
            create.SourceTemplateElementKey,
            "sourceTemplateElementKey",
            WorkforceLimits.MaxKeyLength);
        if (await _repository
                .FindOpenPositionByCodeAsync(organizationId, code, cancellationToken)
                .ConfigureAwait(false) is not null)
        {
            throw new WorkforceConflictException(
                "An open position with this code already exists.",
                WorkforceErrorCodes.PositionCodeExists);
        }

        var now = _clock.GetUtcNow();
        var record = new PositionRecord(
            WorkforceRules.NewPositionId(),
            organizationId,
            unitId,
            jobDefinitionId,
            jobVersionId,
            code,
            titleOverride,
            levelOverride,
            headcount,
            engagementTypes,
            status,
            effectiveFrom,
            effectiveTo,
            null,
            null,
            sourceTemplateVersionId,
            sourceTemplateElementKey,
            now,
            now,
            1);
        var created = await _repository
            .CreatePositionAsync(record, cancellationToken)
            .ConfigureAwait(false);
        return new WorkforceChangeResult<PositionRecord>(
            created,
            new WorkforceDomainEvent(
                "workforce.position.created",
                organizationId,
                "position",
                created.PositionId,
                "create",
                now,
                actor,
                Source: "position",
                EffectiveFrom: created.EffectiveFrom,
                EffectiveTo: created.EffectiveTo,
                RelatedEntityId: created.UnitId));
    }

    public async Task<WorkforceChangeResult<PositionRecord>> VersionPositionAsync(
        PositionVersion version,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(version);
        var organizationId = WorkforceRules.RequireOrganizationId(version.OrganizationId);
        var positionId = WorkforceRules.RequireId(version.PositionId, "positionId");
        var newUnitId = WorkforceRules.RequireId(version.NewUnitId, "newUnitId");
        var newJobVersionId = WorkforceRules.RequireId(
            version.NewJobVersionId,
            "newJobVersionId");
        var effectiveFrom = WorkforceRules.RequireDate(version.EffectiveFrom, "effectiveFrom");
        var expected = WorkforceRules.RequireRowVersion(version.ExpectedRowVersion);
        var actor = WorkforceRules.RequirePrincipalId(version.ActorPrincipalId);
        var reason = WorkforceRules.NormalizeText(
            version.Reason,
            "reason",
            WorkforceLimits.MaxReasonLength);
        var existing = await _repository
            .GetPositionAsync(organizationId, positionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Position '{positionId}' was not found.");
        if (existing.Status == PositionStatuses.Closed)
        {
            throw new WorkforceConflictException(
                "A closed position cannot be versioned.",
                WorkforceErrorCodes.PositionClosed);
        }

        if (effectiveFrom <= existing.EffectiveFrom)
        {
            throw new WorkforceValidationException(
                "The new position version must start after the current version.",
                WorkforceErrorCodes.PositionJobInvalid);
        }

        await RequireUnitAsync(organizationId, newUnitId, cancellationToken).ConfigureAwait(false);
        var targetJobDefinitionId = string.IsNullOrWhiteSpace(version.NewJobDefinitionId)
            ? existing.JobDefinitionId
            : WorkforceRules.RequireId(
                version.NewJobDefinitionId.Trim(),
                "newJobDefinitionId");
        var jobVersion = await RequireJobVersionAsync(
                organizationId,
                targetJobDefinitionId,
                newJobVersionId,
                effectiveFrom,
                cancellationToken)
            .ConfigureAwait(false);
        var titleOverride = existing.TitleOverride;
        var headcount = existing.Headcount;
        if (version.UpdateDetails)
        {
            titleOverride = WorkforceRules.NormalizeText(
                version.NewTitleOverride,
                "titleOverride",
                WorkforceLimits.MaxNameLength);
            headcount = version.NewHeadcount ?? existing.Headcount;
            if (headcount < 1)
            {
                throw new WorkforceValidationException("headcount must be at least 1.");
            }
        }

        var sourceTemplateVersionId = existing.SourceTemplateVersionId;
        var sourceTemplateElementKey = existing.SourceTemplateElementKey;
        if (!string.IsNullOrWhiteSpace(version.SourceTemplateVersionId))
        {
            sourceTemplateVersionId = WorkforceRules.RequireId(
                version.SourceTemplateVersionId.Trim(),
                "sourceTemplateVersionId");
            sourceTemplateElementKey = WorkforceRules.NormalizeText(
                version.SourceTemplateElementKey,
                "sourceTemplateElementKey",
                WorkforceLimits.MaxKeyLength);
        }

        var now = _clock.GetUtcNow();
        var closed = existing with
        {
            Status = PositionStatuses.Closed,
            EffectiveTo = effectiveFrom,
            ClosedAt = now,
            UpdatedAt = now,
            RowVersion = checked(expected + 1),
        };
        var successor = existing with
        {
            PositionId = WorkforceRules.NewPositionId(),
            UnitId = newUnitId,
            JobDefinitionId = jobVersion.Version.JobDefinitionId,
            JobVersionId = newJobVersionId,
            TitleOverride = titleOverride,
            Headcount = headcount,
            SourceTemplateVersionId = sourceTemplateVersionId,
            SourceTemplateElementKey = sourceTemplateElementKey,
            Status = existing.Status,
            EffectiveFrom = effectiveFrom,
            EffectiveTo = null,
            ClosedAt = null,
            SupersedesPositionId = existing.PositionId,
            CreatedAt = now,
            UpdatedAt = now,
            RowVersion = 1,
        };
        var created = await _repository
            .VersionPositionAsync(closed, successor, expected, cancellationToken)
            .ConfigureAwait(false);
        return new WorkforceChangeResult<PositionRecord>(
            created,
            new WorkforceDomainEvent(
                "workforce.position.versioned",
                organizationId,
                "position",
                created.PositionId,
                "version",
                now,
                actor,
                reason,
                "position",
                created.EffectiveFrom,
                created.EffectiveTo,
                existing.PositionId));
    }

    public async Task<WorkforceChangeResult<PositionRecord>> ClosePositionAsync(
        PositionClose close,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(close);
        var organizationId = WorkforceRules.RequireOrganizationId(close.OrganizationId);
        var positionId = WorkforceRules.RequireId(close.PositionId, "positionId");
        var effectiveTo = WorkforceRules.RequireDate(close.EffectiveTo, "effectiveTo");
        var expected = WorkforceRules.RequireRowVersion(close.ExpectedRowVersion);
        var actor = WorkforceRules.RequirePrincipalId(close.ActorPrincipalId);
        var reason = WorkforceRules.NormalizeText(
            close.Reason,
            "reason",
            WorkforceLimits.MaxReasonLength);
        var existing = await _repository
            .GetPositionAsync(organizationId, positionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Position '{positionId}' was not found.");
        if (existing.Status == PositionStatuses.Closed)
        {
            throw new WorkforceConflictException(
                "The position is already closed.",
                WorkforceErrorCodes.PositionClosed);
        }

        if (effectiveTo <= existing.EffectiveFrom)
        {
            throw new WorkforceValidationException(
                "effectiveTo must be later than effectiveFrom.",
                WorkforceErrorCodes.PositionJobInvalid);
        }

        var now = _clock.GetUtcNow();
        var closed = existing with
        {
            Status = PositionStatuses.Closed,
            EffectiveTo = effectiveTo,
            ClosedAt = now,
            UpdatedAt = now,
            RowVersion = checked(expected + 1),
        };
        var updated = await _repository
            .ClosePositionAsync(closed, expected, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Position '{positionId}' was not found.");
        return new WorkforceChangeResult<PositionRecord>(
            updated,
            new WorkforceDomainEvent(
                "workforce.position.closed",
                organizationId,
                "position",
                updated.PositionId,
                "close",
                now,
                actor,
                reason,
                "position",
                updated.EffectiveFrom,
                updated.EffectiveTo));
    }

    public Task<PositionRecord?> GetPositionAsync(
        string organizationId,
        string positionId,
        CancellationToken cancellationToken) =>
        _repository.GetPositionAsync(
            WorkforceRules.RequireOrganizationId(organizationId),
            WorkforceRules.RequireId(positionId, "positionId"),
            cancellationToken);

    public Task<IReadOnlyList<PositionRecord>> ListPositionsAsync(
        string organizationId,
        bool includeClosed,
        string? unitId,
        DateOnly? asOf,
        CancellationToken cancellationToken)
    {
        var org = WorkforceRules.RequireOrganizationId(organizationId);
        var normalizedUnit = string.IsNullOrWhiteSpace(unitId)
            ? null
            : WorkforceRules.RequireId(unitId.Trim(), "unitId");
        if (asOf is { } date)
        {
            WorkforceRules.RequireDate(date, "asOf");
        }

        return _repository.ListPositionsAsync(
            org,
            includeClosed,
            normalizedUnit,
            asOf,
            cancellationToken);
    }

    public async Task<WorkforceChangeResult<PositionResponsibilityRecord>> AddResponsibilityAsync(
        PositionResponsibilityCreate create,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(create);
        var organizationId = WorkforceRules.RequireOrganizationId(create.OrganizationId);
        var positionId = WorkforceRules.RequireId(create.PositionId, "positionId");
        var responsibilityId = WorkforceRules.RequireId(
            create.ResponsibilityId,
            "responsibilityId");
        var effectiveFrom = WorkforceRules.RequireDate(create.EffectiveFrom, "effectiveFrom");
        var effectiveTo = create.EffectiveTo is { } to
            ? WorkforceRules.RequireDate(to, "effectiveTo")
            : (DateOnly?)null;
        WorkforceRules.RequireDateRange(
            effectiveFrom,
            effectiveTo,
            WorkforceErrorCodes.PositionJobInvalid,
            inclusive: false);
        if (create.Weight is < 0)
        {
            throw new WorkforceValidationException("weight must not be negative.");
        }

        var actor = WorkforceRules.RequirePrincipalId(create.ActorPrincipalId);
        var position = await _repository
            .GetPositionAsync(organizationId, positionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Position '{positionId}' was not found.");
        if (position.Status == PositionStatuses.Closed)
        {
            throw new WorkforceConflictException(
                "A closed position cannot receive responsibilities.",
                WorkforceErrorCodes.PositionClosed);
        }

        if (await _repository
                .HasOverlappingResponsibilityAsync(
                    organizationId,
                    positionId,
                    responsibilityId,
                    effectiveFrom,
                    effectiveTo,
                    cancellationToken)
                .ConfigureAwait(false))
        {
            throw new WorkforceConflictException(
                "The responsibility already applies to this position for the period.",
                WorkforceErrorCodes.PositionResponsibilityOverlap);
        }

        var now = _clock.GetUtcNow();
        var record = await _repository
            .CreateResponsibilityAsync(
                new PositionResponsibilityRecord(
                    WorkforceRules.NewPositionResponsibilityId(),
                    organizationId,
                    positionId,
                    responsibilityId,
                    create.Weight,
                    effectiveFrom,
                    effectiveTo,
                    now),
                cancellationToken)
            .ConfigureAwait(false);
        return new WorkforceChangeResult<PositionResponsibilityRecord>(
            record,
            new WorkforceDomainEvent(
                "workforce.position.responsibility_added",
                organizationId,
                "position_responsibility",
                record.PositionResponsibilityId,
                "add_responsibility",
                now,
                actor,
                Source: "position",
                EffectiveFrom: record.EffectiveFrom,
                EffectiveTo: record.EffectiveTo,
                RelatedEntityId: positionId));
    }

    public async Task<WorkforceChangeResult<PositionResponsibilityRecord>> EndResponsibilityAsync(
        PositionResponsibilityEnd end,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(end);
        var organizationId = WorkforceRules.RequireOrganizationId(end.OrganizationId);
        var id = WorkforceRules.RequireId(
            end.PositionResponsibilityId,
            "positionResponsibilityId");
        var effectiveTo = WorkforceRules.RequireDate(end.EffectiveTo, "effectiveTo");
        var actor = WorkforceRules.RequirePrincipalId(end.ActorPrincipalId);
        var existing = await _repository
            .GetResponsibilityAsync(organizationId, id, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException(
                $"Position responsibility '{id}' was not found.");
        if (existing.EffectiveTo is not null)
        {
            throw new WorkforceConflictException(
                "The position responsibility is already ended.",
                WorkforceErrorCodes.PositionClosed);
        }

        if (effectiveTo <= existing.EffectiveFrom)
        {
            throw new WorkforceValidationException(
                "effectiveTo must be later than effectiveFrom.",
                WorkforceErrorCodes.PositionJobInvalid);
        }

        var updated = await _repository
            .EndResponsibilityAsync(organizationId, id, effectiveTo, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException(
                $"Position responsibility '{id}' was not found.");
        return new WorkforceChangeResult<PositionResponsibilityRecord>(
            updated,
            new WorkforceDomainEvent(
                "workforce.position.responsibility_ended",
                organizationId,
                "position_responsibility",
                updated.PositionResponsibilityId,
                "end_responsibility",
                _clock.GetUtcNow(),
                actor,
                Source: "position",
                EffectiveFrom: updated.EffectiveFrom,
                EffectiveTo: updated.EffectiveTo,
                RelatedEntityId: updated.PositionId));
    }

    public Task<IReadOnlyList<PositionResponsibilityRecord>> ListResponsibilitiesAsync(
        string organizationId,
        string positionId,
        CancellationToken cancellationToken) =>
        _repository.ListResponsibilitiesAsync(
            WorkforceRules.RequireOrganizationId(organizationId),
            WorkforceRules.RequireId(positionId, "positionId"),
            cancellationToken);

    public async Task<WorkforceChangeResult<PositionReportingRelationshipRecord>>
        AddReportingRelationshipAsync(
            PositionReportingCreate create,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(create);
        var organizationId = WorkforceRules.RequireOrganizationId(create.OrganizationId);
        var positionId = WorkforceRules.RequireId(create.PositionId, "positionId");
        var reportsTo = WorkforceRules.RequireId(
            create.ReportsToPositionId,
            "reportsToPositionId");
        if (string.Equals(positionId, reportsTo, StringComparison.Ordinal))
        {
            throw new WorkforceValidationException(
                "A position cannot report to itself.",
                WorkforceErrorCodes.PositionReportingSelf);
        }

        var relationshipType = WorkforceRules.RequireOneOf(
            create.RelationshipType,
            "relationshipType",
            PositionReportingRelationshipTypes.IsValid);
        var effectiveFrom = WorkforceRules.RequireDate(create.EffectiveFrom, "effectiveFrom");
        var effectiveTo = create.EffectiveTo is { } to
            ? WorkforceRules.RequireDate(to, "effectiveTo")
            : (DateOnly?)null;
        WorkforceRules.RequireDateRange(
            effectiveFrom,
            effectiveTo,
            WorkforceErrorCodes.PositionJobInvalid,
            inclusive: false);
        var actor = WorkforceRules.RequirePrincipalId(create.ActorPrincipalId);
        var position = await _repository
            .GetPositionAsync(organizationId, positionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Position '{positionId}' was not found.");
        var manager = await _repository
            .GetPositionAsync(organizationId, reportsTo, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException(
                $"Position '{reportsTo}' was not found.");
        if (position.Status == PositionStatuses.Closed || manager.Status == PositionStatuses.Closed)
        {
            throw new WorkforceConflictException(
                "A closed position cannot participate in a reporting relationship.",
                WorkforceErrorCodes.PositionClosed);
        }

        if (relationshipType == PositionReportingRelationshipTypes.Administrative
            && await _repository
                .HasOpenAdministrativeReportingAsync(organizationId, positionId, cancellationToken)
                .ConfigureAwait(false))
        {
            throw new WorkforceConflictException(
                "The position already has a current administrative reporting relationship.",
                WorkforceErrorCodes.PositionReportingCurrentExists);
        }

        if (relationshipType == PositionReportingRelationshipTypes.Administrative)
        {
            var lines = await _repository
                .ListAdministrativeReportingRelationshipsAsync(
                    organizationId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (WouldCreateAdministrativeCycle(
                    lines,
                    positionId,
                    reportsTo,
                    effectiveFrom,
                    effectiveTo))
            {
                throw new WorkforceConflictException(
                    "The reporting relationship would create a cycle.",
                    WorkforceErrorCodes.PositionCycle);
            }
        }

        var now = _clock.GetUtcNow();
        var record = await _repository
            .CreateReportingRelationshipAsync(
                new PositionReportingRelationshipRecord(
                    WorkforceRules.NewPositionReportingId(),
                    organizationId,
                    positionId,
                    reportsTo,
                    relationshipType,
                    effectiveFrom,
                    effectiveTo,
                    now,
                    1),
                cancellationToken)
            .ConfigureAwait(false);
        return new WorkforceChangeResult<PositionReportingRelationshipRecord>(
            record,
            new WorkforceDomainEvent(
                "workforce.position.reporting_added",
                organizationId,
                "position_reporting_relationship",
                record.PositionReportingId,
                "add_reporting",
                now,
                actor,
                Source: "position",
                EffectiveFrom: record.EffectiveFrom,
                EffectiveTo: record.EffectiveTo,
                RelatedEntityId: positionId));
    }

    public async Task<WorkforceChangeResult<PositionReportingRelationshipRecord>>
        EndReportingRelationshipAsync(
            PositionReportingEnd end,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(end);
        var organizationId = WorkforceRules.RequireOrganizationId(end.OrganizationId);
        var id = WorkforceRules.RequireId(
            end.PositionReportingId,
            "positionReportingId");
        var effectiveTo = WorkforceRules.RequireDate(end.EffectiveTo, "effectiveTo");
        var expected = WorkforceRules.RequireRowVersion(end.ExpectedRowVersion);
        var actor = WorkforceRules.RequirePrincipalId(end.ActorPrincipalId);
        var existing = await _repository
            .GetReportingRelationshipAsync(organizationId, id, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException(
                $"Position reporting relationship '{id}' was not found.");
        if (existing.EffectiveTo is not null)
        {
            throw new WorkforceConflictException(
                "The reporting relationship is already ended.",
                WorkforceErrorCodes.PositionClosed);
        }

        if (effectiveTo <= existing.EffectiveFrom)
        {
            throw new WorkforceValidationException(
                "effectiveTo must be later than effectiveFrom.",
                WorkforceErrorCodes.PositionJobInvalid);
        }

        var updated = await _repository
            .EndReportingRelationshipAsync(
                organizationId,
                id,
                effectiveTo,
                expected,
                _clock.GetUtcNow(),
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException(
                $"Position reporting relationship '{id}' was not found.");
        return new WorkforceChangeResult<PositionReportingRelationshipRecord>(
            updated,
            new WorkforceDomainEvent(
                "workforce.position.reporting_ended",
                organizationId,
                "position_reporting_relationship",
                updated.PositionReportingId,
                "end_reporting",
                _clock.GetUtcNow(),
                actor,
                Source: "position",
                EffectiveFrom: updated.EffectiveFrom,
                EffectiveTo: updated.EffectiveTo,
                RelatedEntityId: updated.PositionId));
    }

    public Task<IReadOnlyList<PositionReportingRelationshipRecord>>
        ListReportingRelationshipsAsync(
            string organizationId,
            string positionId,
            CancellationToken cancellationToken) =>
        _repository.ListReportingRelationshipsAsync(
            WorkforceRules.RequireOrganizationId(organizationId),
            WorkforceRules.RequireId(positionId, "positionId"),
            cancellationToken);

    private async Task RequireUnitAsync(
        string organizationId,
        string unitId,
        CancellationToken cancellationToken)
    {
        if (_unitDirectory is null)
        {
            throw new WorkforceValidationException(
                "Unit validation is not configured.",
                WorkforceErrorCodes.PositionUnitInvalid);
        }

        var unit = await _unitDirectory
            .GetUnitAsync(organizationId, unitId, cancellationToken)
            .ConfigureAwait(false);
        if (unit is null
            || !string.Equals(unit.OrganizationId, organizationId, StringComparison.Ordinal)
            || !string.Equals(unit.Status, "active", StringComparison.Ordinal))
        {
            throw new WorkforceValidationException(
                "The unit must be an active unit in the same organization.",
                WorkforceErrorCodes.PositionUnitInvalid);
        }
    }

    private async Task<JobVersionDetail> RequireJobVersionAsync(
        string organizationId,
        string jobDefinitionId,
        string jobVersionId,
        DateOnly effectiveFrom,
        CancellationToken cancellationToken)
    {
        if (_jobs is null)
        {
            throw new WorkforceValidationException(
                "Job validation is not configured.",
                WorkforceErrorCodes.PositionJobInvalid);
        }

        var definition = await _jobs
            .GetJobDefinitionAsync(organizationId, jobDefinitionId, cancellationToken)
            .ConfigureAwait(false);
        if (definition is null || definition.Status != JobDefinitionStatuses.Active)
        {
            throw new WorkforceValidationException(
                "The job definition must be active in the same organization.",
                WorkforceErrorCodes.PositionJobInvalid);
        }

        var version = await _jobs
            .GetVersionAsync(organizationId, jobVersionId, cancellationToken)
            .ConfigureAwait(false);
        if (version is null
            || !string.Equals(
                version.Version.JobDefinitionId,
                jobDefinitionId,
                StringComparison.Ordinal)
            || version.Version.Status != JobVersionStatuses.Active
            || version.Version.EffectiveFrom > effectiveFrom
            || (version.Version.EffectiveTo is not null
                && effectiveFrom > version.Version.EffectiveTo.Value))
        {
            throw new WorkforceValidationException(
                "The job definition version must be active and effective for the position date.",
                WorkforceErrorCodes.PositionJobInvalid);
        }

        return version;
    }

    private static bool WouldCreateAdministrativeCycle(
        IReadOnlyList<PositionReportingRelationshipRecord> lines,
        string positionId,
        string reportsTo,
        DateOnly effectiveFrom,
        DateOnly? effectiveTo)
    {
        var outgoing = lines
            .GroupBy(item => item.PositionId, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.ToArray(),
                StringComparer.Ordinal);
        var visited = new HashSet<(string Node, DateOnly From, DateOnly To)>();
        var stack = new Stack<(string Node, DateOnly From, DateOnly To)>();
        stack.Push((reportsTo, effectiveFrom, effectiveTo ?? DateOnly.MaxValue));
        while (stack.Count > 0)
        {
            var (node, from, to) = stack.Pop();
            if (!visited.Add((node, from, to)))
            {
                continue;
            }

            if (!outgoing.TryGetValue(node, out var edges))
            {
                continue;
            }

            foreach (var edge in edges)
            {
                var overlapFrom = from > edge.EffectiveFrom ? from : edge.EffectiveFrom;
                var edgeEnd = edge.EffectiveTo ?? DateOnly.MaxValue;
                var overlapTo = to < edgeEnd ? to : edgeEnd;
                if (overlapFrom >= overlapTo)
                {
                    continue;
                }

                if (string.Equals(edge.ReportsToPositionId, positionId, StringComparison.Ordinal))
                {
                    return true;
                }

                stack.Push((edge.ReportsToPositionId, overlapFrom, overlapTo));
            }
        }

        return false;
    }
}
