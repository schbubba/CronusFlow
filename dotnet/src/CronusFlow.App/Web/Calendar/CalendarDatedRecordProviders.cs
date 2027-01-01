using System.Globalization;
using CronusFlow.App.Security;
using CronusFlow.App.Web.Workflows;
using CronusFlow.Calendar;
using CronusFlow.Conductor.Projects;
using CronusFlow.Conductor.Workflows.Runs;
using CronusFlow.Core.Organizations;
using CronusFlow.Core.Projects;
using CronusFlow.Core.Time;
using CronusFlow.Operations;

namespace CronusFlow.App.Web.Calendar;

/// <summary>
/// Shared permission and project-visibility helpers for the read-only dated
/// overlays. Each provider calls its owning module's bounded read interface;
/// the calendar never opens another module's database.
/// </summary>
internal static class CalendarDatedRecordProviderSupport
{
    public static HashSet<string> PermittedActiveProjectIds(
        RbacService rbac,
        RbacPrincipal principal,
        string organizationId,
        string permission)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        if (!rbac.HasAnyPermission(principal, permission))
        {
            return result;
        }

        foreach (var projectId in rbac.AccessibleProjectIds(principal, permission))
        {
            var project = rbac.GetProject(projectId);
            if (project is null
                || !string.Equals(project.Status, ProjectStatuses.Active, StringComparison.Ordinal)
                || !string.Equals(
                    RbacService.EffectiveOrganizationId(project),
                    organizationId,
                    StringComparison.Ordinal)
                || !rbac.IsProjectVisible(principal, project))
            {
                continue;
            }

            result.Add(projectId);
        }

        return result;
    }

    public static bool CanEditProject(
        RbacService rbac,
        RbacPrincipal principal,
        string projectId) =>
        rbac.HasProjectPermission(principal, projectId, RbacPermissions.ProjectUpdate);

    public static IReadOnlyList<string> ProjectActions(bool canEdit) =>
        canEdit ? [CalendarEntryActions.Open, CalendarEntryActions.EditInOwner] : [CalendarEntryActions.Open];

    public static bool TryParseDate(string value, out DateOnly date) =>
        DateOnly.TryParseExact(
            value,
            "yyyy-MM-dd",
            CultureInfo.InvariantCulture,
            DateTimeStyles.None,
            out date);

    public static DateTimeOffset LocalDayStart(DateOnly date, string timeZone)
    {
        var zone = PlatformTimeZones.Find(timeZone);
        return PlatformTimeZones.ResolveLocal(zone, date.ToDateTime(TimeOnly.MinValue));
    }

    public static bool MatchesProjectFilter(CalendarEntriesContext context, string projectId) =>
        context.ProjectId is null
        || string.Equals(context.ProjectId, projectId, StringComparison.Ordinal);
}

/// <summary>Read-only all-day milestone overlay backed by the project owner read.</summary>
internal sealed class CalendarProjectMilestoneEntryProvider : ICalendarEntryProvider
{
    private readonly IProjectMilestoneCalendarReader _reader;
    private readonly RbacService _rbac;

    public CalendarProjectMilestoneEntryProvider(
        IProjectMilestoneCalendarReader reader,
        RbacService rbac)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(rbac);
        _reader = reader;
        _rbac = rbac;
    }

    public string Source => CalendarEntryTypes.ProjectMilestone;

    public CalendarProviderOutcome Query(
        CalendarEntriesContext context,
        CancellationToken cancellationToken)
    {
        if (!_rbac.HasAnyPermission(context.Principal, RbacPermissions.ProjectRead))
        {
            return CalendarProviderOutcome.Denied(Source);
        }

        var permitted = CalendarDatedRecordProviderSupport.PermittedActiveProjectIds(
            _rbac,
            context.Principal,
            context.OrganizationId,
            RbacPermissions.ProjectRead);
        if (permitted.Count == 0
            || (context.ProjectId is not null && !permitted.Contains(context.ProjectId)))
        {
            return CalendarProviderOutcome.Ok(Source, []);
        }

        var result = _reader.ListMilestoneOccurrences(
            new ProjectMilestoneCalendarQuery(
                context.OrganizationId,
                permitted,
                context.ProjectId,
                context.From,
                context.To,
                context.AsOf,
                Math.Min(
                    ProjectDatedRecordValidation.MaxListLimit,
                    CalendarEntryLimits.MaxEntriesPerSource)));
        var entries = new List<CalendarEntryCandidate>();
        foreach (var item in result.Items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!permitted.Contains(item.ProjectId)
                || !CalendarDatedRecordProviderSupport.MatchesProjectFilter(context, item.ProjectId)
                || !CalendarDatedRecordProviderSupport.TryParseDate(item.DueDate, out var date))
            {
                continue;
            }

            var canEdit = CalendarDatedRecordProviderSupport.CanEditProject(
                _rbac,
                context.Principal,
                item.ProjectId);
            entries.Add(new CalendarEntryCandidate(
                new PlatformCalendarEntryDto(
                    CalendarEntryIds.Create(CalendarEntryTypes.ProjectMilestone, item.MilestoneId),
                    CalendarEntryTypes.ProjectMilestone,
                    new PlatformCalendarEntriesSourceDto(
                        CalendarEntryTypes.ProjectMilestone,
                        item.MilestoneId,
                        ProjectId: item.ProjectId),
                    item.Title,
                    StartAt: null,
                    EndAt: null,
                    PointInTime: false,
                    AllDay: true,
                    StartDate: date,
                    EndDateExclusive: date.AddDays(1),
                    item.TimeZone,
                    item.Status,
                    CalendarEntryTypes.ProjectMilestone,
                    "details",
                    $"/projects/{Uri.EscapeDataString(item.ProjectId)}#project-milestones",
                    EditableInCalendar: false,
                    CalendarDatedRecordProviderSupport.ProjectActions(canEdit),
                    item.Version),
                CalendarDatedRecordProviderSupport.LocalDayStart(date, item.TimeZone)));
        }

        return CalendarProviderOutcome.Ok(Source, entries, result.Truncated);
    }
}

/// <summary>Read-only all-day deliverable target overlay backed by the project owner read.</summary>
internal sealed class CalendarProjectDeliverableEntryProvider : ICalendarEntryProvider
{
    private readonly IProjectDeliverableCalendarReader _reader;
    private readonly RbacService _rbac;

    public CalendarProjectDeliverableEntryProvider(
        IProjectDeliverableCalendarReader reader,
        RbacService rbac)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(rbac);
        _reader = reader;
        _rbac = rbac;
    }

    public string Source => CalendarEntryTypes.ProjectDeliverable;

    public CalendarProviderOutcome Query(
        CalendarEntriesContext context,
        CancellationToken cancellationToken)
    {
        if (!_rbac.HasAnyPermission(context.Principal, RbacPermissions.ProjectRead))
        {
            return CalendarProviderOutcome.Denied(Source);
        }

        var permitted = CalendarDatedRecordProviderSupport.PermittedActiveProjectIds(
            _rbac,
            context.Principal,
            context.OrganizationId,
            RbacPermissions.ProjectRead);
        if (permitted.Count == 0
            || (context.ProjectId is not null && !permitted.Contains(context.ProjectId)))
        {
            return CalendarProviderOutcome.Ok(Source, []);
        }

        var result = _reader.ListDeliverableTargetOccurrences(
            new ProjectDeliverableCalendarQuery(
                context.OrganizationId,
                permitted,
                context.ProjectId,
                context.From,
                context.To,
                context.AsOf,
                Math.Min(
                    ProjectDatedRecordValidation.MaxListLimit,
                    CalendarEntryLimits.MaxEntriesPerSource)));
        var entries = new List<CalendarEntryCandidate>();
        foreach (var item in result.Items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!permitted.Contains(item.ProjectId)
                || !CalendarDatedRecordProviderSupport.MatchesProjectFilter(context, item.ProjectId)
                || !CalendarDatedRecordProviderSupport.TryParseDate(item.TargetDate, out var date))
            {
                continue;
            }

            var canEdit = CalendarDatedRecordProviderSupport.CanEditProject(
                _rbac,
                context.Principal,
                item.ProjectId);
            entries.Add(new CalendarEntryCandidate(
                new PlatformCalendarEntryDto(
                    CalendarEntryIds.Create(
                        CalendarEntryTypes.ProjectDeliverable,
                        item.DeliverableTargetId),
                    CalendarEntryTypes.ProjectDeliverable,
                    new PlatformCalendarEntriesSourceDto(
                        CalendarEntryTypes.ProjectDeliverable,
                        item.DeliverableTargetId,
                        ProjectId: item.ProjectId),
                    item.OutputName,
                    StartAt: null,
                    EndAt: null,
                    PointInTime: false,
                    AllDay: true,
                    StartDate: date,
                    EndDateExclusive: date.AddDays(1),
                    item.TimeZone,
                    item.Status,
                    CalendarEntryTypes.ProjectDeliverable,
                    "details",
                    $"/projects/{Uri.EscapeDataString(item.ProjectId)}#project-deliverables",
                    EditableInCalendar: false,
                    CalendarDatedRecordProviderSupport.ProjectActions(canEdit),
                    item.Version),
                CalendarDatedRecordProviderSupport.LocalDayStart(date, item.TimeZone)));
        }

        return CalendarProviderOutcome.Ok(Source, entries, result.Truncated);
    }
}

/// <summary>Read-only approval deadline point overlay backed by the Conductor owner read.</summary>
internal sealed class CalendarApprovalDeadlineEntryProvider : ICalendarEntryProvider
{
    private readonly IApprovalDeadlineCalendarReader _reader;
    private readonly RbacService _rbac;

    public CalendarApprovalDeadlineEntryProvider(
        IApprovalDeadlineCalendarReader reader,
        RbacService rbac)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(rbac);
        _reader = reader;
        _rbac = rbac;
    }

    public string Source => CalendarEntryTypes.ApprovalDeadline;

    public CalendarProviderOutcome Query(
        CalendarEntriesContext context,
        CancellationToken cancellationToken)
    {
        if (!_rbac.HasAnyPermission(context.Principal, RbacPermissions.ProjectRead))
        {
            return CalendarProviderOutcome.Denied(Source);
        }

        var permitted = CalendarDatedRecordProviderSupport.PermittedActiveProjectIds(
            _rbac,
            context.Principal,
            context.OrganizationId,
            RbacPermissions.ProjectRead);
        if (permitted.Count == 0
            || (context.ProjectId is not null && !permitted.Contains(context.ProjectId)))
        {
            return CalendarProviderOutcome.Ok(Source, []);
        }

        var result = _reader.ListApprovalDeadlineOccurrences(
            new ApprovalDeadlineCalendarQuery(
                context.OrganizationId,
                permitted,
                context.ProjectId,
                context.From,
                context.To,
                context.AsOf,
                Math.Min(
                    WorkflowRunStore.MaximumApprovalDeadlineLimit,
                    CalendarEntryLimits.MaxEntriesPerSource)));
        var entries = new List<CalendarEntryCandidate>();
        foreach (var item in result.Items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!permitted.Contains(item.ProjectId)
                || !CalendarDatedRecordProviderSupport.MatchesProjectFilter(context, item.ProjectId))
            {
                continue;
            }

            var due = item.DueAt.ToUniversalTime();
            entries.Add(new CalendarEntryCandidate(
                new PlatformCalendarEntryDto(
                    CalendarEntryIds.Create(
                        CalendarEntryTypes.ApprovalDeadline,
                        item.ApprovalRoundId),
                    CalendarEntryTypes.ApprovalDeadline,
                    new PlatformCalendarEntriesSourceDto(
                        CalendarEntryTypes.ApprovalDeadline,
                        item.ApprovalRoundId,
                        ProjectId: item.ProjectId),
                    item.Title,
                    due,
                    due,
                    PointInTime: true,
                    AllDay: false,
                    StartDate: null,
                    EndDateExclusive: null,
                    string.IsNullOrWhiteSpace(item.TimeZone) ? "UTC" : item.TimeZone,
                    item.Status,
                    CalendarEntryTypes.ApprovalDeadline,
                    "details",
                    item.DeepLink,
                    EditableInCalendar: false,
                    [CalendarEntryActions.Open],
                    SourceVersion: null),
                due));
        }

        return CalendarProviderOutcome.Ok(Source, entries, result.Truncated);
    }
}

/// <summary>
/// Read-only report schedule occurrence overlay backed by the Operations
/// schedule owner. It requires both Operations rule-read and Reporting-read.
/// </summary>
internal sealed class CalendarReportScheduleEntryProvider : ICalendarEntryProvider
{
    private readonly IOperationsReportScheduleReader _reader;
    private readonly RbacService _rbac;

    public CalendarReportScheduleEntryProvider(
        IOperationsReportScheduleReader reader,
        RbacService rbac)
    {
        ArgumentNullException.ThrowIfNull(reader);
        ArgumentNullException.ThrowIfNull(rbac);
        _reader = reader;
        _rbac = rbac;
    }

    public string Source => CalendarEntryTypes.ReportSchedule;

    public CalendarProviderOutcome Query(
        CalendarEntriesContext context,
        CancellationToken cancellationToken)
    {
        var hasReportingRead = _rbac.HasAnyPermission(
            context.Principal,
            RbacPermissions.ReportingRead);
        var hasOperationsRulesRead = _rbac.HasAnyPermission(
            context.Principal,
            RbacPermissions.OperationsRulesRead);
        if (!hasReportingRead || !hasOperationsRulesRead)
        {
            return CalendarProviderOutcome.Denied(Source);
        }

        var permittedProjects = CalendarDatedRecordProviderSupport.PermittedActiveProjectIds(
            _rbac,
            context.Principal,
            context.OrganizationId,
            RbacPermissions.ProjectRead);
        if (context.ProjectId is not null && !permittedProjects.Contains(context.ProjectId))
        {
            return CalendarProviderOutcome.Ok(Source, []);
        }

        var result = _reader.ListReportScheduleOccurrences(
            new ReportScheduleOccurrenceQuery(
                context.OrganizationId,
                context.From,
                context.To,
                ProjectId: context.ProjectId,
                AsOf: context.AsOf,
                Limit: CalendarEntryLimits.MaxEntriesPerSource,
                HasReportingRead: hasReportingRead,
                HasOperationsRulesRead: hasOperationsRulesRead,
                CanEditInOwner: _rbac.HasAnyPermission(
                    context.Principal,
                    RbacPermissions.OperationsRulesManage),
                IsProjectVisible: projectId => permittedProjects.Contains(projectId)));
        if (result.Forbidden)
        {
            return CalendarProviderOutcome.Denied(Source);
        }

        var entries = new List<CalendarEntryCandidate>();
        foreach (var item in result.Occurrences)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item.ProjectId is not null
                && (!permittedProjects.Contains(item.ProjectId)
                    || !CalendarDatedRecordProviderSupport.MatchesProjectFilter(
                        context,
                        item.ProjectId)))
            {
                continue;
            }

            if (context.ProjectId is not null && item.ProjectId is null)
            {
                continue;
            }

            var scheduled = item.ScheduledFor.ToUniversalTime();
            var actions = new List<string> { CalendarEntryActions.Open };
            if (item.CanEditInOwner)
            {
                actions.Add(CalendarEntryActions.EditInOwner);
            }

            int? sourceVersion = null;
            if (int.TryParse(
                    item.SourceVersion,
                    NumberStyles.None,
                    CultureInfo.InvariantCulture,
                    out var parsedVersion))
            {
                sourceVersion = parsedVersion;
            }

            entries.Add(new CalendarEntryCandidate(
                new PlatformCalendarEntryDto(
                    CalendarEntryIds.Create(
                        CalendarEntryTypes.ReportSchedule,
                        item.TriggerId,
                        item.OccurrenceKey),
                    CalendarEntryTypes.ReportSchedule,
                    new PlatformCalendarEntriesSourceDto(
                        CalendarEntryTypes.ReportSchedule,
                        item.TriggerId,
                        ProjectId: item.ProjectId),
                    item.Title,
                    scheduled,
                    scheduled,
                    PointInTime: true,
                    AllDay: false,
                    StartDate: null,
                    EndDateExclusive: null,
                    string.IsNullOrWhiteSpace(item.TimeZone) ? "UTC" : item.TimeZone,
                    item.Status,
                    CalendarEntryTypes.ReportSchedule,
                    "details",
                    item.DeepLink,
                    EditableInCalendar: false,
                    actions,
                    sourceVersion),
                scheduled));
        }

        return CalendarProviderOutcome.Ok(Source, entries, result.Truncated);
    }
}

/// <summary>
/// Resolves a declared deliverable output in the visible workflow catalog and
/// returns the owner read descriptor without exposing package contents.
/// </summary>
internal sealed class WorkflowProjectDeliverableCatalogResolver :
    IProjectDeliverableCatalogResolver
{
    private readonly WorkflowApiService _workflows;

    public WorkflowProjectDeliverableCatalogResolver(WorkflowApiService workflows)
    {
        ArgumentNullException.ThrowIfNull(workflows);
        _workflows = workflows;
    }

    public ProjectDeliverableOutputDescriptor? Resolve(
        string organizationId,
        string workflowId,
        string workflowVersion,
        string outputName)
    {
        var package = _workflows.Find(organizationId, workflowId, workflowVersion).Package;
        if (package is null)
        {
            return null;
        }

        var output = package.Outputs.FirstOrDefault(candidate =>
            string.Equals(candidate.Name, outputName, StringComparison.Ordinal));
        if (output is null)
        {
            return null;
        }

        string? sourceStepId = null;
        string? sourcePort = null;
        var dot = output.From.IndexOf('.');
        if (dot > 0)
        {
            var source = output.From[..dot];
            sourcePort = dot < output.From.Length - 1 ? output.From[(dot + 1)..] : null;
            if (!string.Equals(source, "inputs", StringComparison.Ordinal))
            {
                sourceStepId = source;
            }
        }

        var isBinary = package.Models.Any(model =>
            string.Equals(model.Path, output.Model, StringComparison.Ordinal)
            && string.Equals(model.Kind, "binary", StringComparison.Ordinal));
        return new ProjectDeliverableOutputDescriptor(sourceStepId, isBinary, sourcePort);
    }
}
