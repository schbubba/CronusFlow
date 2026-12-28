using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web.Workflows;
using StoryForge.Core.Organizations;
using StoryForge.Core.Projects;
using StoryForge.Core.Users;

namespace StoryForge.App.Web.Projects;

/// <summary>
/// Project owner routes for milestones and deliverable target dates. Writes
/// require project.update, Idempotency-Key and If-Match, and record mandatory
/// audit with row rollback on failure.
/// </summary>
internal static class ProjectDatedRecordEndpoints
{
    private const string IdempotencyHeader = "Idempotency-Key";
    private const string ReplayHeader = "Idempotency-Replayed";

    public static void Map(
        WebApplication app,
        ProjectDatedRecordApi dated,
        AuditTrail? audit = null,
        RbacService? rbac = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(dated);

        app.MapGet(
            "/api/projects/{projectId}/milestones",
            (string projectId, int? limit, HttpContext context) =>
            {
                if (!TryResolveScope(context, rbac, out var organizationId, out _, out var error))
                {
                    return error!;
                }

                var records = dated.ListMilestones(
                    organizationId,
                    projectId,
                    limit ?? ProjectDatedRecordValidation.MaxListLimit);
                return records is null
                    ? ProjectNotFound(projectId)
                    : Results.Ok(records);
            });

        app.MapPost(
            "/api/projects/{projectId}/milestones",
            (string projectId, ProjectMilestoneCreateRequestDto request, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                if (!TryResolveScope(context, rbac, out var organizationId, out var actorId, out var error))
                {
                    return error!;
                }

                if (RequireIdempotencyKey(context, out var key) is { } keyError)
                {
                    return keyError;
                }

                try
                {
                    var result = dated.CreateMilestone(
                        organizationId,
                        actorId,
                        projectId,
                        key,
                        context.Request.Path.Value ?? string.Empty,
                        request);
                    return CompleteMilestone(
                        context,
                        audit,
                        result,
                        isCreate: true,
                        projectId);
                }
                catch (ArgumentException exception)
                {
                    return BadRequest(context, exception.Message, "project.validation_failed");
                }
            })
            .WithMetadata(new RequiredScope("run"));

        app.MapPatch(
            "/api/projects/{projectId}/milestones/{milestoneId}",
            (
                string projectId,
                string milestoneId,
                ProjectMilestoneUpdateRequestDto request,
                HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                if (!TryResolveScope(context, rbac, out var organizationId, out var actorId, out var error))
                {
                    return error!;
                }

                if (RequireIdempotencyKey(context, out var key) is { } keyError)
                {
                    return keyError;
                }

                try
                {
                    var result = dated.UpdateMilestone(
                        organizationId,
                        actorId,
                        projectId,
                        milestoneId,
                        key,
                        context.Request.Path.Value ?? string.Empty,
                        context.Request.Headers.IfMatch.ToString(),
                        request);
                    return CompleteMilestone(
                        context,
                        audit,
                        result,
                        isCreate: false,
                        projectId);
                }
                catch (ArgumentException exception)
                {
                    return BadRequest(context, exception.Message, "project.validation_failed");
                }
            })
            .WithMetadata(new RequiredScope("run"));

        app.MapDelete(
            "/api/projects/{projectId}/milestones/{milestoneId}",
            (string projectId, string milestoneId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                if (!TryResolveScope(context, rbac, out var organizationId, out var actorId, out var error))
                {
                    return error!;
                }

                if (RequireIdempotencyKey(context, out var key) is { } keyError)
                {
                    return keyError;
                }

                try
                {
                    var result = dated.DeleteMilestone(
                        organizationId,
                        actorId,
                        projectId,
                        milestoneId,
                        key,
                        context.Request.Path.Value ?? string.Empty,
                        context.Request.Headers.IfMatch.ToString());
                    return CompleteMilestoneDelete(context, audit, result, projectId);
                }
                catch (ArgumentException exception)
                {
                    return BadRequest(context, exception.Message, "project.validation_failed");
                }
            })
            .WithMetadata(new RequiredScope("run"));

        app.MapGet(
            "/api/projects/{projectId}/deliverable-targets",
            (string projectId, int? limit, HttpContext context) =>
            {
                if (!TryResolveScope(context, rbac, out var organizationId, out _, out var error))
                {
                    return error!;
                }

                var records = dated.ListDeliverableTargets(
                    organizationId,
                    projectId,
                    limit ?? ProjectDatedRecordValidation.MaxListLimit);
                return records is null
                    ? ProjectNotFound(projectId)
                    : Results.Ok(records);
            });

        app.MapPost(
            "/api/projects/{projectId}/deliverable-targets",
            (
                string projectId,
                ProjectDeliverableTargetCreateRequestDto request,
                HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                if (!TryResolveScope(context, rbac, out var organizationId, out var actorId, out var error))
                {
                    return error!;
                }

                if (RequireIdempotencyKey(context, out var key) is { } keyError)
                {
                    return keyError;
                }

                try
                {
                    var result = dated.CreateDeliverableTarget(
                        organizationId,
                        actorId,
                        projectId,
                        key,
                        context.Request.Path.Value ?? string.Empty,
                        request);
                    return CompleteTarget(context, audit, result, projectId);
                }
                catch (ArgumentException exception)
                {
                    return BadRequest(context, exception.Message, "project.validation_failed");
                }
            })
            .WithMetadata(new RequiredScope("run"));

        app.MapPatch(
            "/api/projects/{projectId}/deliverable-targets/{targetId}",
            (
                string projectId,
                string targetId,
                ProjectDeliverableTargetUpdateRequestDto request,
                HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                if (!TryResolveScope(context, rbac, out var organizationId, out var actorId, out var error))
                {
                    return error!;
                }

                if (RequireIdempotencyKey(context, out var key) is { } keyError)
                {
                    return keyError;
                }

                try
                {
                    var result = dated.UpdateDeliverableTarget(
                        organizationId,
                        actorId,
                        projectId,
                        targetId,
                        key,
                        context.Request.Path.Value ?? string.Empty,
                        context.Request.Headers.IfMatch.ToString(),
                        request);
                    return CompleteTarget(context, audit, result, projectId);
                }
                catch (ArgumentException exception)
                {
                    return BadRequest(context, exception.Message, "project.validation_failed");
                }
            })
            .WithMetadata(new RequiredScope("run"));

        app.MapDelete(
            "/api/projects/{projectId}/deliverable-targets/{targetId}",
            (string projectId, string targetId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                if (!TryResolveScope(context, rbac, out var organizationId, out var actorId, out var error))
                {
                    return error!;
                }

                if (RequireIdempotencyKey(context, out var key) is { } keyError)
                {
                    return keyError;
                }

                try
                {
                    var result = dated.DeleteDeliverableTarget(
                        organizationId,
                        actorId,
                        projectId,
                        targetId,
                        key,
                        context.Request.Path.Value ?? string.Empty,
                        context.Request.Headers.IfMatch.ToString());
                    return CompleteTargetDelete(context, audit, result, projectId);
                }
                catch (ArgumentException exception)
                {
                    return BadRequest(context, exception.Message, "project.validation_failed");
                }
            })
            .WithMetadata(new RequiredScope("run"));
    }

    private static IResult CompleteMilestone(
        HttpContext context,
        AuditTrail? audit,
        ProjectDatedRecordOperation<ProjectMilestoneRecord> result,
        bool isCreate,
        string projectId)
    {
        if (result.Replayed)
        {
            return Replayed(context, result);
        }

        if (result.Outcome != ProjectDatedWriteOutcome.Success)
        {
            return OutcomeProblem(context, result.Outcome, "milestone", projectId);
        }

        var record = result.Resource!;
        if (isCreate)
        {
            AuditEndpointSupport.Record(
                context,
                audit,
                "project.milestone.created",
                "projects",
                "create",
                "success",
                "info",
                "project_milestone",
                record.MilestoneId,
                new
                {
                    projectId,
                    milestoneId = record.MilestoneId,
                    status = record.Status,
                    hasDueDate = !string.IsNullOrWhiteSpace(record.DueDate),
                    version = record.Version,
                    changedFields = new[] { "title", "description", "dueDate", "timeZone", "status" },
                },
                rollback: result.Rollback);
        }
        else
        {
            AuditEndpointSupport.Record(
                context,
                audit,
                "project.milestone.updated",
                "projects",
                "update",
                "success",
                "info",
                "project_milestone",
                record.MilestoneId,
                new
                {
                    projectId,
                    milestoneId = record.MilestoneId,
                    status = record.Status,
                    hasDueDate = !string.IsNullOrWhiteSpace(record.DueDate),
                    version = record.Version,
                    changedFields = ChangedMilestoneFields(result.Previous, record),
                },
                rollback: result.Rollback);
        }

        return WrittenJson(context, result.StatusCode, result.Body, result.ETag);
    }

    private static IResult CompleteMilestoneDelete(
        HttpContext context,
        AuditTrail? audit,
        ProjectDatedRecordOperation<ProjectMilestoneRecord> result,
        string projectId)
    {
        if (result.Replayed)
        {
            return Replayed(context, result);
        }

        if (result.Outcome != ProjectDatedWriteOutcome.Success)
        {
            return OutcomeProblem(context, result.Outcome, "milestone", projectId);
        }

        var previous = result.Previous!;
        AuditEndpointSupport.Record(
            context,
            audit,
            "project.milestone.deleted",
            "projects",
            "delete",
            "success",
            "info",
            "project_milestone",
            previous.MilestoneId,
            new
            {
                projectId,
                milestoneId = previous.MilestoneId,
                status = previous.Status,
                hasDueDate = !string.IsNullOrWhiteSpace(previous.DueDate),
                version = previous.Version,
                changedFields = Array.Empty<string>(),
            },
            rollback: result.Rollback);
        return Results.NoContent();
    }

    private static IResult CompleteTarget(
        HttpContext context,
        AuditTrail? audit,
        ProjectDatedRecordOperation<ProjectDeliverableTargetRecord> result,
        string projectId)
    {
        if (result.Replayed)
        {
            return Replayed(context, result);
        }

        if (result.Outcome != ProjectDatedWriteOutcome.Success)
        {
            return OutcomeProblem(context, result.Outcome, "deliverable target", projectId);
        }

        var record = result.Resource!;
        AuditEndpointSupport.Record(
            context,
            audit,
            "project.deliverable_target.set",
            "projects",
            "set",
            "success",
            "info",
            "project_deliverable_target",
            record.DeliverableTargetId,
            new
            {
                projectId,
                deliverableTargetId = record.DeliverableTargetId,
                workflowId = record.WorkflowId,
                workflowVersion = record.WorkflowVersion,
                outputName = record.OutputName,
                hasTargetDate = true,
                version = record.Version,
            },
            rollback: result.Rollback);
        return WrittenJson(context, result.StatusCode, result.Body, result.ETag);
    }

    private static IResult CompleteTargetDelete(
        HttpContext context,
        AuditTrail? audit,
        ProjectDatedRecordOperation<ProjectDeliverableTargetRecord> result,
        string projectId)
    {
        if (result.Replayed)
        {
            return Replayed(context, result);
        }

        if (result.Outcome != ProjectDatedWriteOutcome.Success)
        {
            return OutcomeProblem(context, result.Outcome, "deliverable target", projectId);
        }

        var previous = result.Previous!;
        AuditEndpointSupport.Record(
            context,
            audit,
            "project.deliverable_target.cleared",
            "projects",
            "clear",
            "success",
            "info",
            "project_deliverable_target",
            previous.DeliverableTargetId,
            new
            {
                projectId,
                deliverableTargetId = previous.DeliverableTargetId,
                workflowId = previous.WorkflowId,
                workflowVersion = previous.WorkflowVersion,
                outputName = previous.OutputName,
                hasTargetDate = false,
                version = previous.Version,
            },
            rollback: result.Rollback);
        return Results.NoContent();
    }

    private static string[] ChangedMilestoneFields(
        ProjectMilestoneRecord? previous,
        ProjectMilestoneRecord current)
    {
        if (previous is null)
        {
            return [];
        }

        var changed = new List<string>();
        if (!string.Equals(previous.Title, current.Title, StringComparison.Ordinal))
        {
            changed.Add("title");
        }

        if (!string.Equals(previous.Description, current.Description, StringComparison.Ordinal))
        {
            changed.Add("description");
        }

        if (!string.Equals(previous.DueDate, current.DueDate, StringComparison.Ordinal))
        {
            changed.Add("dueDate");
        }

        if (!string.Equals(previous.TimeZone, current.TimeZone, StringComparison.Ordinal))
        {
            changed.Add("timeZone");
        }

        if (!string.Equals(previous.Status, current.Status, StringComparison.Ordinal))
        {
            changed.Add("status");
        }

        return changed.ToArray();
    }

    private static IResult Replayed<T>(HttpContext context, ProjectDatedRecordOperation<T> result)
    {
        context.Response.Headers[ReplayHeader] = "true";
        if (!string.IsNullOrWhiteSpace(result.ETag))
        {
            context.Response.Headers.ETag = result.ETag;
        }

        if (result.StatusCode == StatusCodes.Status204NoContent)
        {
            return Results.NoContent();
        }

        return WrittenJson(context, result.StatusCode, result.Body, result.ETag);
    }

    private static IResult WrittenJson(
        HttpContext context,
        int statusCode,
        string? body,
        string? etag)
    {
        if (!string.IsNullOrWhiteSpace(etag))
        {
            context.Response.Headers.ETag = etag;
        }

        return Results.Text(
            body ?? "null",
            "application/json; charset=utf-8",
            Encoding.UTF8,
            statusCode);
    }

    private static IResult OutcomeProblem(
        HttpContext context,
        ProjectDatedWriteOutcome outcome,
        string resourceName,
        string projectId) =>
        outcome switch
        {
            ProjectDatedWriteOutcome.NotFound => Results.NotFound(
                new WorkflowErrorResponseDto(
                    $"The project or {resourceName} for '{projectId}' was not found.",
                    [],
                    "project.not_found")),
            ProjectDatedWriteOutcome.ArchivedProject => Problem(
                context,
                StatusCodes.Status409Conflict,
                "project.archived",
                "Archived projects cannot change milestones or deliverable targets."),
            ProjectDatedWriteOutcome.PreconditionRequired => Problem(
                context,
                StatusCodes.Status428PreconditionRequired,
                "project.precondition-required",
                "An If-Match header is required for this write."),
            ProjectDatedWriteOutcome.PreconditionFailed => Problem(
                context,
                StatusCodes.Status412PreconditionFailed,
                "project.precondition-failed",
                "The record changed since you read it. Reload and try again."),
            ProjectDatedWriteOutcome.IdempotencyConflict => Problem(
                context,
                StatusCodes.Status409Conflict,
                "project.idempotency.conflict",
                "This Idempotency-Key was already used for a different request."),
            ProjectDatedWriteOutcome.DuplicateTarget => Problem(
                context,
                StatusCodes.Status409Conflict,
                "project.deliverable_target.duplicate",
                "A target date already exists for this workflow output."),
            ProjectDatedWriteOutcome.LimitReached => Problem(
                context,
                StatusCodes.Status409Conflict,
                "project.dated_record_limit",
                "The project has reached the limit of 500 dated records of this type."),
            _ => Problem(
                context,
                StatusCodes.Status400BadRequest,
                "project.validation_failed",
                "The request could not be completed."),
        };

    private static IResult Problem(
        HttpContext context,
        int statusCode,
        string code,
        string message) =>
        Results.Json(
            new WorkflowErrorResponseDto(message, [], code),
            statusCode: statusCode);

    private static IResult BadRequest(
        HttpContext context,
        string message,
        string code) =>
        Problem(context, StatusCodes.Status400BadRequest, code, message);

    private static IResult? RequireIdempotencyKey(HttpContext context, out string key)
    {
        var raw = context.Request.Headers[IdempotencyHeader].ToString();
        try
        {
            key = ProjectDatedRecordValidation.IdempotencyKey(raw);
            return null;
        }
        catch (ArgumentException exception)
        {
            key = string.Empty;
            return BadRequest(
                context,
                exception.Message,
                "project.idempotency-key-required");
        }
    }

    private static bool TryResolveScope(
        HttpContext context,
        RbacService? rbac,
        out string organizationId,
        out string actorId,
        out IResult? error)
    {
        organizationId = OrganizationIds.LocalOrganization;
        actorId = UserIds.LocalOwner;
        error = null;
        if (rbac is null)
        {
            return true;
        }

        var principal = RbacEndpointSupport.Principal(context);
        if (principal is null)
        {
            error = Results.Json(
                new WorkflowErrorResponseDto("Authentication required.", []),
                statusCode: StatusCodes.Status401Unauthorized);
            return false;
        }

        var active = rbac.EffectiveActiveOrganizationId(principal);
        if (string.IsNullOrWhiteSpace(active))
        {
            error = Results.Json(
                new WorkflowErrorResponseDto(
                    "You do not have permission to perform this action.",
                    []),
                statusCode: StatusCodes.Status403Forbidden);
            return false;
        }

        organizationId = active;
        actorId = RbacEndpointSupport.UserId(context)
            ?? RbacEndpointSupport.OwnerIdOf(RbacEndpointSupport.Identity(context))
            ?? principal.Id;
        return true;
    }

    private static IResult ProjectNotFound(string projectId) =>
        Results.NotFound(new WorkflowErrorResponseDto(
            $"Project '{projectId}' was not found.",
            [],
            "project.not_found"));
}
