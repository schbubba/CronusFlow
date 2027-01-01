using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CronusFlow.Organization;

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

        var fromVersion = await _templates
            .GetVersionAsync(adoption.TemplateVersionId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template version '{adoption.TemplateVersionId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
        if (toVersion.VersionNo <= fromVersion.VersionNo)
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
        var existingInstantiations = await _templates
            .ListInstantiationsAsync(org, proposal.ToVersionId, cancellationToken)
            .ConfigureAwait(false);
        var resumedInstantiation = existingInstantiations
            .Where(item =>
                item.Mode == OrganizationTemplateInstantiationModes.UpdateProposal
                && item.Status == OrganizationTemplateInstantiationStatuses.Failed
                && SummaryMatchesProposal(item.SummaryJson, id))
            .OrderByDescending(item => item.StartedAt)
            .FirstOrDefault();
        var fingerprintMatchesPreview = string.Equals(
            currentFingerprint,
            envelope.Fingerprint,
            StringComparison.Ordinal);
        var fingerprintMatchesFailure = resumedInstantiation is not null
            && SummaryMatchesFingerprint(resumedInstantiation.SummaryJson, currentFingerprint);
        if (!fingerprintMatchesPreview && !fingerprintMatchesFailure)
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

        var instantiation = resumedInstantiation ?? await _templates
            .CreateInstantiationAsync(
                new TemplateInstantiationRecord(
                    OrganizationTemplateRules.NewInstantiationId(),
                    org,
                    proposal.AdoptionId,
                    toVersion.TemplateVersionId,
                    OrganizationTemplateInstantiationModes.UpdateProposal,
                    now,
                    null,
                    OrganizationTemplateInstantiationStatuses.Previewed,
                    null,
                    actor),
                cancellationToken)
            .ConfigureAwait(false);
        var created = new List<TemplateCreatedRecord>();
        try
        {
            await ApplyDiffAsync(
                    org,
                    actor,
                    toVersion,
                    fromContent,
                    toContent,
                    created,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            string? failedFingerprint = null;
            try
            {
                failedFingerprint = await ComputeFingerprintAsync(
                        org,
                        proposal.FromVersionId,
                        CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch
            {
                // Keep the original failure; without a baseline the proposal
                // requires a fresh preview before a retry.
            }

            var failureSummary = JsonSerializer.Serialize(
                new
                {
                    proposalId = id,
                    error = exception.Message,
                    failedFingerprint,
                    created,
                    contentType = "update_proposal_failed",
                },
                OrganizationTemplateRules.JsonOptions);
            await _templates
                .UpdateInstantiationAsync(
                    org,
                    instantiation.InstantiationId,
                    OrganizationTemplateInstantiationStatuses.Failed,
                    _clock.GetUtcNow(),
                    failureSummary,
                    CancellationToken.None)
                .ConfigureAwait(false);
            throw;
        }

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
                proposalId = id,
                created,
                diff = envelope.Diff,
                contentType = "update_proposal",
            },
            OrganizationTemplateRules.JsonOptions);
        instantiation = await _templates
            .UpdateInstantiationAsync(
                org,
                instantiation.InstantiationId,
                OrganizationTemplateInstantiationStatuses.Applied,
                _clock.GetUtcNow(),
                summary,
                cancellationToken,
                newAdoption.AdoptionId)
            .ConfigureAwait(false)
            ?? throw new OrganizationNotFoundException(
                $"Template instantiation '{instantiation.InstantiationId}' was not found.",
                OrganizationTemplateErrorCodes.NotFound);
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

    private async Task ApplyDiffAsync(
        string organizationId,
        string actor,
        OrganizationTemplateVersionRecord toVersion,
        OrganizationTemplateContent fromContent,
        OrganizationTemplateContent toContent,
        List<TemplateCreatedRecord> created,
        CancellationToken cancellationToken)
    {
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
                if (unitIds.ContainsKey(unit.ElementKey))
                {
                    // A resumed apply already created this unit before failing later.
                    continue;
                }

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
            var targetParentUnitId = toParentKey is null ? null : unitIds[toParentKey];
            if (!string.Equals(fromParentKey, toParentKey, StringComparison.Ordinal)
                && !string.Equals(
                    current.ParentUnitId,
                    targetParentUnitId,
                    StringComparison.Ordinal))
            {
                var moved = await _units
                    .MoveAsync(
                        new OrganizationUnitMove(
                            organizationId,
                            current.UnitId,
                            targetParentUnitId,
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
            .ListResponsibilitiesAsync(organizationId, true, cancellationToken)
            .ConfigureAwait(false);
        var responsibilityByKey = existingResponsibilities
            .Where(item => item.SourceTemplateElementKey is not null)
            .GroupBy(item => item.SourceTemplateElementKey!, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group
                    .OrderByDescending(item => item.Status == GovernanceStatuses.Active)
                    .ThenByDescending(item => item.UpdatedAt)
                    .First(),
                StringComparer.Ordinal);
        var responsibilityIds = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var item in existingResponsibilities.Where(item =>
                     item.Status == GovernanceStatuses.Active))
        {
            var key = item.SourceTemplateElementKey ?? item.Code;
            responsibilityIds.TryAdd(key, item.ResponsibilityId);
        }

        var changedResponsibilities = new HashSet<string>(StringComparer.Ordinal);
        var activeAssignments = (await _governance
                .ListResponsibilityAssignmentsAsync(
                    organizationId,
                    null,
                    null,
                    false,
                    cancellationToken)
                .ConfigureAwait(false))
            .ToList();
        foreach (var responsibility in toContent.Responsibilities)
        {
            var fromResponsibility = fromContent.Responsibilities.FirstOrDefault(item =>
                item.ElementKey == responsibility.ElementKey);
            var changed = fromResponsibility is not null
                && !string.Equals(
                    JsonSerializer.Serialize(fromResponsibility, OrganizationTemplateRules.JsonOptions),
                    JsonSerializer.Serialize(responsibility, OrganizationTemplateRules.JsonOptions),
                    StringComparison.Ordinal);
            var existing = responsibilityByKey.GetValueOrDefault(responsibility.ElementKey)
                ?? existingResponsibilities.FirstOrDefault(item =>
                    item.Status == GovernanceStatuses.Active
                    && string.Equals(
                        item.Code,
                        responsibility.ElementKey,
                        StringComparison.OrdinalIgnoreCase));
            if (fromResponsibility is null)
            {
                if (existing is not null
                    && string.Equals(
                        existing.SourceTemplateVersionId,
                        toVersion.TemplateVersionId,
                        StringComparison.Ordinal))
                {
                    responsibilityIds[responsibility.ElementKey] = existing.ResponsibilityId;
                    continue;
                }

                var result = await _governance
                    .CreateResponsibilityAsync(
                        new ResponsibilityDefinitionCreate(
                            organizationId,
                            responsibility.ElementKey,
                            responsibility.Title,
                            responsibility.Description,
                            responsibility.Category,
                            actor,
                            toVersion.TemplateVersionId,
                            responsibility.ElementKey),
                        cancellationToken)
                    .ConfigureAwait(false);
                responsibilityByKey[responsibility.ElementKey] = result.Record;
                responsibilityIds[responsibility.ElementKey] = result.Record.ResponsibilityId;
                created.Add(new TemplateCreatedRecord(
                    "responsibility",
                    responsibility.ElementKey,
                    result.Record.ResponsibilityId));
                continue;
            }

            if (!changed)
            {
                if (existing is not null)
                {
                    responsibilityIds[responsibility.ElementKey] = existing.ResponsibilityId;
                }

                continue;
            }

            if (existing is not null
                && existing.Status == GovernanceStatuses.Active
                && string.Equals(
                    existing.SourceTemplateVersionId,
                    toVersion.TemplateVersionId,
                    StringComparison.Ordinal)
                && string.Equals(
                    existing.SourceTemplateElementKey,
                    responsibility.ElementKey,
                    StringComparison.Ordinal))
            {
                responsibilityIds[responsibility.ElementKey] = existing.ResponsibilityId;
                changedResponsibilities.Add(responsibility.ElementKey);
                continue;
            }

            if (existing is not null && existing.Status == GovernanceStatuses.Active)
            {
                await _governance
                    .ArchiveResponsibilityAsync(
                        new GovernanceDefinitionArchive(
                            organizationId,
                            existing.ResponsibilityId,
                            existing.RowVersion,
                            actor),
                        cancellationToken)
                    .ConfigureAwait(false);
                foreach (var oldAssignment in activeAssignments
                    .Where(item => string.Equals(
                        item.ResponsibilityId,
                        existing.ResponsibilityId,
                        StringComparison.Ordinal))
                    .ToArray())
                {
                    var effectiveTo = oldAssignment.EffectiveFrom >= today
                        ? oldAssignment.EffectiveFrom.AddDays(1)
                        : today;
                    await _governance
                        .EndResponsibilityAssignmentAsync(
                            new ResponsibilityAssignmentEnd(
                                organizationId,
                                oldAssignment.AssignmentId,
                                effectiveTo,
                                oldAssignment.RowVersion,
                                actor),
                            cancellationToken)
                        .ConfigureAwait(false);
                    activeAssignments.Remove(oldAssignment);
                    created.Add(new TemplateCreatedRecord(
                        "responsibility_assignment_ended",
                        oldAssignment.AssignmentId,
                        oldAssignment.ResponsibilityId));
                }
            }

            var code = existing is null
                ? responsibility.ElementKey
                : MakeVersionedCode(responsibility.ElementKey, toVersion.VersionNo);
            var updatedResponsibility = await _governance
                .CreateResponsibilityAsync(
                    new ResponsibilityDefinitionCreate(
                        organizationId,
                        code,
                        responsibility.Title,
                        responsibility.Description,
                        responsibility.Category,
                        actor,
                        toVersion.TemplateVersionId,
                        responsibility.ElementKey),
                    cancellationToken)
                .ConfigureAwait(false);
            responsibilityByKey[responsibility.ElementKey] = updatedResponsibility.Record;
            responsibilityIds[responsibility.ElementKey] =
                updatedResponsibility.Record.ResponsibilityId;
            changedResponsibilities.Add(responsibility.ElementKey);
            created.Add(new TemplateCreatedRecord(
                "responsibility_updated",
                responsibility.ElementKey,
                updatedResponsibility.Record.ResponsibilityId));
        }

        var existingRoles = await _governance
            .ListRolesAsync(organizationId, true, cancellationToken)
            .ConfigureAwait(false);
        var roleByKey = existingRoles
            .Where(item => item.SourceTemplateElementKey is not null)
            .GroupBy(item => item.SourceTemplateElementKey!, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group
                    .OrderByDescending(item => item.Status == GovernanceStatuses.Active)
                    .ThenByDescending(item => item.UpdatedAt)
                    .First(),
                StringComparer.Ordinal);
        var authorities = await _governance
            .ListAuthoritiesAsync(organizationId, false, cancellationToken)
            .ConfigureAwait(false);
        var authorityByCode = authorities.ToDictionary(
            item => item.AuthorityCode,
            item => item.AuthorityId,
            StringComparer.OrdinalIgnoreCase);
        var rolesNeedingResponsibilityReplace = new Dictionary<string, string>(
            StringComparer.Ordinal);
        foreach (var role in toContent.Roles)
        {
            var fromRole = fromContent.Roles.FirstOrDefault(item =>
                item.ElementKey == role.ElementKey);
            var changed = fromRole is not null
                && !string.Equals(
                    JsonSerializer.Serialize(fromRole, OrganizationTemplateRules.JsonOptions),
                    JsonSerializer.Serialize(role, OrganizationTemplateRules.JsonOptions),
                    StringComparison.Ordinal);
            var existingRole = roleByKey.GetValueOrDefault(role.ElementKey);
            if (fromRole is null
                && existingRole is not null
                && existingRole.Status == GovernanceStatuses.Active
                && string.Equals(
                    existingRole.SourceTemplateVersionId,
                    toVersion.TemplateVersionId,
                    StringComparison.Ordinal))
            {
                rolesNeedingResponsibilityReplace[role.ElementKey] = existingRole.OrgRoleId;
                if (role.Authorities.Count > 0)
                {
                    await _governance
                        .ReplaceRoleAuthoritiesAsync(
                            new OrganizationalRoleAuthoritiesReplace(
                                organizationId,
                                existingRole.OrgRoleId,
                                role.Authorities
                                    .Select(item => new RoleAuthorityBinding(
                                        authorityByCode[item.AuthorityCode],
                                        item.ConstraintJson))
                                    .ToArray(),
                                actor),
                            cancellationToken)
                        .ConfigureAwait(false);
                }

                continue;
            }

            if (fromRole is not null && !changed)
            {
                continue;
            }

            if (changed
                && existingRole is not null
                && existingRole.Status == GovernanceStatuses.Active
                && string.Equals(
                    existingRole.SourceTemplateVersionId,
                    toVersion.TemplateVersionId,
                    StringComparison.Ordinal))
            {
                rolesNeedingResponsibilityReplace[role.ElementKey] = existingRole.OrgRoleId;
                if (role.Authorities.Count > 0)
                {
                    await _governance
                        .ReplaceRoleAuthoritiesAsync(
                            new OrganizationalRoleAuthoritiesReplace(
                                organizationId,
                                existingRole.OrgRoleId,
                                role.Authorities
                                    .Select(item => new RoleAuthorityBinding(
                                        authorityByCode[item.AuthorityCode],
                                        item.ConstraintJson))
                                    .ToArray(),
                                actor),
                            cancellationToken)
                        .ConfigureAwait(false);
                }

                continue;
            }

            if (changed && existingRole is not null
                && existingRole.Status == GovernanceStatuses.Active)
            {
                await _governance
                    .ArchiveRoleAsync(
                        new GovernanceDefinitionArchive(
                            organizationId,
                            existingRole.OrgRoleId,
                            existingRole.RowVersion,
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
            rolesNeedingResponsibilityReplace[role.ElementKey] = createdRole.Record.OrgRoleId;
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

            created.Add(new TemplateCreatedRecord(
                changed ? "role_updated" : "role",
                role.ElementKey,
                createdRole.Record.OrgRoleId));
        }

        foreach (var role in toContent.Roles)
        {
            if (rolesNeedingResponsibilityReplace.ContainsKey(role.ElementKey)
                || !roleByKey.TryGetValue(role.ElementKey, out var currentRole)
                || currentRole.Status != GovernanceStatuses.Active)
            {
                continue;
            }

            var fromKeys = fromContent.RoleResponsibilities
                .Where(item => item.RoleElementKey == role.ElementKey)
                .Select(item => item.ResponsibilityElementKey)
                .OrderBy(item => item, StringComparer.Ordinal)
                .ToArray();
            var toKeys = toContent.RoleResponsibilities
                .Where(item => item.RoleElementKey == role.ElementKey)
                .Select(item => item.ResponsibilityElementKey)
                .OrderBy(item => item, StringComparer.Ordinal)
                .ToArray();
            if (fromKeys.SequenceEqual(toKeys, StringComparer.Ordinal)
                && !toKeys.Any(changedResponsibilities.Contains))
            {
                continue;
            }

            rolesNeedingResponsibilityReplace[role.ElementKey] = currentRole.OrgRoleId;
        }

        foreach (var pair in rolesNeedingResponsibilityReplace)
        {
            var ids = toContent.RoleResponsibilities
                .Where(item => item.RoleElementKey == pair.Key)
                .Select(item => responsibilityIds[item.ResponsibilityElementKey])
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            await _governance
                .ReplaceRoleResponsibilitiesAsync(
                    new OrganizationalRoleResponsibilitiesReplace(
                        organizationId,
                        pair.Value,
                        ids,
                        actor),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        static bool JsonChanged<T>(T before, T after) =>
            !string.Equals(
                JsonSerializer.Serialize(before, OrganizationTemplateRules.JsonOptions),
                JsonSerializer.Serialize(after, OrganizationTemplateRules.JsonOptions),
                StringComparison.Ordinal);

        var fromJobsByKey = fromContent.Jobs.ToDictionary(
            item => item.ElementKey,
            StringComparer.Ordinal);
        var fromPositionsByKey = fromContent.Positions.ToDictionary(
            item => item.ElementKey,
            StringComparer.Ordinal);
        var addedJobs = toContent.Jobs
            .Where(item => !fromJobsByKey.ContainsKey(item.ElementKey))
            .ToArray();
        var changedJobs = toContent.Jobs
            .Where(item => fromJobsByKey.TryGetValue(item.ElementKey, out var previous)
                && JsonChanged(previous, item))
            .ToArray();
        var addedPositions = toContent.Positions
            .Where(item => !fromPositionsByKey.ContainsKey(item.ElementKey))
            .ToArray();
        var changedPositions = toContent.Positions
            .Where(item => fromPositionsByKey.TryGetValue(item.ElementKey, out var previous)
                && JsonChanged(previous, item))
            .ToArray();
        var changedJobElementKeys = changedJobs
            .Select(item => item.ElementKey)
            .ToHashSet(StringComparer.Ordinal);
        var jobResults = new Dictionary<string, TemplateJobProvisionResult>(
            StringComparer.Ordinal);
        var positionIds = new Dictionary<string, string>(StringComparer.Ordinal);
        var closedPositionIds = new HashSet<string>(StringComparer.Ordinal);
        var hasWorkforceChanges = addedJobs.Length > 0
            || changedJobs.Length > 0
            || addedPositions.Length > 0
            || changedPositions.Length > 0;
        if (hasWorkforceChanges || _workforce is not null)
        {
            var target = _workforce;
            if (hasWorkforceChanges && target is null)
            {
                throw new OrganizationConflictException(
                    "A workforce target is required to apply job or position changes.",
                    OrganizationTemplateErrorCodes.InstantiationConflict);
            }

            if (target is not null)
            {
                var provisioned = await target
                    .ListProvisionedAsync(organizationId, null, cancellationToken)
                    .ConfigureAwait(false);
                var provisionedForTarget = await target
                    .ListProvisionedAsync(
                        organizationId,
                        toVersion.TemplateVersionId,
                        cancellationToken)
                    .ConfigureAwait(false);
                foreach (var item in provisioned)
                {
                    if (item.Kind == "job_definition" && item.RelatedRecordId is not null)
                    {
                        jobResults[item.ElementKey] = new TemplateJobProvisionResult(
                            item.ElementKey,
                            item.RecordId,
                            item.RelatedRecordId);
                    }
                    else if (item.Kind == "position")
                    {
                        positionIds[item.ElementKey] = item.RecordId;
                    }
                    else if (item.Kind == "position_closed")
                    {
                        closedPositionIds.Add(item.RecordId);
                    }
                }

                if (hasWorkforceChanges)
                {
                    foreach (var job in addedJobs)
                    {
                        if (jobResults.ContainsKey(job.ElementKey))
                        {
                            continue;
                        }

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

                    foreach (var job in changedJobs)
                    {
                        if (!jobResults.TryGetValue(job.ElementKey, out var existingJob))
                        {
                            throw new OrganizationConflictException(
                                $"Job definition '{job.ElementKey}' was not found for template update.",
                                OrganizationTemplateErrorCodes.InstantiationConflict);
                        }

                        var alreadyVersioned = provisionedForTarget
                            .FirstOrDefault(item => item.Kind == "job_definition"
                                && item.ElementKey == job.ElementKey
                                && item.RelatedRecordId is not null);
                        if (alreadyVersioned is not null)
                        {
                            jobResults[job.ElementKey] = new TemplateJobProvisionResult(
                                job.ElementKey,
                                alreadyVersioned.RecordId,
                                alreadyVersioned.RelatedRecordId!);
                            continue;
                        }

                        var result = await target
                            .CreateJobVersionAsync(
                                organizationId,
                                toVersion.TemplateVersionId,
                                existingJob.JobDefinitionId,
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
                            "job_version",
                            job.ElementKey,
                            result.JobVersionId));
                        created.Add(new TemplateCreatedRecord(
                            "job_updated",
                            job.ElementKey,
                            result.JobDefinitionId));
                    }

                    foreach (var position in OrderPositions(toContent.Positions))
                    {
                        var isAdded = !fromPositionsByKey.ContainsKey(position.ElementKey);
                        var isChanged = !isAdded
                            && JsonChanged(fromPositionsByKey[position.ElementKey], position);
                        var jobChanged = changedJobElementKeys.Contains(position.JobElementKey);
                        if (!isAdded && !isChanged && !jobChanged)
                        {
                            continue;
                        }

                        if (!jobResults.TryGetValue(position.JobElementKey, out var jobResult))
                        {
                            throw new OrganizationConflictException(
                                $"Job definition '{position.JobElementKey}' was not found for position '{position.ElementKey}'.",
                                OrganizationTemplateErrorCodes.InstantiationConflict);
                        }

                        var needsUpdate = isChanged || jobChanged;
                        var alreadyAppliedPosition = provisionedForTarget
                            .FirstOrDefault(item => item.Kind == "position"
                                && item.ElementKey == position.ElementKey);
                        if (isAdded && positionIds.ContainsKey(position.ElementKey))
                        {
                            // A resumed apply already created this position before failing later.
                        }
                        else if (needsUpdate && alreadyAppliedPosition is not null)
                        {
                            positionIds[position.ElementKey] = alreadyAppliedPosition.RecordId;
                        }
                        else if (needsUpdate
                            && positionIds.TryGetValue(position.ElementKey, out var existingPositionId))
                        {
                            var result = await target
                                .UpdatePositionAsync(
                                    organizationId,
                                    toVersion.TemplateVersionId,
                                    position.ElementKey,
                                    existingPositionId,
                                    unitIds[position.UnitElementKey],
                                    jobResult.JobDefinitionId,
                                    jobResult.JobVersionId,
                                    position.TitleOverride,
                                    position.Headcount,
                                    today,
                                    actor,
                                    cancellationToken)
                                .ConfigureAwait(false);
                            closedPositionIds.Add(existingPositionId);
                            positionIds[position.ElementKey] = result.PositionId;
                            created.Add(new TemplateCreatedRecord(
                                "position_updated",
                                position.ElementKey,
                                result.PositionId));
                        }
                        else
                        {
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

                    }

                    foreach (var position in OrderPositions(toContent.Positions))
                    {
                        if (position.ReportsToElementKey is null
                            || !positionIds.TryGetValue(position.ElementKey, out var positionId)
                            || !positionIds.TryGetValue(
                                position.ReportsToElementKey,
                                out var reportsToPositionId))
                        {
                            continue;
                        }

                        await target
                            .AddPositionReportingAsync(
                                organizationId,
                                positionId,
                                reportsToPositionId,
                                "administrative",
                                today,
                                actor,
                                cancellationToken)
                            .ConfigureAwait(false);
                    }

                }

                var activePositionAssignments = await _governance
                    .ListResponsibilityAssignmentsAsync(
                        organizationId,
                        ResponsibilityTargetKinds.Position,
                        null,
                        false,
                        cancellationToken)
                    .ConfigureAwait(false);
                foreach (var oldAssignment in activePositionAssignments.Where(item =>
                    item.PositionId is not null
                    && closedPositionIds.Contains(item.PositionId)))
                {
                    var effectiveTo = oldAssignment.EffectiveFrom >= today
                        ? oldAssignment.EffectiveFrom.AddDays(1)
                        : today;
                    await _governance
                        .EndResponsibilityAssignmentAsync(
                            new ResponsibilityAssignmentEnd(
                                organizationId,
                                oldAssignment.AssignmentId,
                                effectiveTo,
                                oldAssignment.RowVersion,
                                actor),
                            cancellationToken)
                        .ConfigureAwait(false);
                    created.Add(new TemplateCreatedRecord(
                        "position_responsibility_ended",
                        oldAssignment.AssignmentId,
                        oldAssignment.PositionId!));
                }
            }
        }

        foreach (var group in toContent.UnitResponsibilities.GroupBy(item => item.UnitElementKey))
        {
            if (!unitIds.TryGetValue(group.Key, out var unitId))
            {
                continue;
            }

            var existingAssignments = await _governance
                .ListResponsibilityAssignmentsAsync(
                    organizationId,
                    ResponsibilityTargetKinds.Unit,
                    unitId,
                    false,
                    cancellationToken)
                .ConfigureAwait(false);
            var assignedResponsibilityIds = existingAssignments
                .Select(item => item.ResponsibilityId)
                .ToHashSet(StringComparer.Ordinal);
            foreach (var link in group)
            {
                if (!responsibilityIds.TryGetValue(
                        link.ResponsibilityElementKey,
                        out var responsibilityId)
                    || !assignedResponsibilityIds.Add(responsibilityId))
                {
                    continue;
                }

                var result = await _governance
                    .CreateResponsibilityAssignmentAsync(
                        new ResponsibilityAssignmentCreate(
                            organizationId,
                            responsibilityId,
                            ResponsibilityTargetKinds.Unit,
                            null,
                            unitId,
                            null,
                            null,
                            null,
                            today,
                            null,
                            ResponsibilitySources.Template,
                            actor),
                        cancellationToken)
                    .ConfigureAwait(false);
                created.Add(new TemplateCreatedRecord(
                    "unit_responsibility",
                    link.UnitElementKey + ":" + link.ResponsibilityElementKey,
                    result.Record.AssignmentId));
            }
        }

        foreach (var link in toContent.PositionResponsibilities)
        {
            if (!positionIds.TryGetValue(link.PositionElementKey, out var positionId)
                || !responsibilityIds.TryGetValue(
                    link.ResponsibilityElementKey,
                    out var responsibilityId))
            {
                continue;
            }

            var existingAssignments = await _governance
                .ListResponsibilityAssignmentsAsync(
                    organizationId,
                    ResponsibilityTargetKinds.Position,
                    positionId,
                    false,
                    cancellationToken)
                .ConfigureAwait(false);
            if (existingAssignments.Any(item =>
                    string.Equals(
                        item.ResponsibilityId,
                        responsibilityId,
                        StringComparison.Ordinal)))
            {
                continue;
            }

            var result = await _governance
                .CreateResponsibilityAssignmentAsync(
                    new ResponsibilityAssignmentCreate(
                        organizationId,
                        responsibilityId,
                        ResponsibilityTargetKinds.Position,
                        null,
                        null,
                        positionId,
                        null,
                        null,
                        today,
                        null,
                        ResponsibilitySources.Template,
                        actor),
                    cancellationToken)
                .ConfigureAwait(false);
            created.Add(new TemplateCreatedRecord(
                "position_responsibility",
                link.PositionElementKey + ":" + link.ResponsibilityElementKey,
                result.Record.AssignmentId));
        }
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
        var assignments = await _governance
            .ListResponsibilityAssignmentsAsync(
                organizationId,
                null,
                null,
                false,
                cancellationToken)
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
            assignments = assignments
                .OrderBy(item => item.AssignmentId, StringComparer.Ordinal)
                .Select(item => new
                {
                    item.AssignmentId,
                    item.ResponsibilityId,
                    item.TargetKind,
                    item.OrgRoleId,
                    item.ScopeUnitId,
                    item.PositionId,
                    item.HumanMemberId,
                    item.AgentId,
                    item.EffectiveFrom,
                    item.EffectiveTo,
                    item.Status,
                    item.Source,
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

    private static bool SummaryMatchesProposal(string? summaryJson, string proposalId)
    {
        if (string.IsNullOrWhiteSpace(summaryJson))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(summaryJson);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("proposalId", out var property)
                && property.ValueKind == JsonValueKind.String
                && string.Equals(property.GetString(), proposalId, StringComparison.Ordinal);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool SummaryMatchesFingerprint(string? summaryJson, string fingerprint)
    {
        if (string.IsNullOrWhiteSpace(summaryJson))
        {
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(summaryJson);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("failedFingerprint", out var property)
                && property.ValueKind == JsonValueKind.String
                && string.Equals(property.GetString(), fingerprint, StringComparison.Ordinal);
        }
        catch (JsonException)
        {
            return false;
        }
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
