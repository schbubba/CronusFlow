using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.Core.Organizations;
using StoryForge.Core.Users;
using StoryForge.Operations;

namespace StoryForge.App.Security;

internal static partial class RbacEndpoints
{
    private static void MapOrganizationLifecycle(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit,
        OperationsStore? operations = null,
        StoryForge.Calendar.CalendarStore? calendar = null,
        StoryForge.Webhooks.WebhookStore? webhooks = null,
        StoryForge.App.Web.Webhooks.IWebhookSecretVault? webhookVault = null,
        StoryForge.Databases.DatabasesStore? databases = null,
        StoryForge.App.Web.Databases.IDatabaseSecretVault? databaseVault = null)
    {
        void MapLifecycle(
            string suffix,
            string targetStatus,
            string action,
            string auditAction)
        {
            app.MapPost(
                $"/api/organizations/{{organizationId}}/{suffix}",
                async (string organizationId, HttpContext context) =>
                {
                    if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                    {
                        return unavailable;
                    }

                    var organization = rbac.Store.GetOrganization(organizationId);
                    if (organization is null)
                    {
                        return OrganizationNotFound(organizationId);
                    }

                    if (string.Equals(
                            organization.OrganizationId,
                            OrganizationIds.LocalOrganization,
                            StringComparison.Ordinal)
                        && targetStatus == "removed")
                    {
                        return Results.Conflict(new
                        {
                            error = "The local organization cannot be removed.",
                        });
                    }

                    OrganizationLifecycleSnapshot snapshot;
                    OrganizationRecord? updated;
                    try
                    {
                        snapshot = rbac.Store.SnapshotOrganizationLifecycle(organizationId);
                        updated = rbac.Store.SetOrganizationStatus(organizationId, targetStatus);
                    }
                    catch (InvalidOperationException exception)
                    {
                        return Results.Conflict(new { error = exception.Message });
                    }

                    if (updated is null)
                    {
                        return OrganizationNotFound(organizationId);
                    }

                    // Preflight every vault before removing any secret or row.
                    // A vault failure must block cleanup with a safe 503 before
                    // another vault or module is changed.
                    if (string.Equals(targetStatus, "removed", StringComparison.Ordinal)
                        && webhooks is not null && webhookVault is not null)
                    {
                        try
                        {
                            foreach (var subscription in webhooks.ListSubscriptions(organizationId))
                            {
                                await webhookVault.GetStatusAsync(
                                        "subscriptions",
                                        organizationId,
                                        subscription.SubscriptionId,
                                        context.RequestAborted)
                                    .ConfigureAwait(false);
                            }

                            foreach (var endpoint in webhooks.ListInboundEndpoints(organizationId))
                            {
                                await webhookVault.GetStatusAsync(
                                        "inbound",
                                        organizationId,
                                        endpoint.EndpointId,
                                        context.RequestAborted)
                                    .ConfigureAwait(false);
                            }
                        }
                        catch (Exception)
                        {
                            rbac.Store.RestoreOrganizationLifecycle(snapshot);
                            return Results.Json(
                                new
                                {
                                    error = "The organization's webhook secrets could not be removed.",
                                },
                                statusCode: StatusCodes.Status503ServiceUnavailable);
                        }
                    }

                    if (string.Equals(targetStatus, "removed", StringComparison.Ordinal)
                        && databases is not null)
                    {
                        try
                        {
                            var networkConnections = databases
                                .ListConnections(organizationId, includeDeleted: true)
                                .Where(connection => connection.SecretReference is not null)
                                .ToArray();
                            if (networkConnections.Length > 0 && databaseVault is null)
                            {
                                throw new StoryForge.App.Web.Databases.DatabaseVaultException(
                                    "The database credential vault is not available.");
                            }

                            foreach (var connection in networkConnections)
                            {
                                await databaseVault!.GetStatusAsync(
                                        organizationId,
                                        connection.ConnectionId,
                                        context.RequestAborted)
                                    .ConfigureAwait(false);
                            }
                        }
                        catch (Exception)
                        {
                            rbac.Store.RestoreOrganizationLifecycle(snapshot);
                            return Results.Json(
                                new
                                {
                                    error = "The organization's database secrets could not be removed.",
                                },
                                statusCode: StatusCodes.Status503ServiceUnavailable);
                        }
                    }

                    if (string.Equals(targetStatus, "removed", StringComparison.Ordinal)
                        && webhooks is not null && webhookVault is not null)
                    {
                        try
                        {
                            foreach (var subscription in webhooks.ListSubscriptions(organizationId))
                            {
                                await webhookVault.RemoveAsync(
                                        "subscriptions",
                                        organizationId,
                                        subscription.SubscriptionId,
                                        context.RequestAborted)
                                    .ConfigureAwait(false);
                            }

                            foreach (var endpoint in webhooks.ListInboundEndpoints(organizationId))
                            {
                                await webhookVault.RemoveAsync(
                                        "inbound",
                                        organizationId,
                                        endpoint.EndpointId,
                                        context.RequestAborted)
                                    .ConfigureAwait(false);
                            }
                        }
                        catch (Exception)
                        {
                            rbac.Store.RestoreOrganizationLifecycle(snapshot);
                            return Results.Json(
                                new
                                {
                                    error = "The organization's webhook secrets could not be removed.",
                                },
                                statusCode: StatusCodes.Status503ServiceUnavailable);
                        }
                    }

                    if (string.Equals(targetStatus, "removed", StringComparison.Ordinal)
                        && databases is not null)
                    {
                        try
                        {
                            foreach (var connection in databases
                                         .ListConnections(organizationId, includeDeleted: true)
                                         .Where(connection => connection.SecretReference is not null))
                            {
                                await databaseVault!.RemoveAsync(
                                        organizationId,
                                        connection.ConnectionId,
                                        context.RequestAborted)
                                    .ConfigureAwait(false);
                            }
                        }
                        catch (Exception)
                        {
                            rbac.Store.RestoreOrganizationLifecycle(snapshot);
                            return Results.Json(
                                new
                                {
                                    error = "The organization's database secrets could not be removed.",
                                },
                                statusCode: StatusCodes.Status503ServiceUnavailable);
                        }
                    }

                    if (string.Equals(targetStatus, "removed", StringComparison.Ordinal)
                        && operations is not null)
                    {
                        try
                        {
                            // Organization removal deletes the organization's
                            // operations data, including records and timeline.
                            // Purge before recording audit success so a failed
                            // purge never leaves a success audit entry behind.
                            operations.PurgeOrganization(organizationId);
                        }
                        catch (Exception)
                        {
                            rbac.Store.RestoreOrganizationLifecycle(snapshot);
                            return Results.Json(
                                new
                                {
                                    error = "The organization's operations data could not be removed.",
                                },
                                statusCode: StatusCodes.Status500InternalServerError);
                        }
                    }

                    if (string.Equals(targetStatus, "removed", StringComparison.Ordinal)
                        && calendar is not null)
                    {
                        try
                        {
                            // Calendar-owned rows, including connection vault://
                            // references, are removed with the organization.
                            calendar.PurgeOrganization(organizationId);
                        }
                        catch (Exception)
                        {
                            rbac.Store.RestoreOrganizationLifecycle(snapshot);
                            return Results.Json(
                                new
                                {
                                    error = "The organization's calendar data could not be removed.",
                                },
                                statusCode: StatusCodes.Status500InternalServerError);
                        }
                    }

                    if (string.Equals(targetStatus, "removed", StringComparison.Ordinal)
                        && webhooks is not null)
                    {
                        try
                        {
                            webhooks.PurgeOrganization(organizationId);
                        }
                        catch (Exception)
                        {
                            rbac.Store.RestoreOrganizationLifecycle(snapshot);
                            return Results.Json(
                                new
                                {
                                    error = "The organization's webhooks data could not be removed.",
                                },
                                statusCode: StatusCodes.Status500InternalServerError);
                        }
                    }

                    if (string.Equals(targetStatus, "removed", StringComparison.Ordinal)
                        && databases is not null)
                    {
                        try
                        {
                            databases.PurgeOrganization(organizationId);
                        }
                        catch (Exception)
                        {
                            rbac.Store.RestoreOrganizationLifecycle(snapshot);
                            return Results.Json(
                                new
                                {
                                    error = "The organization's databases data could not be removed.",
                                },
                                statusCode: StatusCodes.Status500InternalServerError);
                        }
                    }

                    AuditEndpointSupport.Record(
                        context,
                        audit,
                        auditAction,
                        "administration",
                        action,
                        "success",
                        targetStatus == "removed" ? "warning" : "info",
                        "organization",
                        organizationId,
                        new { name = updated.Name, status = updated.Status },
                        rollback: () => rbac.Store.RestoreOrganizationLifecycle(snapshot));

                    return Results.Ok(OrganizationDto(
                        rbac,
                        RbacEndpointSupport.Principal(context)!,
                        updated));
                });
        }

        MapLifecycle("disable", "disabled", "disable", "organization.disabled");
        MapLifecycle("enable", "active", "enable", "organization.enabled");
        MapLifecycle("remove", "removed", "remove", "organization.removed");
    }
}
