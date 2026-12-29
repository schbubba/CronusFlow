using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.Conductor.Projects;
using StoryForge.Core.Organizations;
using StoryForge.Email;

namespace StoryForge.App.Web.Email;

internal static partial class EmailEndpoints
{
    private static void MapGrantRoutes(
        RouteGroupBuilder group,
        IEmailStore store,
        ProjectStore projects,
        RbacService rbac,
        EmailAuditRecorder recorder)
    {
        group.MapPut(
            "/connections/{connectionId}/projects/{projectId}",
            async Task<IResult> (HttpContext context, string connectionId, string projectId) =>
                await EmailEndpointSupport.ExecuteAsync(context, async () =>
                {
                    if (!EmailEndpointSupport.TryResolveScope(
                            context, rbac, RbacPermissions.EmailConnectionsManage, out var scope, out var error))
                    {
                        return error!;
                    }

                    if (EmailEndpointSupport.RequireIdempotencyKey(context, out var key) is { } keyError)
                    {
                        return keyError;
                    }

                    var body = await EmailEndpointSupport.ReadBodyAsync(context).ConfigureAwait(false);
                    if (EmailEndpointSupport.TryReplay(context, store, scope, key, body) is { } replay)
                    {
                        return replay;
                    }

                    if (!EmailEndpointSupport.TryParseObject(context, body, allowEmpty: false, out var json, out var bodyError))
                    {
                        return bodyError!;
                    }

                    RejectUnknown(json, "operations");
                    if (!json.TryGetProperty("operations", out var operationsElement)
                        || operationsElement.ValueKind != JsonValueKind.Array)
                    {
                        throw new EmailValidationException("operations must be an array of strings.");
                    }

                    var operations = operationsElement.EnumerateArray()
                        .Select(item => item.ValueKind == JsonValueKind.String
                            ? item.GetString()!
                            : throw new EmailValidationException("operations must be strings."))
                        .ToArray();
                    EmailValidation.NormalizeGrantOperations(operations);
                    var project = projects.Get(projectId);
                    if (project is null
                        || !string.Equals(
                            project.OrganizationId ?? OrganizationIds.LocalOrganization,
                            scope.OrganizationId,
                            StringComparison.Ordinal))
                    {
                        return EmailProblems.NotFound(context);
                    }

                    var connection = store.GetConnection(scope.OrganizationId, connectionId);
                    if (connection is null)
                    {
                        return EmailProblems.NotFound(context);
                    }

                    var existing = store.GetGrant(scope.OrganizationId, connectionId, projectId, includeRevoked: true);
                    if (existing is not null && existing.Status == EmailGrantStatuses.Active
                        && !EmailEndpointSupport.IfMatchSatisfied(
                            context, EmailEndpointSupport.Etag(existing.GrantId, existing.Version)))
                    {
                        return EmailProblems.PreconditionFailed(context);
                    }

                    if (recorder.Preflight() is { } auditError)
                    {
                        return auditError;
                    }

                    var grant = store.SetGrant(
                        scope.OrganizationId,
                        connectionId,
                        projectId,
                        operations,
                        existing?.Status == EmailGrantStatuses.Active ? existing.Version : null,
                        DateTimeOffset.UtcNow);
                    recorder.RecordMandatory(
                        context,
                        EmailAuditEvents.GrantChanged,
                        EmailAuditEvents.EmailCategory,
                        "grant",
                        "email_connection",
                        $"{scope.OrganizationId}/{connectionId}",
                        new Dictionary<string, object?>
                        {
                            ["connectionId"] = connectionId,
                            ["projectId"] = projectId,
                            ["grantId"] = grant.GrantId,
                            ["operations"] = string.Join(',', grant.Operations),
                            ["status"] = grant.Status,
                            ["version"] = grant.Version,
                        },
                        rollback: () =>
                        {
                            if (existing is null)
                            {
                                store.DeleteGrantForRollback(scope.OrganizationId, connectionId, projectId, grant.GrantId);
                            }
                            else
                            {
                                store.RestoreGrant(existing);
                            }
                        });
                    var dto = EmailDtoMapper.ToDto(grant);
                    EmailEndpointSupport.SaveIdempotency(
                        store, scope, context, key, body, StatusCodes.Status200OK,
                        JsonSerializer.Serialize(dto, EmailEndpointSupport.JsonOptions),
                        resourceId: grant.GrantId);
                    return EmailEndpointSupport.JsonWithEtag(
                        dto,
                        EmailEndpointSupport.Etag(grant.GrantId, grant.Version));
                }));

        group.MapDelete(
            "/connections/{connectionId}/projects/{projectId}",
            async Task<IResult> (HttpContext context, string connectionId, string projectId) =>
                await EmailEndpointSupport.ExecuteAsync(context, async () =>
                {
                    if (!EmailEndpointSupport.TryResolveScope(
                            context, rbac, RbacPermissions.EmailConnectionsManage, out var scope, out var error))
                    {
                        return error!;
                    }

                    if (EmailEndpointSupport.RequireIdempotencyKey(context, out var key) is { } keyError)
                    {
                        return keyError;
                    }

                    var body = await EmailEndpointSupport.ReadBodyAsync(context).ConfigureAwait(false);
                    if (EmailEndpointSupport.TryReplay(context, store, scope, key, body) is { } replay)
                    {
                        return replay;
                    }

                    var existing = store.GetGrant(scope.OrganizationId, connectionId, projectId);
                    if (existing is null)
                    {
                        return EmailProblems.NotFound(context);
                    }

                    if (!EmailEndpointSupport.IfMatchSatisfied(
                            context, EmailEndpointSupport.Etag(existing.GrantId, existing.Version)))
                    {
                        return EmailProblems.PreconditionFailed(context);
                    }

                    if (recorder.Preflight() is { } auditError)
                    {
                        return auditError;
                    }

                    var grant = store.RevokeGrant(
                        scope.OrganizationId,
                        connectionId,
                        projectId,
                        existing.Version,
                        DateTimeOffset.UtcNow);
                    recorder.RecordMandatory(
                        context,
                        EmailAuditEvents.GrantRevoked,
                        EmailAuditEvents.EmailCategory,
                        "revoke-grant",
                        "email_connection",
                        $"{scope.OrganizationId}/{connectionId}",
                        new Dictionary<string, object?>
                        {
                            ["connectionId"] = connectionId,
                            ["projectId"] = projectId,
                            ["grantId"] = grant.GrantId,
                            ["status"] = grant.Status,
                            ["version"] = grant.Version,
                        },
                        rollback: () => store.RestoreGrant(existing));
                    var dto = EmailDtoMapper.ToDto(grant);
                    EmailEndpointSupport.SaveIdempotency(
                        store, scope, context, key, body, StatusCodes.Status200OK,
                        JsonSerializer.Serialize(dto, EmailEndpointSupport.JsonOptions),
                        resourceId: grant.GrantId);
                    return EmailEndpointSupport.JsonWithEtag(
                        dto,
                        EmailEndpointSupport.Etag(grant.GrantId, grant.Version));
                }));
    }
}
