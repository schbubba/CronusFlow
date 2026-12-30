using System.Text.Json;

namespace StoryForge.Organization;

public sealed class OrganizationGovernanceService : IOrganizationGovernanceService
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

    public Task<OrganizationalRoleAssignmentRecord?> GetRoleAssignmentAsync(
        string organizationId,
        string assignmentId,
        CancellationToken cancellationToken) =>
        _repository.GetRoleAssignmentAsync(
            OrganizationRules.RequireOrganizationId(organizationId),
            OrganizationGovernanceRules.RequireDefinitionId(assignmentId, "assignmentId"),
            cancellationToken);

    public Task<IReadOnlyList<OrganizationalRoleAssignmentRecord>> ListRoleAssignmentsAsync(
        string organizationId,
        string? orgRoleId,
        string? holderKind,
        string? holderId,
        bool includeEnded,
        CancellationToken cancellationToken) =>
        _repository.ListRoleAssignmentsAsync(
            OrganizationRules.RequireOrganizationId(organizationId),
            string.IsNullOrWhiteSpace(orgRoleId)
                ? null
                : OrganizationGovernanceRules.RequireDefinitionId(orgRoleId, "orgRoleId"),
            OrganizationGovernanceRules.NormalizeOptionalOneOf(
                holderKind, "holderKind", GovernanceHolderKinds.IsValid),
            string.IsNullOrWhiteSpace(holderId)
                ? null
                : OrganizationGovernanceRules.RequireDefinitionId(holderId, "holderId"),
            includeEnded,
            cancellationToken);

    public async Task<OrganizationGovernanceChangeResult<ResponsibilityAssignmentRecord>>
        CreateResponsibilityAssignmentAsync(
            ResponsibilityAssignmentCreate create,
            CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(create);
        var organizationId = OrganizationRules.RequireOrganizationId(create.OrganizationId);
        var responsibilityId = OrganizationGovernanceRules.RequireDefinitionId(
            create.ResponsibilityId, "responsibilityId");
        var targetKind = OrganizationGovernanceRules.RequireOneOf(
            create.TargetKind, "targetKind", ResponsibilityTargetKinds.IsValid);
        var orgRoleId = NormalizeOptionalId(create.OrgRoleId, "orgRoleId");
        var scopeUnitId = NormalizeOptionalId(create.ScopeUnitId, "scopeUnitId");
        var positionId = NormalizeOptionalId(create.PositionId, "positionId");
        var humanMemberId = NormalizeOptionalId(create.HumanMemberId, "humanMemberId");
        var agentId = NormalizeOptionalId(create.AgentId, "agentId");
        RequireSingleTarget(
            targetKind,
            orgRoleId,
            scopeUnitId,
            positionId,
            humanMemberId,
            agentId);
        var effectiveFrom = OrganizationGovernanceRules.RequireDate(
            create.EffectiveFrom, "effectiveFrom");
        var effectiveTo = create.EffectiveTo is { } to
            ? OrganizationGovernanceRules.RequireDate(to, "effectiveTo")
            : (DateOnly?)null;
        OrganizationGovernanceRules.RequireDateOrder(
            effectiveFrom, effectiveTo,
            "effectiveTo must be later than effectiveFrom.");
        var source = OrganizationGovernanceRules.RequireOneOf(
            create.Source, "source", ResponsibilitySources.IsValid);
        var actor = OrganizationGovernanceRules.RequirePrincipalId(create.ActorPrincipalId);

        var responsibility = await _repository
            .GetResponsibilityAsync(organizationId, responsibilityId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Responsibility '{responsibilityId}' was not found.",
                GovernanceErrorCodes.NotFound);
        if (responsibility.Status != GovernanceStatuses.Active)
        {
            throw new OrganizationConflictException(
                "An archived responsibility cannot be assigned.",
                GovernanceErrorCodes.Archived);
        }

        switch (targetKind)
        {
            case ResponsibilityTargetKinds.OrgRole:
            {
                var role = await _repository
                    .GetRoleAsync(organizationId, orgRoleId!, cancellationToken)
                    .ConfigureAwait(false)
                    ?? throw new OrganizationValidationException(
                        $"Organizational role '{orgRoleId}' was not found in the organization.",
                        GovernanceErrorCodes.NotFound);
                if (role.Status != GovernanceStatuses.Active)
                {
                    throw new OrganizationConflictException(
                        "An archived organizational role cannot receive responsibilities.",
                        GovernanceErrorCodes.Archived);
                }

                break;
            }
            case ResponsibilityTargetKinds.Unit:
                await RequireUnitExistsAsync(organizationId, scopeUnitId!, cancellationToken)
                    .ConfigureAwait(false);
                break;
            case ResponsibilityTargetKinds.Position:
            case ResponsibilityTargetKinds.HumanMember:
            case ResponsibilityTargetKinds.Agent:
                await RequireWorkforceTargetAsync(
                        organizationId,
                        targetKind,
                        positionId,
                        humanMemberId,
                        agentId,
                        cancellationToken)
                    .ConfigureAwait(false);
                break;
        }

        var now = _clock.GetUtcNow();
        var record = await _repository
            .CreateResponsibilityAssignmentAsync(
                new ResponsibilityAssignmentRecord(
                    OrganizationGovernanceRules.NewResponsibilityAssignmentId(),
                    organizationId,
                    responsibilityId,
                    targetKind,
                    orgRoleId,
                    scopeUnitId,
                    positionId,
                    humanMemberId,
                    agentId,
                    effectiveFrom,
                    effectiveTo,
                    ResponsibilityAssignmentStatuses.Active,
                    source,
                    now,
                    now,
                    1),
                cancellationToken)
            .ConfigureAwait(false);
        return new OrganizationGovernanceChangeResult<ResponsibilityAssignmentRecord>(
            record,
            new OrganizationGovernanceDomainEvent(
                GovernanceEventTypes.ResponsibilityAssignmentCreated,
                organizationId,
                "responsibility_assignment",
                record.AssignmentId,
                "create",
                now,
                actor));
    }

    public async Task<OrganizationGovernanceChangeResult<ResponsibilityAssignmentRecord>>
        EndResponsibilityAssignmentAsync(
            ResponsibilityAssignmentEnd end,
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
            .GetResponsibilityAssignmentAsync(organizationId, assignmentId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Responsibility assignment '{assignmentId}' was not found.",
                GovernanceErrorCodes.NotFound);
        if (existing.Status != ResponsibilityAssignmentStatuses.Active)
        {
            throw new OrganizationConflictException(
                "The responsibility assignment is already ended.",
                GovernanceErrorCodes.Archived);
        }

        if (effectiveTo <= existing.EffectiveFrom)
        {
            throw new OrganizationValidationException(
                "effectiveTo must be later than the assignment effectiveFrom date.");
        }

        var now = _clock.GetUtcNow();
        var record = await _repository
            .EndResponsibilityAssignmentAsync(
                organizationId, assignmentId, effectiveTo, expected, now, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Responsibility assignment '{assignmentId}' was not found.",
                GovernanceErrorCodes.NotFound);
        return new OrganizationGovernanceChangeResult<ResponsibilityAssignmentRecord>(
            record,
            new OrganizationGovernanceDomainEvent(
                GovernanceEventTypes.ResponsibilityAssignmentEnded,
                organizationId,
                "responsibility_assignment",
                record.AssignmentId,
                "end",
                now,
                actor));
    }

    public Task<ResponsibilityAssignmentRecord?> GetResponsibilityAssignmentAsync(
        string organizationId,
        string assignmentId,
        CancellationToken cancellationToken) =>
        _repository.GetResponsibilityAssignmentAsync(
            OrganizationRules.RequireOrganizationId(organizationId),
            OrganizationGovernanceRules.RequireDefinitionId(assignmentId, "assignmentId"),
            cancellationToken);

    public Task<IReadOnlyList<ResponsibilityAssignmentRecord>>
        ListResponsibilityAssignmentsAsync(
            string organizationId,
            string? targetKind,
            string? targetId,
            bool includeEnded,
            CancellationToken cancellationToken) =>
        _repository.ListResponsibilityAssignmentsAsync(
            OrganizationRules.RequireOrganizationId(organizationId),
            OrganizationGovernanceRules.NormalizeOptionalOneOf(
                targetKind, "targetKind", ResponsibilityTargetKinds.IsValid),
            string.IsNullOrWhiteSpace(targetId)
                ? null
                : OrganizationGovernanceRules.RequireDefinitionId(targetId, "targetId"),
            includeEnded,
            cancellationToken);

    public async Task<GovernanceAuthorityDecision> CheckAuthorityAsync(
        AuthorityCheckRequest request,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var now = _clock.GetUtcNow();
        var checkedAt = now;
        string organizationId;
        string actorKind;
        string actorId;
        string authorityCode;
        string targetKind;
        string? targetUnitId;
        try
        {
            organizationId = OrganizationRules.RequireOrganizationId(request.OrganizationId);
            actorKind = OrganizationGovernanceRules.RequireOneOf(
                request.ActorKind, "actorKind", GovernanceHolderKinds.IsValid);
            actorId = OrganizationGovernanceRules.RequireDefinitionId(
                request.ActorId, "actorId");
            authorityCode = OrganizationGovernanceRules.RequireAuthorityCode(
                request.AuthorityCode);
            targetKind = OrganizationGovernanceRules.RequireOneOf(
                request.TargetKind, "targetKind", GovernanceScopeKinds.IsValid);
            targetUnitId = OrganizationGovernanceRules.NormalizeText(
                request.TargetUnitId, "targetUnitId", 128);
            if (targetKind == GovernanceScopeKinds.Unit)
            {
                if (targetUnitId is null)
                {
                    throw new OrganizationValidationException("targetUnitId is required.");
                }

                targetUnitId = OrganizationGovernanceRules.RequireDefinitionId(
                    targetUnitId, "targetUnitId");
            }
            else if (targetUnitId is not null)
            {
                throw new OrganizationValidationException(
                    "targetUnitId must be omitted for an organization target.");
            }

            _ = OrganizationGovernanceRules.RequirePrincipalId(request.ActorPrincipalId);
        }
        catch (OrganizationException)
        {
            return Decision(
                false,
                GovernanceDecisionReasonCodes.InvalidRequest,
                request.OrganizationId,
                request.AuthorityCode,
                null,
                request.ActorKind,
                request.ActorId,
                request.TargetKind,
                request.TargetUnitId,
                null,
                null,
                null,
                request.ConstraintsJson,
                checkedAt,
                ["The authority check request is invalid."]);
        }

        var effectiveDate = request.AsOfDate ?? DateOnly.FromDateTime(now.UtcDateTime);
        var trace = new List<string>();
        var authority = await _repository
            .GetAuthorityByCodeAsync(organizationId, authorityCode, cancellationToken)
            .ConfigureAwait(false);
        if (authority is null)
        {
            trace.Add("The approval authority was not found.");
            return Decision(
                false, GovernanceDecisionReasonCodes.AuthorityNotFound,
                organizationId, authorityCode, null, actorKind, actorId,
                targetKind, targetUnitId, null, null, null,
                request.ConstraintsJson, checkedAt, trace);
        }

        if (authority.Status != GovernanceStatuses.Active)
        {
            trace.Add("The approval authority is archived.");
            return Decision(
                false, GovernanceDecisionReasonCodes.AuthorityInactive,
                organizationId, authorityCode, authority.AuthorityId, actorKind, actorId,
                targetKind, targetUnitId, null, null, null,
                request.ConstraintsJson, checkedAt, trace);
        }

        IReadOnlyList<string>? ancestorUnitIds = null;
        if (targetKind == GovernanceScopeKinds.Unit)
        {
            ancestorUnitIds = await _repository
                .GetUnitAncestorIdsAsync(organizationId, targetUnitId!, cancellationToken)
                .ConfigureAwait(false);
            if (ancestorUnitIds is null)
            {
                trace.Add("The target unit was not found in the organization.");
                return Decision(
                    false, GovernanceDecisionReasonCodes.UnitNotFound,
                    organizationId, authorityCode, authority.AuthorityId, actorKind, actorId,
                    targetKind, targetUnitId, null, null, null,
                    request.ConstraintsJson, checkedAt, trace);
            }
        }

        var assignments = await _repository
            .ListEffectiveRoleAssignmentsAsync(
                organizationId, actorKind, actorId, effectiveDate, cancellationToken)
            .ConfigureAwait(false);
        if (assignments.Count == 0)
        {
            trace.Add("No effective organizational role assignment exists for the actor.");
            return Decision(
                false, GovernanceDecisionReasonCodes.ActorNotAssigned,
                organizationId, authorityCode, authority.AuthorityId, actorKind, actorId,
                targetKind, targetUnitId, null, null, null,
                request.ConstraintsJson, checkedAt, trace);
        }

        var sawMatchingRole = false;
        var requiresHumanDenied = false;
        foreach (var assignment in assignments
                     .OrderBy(item => item.AssignmentId, StringComparer.Ordinal))
        {
            var role = await _repository
                .GetRoleAsync(organizationId, assignment.OrgRoleId, cancellationToken)
                .ConfigureAwait(false);
            if (role is null || role.Status != GovernanceStatuses.Active)
            {
                trace.Add($"Assignment {assignment.AssignmentId} references an unavailable role.");
                continue;
            }

            var mappings = await _repository
                .ListRoleAuthoritiesAsync(organizationId, assignment.OrgRoleId, cancellationToken)
                .ConfigureAwait(false);
            var mapped = mappings.FirstOrDefault(item => item.AuthorityId == authority.AuthorityId);
            if (mapped is null)
            {
                continue;
            }

            sawMatchingRole = true;
            if (actorKind == GovernanceHolderKinds.Agent && authority.RequiresHuman)
            {
                requiresHumanDenied = true;
                trace.Add(
                    $"Assignment {assignment.AssignmentId} is denied because the authority requires a human.");
                continue;
            }

            var scopeCovers = targetKind == GovernanceScopeKinds.Organization
                ? assignment.ScopeKind == GovernanceScopeKinds.Organization
                : assignment.ScopeKind == GovernanceScopeKinds.Unit
                    && assignment.ScopeUnitId is not null
                    && (string.Equals(
                            assignment.ScopeUnitId,
                            targetUnitId,
                            StringComparison.Ordinal)
                        || (authority.IncludeAncestorUnitScopes
                            && ancestorUnitIds is not null
                            && ancestorUnitIds.Contains(
                                assignment.ScopeUnitId, StringComparer.Ordinal)));
            if (!scopeCovers)
            {
                trace.Add(
                    $"Assignment {assignment.AssignmentId} does not cover the target scope.");
                continue;
            }

            trace.Add($"Assignment {assignment.AssignmentId} grants the authority.");
            if (mapped.ConstraintJson is not null || request.ConstraintsJson is not null)
            {
                trace.Add(
                    "Constraints are metadata only; they are returned and do not change the decision.");
            }

            return new GovernanceAuthorityDecision(
                true,
                GovernanceDecisionReasonCodes.Allowed,
                organizationId,
                authorityCode,
                authority.AuthorityId,
                actorKind,
                actorId,
                targetKind,
                targetUnitId,
                assignment.AssignmentId,
                assignment.OrgRoleId,
                mapped.ConstraintJson,
                request.ConstraintsJson,
                checkedAt,
                trace);
        }

        var reason = requiresHumanDenied
            ? GovernanceDecisionReasonCodes.RequiresHuman
            : sawMatchingRole
                ? GovernanceDecisionReasonCodes.ScopeNotCovered
                : GovernanceDecisionReasonCodes.ActorNotAssigned;
        if (!sawMatchingRole)
        {
            trace.Add("No effective role assignment maps to the approval authority.");
        }

        return Decision(
            false, reason,
            organizationId, authorityCode, authority.AuthorityId, actorKind, actorId,
            targetKind, targetUnitId, null, null, null,
            request.ConstraintsJson, checkedAt, trace);
    }

    private async Task RequireHolderExistsAsync(
        string organizationId,
        string holderKind,
        string? humanMemberId,
        string? agentId,
        CancellationToken cancellationToken)
    {
        if (_workforceDirectory is null)
        {
            throw new OrganizationValidationException(
                "The workforce directory is not available to validate the holder.");
        }

        var exists = holderKind == GovernanceHolderKinds.Human
            ? await _workforceDirectory
                .MemberExistsAsync(organizationId, humanMemberId!, cancellationToken)
                .ConfigureAwait(false)
            : await _workforceDirectory
                .AgentExistsAsync(organizationId, agentId!, cancellationToken)
                .ConfigureAwait(false);
        if (!exists)
        {
            var field = holderKind == GovernanceHolderKinds.Human
                ? "humanMemberId"
                : "agentId";
            throw new OrganizationValidationException(
                $"{field} was not found in the organization.",
                GovernanceErrorCodes.HolderNotFound);
        }
    }

    private async Task RequireWorkforceTargetAsync(
        string organizationId,
        string targetKind,
        string? positionId,
        string? humanMemberId,
        string? agentId,
        CancellationToken cancellationToken)
    {
        if (_workforceDirectory is null)
        {
            throw new OrganizationValidationException(
                "The workforce directory is not available to validate the target.");
        }

        var exists = targetKind switch
        {
            ResponsibilityTargetKinds.Position => await _workforceDirectory
                .PositionExistsAsync(organizationId, positionId!, cancellationToken)
                .ConfigureAwait(false),
            ResponsibilityTargetKinds.HumanMember => await _workforceDirectory
                .MemberExistsAsync(organizationId, humanMemberId!, cancellationToken)
                .ConfigureAwait(false),
            ResponsibilityTargetKinds.Agent => await _workforceDirectory
                .AgentExistsAsync(organizationId, agentId!, cancellationToken)
                .ConfigureAwait(false),
            _ => false,
        };
        if (!exists)
        {
            throw new OrganizationValidationException(
                "The responsibility assignment target was not found in the organization.",
                GovernanceErrorCodes.HolderNotFound);
        }
    }

    private async Task RequireUnitExistsAsync(
        string organizationId,
        string unitId,
        CancellationToken cancellationToken)
    {
        var status = await _repository
            .GetUnitStatusAsync(organizationId, unitId, cancellationToken)
            .ConfigureAwait(false);
        if (status is null)
        {
            throw new OrganizationValidationException(
                $"Unit '{unitId}' was not found in the organization.",
                GovernanceErrorCodes.UnitNotFound);
        }

        if (status == OrganizationUnitStatuses.Archived)
        {
            throw new OrganizationConflictException(
                "An archived unit cannot receive responsibility assignments.",
                GovernanceErrorCodes.UnitArchived);
        }
    }

    private static string? NormalizeOptionalId(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return OrganizationGovernanceRules.RequireDefinitionId(value.Trim(), field);
    }

    private static void RequireSingleTarget(
        string targetKind,
        string? orgRoleId,
        string? scopeUnitId,
        string? positionId,
        string? humanMemberId,
        string? agentId)
    {
        var values = new[] { orgRoleId, scopeUnitId, positionId, humanMemberId, agentId };
        var expectedIndex = targetKind switch
        {
            ResponsibilityTargetKinds.OrgRole => 0,
            ResponsibilityTargetKinds.Unit => 1,
            ResponsibilityTargetKinds.Position => 2,
            ResponsibilityTargetKinds.HumanMember => 3,
            ResponsibilityTargetKinds.Agent => 4,
            _ => -1,
        };
        if (expectedIndex < 0)
        {
            throw new OrganizationValidationException(
                "targetKind is not supported.",
                GovernanceErrorCodes.ValidationFailed);
        }

        for (var index = 0; index < values.Length; index++)
        {
            var present = values[index] is not null;
            if ((index == expectedIndex) != present)
            {
                throw new OrganizationValidationException(
                    "Exactly the target id matching targetKind must be supplied.",
                    GovernanceErrorCodes.ValidationFailed);
            }
        }
    }

    private static string? ValidateConstraintJson(string? value)
    {
        var normalized = OrganizationGovernanceRules.NormalizeText(
            value, "constraintJson", 1000);
        if (normalized is null)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(normalized);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new OrganizationValidationException(
                    "constraintJson must be a JSON object.",
                    GovernanceErrorCodes.ValidationFailed);
            }
        }
        catch (JsonException)
        {
            throw new OrganizationValidationException(
                "constraintJson must be valid JSON.",
                GovernanceErrorCodes.ValidationFailed);
        }

        return normalized;
    }

    private static GovernanceAuthorityDecision Decision(
        bool allowed,
        string reasonCode,
        string organizationId,
        string authorityCode,
        string? authorityId,
        string actorKind,
        string actorId,
        string targetKind,
        string? targetUnitId,
        string? matchedAssignmentId,
        string? matchedOrgRoleId,
        string? constraintJson,
        string? constraintsJson,
        DateTimeOffset checkedAt,
        IReadOnlyList<string> trace) =>
        new(
            allowed,
            reasonCode,
            organizationId,
            authorityCode,
            authorityId,
            actorKind,
            actorId,
            targetKind,
            targetUnitId,
            matchedAssignmentId,
            matchedOrgRoleId,
            constraintJson,
            constraintsJson,
            checkedAt,
            trace);
}
