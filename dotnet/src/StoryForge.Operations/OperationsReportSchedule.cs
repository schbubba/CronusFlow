namespace StoryForge.Operations;

/// <summary>One bounded read-only projection of an Operations report schedule.</summary>
public sealed record ReportScheduleOccurrence(
    string OccurrenceKey,
    string RuleId,
    string TriggerId,
    string ReportKey,
    int DefinitionVersion,
    string TemplateKey,
    int TemplateVersion,
    string Format,
    string ScopeKind,
    string? ProjectId,
    DateTimeOffset ScheduledFor,
    string TimeZone,
    string Status,
    string DeepLink,
    string? SourceVersion,
    bool CanEditInOwner,
    string Title);

public sealed record ReportScheduleOccurrenceQuery(
    string OrganizationId,
    DateTimeOffset From,
    DateTimeOffset To,
    string? ProjectId = null,
    DateTimeOffset? AsOf = null,
    int Limit = 200,
    bool HasReportingRead = false,
    bool HasOperationsRulesRead = false,
    bool CanEditInOwner = false,
    Func<string, bool>? IsProjectVisible = null);

public sealed record ReportScheduleOccurrenceResult(
    IReadOnlyList<ReportScheduleOccurrence> Occurrences,
    bool Truncated,
    bool Forbidden);

/// <summary>
/// Read-only owner port for Calendar report-schedule overlays. Operations owns
/// the schedule; the calendar never calculates recurrence or copies rows.
/// </summary>
public interface IOperationsReportScheduleReader
{
    ReportScheduleOccurrenceResult ListReportScheduleOccurrences(
        ReportScheduleOccurrenceQuery query);
}
