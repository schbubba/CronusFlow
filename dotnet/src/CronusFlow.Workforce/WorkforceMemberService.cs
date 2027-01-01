namespace CronusFlow.Workforce;

public sealed class WorkforceMemberService : IWorkforceMemberService
{
    private readonly IWorkforceMemberRepository _repository;
    private readonly TimeProvider _clock;
    private readonly IWorkforceAuditSink? _auditSink;

    public WorkforceMemberService(
        IWorkforceMemberRepository repository,
        TimeProvider? clock = null,
        IWorkforceAuditSink? auditSink = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _clock = clock ?? TimeProvider.System;
        _auditSink = auditSink;
    }

    public async Task<WorkforceChangeResult<HumanMemberRecord>> CreateMemberAsync(
        HumanMemberCreate create,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(create);
        var organizationId = WorkforceRules.RequireOrganizationId(create.OrganizationId);
        var givenName = WorkforceRules.RequireText(
            create.GivenName,
            "givenName",
            WorkforceLimits.MaxNameLength);
        var familyName = WorkforceRules.NormalizeText(
            create.FamilyName,
            "familyName",
            WorkforceLimits.MaxNameLength);
        var displayName = WorkforceRules.NormalizeText(
                create.DisplayName,
                "displayName",
                WorkforceLimits.MaxNameLength)
            ?? string.Join(
                " ",
                new[] { givenName, familyName }.Where(part => !string.IsNullOrWhiteSpace(part)));
        var engagementType = WorkforceRules.NormalizeOneOf(
            create.PrimaryEngagementType,
            "primaryEngagementType",
            EngagementTypes.IsValid);
        var employmentStart = create.EmploymentStartDate is { } start
            ? WorkforceRules.RequireDate(start, "employmentStartDate")
            : (DateOnly?)null;
        var employmentEnd = create.EmploymentEndDate is { } end
            ? WorkforceRules.RequireDate(end, "employmentEndDate")
            : (DateOnly?)null;
        if (employmentStart is not null)
        {
            WorkforceRules.RequireDateRange(
                employmentStart.Value,
                employmentEnd,
                WorkforceErrorCodes.EngagementDate);
        }
        else if (employmentEnd is not null)
        {
            throw new WorkforceValidationException(
                "employmentEndDate requires employmentStartDate.");
        }

        var actor = WorkforceRules.RequirePrincipalId(create.ActorPrincipalId);
        var userId = WorkforceRules.NormalizeText(create.UserId, "userId", WorkforceLimits.MaxIdLength);
        if (userId is not null)
        {
            userId = WorkforceRules.RequireId(userId, "userId");
            if (await _repository
                    .HasActiveMemberForUserAsync(organizationId, userId, null, cancellationToken)
                    .ConfigureAwait(false))
            {
                throw new WorkforceConflictException(
                    "An active member is already linked to this user in the organization.",
                    WorkforceErrorCodes.ActiveUserLinkExists);
            }
        }

        var now = _clock.GetUtcNow();
        var member = await _repository
            .CreateMemberAsync(
                new HumanMemberRecord(
                    WorkforceRules.NewMemberId(),
                    organizationId,
                    userId,
                    givenName,
                    familyName,
                    displayName,
                    WorkforceMemberStatuses.Active,
                    engagementType,
                    employmentStart,
                    employmentEnd,
                    now,
                    now,
                    1),
                cancellationToken)
            .ConfigureAwait(false);
        return new WorkforceChangeResult<HumanMemberRecord>(
            member,
            new WorkforceDomainEvent(
                "workforce.member.created",
                organizationId,
                "human_member",
                member.MemberId,
                "create",
                now,
                actor,
                Source: userId is null ? null : "explicit"));
    }

    public async Task<WorkforceChangeResult<HumanMemberRecord>> UpdateMemberAsync(
        HumanMemberUpdate update,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);
        var organizationId = WorkforceRules.RequireOrganizationId(update.OrganizationId);
        var memberId = WorkforceRules.RequireId(update.MemberId, "memberId");
        var givenName = WorkforceRules.RequireText(
            update.GivenName,
            "givenName",
            WorkforceLimits.MaxNameLength);
        var familyName = WorkforceRules.NormalizeText(
            update.FamilyName,
            "familyName",
            WorkforceLimits.MaxNameLength);
        var displayName = WorkforceRules.NormalizeText(
                update.DisplayName,
                "displayName",
                WorkforceLimits.MaxNameLength)
            ?? string.Join(
                " ",
                new[] { givenName, familyName }.Where(part => !string.IsNullOrWhiteSpace(part)));
        var status = WorkforceRules.RequireOneOf(
            update.Status,
            "status",
            WorkforceMemberStatuses.IsValid);
        if (status == WorkforceMemberStatuses.Ended)
        {
            throw new WorkforceValidationException(
                "Use EndMemberAsync to end a member and record the end date.");
        }

        var engagementType = WorkforceRules.NormalizeOneOf(
            update.PrimaryEngagementType,
            "primaryEngagementType",
            EngagementTypes.IsValid);
        var start = update.EmploymentStartDate is { } s ? WorkforceRules.RequireDate(s, "employmentStartDate") : (DateOnly?)null;
        var end = update.EmploymentEndDate is { } e ? WorkforceRules.RequireDate(e, "employmentEndDate") : (DateOnly?)null;
        if (start is not null)
        {
            WorkforceRules.RequireDateRange(start.Value, end, WorkforceErrorCodes.EngagementDate);
        }
        else if (end is not null)
        {
            throw new WorkforceValidationException("employmentEndDate requires employmentStartDate.");
        }

        var actor = WorkforceRules.RequirePrincipalId(update.ActorPrincipalId);
        var expected = WorkforceRules.RequireRowVersion(update.ExpectedRowVersion);
        var existing = await _repository
            .GetMemberAsync(organizationId, memberId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Member '{memberId}' was not found.");
        if (existing.Status == WorkforceMemberStatuses.Ended)
        {
            throw new WorkforceConflictException(
                "An ended member cannot be updated.",
                WorkforceErrorCodes.MemberEnded);
        }

        var now = _clock.GetUtcNow();
        var updated = await _repository
            .UpdateMemberAsync(
                existing with
                {
                    GivenName = givenName,
                    FamilyName = familyName,
                    DisplayName = displayName,
                    Status = status,
                    PrimaryEngagementType = engagementType,
                    EmploymentStartDate = start,
                    EmploymentEndDate = end,
                    UpdatedAt = now,
                    RowVersion = checked(expected + 1),
                },
                expected,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Member '{memberId}' was not found.");
        return new WorkforceChangeResult<HumanMemberRecord>(
            updated,
            new WorkforceDomainEvent(
                "workforce.member.updated",
                organizationId,
                "human_member",
                updated.MemberId,
                "update",
                now,
                actor));
    }

    public async Task<WorkforceChangeResult<HumanMemberRecord>> EndMemberAsync(
        HumanMemberEnd end,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(end);
        var organizationId = WorkforceRules.RequireOrganizationId(end.OrganizationId);
        var memberId = WorkforceRules.RequireId(end.MemberId, "memberId");
        var endDate = WorkforceRules.RequireDate(end.EndDate, "endDate");
        var reason = WorkforceRules.NormalizeText(
            end.Reason,
            "reason",
            WorkforceLimits.MaxReasonLength);
        var actor = WorkforceRules.RequirePrincipalId(end.ActorPrincipalId);
        var expected = WorkforceRules.RequireRowVersion(end.ExpectedRowVersion);
        var existing = await _repository
            .GetMemberAsync(organizationId, memberId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Member '{memberId}' was not found.");
        if (existing.Status == WorkforceMemberStatuses.Ended)
        {
            throw new WorkforceConflictException(
                "The member is already ended.",
                WorkforceErrorCodes.MemberEnded);
        }

        if (existing.EmploymentStartDate is { } start && endDate < start)
        {
            throw new WorkforceValidationException(
                "endDate must not be earlier than the employment start date.",
                WorkforceErrorCodes.EngagementDate);
        }

        var now = _clock.GetUtcNow();
        var updated = await _repository
            .EndMemberAsync(
                existing with
                {
                    Status = WorkforceMemberStatuses.Ended,
                    EmploymentEndDate = endDate,
                    UpdatedAt = now,
                    RowVersion = checked(expected + 1),
                },
                endDate,
                reason,
                expected,
                now,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Member '{memberId}' was not found.");
        return new WorkforceChangeResult<HumanMemberRecord>(
            updated,
            new WorkforceDomainEvent(
                "workforce.member.ended",
                organizationId,
                "human_member",
                updated.MemberId,
                "end_employment",
                now,
                actor,
                reason));
    }

    public async Task<WorkforceChangeResult<HumanMemberRecord>> LinkUserAsync(
        HumanMemberLinkUser link,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(link);
        var organizationId = WorkforceRules.RequireOrganizationId(link.OrganizationId);
        var memberId = WorkforceRules.RequireId(link.MemberId, "memberId");
        var actor = WorkforceRules.RequirePrincipalId(link.ActorPrincipalId);
        var expected = WorkforceRules.RequireRowVersion(link.ExpectedRowVersion);
        var userId = WorkforceRules.NormalizeText(link.UserId, "userId", WorkforceLimits.MaxIdLength);
        if (userId is not null)
        {
            userId = WorkforceRules.RequireId(userId, "userId");
            if (await _repository
                    .HasActiveMemberForUserAsync(
                        organizationId,
                        userId,
                        memberId,
                        cancellationToken)
                    .ConfigureAwait(false))
            {
                throw new WorkforceConflictException(
                    "An active member is already linked to this user in the organization.",
                    WorkforceErrorCodes.ActiveUserLinkExists);
            }
        }

        var existing = await _repository
            .GetMemberAsync(organizationId, memberId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Member '{memberId}' was not found.");
        if (existing.Status == WorkforceMemberStatuses.Ended)
        {
            throw new WorkforceConflictException(
                "An ended member cannot be linked.",
                WorkforceErrorCodes.MemberEnded);
        }

        var now = _clock.GetUtcNow();
        var updated = await _repository
            .UpdateMemberAsync(
                existing with
                {
                    UserId = userId,
                    UpdatedAt = now,
                    RowVersion = checked(expected + 1),
                },
                expected,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Member '{memberId}' was not found.");
        var domainEvent = new WorkforceDomainEvent(
            userId is null
                ? "workforce.member.user_unlinked"
                : "workforce.member.user_linked",
            organizationId,
            "human_member",
            updated.MemberId,
            userId is null ? "unlink_user" : "link_user",
            now,
            actor,
            Source: "security-user");
        if (_auditSink is not null)
        {
            try
            {
                await _auditSink.RecordAsync(domainEvent, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch
            {
                try
                {
                    await _repository
                        .UpdateMemberAsync(
                            existing with
                            {
                                UpdatedAt = _clock.GetUtcNow(),
                                RowVersion = checked(expected + 2),
                            },
                            checked(expected + 1),
                            CancellationToken.None)
                        .ConfigureAwait(false);
                }
                catch
                {
                    // Preserve the original audit failure.
                }

                throw;
            }
        }

        return new WorkforceChangeResult<HumanMemberRecord>(updated, domainEvent);
    }

    public async Task<WorkforceChangeResult<MemberEngagementRecord>> AddEngagementAsync(
        MemberEngagementCreate create,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(create);
        var organizationId = WorkforceRules.RequireOrganizationId(create.OrganizationId);
        var memberId = WorkforceRules.RequireId(create.MemberId, "memberId");
        var engagementType = WorkforceRules.RequireOneOf(
            create.EngagementType,
            "engagementType",
            EngagementTypes.IsValid);
        var startDate = WorkforceRules.RequireDate(create.StartDate, "startDate");
        var endDate = create.EndDate is { } e ? WorkforceRules.RequireDate(e, "endDate") : (DateOnly?)null;
        WorkforceRules.RequireDateRange(
            startDate,
            endDate,
            WorkforceErrorCodes.EngagementDate);
        var title = WorkforceRules.NormalizeText(
            create.JobTitleText,
            "jobTitleText",
            WorkforceLimits.MaxNameLength);
        var actor = WorkforceRules.RequirePrincipalId(create.ActorPrincipalId);
        var member = await _repository
            .GetMemberAsync(organizationId, memberId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Member '{memberId}' was not found.");
        if (member.Status == WorkforceMemberStatuses.Ended)
        {
            throw new WorkforceConflictException(
                "An ended member cannot receive a new engagement.",
                WorkforceErrorCodes.MemberEnded);
        }

        if (await _repository
                .HasOverlappingEngagementAsync(
                    organizationId,
                    memberId,
                    startDate,
                    endDate,
                    null,
                    cancellationToken)
                .ConfigureAwait(false))
        {
            throw new WorkforceConflictException(
                "The engagement overlaps an existing engagement for this member.",
                WorkforceErrorCodes.EngagementOverlap);
        }

        var now = _clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        var status = startDate > today
            ? EngagementStatuses.Future
            : EngagementStatuses.Active;
        var record = await _repository
            .CreateEngagementAsync(
                new MemberEngagementRecord(
                    WorkforceRules.NewEngagementId(),
                    organizationId,
                    memberId,
                    engagementType,
                    status,
                    startDate,
                    endDate,
                    title,
                    null,
                    now,
                    now,
                    1),
                cancellationToken)
            .ConfigureAwait(false);
        return new WorkforceChangeResult<MemberEngagementRecord>(
            record,
            new WorkforceDomainEvent(
                "workforce.member.engagement_added",
                organizationId,
                "member_engagement",
                record.EngagementId,
                "add_engagement",
                now,
                actor));
    }

    public async Task<WorkforceChangeResult<MemberEngagementRecord>> EndEngagementAsync(
        MemberEngagementEnd end,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(end);
        var organizationId = WorkforceRules.RequireOrganizationId(end.OrganizationId);
        var engagementId = WorkforceRules.RequireId(end.EngagementId, "engagementId");
        var endDate = WorkforceRules.RequireDate(end.EndDate, "endDate");
        var reason = WorkforceRules.NormalizeText(
            end.ReasonForEnding,
            "reasonForEnding",
            WorkforceLimits.MaxReasonLength);
        var actor = WorkforceRules.RequirePrincipalId(end.ActorPrincipalId);
        var expected = WorkforceRules.RequireRowVersion(end.ExpectedRowVersion);
        var existing = await _repository
            .GetEngagementAsync(organizationId, engagementId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Engagement '{engagementId}' was not found.");
        if (existing.Status is EngagementStatuses.Ended or EngagementStatuses.Cancelled)
        {
            throw new WorkforceConflictException("The engagement is already closed.");
        }

        if (endDate < existing.StartDate)
        {
            throw new WorkforceValidationException(
                "endDate must not be earlier than the engagement start date.",
                WorkforceErrorCodes.EngagementDate);
        }

        var now = _clock.GetUtcNow();
        var updated = await _repository
            .EndEngagementAsync(
                organizationId,
                engagementId,
                endDate,
                reason,
                expected,
                now,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Engagement '{engagementId}' was not found.");
        return new WorkforceChangeResult<MemberEngagementRecord>(
            updated,
            new WorkforceDomainEvent(
                "workforce.member.engagement_ended",
                organizationId,
                "member_engagement",
                updated.EngagementId,
                "end_engagement",
                now,
                actor,
                reason));
    }

    public async Task<WorkforceChangeResult<MemberContactPointRecord>> AddContactPointAsync(
        MemberContactPointCreate create,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(create);
        var organizationId = WorkforceRules.RequireOrganizationId(create.OrganizationId);
        var memberId = WorkforceRules.RequireId(create.MemberId, "memberId");
        var kind = WorkforceRules.RequireOneOf(
            create.Kind,
            "kind",
            ContactPointKinds.IsValid);
        var value = WorkforceRules.RequireText(
            create.Value,
            "value",
            WorkforceLimits.MaxTextLength);
        var actor = WorkforceRules.RequirePrincipalId(create.ActorPrincipalId);
        var member = await _repository
            .GetMemberAsync(organizationId, memberId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new WorkforceNotFoundException($"Member '{memberId}' was not found.");
        if (member.Status == WorkforceMemberStatuses.Ended)
        {
            throw new WorkforceConflictException(
                "An ended member cannot receive a new contact point.",
                WorkforceErrorCodes.MemberEnded);
        }

        var now = _clock.GetUtcNow();
        var record = await _repository
            .AddContactPointAsync(
                new MemberContactPointRecord(
                    WorkforceRules.NewContactPointId(),
                    organizationId,
                    memberId,
                    kind,
                    value,
                    create.IsPrimary,
                    now,
                    now),
                clearOtherPrimaries: create.IsPrimary,
                cancellationToken)
            .ConfigureAwait(false);
        return new WorkforceChangeResult<MemberContactPointRecord>(
            record,
            new WorkforceDomainEvent(
                "workforce.member.contact_added",
                organizationId,
                "member_contact_point",
                record.ContactPointId,
                "add_contact",
                now,
                actor));
    }

    public Task<HumanMemberRecord?> GetMemberAsync(
        string organizationId,
        string memberId,
        CancellationToken cancellationToken) =>
        _repository.GetMemberAsync(
            WorkforceRules.RequireOrganizationId(organizationId),
            WorkforceRules.RequireId(memberId, "memberId"),
            cancellationToken);

    public Task<IReadOnlyList<HumanMemberRecord>> ListMembersAsync(
        string organizationId,
        bool includeEnded,
        CancellationToken cancellationToken) =>
        _repository.ListMembersAsync(
            WorkforceRules.RequireOrganizationId(organizationId),
            includeEnded,
            cancellationToken);

    public Task<IReadOnlyList<MemberEngagementRecord>> ListEngagementsAsync(
        string organizationId,
        string memberId,
        CancellationToken cancellationToken) =>
        _repository.ListEngagementsAsync(
            WorkforceRules.RequireOrganizationId(organizationId),
            WorkforceRules.RequireId(memberId, "memberId"),
            cancellationToken);

    public Task<IReadOnlyList<MemberContactPointRecord>> ListContactPointsAsync(
        string organizationId,
        string memberId,
        CancellationToken cancellationToken) =>
        _repository.ListContactPointsAsync(
            WorkforceRules.RequireOrganizationId(organizationId),
            WorkforceRules.RequireId(memberId, "memberId"),
            cancellationToken);
}
