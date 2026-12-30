using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace StoryForge.Organization;

public sealed class OrganizationTemplateAdoptionService
    : IOrganizationTemplateAdoptionService
{
    private static readonly JsonSerializerOptions EnvelopeOptions = new(
        OrganizationTemplateRules.JsonOptions)
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly IOrganizationTemplateRepository _templates;
    private readonly IOrganizationUnitService _units;
    private readonly IOrganizationGovernanceService _governance;
    private readonly IOrganizationTemplateWorkforceTarget? _workforce;
    private readonly IOrganizationTemplateReferenceDirectory? _references;
    private readonly TimeProvider _clock;

    public OrganizationTemplateAdoptionService(
        IOrganizationTemplateRepository templates,
        IOrganizationUnitService units,
        IOrganizationGovernanceService governance,
        IOrganizationTemplateWorkforceTarget? workforce = null,
        IOrganizationTemplateReferenceDirectory? references = null,
        TimeProvider? clock = null)
    {
        _templates = templates ?? throw new ArgumentNullException(nameof(templates));
        _units = units ?? throw new ArgumentNullException(nameof(units));
        _governance = governance ?? throw new ArgumentNullException(nameof(governance));
        _workforce = workforce;
        _references = references;
        _clock = clock ?? TimeProvider.System;
    }

    public async Task<OrganizationTemplateAdoptionRecord> AdoptAsync(
        TemplateAdoptionCreate create,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(create);
        var organizationId = OrganizationRules.RequireOrganizationId(create.OrganizationId);
        var versionId = OrganizationTemplateRules.RequireId(
            create.TemplateVersionId,
            "templateVersionId");
        var actor = OrganizationTemplateRules.RequirePrincipalId(create.ActorPrincipalId);
        var version = await _templates
            .GetVersionAsync(versionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template version '{versionId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        if (version.Status == OrganizationTemplateVersionStatuses.Draft)
        {
            throw new OrganizationConflictException(
                "Only a published template version can be adopted.",
                OrganizationTemplateErrorCodes.VersionNotPublished);
        }

        var now = _clock.GetUtcNow();
        return await _templates
            .CreateAdoptionAsync(
                new OrganizationTemplateAdoptionRecord(
                    OrganizationTemplateRules.NewAdoptionId(),
                    organizationId,
                    version.TemplateVersionId,
                    version.TemplateId,
                    now,
                    actor,
                    OrganizationTemplateAdoptionStatuses.Active,
                    1),
                cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<IReadOnlyList<OrganizationTemplateAdoptionRecord>> ListAdoptionsAsync(
        string organizationId,
        CancellationToken cancellationToken) =>
        _templates.ListAdoptionsAsync(
            OrganizationRules.RequireOrganizationId(organizationId),
            cancellationToken);

    public async Task<OrganizationTemplateAdoptionRecord> WithdrawAdoptionAsync(
        TemplateAdoptionWithdraw withdraw,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(withdraw);
        var organizationId = OrganizationRules.RequireOrganizationId(withdraw.OrganizationId);
        var adoptionId = OrganizationTemplateRules.RequireId(
            withdraw.AdoptionId,
            "adoptionId");
        _ = OrganizationTemplateRules.RequirePrincipalId(withdraw.ActorPrincipalId);
        var expected = OrganizationTemplateRules.RequireRowVersion(withdraw.ExpectedRowVersion);
        var now = _clock.GetUtcNow();
        return await _templates
            .WithdrawAdoptionAsync(
                organizationId,
                adoptionId,
                expected,
                now,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template adoption '{adoptionId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
    }

    public async Task<TemplateUpdateProposalRecord> CreateProposalAsync(
        TemplateUpdateProposalCreate create,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(create);
        var organizationId = OrganizationRules.RequireOrganizationId(create.OrganizationId);
        var adoptionId = OrganizationTemplateRules.RequireId(
            create.AdoptionId,
            "adoptionId");
        var toVersionId = OrganizationTemplateRules.RequireId(
            create.ToVersionId,
            "toVersionId");
        var actor = OrganizationTemplateRules.RequirePrincipalId(create.ActorPrincipalId);
        var adoption = await _templates
            .GetAdoptionAsync(organizationId, adoptionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template adoption '{adoptionId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        if (adoption.Status != OrganizationTemplateAdoptionStatuses.Active)
        {
            throw new OrganizationConflictException(
                "Only an active template adoption can create an update proposal.",
                OrganizationTemplateErrorCodes.ProposalInvalid);
        }

        var toVersion = await _templates
            .GetVersionAsync(toVersionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template version '{toVersionId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        if (toVersion.Status == OrganizationTemplateVersionStatuses.Draft)
        {
            throw new OrganizationConflictException(
                "An update proposal targets a published template version.",
                OrganizationTemplateErrorCodes.VersionNotPublished);
        }

        if (toVersion.TemplateId != adoption.TemplateId)
        {
            throw new OrganizationTemplateValidationException(
                [new("toVersionId", "The target version belongs to a different template.")]);
        }

        if (toVersion.VersionNo <= 0
            || toVersion.TemplateVersionId == adoption.TemplateVersionId)
        {
            throw new OrganizationTemplateValidationException(
                [new("toVersionId", "The target version must be newer than the adopted version.")]);
        }

        var now = _clock.GetUtcNow();
        return await _templates
            .CreateProposalAsync(
                new TemplateUpdateProposalRecord(
                    OrganizationTemplateRules.NewProposalId(),
                    organizationId,
                    adoptionId,
                    adoption.TemplateVersionId,
                    toVersion.TemplateVersionId,
                    OrganizationTemplateProposalStatuses.Draft,
                    null,
                    actor,
                    null,
                    now,
                    null,
                    1),
                cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<IReadOnlyList<TemplateUpdateProposalRecord>> ListProposalsAsync(
        string organizationId,
        CancellationToken cancellationToken) =>
        _templates.ListProposalsAsync(
            OrganizationRules.RequireOrganizationId(organizationId),
            cancellationToken);

    public Task<TemplateUpdateProposalRecord?> GetProposalAsync(
        string organizationId,
        string proposalId,
        CancellationToken cancellationToken) =>
        _templates.GetProposalAsync(
            OrganizationRules.RequireOrganizationId(organizationId),
            OrganizationTemplateRules.RequireId(proposalId, "proposalId"),
            cancellationToken);

    public async Task<TemplateUpdateProposalPreview> PreviewProposalAsync(
        string organizationId,
        string proposalId,
        CancellationToken cancellationToken)
    {
        var org = OrganizationRules.RequireOrganizationId(organizationId);
        var id = OrganizationTemplateRules.RequireId(proposalId, "proposalId");
        var proposal = await _templates
            .GetProposalAsync(org, id, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template update proposal '{id}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        if (proposal.Status is not (OrganizationTemplateProposalStatuses.Draft
            or OrganizationTemplateProposalStatuses.Previewed
            or OrganizationTemplateProposalStatuses.Stale))
        {
            throw new OrganizationConflictException(
                "Only a draft or stale proposal can be previewed.",
                OrganizationTemplateErrorCodes.ProposalInvalid);
        }

        var fromContent = await _templates
            .GetContentAsync(proposal.FromVersionId, cancellationToken)
            .ConfigureAwait(false);
        var toContent = await _templates
            .GetContentAsync(proposal.ToVersionId, cancellationToken)
            .ConfigureAwait(false);
        var validationErrors = OrganizationTemplateRules.ValidateContent(
            OrganizationTemplateRules.Normalize(toContent));
        if (validationErrors.Count > 0)
        {
            throw new OrganizationTemplateValidationException(validationErrors);
        }

        var diff = BuildDiff(fromContent, toContent);
        var fingerprint = await ComputeFingerprintAsync(
                org,
                proposal.FromVersionId,
                cancellationToken)
            .ConfigureAwait(false);
        var envelope = JsonSerializer.Serialize(
            new ProposalEnvelope(diff, fingerprint),
            OrganizationTemplateRules.JsonOptions);
        if (envelope.Length > OrganizationTemplateLimits.MaxDiffSummaryLength)
        {
            throw new OrganizationTemplateValidationException(
                [new("diff", "The proposal diff is too large to bound safely.")]);
        }

        var updated = await _templates
            .UpdateProposalAsync(
                org,
                id,
                OrganizationTemplateProposalStatuses.Previewed,
                envelope,
                null,
                null,
                proposal.RowVersion,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template update proposal '{id}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        return new TemplateUpdateProposalPreview(updated, diff);
    }

    public async Task<TemplateUpdateProposalRecord> ApproveProposalAsync(
        TemplateUpdateProposalDecision decision,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(decision);
        var org = OrganizationRules.RequireOrganizationId(decision.OrganizationId);
        var id = OrganizationTemplateRules.RequireId(decision.ProposalId, "proposalId");
        var actor = OrganizationTemplateRules.RequirePrincipalId(decision.ActorPrincipalId);
        var expected = OrganizationTemplateRules.RequireRowVersion(decision.ExpectedRowVersion);
        var proposal = await _templates
            .GetProposalAsync(org, id, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template update proposal '{id}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        if (proposal.Status != OrganizationTemplateProposalStatuses.Previewed)
        {
            throw new OrganizationConflictException(
                "Only a previewed proposal can be approved.",
                OrganizationTemplateErrorCodes.ProposalInvalid);
        }

        var now = _clock.GetUtcNow();
        return await _templates
            .UpdateProposalAsync(
                org,
                id,
                OrganizationTemplateProposalStatuses.Approved,
                null,
                actor,
                now,
                expected,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template update proposal '{id}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
    }

    public async Task<TemplateUpdateProposalApplyResult> ApplyProposalAsync(
        TemplateUpdateProposalDecision decision,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(decision);
        var org = OrganizationRules.RequireOrganizationId(decision.OrganizationId);
        var id = OrganizationTemplateRules.RequireId(decision.ProposalId, "proposalId");
        var actor = OrganizationTemplateRules.RequirePrincipalId(decision.ActorPrincipalId);
        var expected = OrganizationTemplateRules.RequireRowVersion(decision.ExpectedRowVersion);
        var proposal = await _templates
            .GetProposalAsync(org, id, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template update proposal '{id}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        if (proposal.Status != OrganizationTemplateProposalStatuses.Approved)
        {
            throw new OrganizationConflictException(
                "Only an approved proposal can be applied.",
                OrganizationTemplateErrorCodes.ProposalInvalid);
        }

        if (proposal.DiffSummaryJson is null)
        {
            throw new OrganizationConflictException(
                "The proposal has no preview and must be previewed again.",
                OrganizationTemplateErrorCodes.ProposalStale);
        }

        var envelope = JsonSerializer.Deserialize<ProposalEnvelope>(
                proposal.DiffSummaryJson,
                EnvelopeOptions)
            ?? throw new OrganizationConflictException(
                "The proposal preview data is invalid.",
                OrganizationTemplateErrorCodes.ProposalInvalid);
        var currentFingerprint = await ComputeFingerprintAsync(
                org,
                proposal.FromVersionId,
                cancellationToken)
            .ConfigureAwait(false);
        var now = _clock.GetUtcNow();
        if (!string.Equals(
                currentFingerprint,
                envelope.Fingerprint,
                StringComparison.Ordinal))
        {
            await _templates
                .UpdateProposalAsync(
                    org,
                    id,
                    OrganizationTemplateProposalStatuses.Stale,
                    null,
                    null,
                    now,
                    expected,
                    cancellationToken)
                .ConfigureAwait(false);
            throw new OrganizationConflictException(
                "Organization data changed since the proposal preview; preview again before applying.",
                OrganizationTemplateErrorCodes.ProposalStale);
        }

        var fromContent = OrganizationTemplateRules.Normalize(
            await _templates
                .GetContentAsync(proposal.FromVersionId, cancellationToken)
                .ConfigureAwait(false));
        var toVersion = await _templates
            .GetVersionAsync(proposal.ToVersionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template version '{proposal.ToVersionId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        var toContent = OrganizationTemplateRules.Normalize(
            await _templates
                .GetContentAsync(proposal.ToVersionId, cancellationToken)
                .ConfigureAwait(false));
        var toTemplate = await _templates
            .GetTemplateAsync(toVersion.TemplateId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template '{toVersion.TemplateId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        var errors = OrganizationTemplateRules.ValidateContent(toContent).ToList();
        errors.AddRange(
            await OrganizationTemplateRules
                .ValidateReferencesAsync(
                    toContent,
                    new OrganizationTemplateReferenceContext(
                        toTemplate.OwnerOrganizationId,
                        org),
                    _references,
                    cancellationToken)
                .ConfigureAwait(false));
        if (errors.Count > 0)
        {
            throw new OrganizationTemplateValidationException(errors);
        }

        var created = await ApplyDiffAsync(
                org,
                actor,
                toVersion,
                fromContent,
                toContent,
                cancellationToken)
            .ConfigureAwait(false);
        var adoption = await _templates
            .GetAdoptionAsync(org, proposal.AdoptionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template adoption '{proposal.AdoptionId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        if (adoption.Status == OrganizationTemplateAdoptionStatuses.Active)
        {
            await _templates
                .SupersedeAdoptionAsync(
                    org,
                    adoption.AdoptionId,
                    now,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        var newAdoption = await _templates
            .CreateAdoptionAsync(
                new OrganizationTemplateAdoptionRecord(
                    OrganizationTemplateRules.NewAdoptionId(),
                    org,
                    toVersion.TemplateVersionId,
                    toVersion.TemplateId,
                    now,
                    actor,
                    OrganizationTemplateAdoptionStatuses.Active,
                    1),
                cancellationToken)
            .ConfigureAwait(false);
        var summary = JsonSerializer.Serialize(
            new
            {
                created,
                diff = envelope.Diff,
                contentType = "update_proposal",
            },
            OrganizationTemplateRules.JsonOptions);
        var instantiation = await _templates
            .CreateInstantiationAsync(
                new TemplateInstantiationRecord(
                    OrganizationTemplateRules.NewInstantiationId(),
                    org,
                    newAdoption.AdoptionId,
                    toVersion.TemplateVersionId,
                    OrganizationTemplateInstantiationModes.UpdateProposal,
                    now,
                    _clock.GetUtcNow(),
                    OrganizationTemplateInstantiationStatuses.Applied,
                    summary,
                    actor),
                cancellationToken)
            .ConfigureAwait(false);
        var updatedProposal = await _templates
            .UpdateProposalAsync(
                org,
                id,
                OrganizationTemplateProposalStatuses.Applied,
                null,
                null,
                now,
                expected,
                cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template update proposal '{id}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        return new TemplateUpdateProposalApplyResult(
            updatedProposal,
            new TemplateInstantiationResult(instantiation, created, []),
            envelope.Diff);
    }

    private async Task<List<TemplateCreatedRecord>> ApplyDiffAsync(
        string organizationId,
        string actor,
        OrganizationTemplateVersionRecord toVersion,
        OrganizationTemplateContent fromContent,
        OrganizationTemplateContent toContent,
        CancellationToken cancellationToken)
    {
        var created = new List<TemplateCreatedRecord>();
        var now = _clock.GetUtcNow();
        var today = DateOnly.FromDateTime(now.UtcDateTime);
        async Task<DateOnly> NextEffectiveDateAsync(
            OrganizationUnitRecord unit,
            CancellationToken token)
        {
            var history = await _units
                .GetHistoryAsync(organizationId, unit.UnitId, token)
                .ConfigureAwait(false);
            var open = history.FirstOrDefault(item => item.ValidTo is null);
            var basis = open?.ValidFrom ?? unit.EffectiveFrom;
            return basis >= today ? basis.AddDays(1) : today;
        }
        var existingUnits = await _units
            .ListAsync(organizationId, true, cancellationToken)
            .ConfigureAwait(false);
        var unitIdByKey = existingUnits
            .Where(item => item.SourceTemplateVersionId == toVersion.TemplateVersionId
                || item.SourceTemplateElementKey is not null)
            .Where(item => item.SourceTemplateElementKey is not null)
            .GroupBy(item => item.SourceTemplateElementKey!, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.OrderByDescending(item => item.UpdatedAt).First(),
                StringComparer.Ordinal);
        var existingLinkedFromVersion = existingUnits
            .Where(item => item.SourceTemplateVersionId != null
                && item.SourceTemplateElementKey is not null)
            .GroupBy(item => item.SourceTemplateElementKey!, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.OrderByDescending(item => item.UpdatedAt).First(),
                StringComparer.Ordinal);
        var fromUnitKeys = fromContent.Units
            .Select(item => item.ElementKey)
            .ToHashSet(StringComparer.Ordinal);
        var unitIds = existingLinkedFromVersion.ToDictionary(
            item => item.Key,
            item => item.Value.UnitId,
            StringComparer.Ordinal);
        foreach (var unit in OrderUnits(toContent.Units))
        {
            if (!fromUnitKeys.Contains(unit.ElementKey))
            {
                var parentId = unit.ParentElementKey is null
                    ? null
                    : unitIds[unit.ParentElementKey];
                var createdUnit = await _units
                    .CreateAsync(
                        new OrganizationUnitCreate(
                            organizationId,
                            parentId,
                            unit.UnitType,
                            unit.Name,
                            unit.ElementKey,
                            null,
                            today,
                            actor,
                            "Template update proposal",
                            toVersion.TemplateVersionId,
                            unit.ElementKey),
                        cancellationToken)
                    .ConfigureAwait(false);
                unitIds[unit.ElementKey] = createdUnit.Unit.UnitId;
                created.Add(new TemplateCreatedRecord(
                    "unit",
                    unit.ElementKey,
                    createdUnit.Unit.UnitId));
                continue;
            }

            if (!existingLinkedFromVersion.TryGetValue(unit.ElementKey, out var existing))
            {
                if (unitIdByKey.TryGetValue(unit.ElementKey, out var already))
                {
                    existing = already;
                }
                else
                {
                    continue;
                }
            }

            var fromUnit = fromContent.Units.First(item =>
                item.ElementKey == unit.ElementKey);
            var current = existing;
            if (!string.Equals(current.Name, unit.Name, StringComparison.Ordinal)
                || !string.Equals(current.UnitType, unit.UnitType, StringComparison.Ordinal))
            {
                var updated = await _units
                    .UpdateAsync(
                        new OrganizationUnitUpdate(
                            organizationId,
                            current.UnitId,
                            unit.UnitType,
                            unit.Name,
                            current.Code,
                            current.Description,
                            await NextEffectiveDateAsync(current, cancellationToken)
                                .ConfigureAwait(false),
                            actor,
                            current.RowVersion,
                            "Template update proposal"),
                        cancellationToken)
                    .ConfigureAwait(false);
                current = updated.Unit;
                created.Add(new TemplateCreatedRecord(
                    "unit_updated",
                    unit.ElementKey,
                    current.UnitId));
            }

            var fromParentKey = fromUnit.ParentElementKey;
            var toParentKey = unit.ParentElementKey;
            if (!string.Equals(fromParentKey, toParentKey, StringComparison.Ordinal))
            {
                var moved = await _units
                    .MoveAsync(
                        new OrganizationUnitMove(
                            organizationId,
                            current.UnitId,
                            toParentKey is null ? null : unitIds[toParentKey],
                            await NextEffectiveDateAsync(current, cancellationToken)
                                .ConfigureAwait(false),
                            actor,
                            current.RowVersion,
                            "Template update proposal"),
                        cancellationToken)
                    .ConfigureAwait(false);
                current = moved.Unit;
                created.Add(new TemplateCreatedRecord(
                    "unit_moved",
                    unit.ElementKey,
                    current.UnitId));
            }

            unitIds[unit.ElementKey] = current.UnitId;
        }

        var existingResponsibilities = await _governance
            .ListResponsibilitiesAsync(organizationId, false, cancellationToken)
            .ConfigureAwait(false);
        var responsibilityIds = existingResponsibilities
            .ToDictionary(
                item => item.Code,
                item => item.ResponsibilityId,
                StringComparer.OrdinalIgnoreCase);
        var fromResponsibilityKeys = fromContent.Responsibilities
            .Select(item => item.ElementKey)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var responsibility in toContent.Responsibilities)
        {
            if (!fromResponsibilityKeys.Contains(responsibility.ElementKey))
            {
                var result = await _governance
                    .CreateResponsibilityAsync(
                        new ResponsibilityDefinitionCreate(
                            organizationId,
                            responsibility.ElementKey,
                            responsibility.Title,
                            responsibility.Description,
                            responsibility.Category,
                            actor),
                        cancellationToken)
                    .ConfigureAwait(false);
                responsibilityIds[responsibility.ElementKey] =
                    result.Record.ResponsibilityId;
                created.Add(new TemplateCreatedRecord(
                    "responsibility",
                    responsibility.ElementKey,
                    result.Record.ResponsibilityId));
            }
        }

        var existingRoles = await _governance
            .ListRolesAsync(organizationId, true, cancellationToken)
            .ConfigureAwait(false);
        var roleByKey = existingRoles
            .Where(item => item.SourceTemplateElementKey is not null)
            .GroupBy(item => item.SourceTemplateElementKey!, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group.OrderByDescending(item => item.UpdatedAt).First(),
                StringComparer.Ordinal);
        var authorities = await _governance
            .ListAuthoritiesAsync(organizationId, false, cancellationToken)
            .ConfigureAwait(false);
        var authorityByCode = authorities.ToDictionary(
            item => item.AuthorityCode,
            item => item.AuthorityId,
            StringComparer.OrdinalIgnoreCase);
        foreach (var role in toContent.Roles)
        {
            var fromRole = fromContent.Roles.FirstOrDefault(item =>
                item.ElementKey == role.ElementKey);
            var changed = fromRole is not null
                && !string.Equals(
                    JsonSerializer.Serialize(fromRole, OrganizationTemplateRules.JsonOptions),
                    JsonSerializer.Serialize(role, OrganizationTemplateRules.JsonOptions),
                    StringComparison.Ordinal);
            if (fromRole is not null && !changed)
            {
                continue;
            }

            if (changed && roleByKey.TryGetValue(role.ElementKey, out var oldRole))
            {
                await _governance
                    .ArchiveRoleAsync(
                        new GovernanceDefinitionArchive(
                            organizationId,
                            oldRole.OrgRoleId,
                            oldRole.RowVersion,
                            actor),
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            var code = changed
                ? MakeVersionedCode(role.ElementKey, toVersion.VersionNo)
                : role.ElementKey;
            var createdRole = await _governance
                .CreateRoleAsync(
                    new OrganizationalRoleCreate(
                        organizationId,
                        code,
                        role.Name,
                        role.Description,
                        role.ScopeKind,
                        toVersion.TemplateVersionId,
                        role.ElementKey,
                        actor),
                    cancellationToken)
                .ConfigureAwait(false);
            roleByKey[role.ElementKey] = createdRole.Record;
            if (role.Authorities.Count > 0)
            {
                await _governance
                    .ReplaceRoleAuthoritiesAsync(
                        new OrganizationalRoleAuthoritiesReplace(
                            organizationId,
                            createdRole.Record.OrgRoleId,
                            role.Authorities
                                .Select(item => new RoleAuthorityBinding(
                                    authorityByCode[item.AuthorityCode],
                                    item.ConstraintJson))
                                .ToArray(),
                            actor),
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            var roleResponsibilityIds = toContent.RoleResponsibilities
                .Where(item => item.RoleElementKey == role.ElementKey)
                .Select(item => responsibilityIds[item.ResponsibilityElementKey])
                .ToArray();
            if (roleResponsibilityIds.Length > 0)
            {
                await _governance
                    .ReplaceRoleResponsibilitiesAsync(
                        new OrganizationalRoleResponsibilitiesReplace(
                            organizationId,
                            createdRole.Record.OrgRoleId,
                            roleResponsibilityIds,
                            actor),
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            created.Add(new TemplateCreatedRecord(
                changed ? "role_updated" : "role",
                role.ElementKey,
                createdRole.Record.OrgRoleId));
        }

        var fromJobKeys = fromContent.Jobs.Select(item => item.ElementKey)
            .ToHashSet(StringComparer.Ordinal);
        var fromPositionKeys = fromContent.Positions.Select(item => item.ElementKey)
            .ToHashSet(StringComparer.Ordinal);
        var addedJobs = toContent.Jobs
            .Where(item => !fromJobKeys.Contains(item.ElementKey))
            .ToArray();
        var addedPositions = toContent.Positions
            .Where(item => !fromPositionKeys.Contains(item.ElementKey))
            .ToArray();
        if (addedJobs.Length > 0 || addedPositions.Length > 0)
        {
            var target = _workforce
                ?? throw new OrganizationConflictException(
                    "A workforce target is required to apply job or position additions.",
                    OrganizationTemplateErrorCodes.InstantiationConflict);
            var provisioned = await target
                .ListProvisionedAsync(organizationId, null, cancellationToken)
                .ConfigureAwait(false);
            var jobResults = new Dictionary<string, TemplateJobProvisionResult>(
                StringComparer.Ordinal);
            foreach (var item in provisioned)
            {
                if (item.Kind == "job_definition" && item.RelatedRecordId is not null)
                {
                    jobResults[item.ElementKey] = new TemplateJobProvisionResult(
                        item.ElementKey,
                        item.RecordId,
                        item.RelatedRecordId);
                }
            }

            foreach (var job in addedJobs)
            {
                var result = await target
                    .CreateJobAsync(
                        organizationId,
                        toVersion.TemplateVersionId,
                        new TemplateJobProvisionRequest(
                            job.ElementKey,
                            job.ElementKey,
                            job.Title,
                            job.Level,
                            job.Summary,
                            job.Qualifications,
                            job.Duties
                                .OrderBy(item => item.SortOrder)
                                .Select(item => item.Description)
                                .ToArray(),
                            today),
                        actor,
                        cancellationToken)
                    .ConfigureAwait(false);
                jobResults[job.ElementKey] = result;
                created.Add(new TemplateCreatedRecord(
                    "job_definition",
                    job.ElementKey,
                    result.JobDefinitionId));
                created.Add(new TemplateCreatedRecord(
                    "job_version",
                    job.ElementKey,
                    result.JobVersionId));
            }

            var positionIds = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var position in OrderPositions(addedPositions))
            {
                var jobResult = jobResults[position.JobElementKey];
                var result = await target
                    .CreatePositionAsync(
                        organizationId,
                        toVersion.TemplateVersionId,
                        new TemplatePositionProvisionRequest(
                            position.ElementKey,
                            position.ElementKey,
                            position.TitleOverride,
                            position.Headcount,
                            unitIds[position.UnitElementKey],
                            jobResult.JobDefinitionId,
                            jobResult.JobVersionId,
                            today),
                        actor,
                        cancellationToken)
                    .ConfigureAwait(false);
                positionIds[position.ElementKey] = result.PositionId;
                created.Add(new TemplateCreatedRecord(
                    "position",
                    position.ElementKey,
                    result.PositionId));
            }

            foreach (var position in addedPositions)
            {
                if (position.ReportsToElementKey is not null
                    && positionIds.ContainsKey(position.ReportsToElementKey))
                {
                    await target
                        .AddPositionReportingAsync(
                            organizationId,
                            positionIds[position.ElementKey],
                            positionIds[position.ReportsToElementKey],
                            "administrative",
                            today,
                            actor,
                            cancellationToken)
                        .ConfigureAwait(false);
                }
            }
        }

        return created;
    }

    private async Task<string> ComputeFingerprintAsync(
        string organizationId,
        string templateVersionId,
        CancellationToken cancellationToken)
    {
        var units = await _units
            .ListAsync(organizationId, true, cancellationToken)
            .ConfigureAwait(false);
        var roles = await _governance
            .ListRolesAsync(organizationId, true, cancellationToken)
            .ConfigureAwait(false);
        var responsibilities = await _governance
            .ListResponsibilitiesAsync(organizationId, true, cancellationToken)
            .ConfigureAwait(false);
        var provisioned = _workforce is null
            ? []
            : await _workforce
                .ListProvisionedAsync(organizationId, templateVersionId, cancellationToken)
                .ConfigureAwait(false);
        var state = new
        {
            units = units
                .OrderBy(item => item.UnitId, StringComparer.Ordinal)
                .Select(item => new
                {
                    item.UnitId,
                    item.ParentUnitId,
                    item.UnitType,
                    item.Name,
                    item.Code,
                    item.Status,
                    item.EffectiveFrom,
                    item.EffectiveTo,
                    item.SourceTemplateVersionId,
                    item.SourceTemplateElementKey,
                    item.UpdatedAt,
                    item.RowVersion,
                }),
            roles = roles
                .OrderBy(item => item.OrgRoleId, StringComparer.Ordinal)
                .Select(item => new
                {
                    item.OrgRoleId,
                    item.Code,
                    item.Name,
                    item.Description,
                    item.ScopeKind,
                    item.Status,
                    item.SourceTemplateVersionId,
                    item.SourceTemplateElementKey,
                    item.UpdatedAt,
                    item.RowVersion,
                }),
            responsibilities = responsibilities
                .OrderBy(item => item.ResponsibilityId, StringComparer.Ordinal)
                .Select(item => new
                {
                    item.ResponsibilityId,
                    item.Code,
                    item.Title,
                    item.Description,
                    item.Category,
                    item.Status,
                    item.UpdatedAt,
                    item.RowVersion,
                }),
            provisioned = provisioned
                .OrderBy(item => item.Kind, StringComparer.Ordinal)
                .ThenBy(item => item.ElementKey, StringComparer.Ordinal)
                .Select(item => new { item.Kind, item.ElementKey, item.RecordId }),
        };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(state, OrganizationTemplateRules.JsonOptions);
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }

    private static IReadOnlyList<TemplateDiffEntry> BuildDiff(
        OrganizationTemplateContent from,
        OrganizationTemplateContent to)
    {
        var diff = new List<TemplateDiffEntry>();
        DiffKind(
            diff,
            "unit",
            from.Units,
            to.Units,
            item => item.ElementKey);
        DiffKind(
            diff,
            "job",
            from.Jobs,
            to.Jobs,
            item => item.ElementKey);
        DiffKind(
            diff,
            "position",
            from.Positions,
            to.Positions,
            item => item.ElementKey);
        DiffKind(
            diff,
            "role",
            from.Roles,
            to.Roles,
            item => item.ElementKey);
        DiffKind(
            diff,
            "responsibility",
            from.Responsibilities,
            to.Responsibilities,
            item => item.ElementKey);
        DiffKind(
            diff,
            "workforce_requirement",
            from.WorkforceRequirements,
            to.WorkforceRequirements,
            item => item.RequirementId);
        return diff;
    }

    private static void DiffKind<T>(
        ICollection<TemplateDiffEntry> diff,
        string kind,
        IReadOnlyList<T> from,
        IReadOnlyList<T> to,
        Func<T, string> keySelector)
    {
        var before = from.ToDictionary(
            keySelector,
            item => JsonSerializer.Serialize(item, OrganizationTemplateRules.JsonOptions),
            StringComparer.Ordinal);
        var after = to.ToDictionary(
            keySelector,
            item => JsonSerializer.Serialize(item, OrganizationTemplateRules.JsonOptions),
            StringComparer.Ordinal);
        foreach (var key in before.Keys.Concat(after.Keys).Distinct(StringComparer.Ordinal)
                     .OrderBy(item => item, StringComparer.Ordinal))
        {
            var hasBefore = before.TryGetValue(key, out var beforeJson);
            var hasAfter = after.TryGetValue(key, out var afterJson);
            if (!hasBefore)
            {
                diff.Add(new TemplateDiffEntry(kind, key, "added", "element", null, afterJson));
            }
            else if (!hasAfter)
            {
                diff.Add(new TemplateDiffEntry(kind, key, "removed", "element", beforeJson, null));
            }
            else if (!string.Equals(beforeJson, afterJson, StringComparison.Ordinal))
            {
                diff.Add(new TemplateDiffEntry(kind, key, "changed", "element", beforeJson, afterJson));
            }
        }
    }

    private static IEnumerable<TemplateUnitDefinition> OrderUnits(
        IReadOnlyList<TemplateUnitDefinition> units)
    {
        var byKey = units.ToDictionary(item => item.ElementKey, StringComparer.Ordinal);
        int Depth(TemplateUnitDefinition unit)
        {
            var depth = 0;
            var current = unit;
            var visited = new HashSet<string>(StringComparer.Ordinal);
            while (current.ParentElementKey is not null
                && visited.Add(current.ElementKey)
                && byKey.TryGetValue(current.ParentElementKey, out var parent))
            {
                depth++;
                current = parent;
            }

            return depth;
        }

        return units
            .OrderBy(Depth)
            .ThenBy(item => item.SortOrder)
            .ThenBy(item => item.ElementKey, StringComparer.Ordinal);
    }

    private static IEnumerable<TemplatePositionDefinition> OrderPositions(
        IReadOnlyList<TemplatePositionDefinition> positions)
    {
        var byKey = positions.ToDictionary(item => item.ElementKey, StringComparer.Ordinal);
        int Depth(TemplatePositionDefinition position)
        {
            var depth = 0;
            var current = position;
            var visited = new HashSet<string>(StringComparer.Ordinal);
            while (current.ReportsToElementKey is not null
                && visited.Add(current.ElementKey)
                && byKey.TryGetValue(current.ReportsToElementKey, out var manager))
            {
                depth++;
                current = manager;
            }

            return depth;
        }

        return positions
            .OrderBy(Depth)
            .ThenBy(item => item.ElementKey, StringComparer.Ordinal);
    }

    private static string MakeVersionedCode(string elementKey, int versionNo)
    {
        var suffix = "-v" + versionNo.ToString(System.Globalization.CultureInfo.InvariantCulture);
        var maxBase = Math.Max(1, 64 - suffix.Length);
        var baseCode = elementKey.Length > maxBase
            ? elementKey[..maxBase]
            : elementKey;
        return baseCode + suffix;
    }

    private sealed record ProposalEnvelope(
        IReadOnlyList<TemplateDiffEntry> Diff,
        string Fingerprint);
}
