using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StoryForge.App.Web.Workflows;
using StoryForge.Conductor.Projects;
using StoryForge.Core.Organizations;
using StoryForge.Core.Projects;

namespace StoryForge.App.Web.Projects;

internal sealed record ProjectDatedRecordOperation<T>(
    ProjectDatedWriteOutcome Outcome,
    int StatusCode,
    string? Body,
    string? ETag,
    bool Replayed,
    T? Resource,
    T? Previous,
    Action? Rollback);

/// <summary>
/// Project owner API for milestones, deliverable target dates and their durable
/// idempotency behavior. It never touches calendar.db.
/// </summary>
internal sealed class ProjectDatedRecordApi
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly IProjectStore _projects;
    private readonly IProjectDatedRecordStore _dated;
    private readonly Func<string, string?>? _organizationTimeZone;
    private readonly WorkflowApiService? _workflows;

    public ProjectDatedRecordApi(
        IProjectStore projects,
        IProjectDatedRecordStore dated,
        Func<string, string?>? organizationTimeZone = null,
        WorkflowApiService? workflows = null)
    {
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(dated);
        _projects = projects;
        _dated = dated;
        _organizationTimeZone = organizationTimeZone;
        _workflows = workflows;
    }

    public IReadOnlyList<ProjectMilestoneDto>? ListMilestones(
        string organizationId,
        string projectId,
        int limit = ProjectDatedRecordValidation.MaxListLimit)
    {
        if (!ProjectInScope(organizationId, projectId))
        {
            return null;
        }

        return _dated.ListMilestones(projectId, limit)
            .Select(MilestoneDto)
            .ToArray();
    }

    public IReadOnlyList<ProjectDeliverableTargetDto>? ListDeliverableTargets(
        string organizationId,
        string projectId,
        int limit = ProjectDatedRecordValidation.MaxListLimit)
    {
        if (!ProjectInScope(organizationId, projectId))
        {
            return null;
        }

        return _dated.ListDeliverableTargets(projectId, limit)
            .Select(TargetDto)
            .ToArray();
    }

    public ProjectDatedRecordOperation<ProjectMilestoneRecord> CreateMilestone(
        string organizationId,
        string actorUserId,
        string projectId,
        string? idempotencyKey,
        string path,
        ProjectMilestoneCreateRequestDto request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var key = ProjectDatedRecordValidation.IdempotencyKey(idempotencyKey);
        const string routeKey = "POST milestones";
        var context = Context(
            organizationId,
            actorUserId,
            projectId,
            routeKey,
            key,
            "POST",
            path,
            string.Empty,
            JsonSerializer.Serialize(request, Json));
        var result = _dated.CreateMilestone(
            context,
            new ProjectMilestoneCreateInput(
                request.Title ?? string.Empty,
                request.Description,
                request.DueDate ?? string.Empty,
                request.TimeZone),
            ResolveOrganizationTimeZone(organizationId));
        return Wrap(result);
    }

    public ProjectDatedRecordOperation<ProjectMilestoneRecord> UpdateMilestone(
        string organizationId,
        string actorUserId,
        string projectId,
        string milestoneId,
        string? idempotencyKey,
        string path,
        string? ifMatchHeader,
        ProjectMilestoneUpdateRequestDto request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var key = ProjectDatedRecordValidation.IdempotencyKey(idempotencyKey);
        var routeKey = $"PATCH milestones/{milestoneId}";
        var context = Context(
            organizationId,
            actorUserId,
            projectId,
            routeKey,
            key,
            "PATCH",
            path,
            ifMatchHeader ?? string.Empty,
            JsonSerializer.Serialize(request, Json));
        var result = _dated.UpdateMilestone(
            context,
            milestoneId,
            new ProjectMilestoneUpdateInput(
                request.Title,
                request.Description,
                request.DueDate,
                request.TimeZone,
                request.Status),
            ifMatchHeader);
        return Wrap(result);
    }

    public ProjectDatedRecordOperation<ProjectMilestoneRecord> DeleteMilestone(
        string organizationId,
        string actorUserId,
        string projectId,
        string milestoneId,
        string? idempotencyKey,
        string path,
        string? ifMatchHeader)
    {
        var key = ProjectDatedRecordValidation.IdempotencyKey(idempotencyKey);
        var routeKey = $"DELETE milestones/{milestoneId}";
        var context = Context(
            organizationId,
            actorUserId,
            projectId,
            routeKey,
            key,
            "DELETE",
            path,
            ifMatchHeader ?? string.Empty,
            string.Empty);
        return Wrap(_dated.DeleteMilestone(
            context,
            milestoneId,
            ifMatchHeader));
    }

    public ProjectDatedRecordOperation<ProjectDeliverableTargetRecord> CreateDeliverableTarget(
        string organizationId,
        string actorUserId,
        string projectId,
        string? idempotencyKey,
        string path,
        ProjectDeliverableTargetCreateRequestDto request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var key = ProjectDatedRecordValidation.IdempotencyKey(idempotencyKey);
        const string routeKey = "POST deliverable-targets";
        var context = Context(
            organizationId,
            actorUserId,
            projectId,
            routeKey,
            key,
            "POST",
            path,
            string.Empty,
            JsonSerializer.Serialize(request, Json));
        string? ValidateOutput(ProjectDeliverableTargetCreateInput input)
        {
            if (_workflows is null)
            {
                return "The workflow catalog is not available.";
            }

            var lookup = _workflows.Find(
                organizationId,
                input.WorkflowId,
                input.WorkflowVersion);
            if (lookup.Package is null)
            {
                return $"Workflow '{input.WorkflowId}@{input.WorkflowVersion}' is not available in the active organization's workflow catalog.";
            }

            if (!lookup.Package.Outputs.Any(output =>
                    string.Equals(
                        output.Name,
                        input.OutputName,
                        StringComparison.Ordinal)))
            {
                return $"Workflow '{input.WorkflowId}@{input.WorkflowVersion}' declares no final output named '{input.OutputName}'.";
            }

            return null;
        }

        var result = _dated.CreateDeliverableTarget(
            context,
            new ProjectDeliverableTargetCreateInput(
                request.WorkflowId ?? string.Empty,
                request.WorkflowVersion ?? string.Empty,
                request.OutputName ?? string.Empty,
                request.TargetDate ?? string.Empty,
                request.TimeZone),
            ResolveOrganizationTimeZone(organizationId),
            ValidateOutput);
        return Wrap(result);
    }

    public ProjectDatedRecordOperation<ProjectDeliverableTargetRecord> UpdateDeliverableTarget(
        string organizationId,
        string actorUserId,
        string projectId,
        string targetId,
        string? idempotencyKey,
        string path,
        string? ifMatchHeader,
        ProjectDeliverableTargetUpdateRequestDto request)
    {
        ArgumentNullException.ThrowIfNull(request);
        var key = ProjectDatedRecordValidation.IdempotencyKey(idempotencyKey);
        var routeKey = $"PATCH deliverable-targets/{targetId}";
        var context = Context(
            organizationId,
            actorUserId,
            projectId,
            routeKey,
            key,
            "PATCH",
            path,
            ifMatchHeader ?? string.Empty,
            JsonSerializer.Serialize(request, Json));
        var result = _dated.UpdateDeliverableTarget(
            context,
            targetId,
            new ProjectDeliverableTargetUpdateInput(
                request.TargetDate,
                request.TimeZone),
            ifMatchHeader);
        return Wrap(result);
    }

    public ProjectDatedRecordOperation<ProjectDeliverableTargetRecord> DeleteDeliverableTarget(
        string organizationId,
        string actorUserId,
        string projectId,
        string targetId,
        string? idempotencyKey,
        string path,
        string? ifMatchHeader)
    {
        var key = ProjectDatedRecordValidation.IdempotencyKey(idempotencyKey);
        var routeKey = $"DELETE deliverable-targets/{targetId}";
        var context = Context(
            organizationId,
            actorUserId,
            projectId,
            routeKey,
            key,
            "DELETE",
            path,
            ifMatchHeader ?? string.Empty,
            string.Empty);
        return Wrap(_dated.DeleteDeliverableTarget(
            context,
            targetId,
            ifMatchHeader));
    }

    private bool ProjectInScope(string organizationId, string projectId)
    {
        if (_projects.Get(projectId) is not { } project)
        {
            return false;
        }

        var projectOrganization = string.IsNullOrWhiteSpace(project.OrganizationId)
            ? OrganizationIds.LocalOrganization
            : project.OrganizationId;
        return string.Equals(
            projectOrganization,
            organizationId,
            StringComparison.Ordinal);
    }

    private string ResolveOrganizationTimeZone(string organizationId)
    {
        try
        {
            var zone = _organizationTimeZone?.Invoke(organizationId);
            return ProjectDatedRecordValidation.TimeZoneOrDefault(zone, "UTC");
        }
        catch (ArgumentException)
        {
            return "UTC";
        }
    }

    private static ProjectSubresourceWriteContext Context(
        string organizationId,
        string actorUserId,
        string projectId,
        string routeKey,
        string idempotencyKey,
        string method,
        string path,
        string ifMatch,
        string body) =>
        new(
            organizationId,
            projectId,
            actorUserId,
            routeKey,
            idempotencyKey,
            Fingerprint(
                organizationId,
                projectId,
                method,
                path,
                routeKey,
                ifMatch,
                body));

    private static string Fingerprint(
        string organizationId,
        string projectId,
        string method,
        string path,
        string routeKey,
        string ifMatch,
        string body)
    {
        var canonical = string.Join(
            "\n",
            organizationId,
            projectId,
            $"{method} {path}",
            routeKey,
            ifMatch.Trim(),
            body);
        return Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))
            .ToLowerInvariant();
    }

    private static ProjectDatedRecordOperation<T> Wrap<T>(
        ProjectDatedWriteResult<T> result) =>
        new(
            result.Outcome,
            result.StatusCode,
            result.ResponseJson,
            result.ETag,
            result.Replayed,
            result.Resource,
            result.Previous,
            result.Rollback);

    private static ProjectMilestoneDto MilestoneDto(ProjectMilestoneRecord record) =>
        new(
            record.MilestoneId,
            record.ProjectId,
            record.Title,
            record.Description,
            record.DueDate,
            record.TimeZone,
            record.Status,
            record.CompletedAt,
            record.Version,
            record.CreatedAt,
            record.UpdatedAt);

    private static ProjectDeliverableTargetDto TargetDto(
        ProjectDeliverableTargetRecord record) =>
        new(
            record.DeliverableTargetId,
            record.ProjectId,
            record.WorkflowId,
            record.WorkflowVersion,
            record.OutputName,
            record.TargetDate,
            record.TimeZone,
            record.Version,
            record.CreatedAt,
            record.UpdatedAt);
}
