using System.Text.Json;

namespace CronusFlow.Organization;

public sealed partial class OrganizationGovernanceService : IOrganizationGovernanceService
{
    private readonly IOrganizationGovernanceRepository _repository;
    private readonly IOrganizationWorkforceDirectory? _workforceDirectory;
    private readonly TimeProvider _clock;

    public OrganizationGovernanceService(
        IOrganizationGovernanceRepository repository,
        IOrganizationWorkforceDirectory? workforceDirectory = null,
        TimeProvider? clock = null)
    {
        _repository = repository ?? throw new ArgumentNullException(nameof(repository));
        _workforceDirectory = workforceDirectory;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<OrganizationGovernanceChangeResult<ResponsibilityDefinitionRecord>>
        CreateResponsibilityAsync(
            ResponsibilityDefinitionCreate create,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(create);
        var organizationId = OrganizationRules.RequireOrganizationId(create.OrganizationId);
        var code = OrganizationGovernanceRules.RequireCode(create.Code, "code");
        var title = OrganizationGovernanceRules.RequireText(create.Title, "title", 200);
        var description = OrganizationGovernanceRules.NormalizeText(
            create.Description, "description", 1000);
        var category = OrganizationGovernanceRules.RequireOneOf(
            create.Category, "category", ResponsibilityCategories.IsValid);
        var actor = OrganizationGovernanceRules.RequirePrincipalId(create.ActorPrincipalId);
        var sourceTemplateVersionId = string.IsNullOrWhiteSpace(create.SourceTemplateVersionId)
            ? null
            : OrganizationGovernanceRules.RequireDefinitionId(
                create.SourceTemplateVersionId.Trim(),
                "sourceTemplateVersionId");
        var sourceTemplateElementKey = OrganizationGovernanceRules.NormalizeText(
            create.SourceTemplateElementKey,
            "sourceTemplateElementKey",
            128);
        var now = _clock.GetUtcNow();
        var record = await _repository
            .CreateResponsibilityAsync(
                new ResponsibilityDefinitionRecord(
                    OrganizationGovernanceRules.NewResponsibilityId(),
                    organizationId,
                    code,
                    title,
                    description,
                    category,
                    GovernanceStatuses.Active,
                    now,
                    now,
                    1,
                    sourceTemplateVersionId,
                    sourceTemplateElementKey),
                cancellationToken)
            .ConfigureAwait(false);
        return new OrganizationGovernanceChangeResult<ResponsibilityDefinitionRecord>(
            record,
            new OrganizationGovernanceDomainEvent(
                GovernanceEventTypes.ResponsibilityCreated,
                organizationId,
                "responsibility_definition",
                record.ResponsibilityId,
                "create",
                now,
                actor));
    }

    public async Task<OrganizationGovernanceChangeResult<ResponsibilityDefinitionRecord>>
        ArchiveResponsibilityAsync(
            GovernanceDefinitionArchive archive,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(archive);
        var organizationId = OrganizationRules.RequireOrganizationId(archive.OrganizationId);
        var id = OrganizationGovernanceRules.RequireDefinitionId(
            archive.EntityId, "responsibilityId");
        var expected = OrganizationGovernanceRules.RequireRowVersion(archive.ExpectedRowVersion);
        var actor = OrganizationGovernanceRules.RequirePrincipalId(archive.ActorPrincipalId);
        var now = _clock.GetUtcNow();
        var existing = await _repository
            .GetResponsibilityAsync(organizationId, id, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Responsibility '{id}' was not found.",
                GovernanceErrorCodes.NotFound);
        if (existing.Status != GovernanceStatuses.Active)
        {
            throw new OrganizationConflictException(
                "The responsibility is already archived.",
                GovernanceErrorCodes.Archived);
        }

        var record = await _repository
            .ArchiveResponsibilityAsync(organizationId, id, expected, now, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Responsibility '{id}' was not found.",
                GovernanceErrorCodes.NotFound);
        return new OrganizationGovernanceChangeResult<ResponsibilityDefinitionRecord>(
            record,
            new OrganizationGovernanceDomainEvent(
                GovernanceEventTypes.ResponsibilityArchived,
                organizationId,
                "responsibility_definition",
                record.ResponsibilityId,
                "archive",
                now,
                actor));
    }

    public Task<ResponsibilityDefinitionRecord?> GetResponsibilityAsync(
        string organizationId,
        string responsibilityId,
        CancellationToken cancellationToken) =>
        _repository.GetResponsibilityAsync(
            OrganizationRules.RequireOrganizationId(organizationId),
            OrganizationGovernanceRules.RequireDefinitionId(
                responsibilityId, "responsibilityId"),
            cancellationToken);

    public Task<IReadOnlyList<ResponsibilityDefinitionRecord>> ListResponsibilitiesAsync(
        string organizationId,
        bool includeArchived,
        CancellationToken cancellationToken) =>
        _repository.ListResponsibilitiesAsync(
            OrganizationRules.RequireOrganizationId(organizationId),
            includeArchived,
            cancellationToken);

    public async Task<OrganizationGovernanceChangeResult<OrganizationalRoleRecord>>
        CreateRoleAsync(
            OrganizationalRoleCreate create,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(create);
        var organizationId = OrganizationRules.RequireOrganizationId(create.OrganizationId);
        var code = OrganizationGovernanceRules.RequireCode(create.Code, "code");
        var name = OrganizationGovernanceRules.RequireText(create.Name, "name", 200);
        var description = OrganizationGovernanceRules.NormalizeText(
            create.Description, "description", 1000);
        var scopeKind = OrganizationGovernanceRules.RequireOneOf(
            create.ScopeKind, "scopeKind", GovernanceScopeKinds.IsValid);
        var templateVersionId = OrganizationGovernanceRules.NormalizeText(
            create.SourceTemplateVersionId, "sourceTemplateVersionId", 128);
        var templateElementKey = OrganizationGovernanceRules.NormalizeText(
            create.SourceTemplateElementKey, "sourceTemplateElementKey", 128);
        var actor = OrganizationGovernanceRules.RequirePrincipalId(create.ActorPrincipalId);
        var now = _clock.GetUtcNow();
        var record = await _repository
            .CreateRoleAsync(
                new OrganizationalRoleRecord(
                    OrganizationGovernanceRules.NewRoleId(),
                    organizationId,
                    code,
                    name,
                    description,
                    scopeKind,
                    GovernanceStatuses.Active,
                    templateVersionId,
                    templateElementKey,
                    now,
                    now,
                    1),
                cancellationToken)
            .ConfigureAwait(false);
        return new OrganizationGovernanceChangeResult<OrganizationalRoleRecord>(
            record,
            new OrganizationGovernanceDomainEvent(
                GovernanceEventTypes.RoleCreated,
                organizationId,
                "organizational_role",
                record.OrgRoleId,
                "create",
                now,
                actor));
    }

    public async Task<OrganizationGovernanceChangeResult<OrganizationalRoleRecord>>
        ArchiveRoleAsync(
            GovernanceDefinitionArchive archive,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(archive);
        var organizationId = OrganizationRules.RequireOrganizationId(archive.OrganizationId);
        var id = OrganizationGovernanceRules.RequireDefinitionId(archive.EntityId, "orgRoleId");
        var expected = OrganizationGovernanceRules.RequireRowVersion(archive.ExpectedRowVersion);
        var actor = OrganizationGovernanceRules.RequirePrincipalId(archive.ActorPrincipalId);
        var now = _clock.GetUtcNow();
        var existing = await _repository
            .GetRoleAsync(organizationId, id, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Organizational role '{id}' was not found.",
                GovernanceErrorCodes.NotFound);
        if (existing.Status != GovernanceStatuses.Active)
        {
            throw new OrganizationConflictException(
                "The organizational role is already archived.",
                GovernanceErrorCodes.Archived);
        }

        var record = await _repository
            .ArchiveRoleAsync(organizationId, id, expected, now, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Organizational role '{id}' was not found.",
                GovernanceErrorCodes.NotFound);
        return new OrganizationGovernanceChangeResult<OrganizationalRoleRecord>(
            record,
            new OrganizationGovernanceDomainEvent(
                GovernanceEventTypes.RoleArchived,
                organizationId,
                "organizational_role",
                record.OrgRoleId,
                "archive",
                now,
                actor));
    }

    public Task<OrganizationalRoleRecord?> GetRoleAsync(
        string organizationId,
        string orgRoleId,
        CancellationToken cancellationToken) =>
        _repository.GetRoleAsync(
            OrganizationRules.RequireOrganizationId(organizationId),
            OrganizationGovernanceRules.RequireDefinitionId(orgRoleId, "orgRoleId"),
            cancellationToken);

    public Task<IReadOnlyList<OrganizationalRoleRecord>> ListRolesAsync(
        string organizationId,
        bool includeArchived,
        CancellationToken cancellationToken) =>
        _repository.ListRolesAsync(
            OrganizationRules.RequireOrganizationId(organizationId),
            includeArchived,
            cancellationToken);

    public async Task<OrganizationGovernanceChangeResult<ApprovalAuthorityRecord>>
        CreateAuthorityAsync(
            ApprovalAuthorityCreate create,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(create);
        var organizationId = OrganizationRules.RequireOrganizationId(create.OrganizationId);
        var code = OrganizationGovernanceRules.RequireAuthorityCode(create.AuthorityCode);
        var title = OrganizationGovernanceRules.RequireText(create.Title, "title", 200);
        var description = OrganizationGovernanceRules.NormalizeText(
            create.Description, "description", 1000);
        var actionScope = OrganizationGovernanceRules.RequireText(
            create.ActionScope, "actionScope", 100);
        var actor = OrganizationGovernanceRules.RequirePrincipalId(create.ActorPrincipalId);
        var now = _clock.GetUtcNow();
        var record = await _repository
            .CreateAuthorityAsync(
                new ApprovalAuthorityRecord(
                    OrganizationGovernanceRules.NewAuthorityId(),
                    organizationId,
                    code,
                    title,
                    description,
                    actionScope,
                    create.RequiresHuman,
                    create.IncludeAncestorUnitScopes,
                    GovernanceStatuses.Active,
                    now,
                    now,
                    1),
                cancellationToken)
            .ConfigureAwait(false);
        return new OrganizationGovernanceChangeResult<ApprovalAuthorityRecord>(
            record,
            new OrganizationGovernanceDomainEvent(
                GovernanceEventTypes.AuthorityCreated,
                organizationId,
                "approval_authority",
                record.AuthorityId,
                "create",
                now,
                actor));
    }

    public async Task<OrganizationGovernanceChangeResult<ApprovalAuthorityRecord>>
        ArchiveAuthorityAsync(
            GovernanceDefinitionArchive archive,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(archive);
        var organizationId = OrganizationRules.RequireOrganizationId(archive.OrganizationId);
        var id = OrganizationGovernanceRules.RequireDefinitionId(archive.EntityId, "authorityId");
        var expected = OrganizationGovernanceRules.RequireRowVersion(archive.ExpectedRowVersion);
        var actor = OrganizationGovernanceRules.RequirePrincipalId(archive.ActorPrincipalId);
        var now = _clock.GetUtcNow();
        var existing = await _repository
            .GetAuthorityAsync(organizationId, id, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Approval authority '{id}' was not found.",
                GovernanceErrorCodes.NotFound);
        if (existing.Status != GovernanceStatuses.Active)
        {
            throw new OrganizationConflictException(
                "The approval authority is already archived.",
                GovernanceErrorCodes.Archived);
        }

        var record = await _repository
            .ArchiveAuthorityAsync(organizationId, id, expected, now, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Approval authority '{id}' was not found.",
                GovernanceErrorCodes.NotFound);
        return new OrganizationGovernanceChangeResult<ApprovalAuthorityRecord>(
            record,
            new OrganizationGovernanceDomainEvent(
                GovernanceEventTypes.AuthorityArchived,
                organizationId,
                "approval_authority",
                record.AuthorityId,
                "archive",
                now,
                actor));
    }

    public Task<ApprovalAuthorityRecord?> GetAuthorityAsync(
        string organizationId,
        string authorityId,
        CancellationToken cancellationToken) =>
        _repository.GetAuthorityAsync(
            OrganizationRules.RequireOrganizationId(organizationId),
            OrganizationGovernanceRules.RequireDefinitionId(authorityId, "authorityId"),
            cancellationToken);

    public Task<IReadOnlyList<ApprovalAuthorityRecord>> ListAuthoritiesAsync(
        string organizationId,
        bool includeArchived,
        CancellationToken cancellationToken) =>
        _repository.ListAuthoritiesAsync(
            OrganizationRules.RequireOrganizationId(organizationId),
            includeArchived,
            cancellationToken);

    public async Task<OrganizationGovernanceChangeResult<IReadOnlyList<RoleAuthorityRecord>>>
        ReplaceRoleAuthoritiesAsync(
            OrganizationalRoleAuthoritiesReplace replace,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(replace);
        var organizationId = OrganizationRules.RequireOrganizationId(replace.OrganizationId);
        var roleId = OrganizationGovernanceRules.RequireDefinitionId(
            replace.OrgRoleId, "orgRoleId");
        var actor = OrganizationGovernanceRules.RequirePrincipalId(replace.ActorPrincipalId);
        var role = await _repository.GetRoleAsync(organizationId, roleId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Organizational role '{roleId}' was not found.",
                GovernanceErrorCodes.NotFound);
        if (role.Status != GovernanceStatuses.Active)
        {
            throw new OrganizationConflictException(
                "The organizational role is archived.",
                GovernanceErrorCodes.Archived);
        }

        var bindings = replace.Authorities ?? [];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var records = new List<RoleAuthorityRecord>(bindings.Count);
        var now = _clock.GetUtcNow();
        foreach (var binding in bindings)
        {
            var authorityId = OrganizationGovernanceRules.RequireDefinitionId(
                binding.AuthorityId, "authorityId");
            if (!seen.Add(authorityId))
            {
                throw new OrganizationValidationException(
                    "An authority can only be mapped once per role.",
                    GovernanceErrorCodes.ValidationFailed);
            }

            var authority = await _repository
                .GetAuthorityAsync(organizationId, authorityId, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new OrganizationNotFoundException(
                    $"Approval authority '{authorityId}' was not found.",
                    GovernanceErrorCodes.NotFound);
            if (authority.Status != GovernanceStatuses.Active)
            {
                throw new OrganizationValidationException(
                    "An archived approval authority cannot be mapped to a role.",
                    GovernanceErrorCodes.Archived);
            }

            var constraintJson = ValidateConstraintJson(binding.ConstraintJson);
            records.Add(new RoleAuthorityRecord(
                roleId,
                authorityId,
                organizationId,
                constraintJson,
                now));
        }

        var saved = await _repository
            .ReplaceRoleAuthoritiesAsync(organizationId, roleId, records, cancellationToken)
            .ConfigureAwait(false);
        return new OrganizationGovernanceChangeResult<IReadOnlyList<RoleAuthorityRecord>>(
            saved,
            new OrganizationGovernanceDomainEvent(
                GovernanceEventTypes.RoleAuthorityChanged,
                organizationId,
                "organizational_role",
                roleId,
                "replace_authorities",
                now,
                actor));
    }

    public Task<IReadOnlyList<RoleAuthorityRecord>> ListRoleAuthoritiesAsync(
        string organizationId,
        string orgRoleId,
        CancellationToken cancellationToken) =>
        _repository.ListRoleAuthoritiesAsync(
            OrganizationRules.RequireOrganizationId(organizationId),
            OrganizationGovernanceRules.RequireDefinitionId(orgRoleId, "orgRoleId"),
            cancellationToken);

    public async Task<OrganizationGovernanceChangeResult<IReadOnlyList<RoleResponsibilityRecord>>>
        ReplaceRoleResponsibilitiesAsync(
            OrganizationalRoleResponsibilitiesReplace replace,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(replace);
        var organizationId = OrganizationRules.RequireOrganizationId(replace.OrganizationId);
        var roleId = OrganizationGovernanceRules.RequireDefinitionId(
            replace.OrgRoleId, "orgRoleId");
        var actor = OrganizationGovernanceRules.RequirePrincipalId(replace.ActorPrincipalId);
        var role = await _repository.GetRoleAsync(organizationId, roleId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Organizational role '{roleId}' was not found.",
                GovernanceErrorCodes.NotFound);
        if (role.Status != GovernanceStatuses.Active)
        {
            throw new OrganizationConflictException(
                "The organizational role is archived.",
                GovernanceErrorCodes.Archived);
        }

        var ids = replace.ResponsibilityIds ?? [];
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var records = new List<RoleResponsibilityRecord>(ids.Count);
        var now = _clock.GetUtcNow();
        foreach (var raw in ids)
        {
            var responsibilityId = OrganizationGovernanceRules.RequireDefinitionId(
                raw, "responsibilityId");
            if (!seen.Add(responsibilityId))
            {
                throw new OrganizationValidationException(
                    "A responsibility can only be mapped once per role.",
                    GovernanceErrorCodes.ValidationFailed);
            }

            var responsibility = await _repository
                .GetResponsibilityAsync(organizationId, responsibilityId, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new OrganizationNotFoundException(
                    $"Responsibility '{responsibilityId}' was not found.",
                    GovernanceErrorCodes.NotFound);
            if (responsibility.Status != GovernanceStatuses.Active)
            {
                throw new OrganizationValidationException(
                    "An archived responsibility cannot be mapped to a role.",
                    GovernanceErrorCodes.Archived);
            }

            records.Add(new RoleResponsibilityRecord(
                roleId, responsibilityId, organizationId, now));
        }

        var saved = await _repository
            .ReplaceRoleResponsibilitiesAsync(
                organizationId, roleId, records, cancellationToken)
            .ConfigureAwait(false);
        return new OrganizationGovernanceChangeResult<IReadOnlyList<RoleResponsibilityRecord>>(
            saved,
            new OrganizationGovernanceDomainEvent(
                GovernanceEventTypes.RoleResponsibilityChanged,
                organizationId,
                "organizational_role",
                roleId,
                "replace_responsibilities",
                now,
                actor));
    }

    public Task<IReadOnlyList<RoleResponsibilityRecord>> ListRoleResponsibilitiesAsync(
        string organizationId,
        string orgRoleId,
        CancellationToken cancellationToken) =>
        _repository.ListRoleResponsibilitiesAsync(
            OrganizationRules.RequireOrganizationId(organizationId),
            OrganizationGovernanceRules.RequireDefinitionId(orgRoleId, "orgRoleId"),
            cancellationToken);

    public async Task<OrganizationGovernanceChangeResult<OrganizationalRoleAssignmentRecord>>
        CreateRoleAssignmentAsync(
            OrganizationalRoleAssignmentCreate create,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(create);
        var organizationId = OrganizationRules.RequireOrganizationId(create.OrganizationId);
        var roleId = OrganizationGovernanceRules.RequireDefinitionId(
            create.OrgRoleId, "orgRoleId");
        var holderKind = OrganizationGovernanceRules.RequireOneOf(
            create.HolderKind, "holderKind", GovernanceHolderKinds.IsValid);
        var humanMemberId = OrganizationGovernanceRules.NormalizeText(
            create.HumanMemberId, "humanMemberId", 128);
        var agentId = OrganizationGovernanceRules.NormalizeText(
            create.AgentId, "agentId", 128);
        if (holderKind == GovernanceHolderKinds.Human)
        {
            if (humanMemberId is null || agentId is not null)
            {
                throw new OrganizationValidationException(
                    "A human holder requires humanMemberId and no agentId.",
                    GovernanceErrorCodes.ValidationFailed);
            }

            humanMemberId = OrganizationGovernanceRules.RequireDefinitionId(
                humanMemberId, "humanMemberId");
        }
        else
        {
            if (agentId is null || humanMemberId is not null)
            {
                throw new OrganizationValidationException(
                    "An agent holder requires agentId and no humanMemberId.",
                    GovernanceErrorCodes.ValidationFailed);
            }

            agentId = OrganizationGovernanceRules.RequireDefinitionId(agentId, "agentId");
        }

        var scopeKind = OrganizationGovernanceRules.RequireOneOf(
            create.ScopeKind, "scopeKind", GovernanceScopeKinds.IsValid);
        var scopeUnitId = OrganizationGovernanceRules.NormalizeText(
            create.ScopeUnitId, "scopeUnitId", 128);
        if (scopeKind == GovernanceScopeKinds.Organization)
        {
            if (scopeUnitId is not null)
            {
                throw new OrganizationValidationException(
                    "An organization-scoped assignment must not name a unit.",
                    GovernanceErrorCodes.ValidationFailed);
            }
        }
        else
        {
            if (scopeUnitId is null)
            {
                throw new OrganizationValidationException(
                    "A unit-scoped assignment requires scopeUnitId.",
                    GovernanceErrorCodes.ValidationFailed);
            }

            scopeUnitId = OrganizationGovernanceRules.RequireDefinitionId(
                scopeUnitId, "scopeUnitId");
        }

        var effectiveFrom = OrganizationGovernanceRules.RequireDate(
            create.EffectiveFrom, "effectiveFrom");
        var effectiveTo = create.EffectiveTo is { } to
            ? OrganizationGovernanceRules.RequireDate(to, "effectiveTo")
            : (DateOnly?)null;
        OrganizationGovernanceRules.RequireDateOrder(
            effectiveFrom, effectiveTo,
            "effectiveTo must be later than effectiveFrom.");
        var actor = OrganizationGovernanceRules.RequirePrincipalId(create.ActorPrincipalId);
        var notes = OrganizationGovernanceRules.NormalizeText(
            create.Notes, "notes", 500);

        var role = await _repository.GetRoleAsync(organizationId, roleId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Organizational role '{roleId}' was not found.",
                GovernanceErrorCodes.NotFound);
        if (role.Status != GovernanceStatuses.Active)
        {
            throw new OrganizationConflictException(
                "An archived organizational role cannot be assigned.",
                GovernanceErrorCodes.Archived);
        }

        if (role.ScopeKind == GovernanceScopeKinds.Unit
            && scopeKind != GovernanceScopeKinds.Unit)
        {
            throw new OrganizationValidationException(
                "A unit-scoped organizational role can only be assigned to a unit.",
                GovernanceErrorCodes.ScopeNotAllowed);
        }

        if (scopeKind == GovernanceScopeKinds.Unit)
        {
            var unitStatus = await _repository
                .GetUnitStatusAsync(organizationId, scopeUnitId!, cancellationToken)
                .ConfigureAwait(false);
            if (unitStatus is null)
            {
                throw new OrganizationValidationException(
                    $"Unit '{scopeUnitId}' was not found in the organization.",
                    GovernanceErrorCodes.UnitNotFound);
            }

            if (unitStatus == OrganizationUnitStatuses.Archived)
            {
                throw new OrganizationConflictException(
                    "An archived unit cannot be the scope of an assignment.",
                    GovernanceErrorCodes.UnitArchived);
            }
        }

        await RequireHolderExistsAsync(
                organizationId, holderKind, humanMemberId, agentId, cancellationToken)
            .ConfigureAwait(false);
        if (await _repository
                .HasActiveRoleAssignmentAsync(
                    organizationId,
                    roleId,
                    holderKind,
                    humanMemberId,
                    agentId,
                    scopeKind,
                    scopeUnitId,
                    cancellationToken)
                .ConfigureAwait(false))
        {
            throw new OrganizationConflictException(
                "An identical active role assignment already exists.",
                GovernanceErrorCodes.RoleAssignmentDuplicate);
        }

        var now = _clock.GetUtcNow();
        var record = await _repository
            .CreateRoleAssignmentAsync(
                new OrganizationalRoleAssignmentRecord(
                    OrganizationGovernanceRules.NewRoleAssignmentId(),
                    organizationId,
                    roleId,
                    holderKind,
                    humanMemberId,
                    agentId,
                    scopeKind,
                    scopeUnitId,
                    effectiveFrom,
                    effectiveTo,
                    RoleAssignmentStatuses.Active,
                    actor,
                    notes,
                    now,
                    now,
                    1),
                cancellationToken)
            .ConfigureAwait(false);
        return new OrganizationGovernanceChangeResult<OrganizationalRoleAssignmentRecord>(
            record,
            new OrganizationGovernanceDomainEvent(
                GovernanceEventTypes.RoleAssignmentCreated,
                organizationId,
                "organizational_role_assignment",
                record.AssignmentId,
                "create",
                now,
                actor));
    }

    public async Task<OrganizationGovernanceChangeResult<OrganizationalRoleAssignmentRecord>>
        EndRoleAssignmentAsync(
            OrganizationalRoleAssignmentEnd end,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(end);
        var organizationId = OrganizationRules.RequireOrganizationId(end.OrganizationId);
        var assignmentId = OrganizationGovernanceRules.RequireDefinitionId(
            end.AssignmentId, "assignmentId");
        var effectiveTo = OrganizationGovernanceRules.RequireDate(
            end.EffectiveTo, "effectiveTo");
        var expected = OrganizationGovernanceRules.RequireRowVersion(end.ExpectedRowVersion);
        var actor = OrganizationGovernanceRules.RequirePrincipalId(end.ActorPrincipalId);
        var existing = await _repository
            .GetRoleAssignmentAsync(organizationId, assignmentId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Role assignment '{assignmentId}' was not found.",
                GovernanceErrorCodes.NotFound);
        if (existing.Status != RoleAssignmentStatuses.Active)
        {
            throw new OrganizationConflictException(
                "The role assignment is already ended.",
                GovernanceErrorCodes.Archived);
        }

        if (effectiveTo <= existing.EffectiveFrom)
        {
            throw new OrganizationValidationException(
                "effectiveTo must be later than the assignment effectiveFrom date.");
        }

        var now = _clock.GetUtcNow();
        var record = await _repository
            .EndRoleAssignmentAsync(
                organizationId, assignmentId, effectiveTo, expected, now, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Role assignment '{assignmentId}' was not found.",
                GovernanceErrorCodes.NotFound);
        return new OrganizationGovernanceChangeResult<OrganizationalRoleAssignmentRecord>(
            record,
            new OrganizationGovernanceDomainEvent(
                GovernanceEventTypes.RoleAssignmentEnded,
                organizationId,
                "organizational_role_assignment",
                record.AssignmentId,
                "end",
                now,
                actor,
                end.Reason));
    }

}
