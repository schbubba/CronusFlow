using StoryForge.Core.Projects;

namespace StoryForge.Conductor.Projects;

/// <summary>
/// A resolved declared workflow output for deliverable target reads. The host
/// supplies this from the active organization's visible workflow catalog.
/// </summary>
public sealed record ProjectDeliverableOutputDescriptor(
    string? SourceStepId,
    bool IsBinary,
    string? SourcePort);

/// <summary>Resolves one visible published workflow output for project owner reads.</summary>
public interface IProjectDeliverableCatalogResolver
{
    ProjectDeliverableOutputDescriptor? Resolve(
        string organizationId,
        string workflowId,
        string workflowVersion,
        string outputName);
}

/// <summary>Named bounded owner read for project milestones.</summary>
public interface IProjectMilestoneCalendarReader
{
    ProjectMilestoneCalendarResult ListMilestoneOccurrences(
        ProjectMilestoneCalendarQuery query);
}

/// <summary>Named bounded owner read for project deliverable target dates.</summary>
public interface IProjectDeliverableCalendarReader
{
    ProjectDeliverableCalendarResult ListDeliverableTargetOccurrences(
        ProjectDeliverableCalendarQuery query);
}

/// <summary>
/// Read-only owner projections for the unified calendar. This class reads the
/// project store directly and never writes calendar.db or any dated owner row.
/// </summary>
public sealed class ProjectDatedRecordCalendarReader :
    IProjectMilestoneCalendarReader,
    IProjectDeliverableCalendarReader
{
    private readonly ProjectStore _store;
    private readonly IProjectDeliverableCatalogResolver _catalog;

    public ProjectDatedRecordCalendarReader(
        ProjectStore store,
        IProjectDeliverableCatalogResolver catalog)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(catalog);
        _store = store;
        _catalog = catalog;
    }

    public ProjectMilestoneCalendarResult ListMilestoneOccurrences(
        ProjectMilestoneCalendarQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        ValidateQuery(
            query.OrganizationId,
            query.PermittedProjectIds,
            query.ProjectId,
            query.FromInclusive,
            query.ToExclusive,
            query.Limit);

        var limit = query.Limit;
        var matches = new List<ProjectMilestoneCalendarOccurrence>();
        var truncated = false;
        foreach (var record in _store.ReadMilestoneOccurrenceCandidates(
                     query.OrganizationId,
                     query.PermittedProjectIds,
                     query.ProjectId,
                     query.FromInclusive,
                     query.ToExclusive))
        {
            var (start, end) = ProjectDatedRecordValidation.LocalDay(
                record.DueDate,
                record.TimeZone);
            if (start >= query.ToExclusive || end <= query.FromInclusive)
            {
                continue;
            }

            if (matches.Count >= limit)
            {
                truncated = true;
                break;
            }

            var status = ProjectDatedRecordValidation.IsBeforeLocalToday(
                record.DueDate,
                record.TimeZone,
                query.AsOf)
                ? "overdue"
                : "scheduled";
            matches.Add(new ProjectMilestoneCalendarOccurrence(
                record.MilestoneId,
                record.ProjectId,
                record.Title,
                record.DueDate,
                record.TimeZone,
                status,
                record.Version));
        }

        return new(matches, truncated);
    }

    public ProjectDeliverableCalendarResult ListDeliverableTargetOccurrences(
        ProjectDeliverableCalendarQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        ValidateQuery(
            query.OrganizationId,
            query.PermittedProjectIds,
            query.ProjectId,
            query.FromInclusive,
            query.ToExclusive,
            query.Limit);

        var limit = query.Limit;
        var matches = new List<ProjectDeliverableCalendarOccurrence>();
        var truncated = false;
        foreach (var record in _store.ReadTargetOccurrenceCandidates(
                     query.OrganizationId,
                     query.PermittedProjectIds,
                     query.ProjectId,
                     query.FromInclusive,
                     query.ToExclusive))
        {
            var (start, end) = ProjectDatedRecordValidation.LocalDay(
                record.TargetDate,
                record.TimeZone);
            if (start >= query.ToExclusive || end <= query.FromInclusive)
            {
                continue;
            }

            if (matches.Count >= limit)
            {
                truncated = true;
                break;
            }

            var descriptor = _catalog.Resolve(
                query.OrganizationId,
                record.WorkflowId,
                record.WorkflowVersion,
                record.OutputName);
            string status;
            if (descriptor is null)
            {
                status = ProjectDeliverableTargetStatuses.Unavailable;
            }
            else if (descriptor.SourceStepId is not null
                     && _store.HasProducedOutput(
                         record.ProjectId,
                         record.WorkflowId,
                         record.WorkflowVersion,
                         descriptor.SourceStepId,
                         descriptor.IsBinary,
                         descriptor.SourcePort))
            {
                status = ProjectDeliverableTargetStatuses.Produced;
            }
            else if (ProjectDatedRecordValidation.IsBeforeLocalToday(
                         record.TargetDate,
                         record.TimeZone,
                         query.AsOf))
            {
                status = ProjectDeliverableTargetStatuses.Overdue;
            }
            else
            {
                status = ProjectDeliverableTargetStatuses.Scheduled;
            }

            matches.Add(new ProjectDeliverableCalendarOccurrence(
                record.DeliverableTargetId,
                record.ProjectId,
                record.WorkflowId,
                record.WorkflowVersion,
                record.OutputName,
                record.TargetDate,
                record.TimeZone,
                status,
                record.Version));
        }

        return new(matches, truncated);
    }

    private static void ValidateQuery(
        string organizationId,
        IReadOnlySet<string> permittedProjectIds,
        string? projectId,
        DateTimeOffset fromInclusive,
        DateTimeOffset toExclusive,
        int limit)
    {
        if (string.IsNullOrWhiteSpace(organizationId))
        {
            throw new ArgumentException(
                "organizationId is required.",
                nameof(organizationId));
        }

        ArgumentNullException.ThrowIfNull(permittedProjectIds);
        if (!string.IsNullOrWhiteSpace(projectId))
        {
            _ = ProjectDatedRecordValidation.Identifier(projectId, "projectId");
        }

        if (toExclusive <= fromInclusive)
        {
            throw new ArgumentException(
                "to must be later than from.",
                nameof(toExclusive));
        }

        if (toExclusive - fromInclusive >
            TimeSpan.FromDays(ProjectDatedRecordValidation.MaxCalendarRangeDays))
        {
            throw new ArgumentException(
                $"The query range must be at most {ProjectDatedRecordValidation.MaxCalendarRangeDays} days.",
                nameof(toExclusive));
        }

        if (limit < 1 || limit > ProjectDatedRecordValidation.MaxListLimit)
        {
            throw new ArgumentException(
                $"limit must be between 1 and {ProjectDatedRecordValidation.MaxListLimit}.",
                nameof(limit));
        }
    }
}
