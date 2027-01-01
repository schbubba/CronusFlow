namespace StoryForge.Platform;

public sealed class PlatformOperatorService
{
    private readonly IPlatformOperatorRepository _repository;
    private readonly IPlatformClock _clock;

    public PlatformOperatorService(IPlatformOperatorRepository repository, IPlatformClock clock)
    {
        _repository = repository;
        _clock = clock;
    }

    public async Task<PlatformOperatorRecord> BootstrapOperatorAsync(
        BootstrapOperatorRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = _clock.UtcNow;
        var operatorId = request.OperatorId is null
            ? PlatformRules.NewId("op")
            : PlatformRules.RequireId(request.OperatorId, nameof(request.OperatorId));
        var issuer = PlatformRules.RequireText(request.Issuer, "issuer", 256);
        var subject = PlatformRules.RequireText(request.Subject, "subject", 512);
        var displayName = PlatformRules.RequireText(request.DisplayName, "displayName", 200);
        var email = PlatformRules.RequireEmail(request.Email);
        var actor = PlatformActor.System("bootstrap");
        var count = await _repository.CountOperatorsAsync(cancellationToken).ConfigureAwait(false);
        if (count == 0)
        {
            if (request.RequestedByOperatorId is not null)
            {
                throw new PlatformAccessDeniedException(
                    "The first platform operator must be created by local bootstrap without an existing operator.");
            }
        }
        else
        {
            if (request.RequestedByOperatorId is null)
            {
                throw new PlatformAccessDeniedException(
                    "Platform operator bootstrap requires a platform owner after the first operator exists.");
            }

            var requester = await RequireRoleAsync(
                request.RequestedByOperatorId,
                [PlatformRoles.PlatformOwner],
                cancellationToken).ConfigureAwait(false);
            actor = PlatformActor.Operator(requester.OperatorId);
        }

        var operatorRecord = new PlatformOperatorRecord(
            operatorId,
            issuer,
            subject,
            displayName,
            email,
            PlatformOperatorStatuses.Active,
            true,
            now,
            now,
            null,
            1);
        var assignment = new PlatformRoleAssignmentRecord(
            PlatformRules.NewId("prole"),
            operatorId,
            PlatformRoles.PlatformOwner,
            actor.ActorType == PlatformActorTypes.PlatformOperator ? actor.ActorId : operatorId,
            now,
            null,
            "bootstrap");
        var audit = PlatformRules.Audit(
            now,
            actor,
            "platform_operator.bootstrapped",
            "platform_operator",
            operatorId,
            metadataJson: "{\"role\":\"platform_owner\"}");
        await _repository.CreateOperatorAsync(operatorRecord, assignment, audit, cancellationToken)
            .ConfigureAwait(false);
        return operatorRecord;
    }

    public async Task<PlatformOperatorRecord> GetOperatorAsync(
        string operatorId,
        CancellationToken cancellationToken)
    {
        var id = PlatformRules.RequireId(operatorId, nameof(operatorId));
        return await _repository.GetOperatorAsync(id, cancellationToken).ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Platform operator was not found.");
    }

    public Task<IReadOnlyList<PlatformOperatorRecord>> ListOperatorsAsync(
        int limit,
        CancellationToken cancellationToken) =>
        _repository.ListOperatorsAsync(NormalizeLimit(limit), cancellationToken);

    public async Task<PlatformRoleAssignmentRecord> AssignRoleAsync(
        AssignPlatformRoleRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = _clock.UtcNow;
        var actor = await RequireRoleAsync(
            request.ActorOperatorId,
            [PlatformRoles.PlatformOwner],
            cancellationToken).ConfigureAwait(false);
        var operatorId = PlatformRules.RequireId(request.OperatorId, nameof(request.OperatorId));
        var role = PlatformRules.RequireChoice(request.Role, nameof(request.Role), PlatformRoles.All);
        var target = await _repository.GetOperatorAsync(operatorId, cancellationToken).ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Platform operator was not found.");
        if (target.Status != PlatformOperatorStatuses.Active)
        {
            throw new PlatformAccessDeniedException("Only an active platform operator can receive a platform role.");
        }

        var reason = PlatformRules.OptionalReason(request.Reason);
        var assignment = new PlatformRoleAssignmentRecord(
            PlatformRules.NewId("prole"),
            operatorId,
            role,
            actor.OperatorId,
            now,
            null,
            reason);
        var audit = PlatformRules.Audit(
            now,
            PlatformActor.Operator(actor.OperatorId),
            "platform_role.granted",
            "platform_operator",
            operatorId,
            reason: reason,
            metadataJson: $"{{\"role\":\"{role}\"}}");
        return await _repository.AssignRoleAsync(assignment, audit, cancellationToken).ConfigureAwait(false);
    }

    public async Task<PlatformRoleAssignmentRecord> RevokeRoleAsync(
        RevokePlatformRoleRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = _clock.UtcNow;
        var actor = await RequireRoleAsync(
            request.ActorOperatorId,
            [PlatformRoles.PlatformOwner],
            cancellationToken).ConfigureAwait(false);
        var assignmentId = PlatformRules.RequireId(request.AssignmentId, nameof(request.AssignmentId));
        var reason = PlatformRules.OptionalReason(request.Reason);
        var audit = PlatformRules.Audit(
            now,
            PlatformActor.Operator(actor.OperatorId),
            "platform_role.revoked",
            "platform_role_assignment",
            assignmentId,
            reason: reason);
        return await _repository.RevokeRoleAsync(
            assignmentId,
            now,
            actor.OperatorId,
            reason,
            audit,
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<PlatformOperatorRecord> RequireRoleAsync(
        string operatorId,
        IReadOnlyCollection<string> allowedRoles,
        CancellationToken cancellationToken)
    {
        var id = PlatformRules.RequireId(operatorId, nameof(operatorId));
        foreach (var role in allowedRoles)
        {
            if (!PlatformRoles.All.Contains(role, StringComparer.Ordinal))
            {
                throw new PlatformValidationException("Platform authorization only accepts platform roles.");
            }
        }

        var operatorRecord = await _repository.GetOperatorAsync(id, cancellationToken).ConfigureAwait(false);
        if (operatorRecord is null || operatorRecord.Status != PlatformOperatorStatuses.Active)
        {
            await RecordDeniedAsync(
                operatorId,
                "platform.authorization.denied",
                "platform_operator",
                id,
                cancellationToken).ConfigureAwait(false);
            throw new PlatformAccessDeniedException("Platform operator is not active or does not exist.");
        }

        var roles = await _repository.ListActiveRolesAsync(id, cancellationToken).ConfigureAwait(false);
        if (!roles.Any(item => allowedRoles.Contains(item.Role, StringComparer.Ordinal)))
        {
            await RecordDeniedAsync(
                operatorId,
                "platform.authorization.denied",
                "platform_operator",
                id,
                cancellationToken).ConfigureAwait(false);
            throw new PlatformAccessDeniedException("The platform operator does not have the required platform role.");
        }

        return operatorRecord;
    }

    public Task RecordAuditAsync(PlatformAuditEventRecord audit, CancellationToken cancellationToken) =>
        _repository.RecordAuditAsync(audit, cancellationToken);

    internal async Task RecordDeniedAsync(
        string actorId,
        string action,
        string targetType,
        string targetId,
        CancellationToken cancellationToken)
    {
        var now = _clock.UtcNow;
        PlatformActor actor;
        try
        {
            actor = PlatformActor.Operator(PlatformRules.RequireId(actorId, nameof(actorId)));
        }
        catch (PlatformValidationException)
        {
            return;
        }

        var audit = PlatformRules.Audit(
            now,
            actor,
            action,
            targetType,
            PlatformRules.RequireId(targetId, nameof(targetId)),
            outcome: PlatformAuditOutcomes.Denied);
        try
        {
            await _repository.RecordAuditAsync(audit, cancellationToken).ConfigureAwait(false);
        }
        catch (PlatformValidationException)
        {
            // Denied audit must never turn an access-denied response into success.
        }
    }

    internal static int NormalizeLimit(int limit)
    {
        if (limit <= 0)
        {
            throw new PlatformValidationException("Limit must be greater than zero.");
        }

        return Math.Min(limit, PlatformLimits.MaxListLimit);
    }
}
