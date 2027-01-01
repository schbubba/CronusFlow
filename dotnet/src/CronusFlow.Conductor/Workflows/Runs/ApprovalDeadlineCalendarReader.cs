using System.Text.Json;
using CronusFlow.Core.Organizations;

namespace CronusFlow.Conductor.Workflows.Runs;

/// <summary>Bounded owner query for calendar approval deadline occurrences.</summary>
public sealed record ApprovalDeadlineCalendarQuery(
    string OrganizationId,
    IReadOnlyCollection<string> PermittedProjectIds,
    string? ProjectId,
    DateTimeOffset FromInclusive,
    DateTimeOffset ToExclusive,
    DateTimeOffset AsOf,
    int Limit);

/// <summary>One read-only approval deadline occurrence for the calendar.</summary>
public sealed record ApprovalDeadlineOccurrence(
    string ApprovalRoundId,
    string RunId,
    string ProjectId,
    string StepId,
    string WorkflowId,
    string WorkflowVersion,
    DateTimeOffset OpenedAt,
    DateTimeOffset DueAt,
    string TimeZone,
    string Status,
    string Title,
    string DeepLink,
    string SourceType = "approval_deadline");

/// <summary>Bounded approval deadline results with a truncation marker.</summary>
public sealed record ApprovalDeadlineCalendarResult(
    IReadOnlyList<ApprovalDeadlineOccurrence> Items,
    bool Truncated);

/// <summary>
/// Read-only owner contract used by a calendar provider. The host resolves the
/// caller's permitted active project ids before calling this interface.
/// </summary>
public interface IApprovalDeadlineCalendarReader
{
    ApprovalDeadlineCalendarResult ListApprovalDeadlineOccurrences(
        ApprovalDeadlineCalendarQuery query);
}

public partial class WorkflowRunStore : IApprovalDeadlineCalendarReader
{
    public const int MaximumApprovalDeadlineRangeDays = 93;

    public const int MaximumApprovalDeadlineLimit = 500;

    public ApprovalDeadlineCalendarResult ListApprovalDeadlineOccurrences(
        ApprovalDeadlineCalendarQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        ArgumentException.ThrowIfNullOrWhiteSpace(query.OrganizationId);
        ArgumentNullException.ThrowIfNull(query.PermittedProjectIds);
        if (query.FromInclusive >= query.ToExclusive)
        {
            throw new ArgumentException(
                "The approval deadline range must have from before to.",
                nameof(query));
        }

        if (query.ToExclusive - query.FromInclusive
            > TimeSpan.FromDays(MaximumApprovalDeadlineRangeDays))
        {
            throw new ArgumentOutOfRangeException(
                nameof(query),
                $"The approval deadline range must be at most {MaximumApprovalDeadlineRangeDays} days.");
        }

        if (query.Limit is < 1 or > MaximumApprovalDeadlineLimit)
        {
            throw new ArgumentOutOfRangeException(
                nameof(query),
                $"The approval deadline limit must be between 1 and {MaximumApprovalDeadlineLimit}.");
        }

        var permitted = JsonSerializer.Serialize(
            query.PermittedProjectIds
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id.Trim())
                .Distinct(StringComparer.Ordinal)
                .ToArray());
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT r.run_id, r.project_id, r.workflow_id, r.workflow_version,
                   ar.approval_round_id, ar.step_id, ar.opened_at,
                   ar.due_at, ar.time_zone
            FROM approval_rounds ar
            JOIN runs r ON r.run_id = ar.run_id
            JOIN projects p ON p.project_id = r.project_id
            WHERE ar.closed_at IS NULL
              AND ar.due_at IS NOT NULL
              AND ar.due_at >= $from
              AND ar.due_at < $to
              AND p.status = 'active'
              AND COALESCE(NULLIF(trim(p.organization_id), ''), $localOrganization)
                    = $organization
              AND r.project_id IN (SELECT value FROM json_each($permitted))
              AND ($project IS NULL OR r.project_id = $project)
            ORDER BY ar.due_at, ar.approval_round_id
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$from", Timestamp(query.FromInclusive));
        command.Parameters.AddWithValue("$to", Timestamp(query.ToExclusive));
        command.Parameters.AddWithValue("$localOrganization", OrganizationIds.LocalOrganization);
        command.Parameters.AddWithValue("$organization", query.OrganizationId.Trim());
        command.Parameters.AddWithValue("$permitted", permitted);
        command.Parameters.AddWithValue(
            "$project",
            string.IsNullOrWhiteSpace(query.ProjectId)
                ? DBNull.Value
                : query.ProjectId.Trim());
        command.Parameters.AddWithValue("$limit", query.Limit + 1);
        using var reader = command.ExecuteReader();
        var items = new List<ApprovalDeadlineOccurrence>();
        var truncated = false;
        while (reader.Read())
        {
            if (items.Count >= query.Limit)
            {
                truncated = true;
                break;
            }

            var runId = reader.GetString(0);
            var projectId = reader.GetString(1);
            var workflowId = reader.GetString(2);
            var workflowVersion = reader.GetString(3);
            var approvalRoundId = reader.GetString(4);
            var stepId = reader.GetString(5);
            var openedAt = ParseTimestamp(reader.GetString(6));
            var dueAt = ParseTimestamp(reader.GetString(7));
            var timeZone = reader.GetString(8);
            var status = dueAt < query.AsOf ? "overdue" : "pending";
            items.Add(new ApprovalDeadlineOccurrence(
                approvalRoundId,
                runId,
                projectId,
                stepId,
                workflowId,
                workflowVersion,
                openedAt,
                dueAt,
                timeZone,
                status,
                $"Approval needed: {workflowId} {workflowVersion} · {stepId}",
                $"/runs/{Uri.EscapeDataString(runId)}#step-{Uri.EscapeDataString(stepId)}"));
        }

        return new ApprovalDeadlineCalendarResult(items, truncated);
    }
}
