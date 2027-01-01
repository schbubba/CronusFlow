using CronusFlow.App.Security;
using CronusFlow.Reporting;

namespace CronusFlow.App.Web.Reporting;

internal sealed partial class ReportingGenerationService
{
    private const int MaxTriggerListLimit = 50;
    private const int TriggerScanLimit = 200;

    /// <summary>Bounded trigger list for an organization or project scope.</summary>
    public IReadOnlyList<ReportTriggerDto> ListTriggers(
        RbacPrincipal principal,
        string organizationId,
        string? projectId,
        string? reportKey,
        string? triggerKind,
        string? state,
        int? limit)
    {
        ArgumentNullException.ThrowIfNull(principal);
        var project = RequireReadScope(principal, organizationId, projectId);
        organizationId = project is null
            ? organizationId
            : RbacService.EffectiveOrganizationId(project);
        var pageLimit = Math.Clamp(limit ?? MaxTriggerListLimit, 1, MaxTriggerListLimit);
        if (!string.IsNullOrWhiteSpace(reportKey))
        {
            var key = reportKey.Trim();
            ReportingIdentifiers.Validate(key, nameof(reportKey));
            reportKey = key;
        }
        else
        {
            reportKey = null;
        }

        if (!string.IsNullOrWhiteSpace(triggerKind))
        {
            triggerKind = triggerKind.Trim();
            if (!ReportTriggerKinds.IsValid(triggerKind))
            {
                throw Validation("report.request.invalid");
            }
        }
        else
        {
            triggerKind = null;
        }

        if (!string.IsNullOrWhiteSpace(state))
        {
            state = state.Trim();
            if (!ReportingGenerationJobStates.IsValid(state))
            {
                throw Validation("report.request.invalid");
            }
        }
        else
        {
            state = null;
        }

        var triggers = project is null
            ? _store.ListTriggers(
                organizationId,
                projectId: null,
                reportKey: reportKey,
                triggerKind: triggerKind,
                limit: TriggerScanLimit)
                .Where(trigger => trigger.ProjectId is null)
            : _store.ListTriggersForProject(
                organizationId,
                project.ProjectId,
                limit: TriggerScanLimit)
                .Where(trigger => string.Equals(trigger.ProjectId, project.ProjectId, StringComparison.Ordinal));

        var rows = new List<ReportTriggerDto>();
        foreach (var trigger in triggers)
        {
            if (reportKey is not null
                && !string.Equals(trigger.ReportKey, reportKey, StringComparison.Ordinal))
            {
                continue;
            }

            if (triggerKind is not null
                && !string.Equals(trigger.TriggerKind, triggerKind, StringComparison.Ordinal))
            {
                continue;
            }

            var job = _store.GetGenerationJob(trigger.OrganizationId, trigger.GenerationId);
            if (job is null)
            {
                continue;
            }

            if (state is not null
                && !string.Equals(job.State, state, StringComparison.Ordinal))
            {
                continue;
            }

            rows.Add(MapTrigger(trigger, job));
            if (rows.Count >= pageLimit)
            {
                break;
            }
        }

        return rows;
    }

    /// <summary>One trigger in the requested organization or project scope.</summary>
    public ReportTriggerDto GetTrigger(
        RbacPrincipal principal,
        string organizationId,
        string? projectId,
        string triggerRecordId)
    {
        ArgumentNullException.ThrowIfNull(principal);
        var project = RequireReadScope(principal, organizationId, projectId);
        organizationId = project is null
            ? organizationId
            : RbacService.EffectiveOrganizationId(project);
        var trigger = _store.GetTrigger(organizationId, triggerRecordId)
            ?? throw NotFound("report.trigger.not_found");
        if (project is null)
        {
            if (trigger.ProjectId is not null)
            {
                throw NotFound("report.trigger.not_found");
            }
        }
        else if (!string.Equals(trigger.ProjectId, project.ProjectId, StringComparison.Ordinal))
        {
            throw NotFound("report.trigger.not_found");
        }

        var job = _store.GetGenerationJob(trigger.OrganizationId, trigger.GenerationId)
            ?? throw NotFound("report.generation.not_found");
        return MapTrigger(trigger, job);
    }

    private ReportGenerationTriggerSummaryDto MapTriggerSummary(ReportTriggerRecord trigger) =>
        new(
            trigger.TriggerRecordId,
            trigger.TriggerKey,
            trigger.TriggerKind,
            trigger.SourceType,
            trigger.SourceId,
            trigger.SourceVersion,
            trigger.SourceActionIndex,
            trigger.ProjectId,
            trigger.AuthorityUserId,
            AuthorityDisplayName(trigger.AuthorityUserId),
            trigger.TriggeredAt,
            SourceLink(trigger));

    private ReportTriggerDto MapTrigger(
        ReportTriggerRecord trigger,
        ReportGenerationJobRecord job)
    {
        var outputAvailable = string.Equals(
                job.State,
                ReportingGenerationJobStates.Completed,
                StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(job.OutputArtifactId)
            && job.OutputArtifactVersion is not null;
        var contentUrl = outputAvailable
            ? job.ProjectId is null
                ? $"/api/organizations/{Uri.EscapeDataString(job.OrganizationId)}"
                    + $"/reporting/generations/{Uri.EscapeDataString(job.GenerationId)}/download"
                : $"/api/projects/{Uri.EscapeDataString(job.ProjectId)}"
                    + $"/reporting/generations/{Uri.EscapeDataString(job.GenerationId)}/download"
            : null;
        return new ReportTriggerDto(
            trigger.TriggerRecordId,
            trigger.OrganizationId,
            trigger.ProjectId,
            trigger.ScopeKind,
            trigger.TriggerKey,
            trigger.TriggerKind,
            trigger.SourceType,
            trigger.SourceId,
            trigger.SourceVersion,
            trigger.SourceActionIndex,
            SourceLink(trigger),
            trigger.AuthorityUserId,
            AuthorityDisplayName(trigger.AuthorityUserId),
            trigger.TriggeredAt,
            job.ReportKey,
            job.DefinitionVersion,
            job.TemplateKey,
            job.TemplateVersion,
            job.Format,
            job.GenerationId,
            job.State,
            job.Attempts,
            job.MaxAttempts,
            job.ErrorCode,
            job.CancellationRequested,
            job.SnapshotExpiresAt,
            job.SnapshotExpired,
            job.OutputArtifactId,
            job.OutputArtifactVersion,
            job.OutputSha256,
            outputAvailable,
            contentUrl,
            job.CreatedAt,
            job.CompletedAt,
            trigger.CreatedAt);
    }

    private string? AuthorityDisplayName(string authorityUserId) =>
        _rbac.Store.GetUser(authorityUserId)?.DisplayName;

    private static string? SourceLink(ReportTriggerRecord trigger) =>
        trigger.SourceType switch
        {
            ReportTriggerSourceTypes.OperationsRule =>
                $"/operations/rules?trigger={Uri.EscapeDataString(trigger.SourceId)}",
            ReportTriggerSourceTypes.WorkflowRun =>
                $"/runs/{Uri.EscapeDataString(trigger.SourceId)}",
            _ => null,
        };
}
