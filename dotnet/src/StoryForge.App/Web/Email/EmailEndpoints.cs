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

/// <summary>
/// Organization-scoped email connection, project grant, secret-status and
/// OAuth-foundation API. Every route is human-only and uses the active
/// organization from the caller. Secret values never appear in responses.
/// </summary>
internal static partial class EmailEndpoints
{
    public const string RoutePrefix = "/api/email";

    public static RouteGroupBuilder Map(
        WebApplication app,
        IEmailStore store,
        ProjectStore projects,
        RbacService rbac,
        AuditTrail? audit,
        IEmailSecretVault? secretVault = null,
        EmailOptions? options = null,
        EmailOAuthStateStore? oauthStates = null,
        EmailWorkflowService? workflow = null,
        IEnumerable<IEmailProvider>? providers = null,
        EmailInboundService? inbound = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(rbac);
        var group = app.MapGroup(RoutePrefix);
        var recorder = new EmailAuditRecorder(audit);
        var vault = secretVault ?? new UnavailableEmailSecretVault();
        var emailOptions = (options ?? new EmailOptions()).Validate();
        var states = oauthStates ?? new EmailOAuthStateStore();
        var providerMap = (providers ?? [])
            .ToDictionary(provider => provider.ProviderKind, StringComparer.Ordinal);
        MapReadRoutes(group, store, rbac, vault, emailOptions);
        MapWriteRoutes(group, store, projects, rbac, recorder, vault, emailOptions, providerMap);
        EmailOAuthEndpoints.Map(
            group, store, rbac, vault, emailOptions, states, workflow, recorder);
        if (workflow is not null)
        {
            EmailWorkflowEndpoints.Map(group, store, rbac, workflow);
        }

        EmailInboundEndpoints.Map(group, store, rbac, inbound, audit);

        return group;
    }

    private static void MapReadRoutes(
        RouteGroupBuilder group,
        IEmailStore store,
        RbacService rbac,
        IEmailSecretVault vault,
        EmailOptions options)
    {
        group.MapGet("/overview", (HttpContext context) =>
            EmailEndpointSupport.Execute(context, () =>
            {
                if (!EmailEndpointSupport.TryResolveScope(
                        context, rbac, RbacPermissions.EmailRead, out var scope, out var error))
                {
                    return error!;
                }

                var connections = store.ListConnections(scope.OrganizationId);
                var canManage = rbac.HasOrganizationPermission(
                    scope.Principal,
                    scope.OrganizationId,
                    RbacPermissions.EmailConnectionsManage);
                return EmailEndpointSupport.JsonWithEtag(
                    new EmailOverviewDto(
                        connections.Count,
                        connections.Count(item => item.Status == EmailConnectionStatuses.Active),
                        connections.Count(item => item.Status == EmailConnectionStatuses.Pending),
                        connections.Count(item => item.Status == EmailConnectionStatuses.Disabled),
                        connections.Count(item => item.Status == EmailConnectionStatuses.Revoked),
                        options.ProviderAvailability(),
                        true,
                        canManage,
                        DateTimeOffset.UtcNow),
                    "\"email-overview\"");
            }));

        group.MapGet("/connections", async Task<IResult> (HttpContext context) =>
            await EmailEndpointSupport.ExecuteAsync(context, async () =>
            {
                if (!EmailEndpointSupport.TryResolveScope(
                        context, rbac, RbacPermissions.EmailRead, out var scope, out var error))
                {
                    return error!;
                }

                var items = new List<EmailConnectionDto>();
                foreach (var record in store.ListConnections(scope.OrganizationId))
                {
                    items.Add(await ToSafeDtoAsync(record, vault, context.RequestAborted)
                        .ConfigureAwait(false));
                }

                return EmailEndpointSupport.JsonWithEtag(
                    new EmailConnectionListDto(items),
                    "\"email-connections\"");
            }));

        group.MapGet("/connections/{connectionId}", async Task<IResult> (HttpContext context, string connectionId) =>
            await EmailEndpointSupport.ExecuteAsync(context, async () =>
            {
                if (!EmailEndpointSupport.TryResolveScope(
                        context, rbac, RbacPermissions.EmailRead, out var scope, out var error))
                {
                    return error!;
                }

                var record = store.GetConnection(scope.OrganizationId, connectionId);
                if (record is null)
                {
                    return EmailProblems.NotFound(context);
                }

                var dto = await ToSafeDtoAsync(record, vault, context.RequestAborted)
                    .ConfigureAwait(false);
                var grants = store.ListGrants(scope.OrganizationId, connectionId)
                    .Select(EmailDtoMapper.ToDto)
                    .ToArray();
                return EmailEndpointSupport.JsonWithEtag(
                    new EmailConnectionDetailDto(dto, grants),
                    EmailEndpointSupport.Etag(record.ConnectionId, record.Version));
            }));

        group.MapGet("/connections/{connectionId}/secret", async Task<IResult> (HttpContext context, string connectionId) =>
            await EmailEndpointSupport.ExecuteAsync(context, async () =>
            {
                if (!EmailEndpointSupport.TryResolveScope(
                        context, rbac, RbacPermissions.EmailRead, out var scope, out var error))
                {
                    return error!;
                }

                if (store.GetConnection(scope.OrganizationId, connectionId) is null)
                {
                    return EmailProblems.NotFound(context);
                }

                var status = await vault
                    .GetStatusAsync(scope.OrganizationId, connectionId, context.RequestAborted)
                    .ConfigureAwait(false);
                return EmailEndpointSupport.JsonWithEtag(
                    EmailDtoMapper.ToStatus(status),
                    EmailEndpointSupport.Etag(connectionId, 0));
            }));
    }

    private static void MapWriteRoutes(
        RouteGroupBuilder group,
        IEmailStore store,
        ProjectStore projects,
        RbacService rbac,
        EmailAuditRecorder recorder,
        IEmailSecretVault vault,
        EmailOptions options,
        IReadOnlyDictionary<string, IEmailProvider> providers)
    {
        MapConnectionRoutes(group, store, rbac, recorder, vault, options, providers);
        MapSecretRoutes(group, store, rbac, recorder, vault);
        MapGrantRoutes(group, store, projects, rbac, recorder);
    }

    private static async Task<EmailConnectionDto> ToSafeDtoAsync(
        EmailConnectionRecord record,
        IEmailSecretVault vault,
        CancellationToken cancellationToken)
    {
        try
        {
            var status = await vault
                .GetStatusAsync(record.OrganizationId, record.ConnectionId, cancellationToken)
                .ConfigureAwait(false);
            return EmailDtoMapper.ToDto(record, status.SecretSet, true);
        }
        catch (EmailVaultException)
        {
            return EmailDtoMapper.ToDto(record, false, false);
        }
    }

    private static async Task<string?> TryResolveAsync(
        IEmailSecretVault vault,
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken)
    {
        try
        {
            return await vault.ResolveAsync(organizationId, connectionId, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (EmailVaultException exception) when (exception.Message.Contains("no email secret", StringComparison.Ordinal))
        {
            return null;
        }
    }

    private static async Task RestoreSecretAsync(
        IEmailSecretVault vault,
        string organizationId,
        string connectionId,
        string? previousSecret,
        CancellationToken cancellationToken)
    {
        try
        {
            if (previousSecret is null)
            {
                await vault.RemoveAsync(organizationId, connectionId, cancellationToken).ConfigureAwait(false);
            }
            else
            {
                await vault.SetAsync(organizationId, connectionId, previousSecret, cancellationToken).ConfigureAwait(false);
            }
        }
        catch (EmailVaultException)
        {
            // The original failure is more important; the row remains unverified.
        }
    }

    private static void RejectUnknown(JsonElement body, params string[] allowed)
    {
        foreach (var property in body.EnumerateObject())
        {
            if (!allowed.Contains(property.Name, StringComparer.Ordinal))
            {
                throw new EmailValidationException(
                    $"Request field '{property.Name}' is not allowed.");
            }
        }
    }

    private static string? OptionalString(JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out var value) || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : throw new EmailValidationException($"{name} must be a string.");
    }
}
