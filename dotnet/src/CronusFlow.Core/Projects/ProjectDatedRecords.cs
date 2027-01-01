using System.Globalization;
using CronusFlow.Core.Time;

namespace CronusFlow.Core.Projects;

/// <summary>The states a project milestone can be in.</summary>
public static class ProjectMilestoneStatuses
{
    public const string Open = "open";
    public const string Completed = "completed";
    public const string Cancelled = "cancelled";

    public static bool IsValid(string? value) =>
        value is Open or Completed or Cancelled;

    public static bool IsTerminal(string? value) =>
        value is Completed or Cancelled;
}

/// <summary>Computed statuses for a deliverable target in the calendar owner read.</summary>
public static class ProjectDeliverableTargetStatuses
{
    public const string Scheduled = "scheduled";
    public const string Overdue = "overdue";
    public const string Produced = "produced";
    public const string Unavailable = "unavailable";
}

/// <summary>Opaque ids for project dated records.</summary>
public static class ProjectDatedRecordIds
{
    public static string NewMilestone() => $"ms_{Guid.NewGuid():N}";

    public static string NewDeliverableTarget() => $"pdt_{Guid.NewGuid():N}";
}

/// <summary>Strong validators for project dated record writes.</summary>
public static class ProjectDatedRecordEtags
{
    public static string For(string resourceId, int version) =>
        $"\"{resourceId}-v{version}\"";

    /// <summary>
    /// A write requires If-Match. The value must name the current state; "*"
    /// matches any existing record. Weak prefixes are accepted as a client
    /// courtesy, but stored validators are strong.
    /// </summary>
    public static bool MatchesIfMatch(string? header, string etag)
    {
        if (string.IsNullOrWhiteSpace(header))
        {
            return false;
        }

        return header
            .Split(',', StringSplitOptions.RemoveEmptyEntries)
            .Select(value => value.Trim())
            .Select(value => value.StartsWith("W/", StringComparison.Ordinal)
                ? value[2..].Trim()
                : value)
            .Any(value =>
                value == "*" || string.Equals(value, etag, StringComparison.Ordinal));
    }
}

/// <summary>Checks dates, time zones and safe fields for project dated records.</summary>
public static class ProjectDatedRecordValidation
{
    public const int MaxTitleLength = 200;
    public const int MaxDescriptionLength = 1000;
    public const int MaxIdentifierLength = 200;
    public const int MaxListLimit = 500;
    public const int MaxCalendarRangeDays = 93;
    public const int MaxIdempotencyKeyLength = 200;

    private static readonly DateOnly MinDate = new(1900, 1, 1);
    private static readonly DateOnly MaxDate = new(2100, 12, 31);

    public static string Title(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException("A milestone title is required.", nameof(value));
        }

        var trimmed = value.Trim();
        if (trimmed.Length > MaxTitleLength)
        {
            throw new ArgumentException(
                $"A milestone title can have at most {MaxTitleLength} characters.",
                nameof(value));
        }

        if (trimmed.Any(char.IsControl))
        {
            throw new ArgumentException(
                "A milestone title must not contain control characters.",
                nameof(value));
        }

        return trimmed;
    }

    public static string? Description(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        if (trimmed.Length > MaxDescriptionLength)
        {
            throw new ArgumentException(
                $"A milestone description can have at most {MaxDescriptionLength} characters.",
                nameof(value));
        }

        if (trimmed.Any(character => char.IsControl(character)
            && character is not '\n' and not '\r' and not '\t'))
        {
            throw new ArgumentException(
                "A milestone description must not contain control characters.",
                nameof(value));
        }

        return trimmed;
    }

    public static string Date(string? value, string parameterName = "date")
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"{parameterName} is required.", parameterName);
        }

        var trimmed = value.Trim();
        if (!DateOnly.TryParseExact(
                trimmed,
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var date))
        {
            throw new ArgumentException(
                $"{parameterName} must be a real date in YYYY-MM-DD form.",
                parameterName);
        }

        if (date < MinDate || date > MaxDate)
        {
            throw new ArgumentException(
                $"{parameterName} must be between 1900-01-01 and 2100-12-31.",
                parameterName);
        }

        return date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
    }

    public static DateOnly ParseDate(string value) =>
        DateOnly.ParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string TimeZoneOrDefault(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return PlatformTimeZones.RequireIana(
                string.IsNullOrWhiteSpace(fallback)
                    ? PlatformTimeZones.Default
                    : fallback);
        }

        return PlatformTimeZones.RequireIana(value);
    }

    public static string TimeZone(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException(
                "timeZone must be an IANA time zone name.",
                nameof(value));
        }

        return PlatformTimeZones.RequireIana(value);
    }

    public static string Status(string? value)
    {
        if (!ProjectMilestoneStatuses.IsValid(value))
        {
            throw new ArgumentException(
                "Milestone status must be 'open', 'completed' or 'cancelled'.",
                nameof(value));
        }

        return value!;
    }

    public static string Identifier(string? value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"{parameterName} is required.", parameterName);
        }

        var trimmed = value.Trim();
        if (trimmed.Length > MaxIdentifierLength)
        {
            throw new ArgumentException(
                $"{parameterName} can have at most {MaxIdentifierLength} characters.",
                parameterName);
        }

        if (trimmed.Any(char.IsControl))
        {
            throw new ArgumentException(
                $"{parameterName} must not contain control characters.",
                parameterName);
        }

        return trimmed;
    }

    public static string IdempotencyKey(string? value)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed)
            || trimmed.Length > MaxIdempotencyKeyLength
            || trimmed.Any(character => char.IsControl(character)))
        {
            throw new ArgumentException(
                $"Idempotency-Key must be 1-{MaxIdempotencyKeyLength} printable characters.",
                nameof(value));
        }

        return trimmed;
    }

    public static int Limit(int limit) => Math.Clamp(limit, 1, MaxListLimit);

    public static bool IsBeforeLocalToday(
        string date,
        string timeZone,
        DateTimeOffset asOf)
    {
        var localDate = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(
                    asOf.ToUniversalTime(),
                    PlatformTimeZones.Find(timeZone))
                .DateTime);
        return ParseDate(date) < localDate;
    }

    public static (DateTimeOffset Start, DateTimeOffset EndExclusive) LocalDay(
        string date,
        string timeZone)
    {
        var zone = PlatformTimeZones.Find(timeZone);
        var start = PlatformTimeZones.ResolveLocal(zone, ParseDate(date), 0);
        var end = PlatformTimeZones.ResolveLocal(zone, ParseDate(date).AddDays(1), 0);
        return (start, end);
    }
}

/// <summary>One project milestone. Dates are all-day values in the stored zone.</summary>
public sealed record ProjectMilestoneRecord(
    string MilestoneId,
    string ProjectId,
    string Title,
    string? Description,
    string DueDate,
    string TimeZone,
    string Status,
    DateTimeOffset? CompletedAt,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>One deliverable target date attached to a declared workflow output.</summary>
public sealed record ProjectDeliverableTargetRecord(
    string DeliverableTargetId,
    string ProjectId,
    string WorkflowId,
    string WorkflowVersion,
    string OutputName,
    string TargetDate,
    string TimeZone,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>Fields needed to create one open milestone.</summary>
public sealed record ProjectMilestoneCreateInput(
    string Title,
    string? Description,
    string DueDate,
    string? TimeZone);

/// <summary>Fields needed to change a milestone. Null leaves a field unchanged.</summary>
public sealed record ProjectMilestoneUpdateInput(
    string? Title,
    string? Description,
    string? DueDate,
    string? TimeZone,
    string? Status);

/// <summary>Fields needed to create one deliverable target.</summary>
public sealed record ProjectDeliverableTargetCreateInput(
    string WorkflowId,
    string WorkflowVersion,
    string OutputName,
    string TargetDate,
    string? TimeZone);

/// <summary>Fields needed to change a deliverable target.</summary>
public sealed record ProjectDeliverableTargetUpdateInput(
    string? TargetDate,
    string? TimeZone);

/// <summary>The idempotency and ownership scope of one dated-record write.</summary>
public sealed record ProjectSubresourceWriteContext(
    string OrganizationId,
    string ProjectId,
    string ActorUserId,
    string RouteKey,
    string IdempotencyKey,
    string RequestFingerprint);

/// <summary>Controlled outcomes of a durable project subresource write.</summary>
public enum ProjectDatedWriteOutcome
{
    Success,
    Replayed,
    NotFound,
    ArchivedProject,
    PreconditionRequired,
    PreconditionFailed,
    IdempotencyConflict,
    DuplicateTarget,
    LimitReached,
}

/// <summary>
/// The committed record or a controlled refusal. Replayed responses carry the
/// original status, body and ETag without repeating the mutation or audit.
/// </summary>
public sealed record ProjectDatedWriteResult<T>(
    ProjectDatedWriteOutcome Outcome,
    T? Resource,
    T? Previous,
    int StatusCode,
    string? ResponseJson,
    string? ETag,
    bool Replayed,
    Action? Rollback);

/// <summary>
/// Durable owner operations for project milestones, deliverable targets and
/// their operational idempotency records in <c>runs.db</c>.
/// </summary>
public interface IProjectDatedRecordStore
{
    IReadOnlyList<ProjectMilestoneRecord> ListMilestones(
        string projectId,
        int limit = ProjectDatedRecordValidation.MaxListLimit);

    IReadOnlyList<ProjectDeliverableTargetRecord> ListDeliverableTargets(
        string projectId,
        int limit = ProjectDatedRecordValidation.MaxListLimit);

    ProjectDatedWriteResult<ProjectMilestoneRecord> CreateMilestone(
        ProjectSubresourceWriteContext context,
        ProjectMilestoneCreateInput input,
        string defaultTimeZone);

    ProjectDatedWriteResult<ProjectMilestoneRecord> UpdateMilestone(
        ProjectSubresourceWriteContext context,
        string milestoneId,
        ProjectMilestoneUpdateInput input,
        string? ifMatchHeader);

    ProjectDatedWriteResult<ProjectMilestoneRecord> DeleteMilestone(
        ProjectSubresourceWriteContext context,
        string milestoneId,
        string? ifMatchHeader);

    ProjectDatedWriteResult<ProjectDeliverableTargetRecord> CreateDeliverableTarget(
        ProjectSubresourceWriteContext context,
        ProjectDeliverableTargetCreateInput input,
        string defaultTimeZone,
        Func<ProjectDeliverableTargetCreateInput, string?>? validateOutput = null);

    ProjectDatedWriteResult<ProjectDeliverableTargetRecord> UpdateDeliverableTarget(
        ProjectSubresourceWriteContext context,
        string targetId,
        ProjectDeliverableTargetUpdateInput input,
        string? ifMatchHeader);

    ProjectDatedWriteResult<ProjectDeliverableTargetRecord> DeleteDeliverableTarget(
        ProjectSubresourceWriteContext context,
        string targetId,
        string? ifMatchHeader);

    int PurgeExpiredIdempotency(DateTimeOffset cutoff, int batchSize = 500);

    int PurgeOrganization(string organizationId);
}

/// <summary>Bounded query for project milestone calendar occurrences.</summary>
public sealed record ProjectMilestoneCalendarQuery(
    string OrganizationId,
    IReadOnlySet<string> PermittedProjectIds,
    string? ProjectId,
    DateTimeOffset FromInclusive,
    DateTimeOffset ToExclusive,
    DateTimeOffset AsOf,
    int Limit);

/// <summary>One milestone occurrence for the calendar owner read.</summary>
public sealed record ProjectMilestoneCalendarOccurrence(
    string MilestoneId,
    string ProjectId,
    string Title,
    string DueDate,
    string TimeZone,
    string Status,
    int Version);

/// <summary>Bounded milestone calendar read result.</summary>
public sealed record ProjectMilestoneCalendarResult(
    IReadOnlyList<ProjectMilestoneCalendarOccurrence> Items,
    bool Truncated);

/// <summary>Bounded query for project deliverable target calendar occurrences.</summary>
public sealed record ProjectDeliverableCalendarQuery(
    string OrganizationId,
    IReadOnlySet<string> PermittedProjectIds,
    string? ProjectId,
    DateTimeOffset FromInclusive,
    DateTimeOffset ToExclusive,
    DateTimeOffset AsOf,
    int Limit);

/// <summary>One deliverable target occurrence for the calendar owner read.</summary>
public sealed record ProjectDeliverableCalendarOccurrence(
    string DeliverableTargetId,
    string ProjectId,
    string WorkflowId,
    string WorkflowVersion,
    string OutputName,
    string TargetDate,
    string TimeZone,
    string Status,
    int Version);

/// <summary>Bounded deliverable target calendar read result.</summary>
public sealed record ProjectDeliverableCalendarResult(
    IReadOnlyList<ProjectDeliverableCalendarOccurrence> Items,
    bool Truncated);
