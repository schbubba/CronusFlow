using System.Text.Json.Serialization;

namespace CronusFlow.App.Web.Projects;

/// <summary>One project milestone. Dates are all-day in the stored IANA zone.</summary>
public sealed record ProjectMilestoneDto(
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

/// <summary>Creates one open project milestone.</summary>
public sealed record ProjectMilestoneCreateRequestDto(
    string? Title,
    string? Description,
    string? DueDate,
    string? TimeZone);

/// <summary>Changes a project milestone. A null field stays unchanged.</summary>
public sealed record ProjectMilestoneUpdateRequestDto(
    string? Title,
    string? Description,
    string? DueDate,
    string? TimeZone,
    string? Status);

/// <summary>One deliverable target date for a declared workflow output.</summary>
public sealed record ProjectDeliverableTargetDto(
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

/// <summary>Sets a target date for one declared workflow output.</summary>
public sealed record ProjectDeliverableTargetCreateRequestDto(
    string? WorkflowId,
    string? WorkflowVersion,
    string? OutputName,
    string? TargetDate,
    string? TimeZone);

/// <summary>Changes a deliverable target date. A null field stays unchanged.</summary>
public sealed record ProjectDeliverableTargetUpdateRequestDto(
    string? TargetDate,
    string? TimeZone);

/// <summary>A project dated-record error with a stable code.</summary>
public sealed record ProjectDatedRecordErrorDto(
    string Error,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    string? Code = null);
