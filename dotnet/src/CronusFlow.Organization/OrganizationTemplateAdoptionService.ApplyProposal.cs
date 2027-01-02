using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace CronusFlow.Organization;

public sealed partial class OrganizationTemplateAdoptionService
    : IOrganizationTemplateAdoptionService
{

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
}
