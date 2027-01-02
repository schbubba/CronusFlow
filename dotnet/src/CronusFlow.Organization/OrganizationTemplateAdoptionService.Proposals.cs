using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CronusFlow.Organization;

public sealed partial class OrganizationTemplateAdoptionService
    : IOrganizationTemplateAdoptionService
{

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
}
