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
internal static class EmailEndpoints
{
    public const string RoutePrefix = "/api/email";

    public static RouteGroupBuilder Map(
        WebApplication app,
        EmailStore store,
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
        EmailStore store,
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
        EmailStore store,
        ProjectStore projects,
        RbacService rbac,
        EmailAuditRecorder recorder,
        IEmailSecretVault vault,
        EmailOptions options,
        IReadOnlyDictionary<string, IEmailProvider> providers)
    {
        group.MapPost("/connections", async Task<IResult> (HttpContext context) =>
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

                RejectUnknown(json, "name", "providerKind", "config");
                var name = EmailValidation.NormalizeName(OptionalString(json, "name"));
                var providerKind = EmailValidation.ValidateProviderKind(OptionalString(json, "providerKind"));
                if (!json.TryGetProperty("config", out var configElement)
                    || configElement.ValueKind != JsonValueKind.Object)
                {
                    throw new EmailValidationException("config must be a JSON object.");
                }

                var configJson = EmailValidation.CanonicalConfigJson(providerKind, configElement);
                options.ValidateConnectionConfig(providerKind, configJson);
                if (recorder.Preflight() is { } auditError)
                {
                    return auditError;
                }

                var now = DateTimeOffset.UtcNow;
                var connectionId = EmailIds.NewConnectionId();
                var record = store.CreateConnection(new EmailConnectionRecord(
                    scope.OrganizationId,
                    connectionId,
                    name,
                    providerKind,
                    EmailConnectionStatuses.Pending,
                    configJson,
                    EmailSecretReferences.ForConnection(scope.OrganizationId, connectionId),
                    "[]",
                    "[]",
                    null,
                    1,
                    null,
                    null,
                    null,
                    now,
                    now,
                    null));
                recorder.RecordMandatory(
                    context,
                    EmailAuditEvents.ConnectionCreated,
                    EmailAuditEvents.EmailCategory,
                    "create",
                    "email_connection",
                    connectionId,
                    new Dictionary<string, object?>
                    {
                        ["connectionId"] = connectionId,
                        ["providerKind"] = providerKind,
                        ["status"] = record.Status,
                        ["version"] = record.Version,
                        ["connectionCount"] = store.ListConnections(scope.OrganizationId).Count,
                    },
                    rollback: () => store.DeleteConnectionForRollback(scope.OrganizationId, connectionId));
                var dto = await ToSafeDtoAsync(record, vault, context.RequestAborted).ConfigureAwait(false);
                var location = $"/api/email/connections/{connectionId}";
                var responseJson = EmailEndpointSupport.JsonWithEtag(
                    dto,
                    EmailEndpointSupport.Etag(connectionId, record.Version),
                    StatusCodes.Status201Created,
                    location);
                EmailEndpointSupport.SaveIdempotency(
                    store, scope, context, key, body, StatusCodes.Status201Created,
                    JsonSerializer.Serialize(dto, EmailEndpointSupport.JsonOptions),
                    location, connectionId);
                return responseJson;
            }));

        group.MapPatch("/connections/{connectionId}", async Task<IResult> (HttpContext context, string connectionId) =>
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

                RejectUnknown(json, "name", "config", "status");
                var current = store.GetConnection(scope.OrganizationId, connectionId);
                if (current is null)
                {
                    return EmailProblems.NotFound(context);
                }

                if (!EmailEndpointSupport.IfMatchSatisfied(
                        context, EmailEndpointSupport.Etag(connectionId, current.Version)))
                {
                    return EmailProblems.PreconditionFailed(context);
                }

                string? configJson = null;
                if (json.TryGetProperty("config", out var configElement)
                    && configElement.ValueKind != JsonValueKind.Null)
                {
                    if (configElement.ValueKind != JsonValueKind.Object)
                    {
                        throw new EmailValidationException("config must be a JSON object.");
                    }

                    configJson = EmailValidation.CanonicalConfigJson(current.ProviderKind, configElement);
                    options.ValidateConnectionConfig(current.ProviderKind, configJson);
                }

                string? status = null;
                if (json.TryGetProperty("status", out var statusElement)
                    && statusElement.ValueKind != JsonValueKind.Null)
                {
                    status = statusElement.ValueKind == JsonValueKind.String
                        ? statusElement.GetString()!.Trim().ToLowerInvariant()
                        : throw new EmailValidationException("status must be a string.");
                    if (status is not (EmailConnectionStatuses.Disabled or EmailConnectionStatuses.Pending))
                    {
                        throw new EmailValidationException(
                            "PATCH status may only disable or return a connection to pending.");
                    }
                }

                var name = json.TryGetProperty("name", out var nameElement)
                    && nameElement.ValueKind != JsonValueKind.Null
                        ? EmailValidation.NormalizeName(
                            nameElement.ValueKind == JsonValueKind.String
                                ? nameElement.GetString()
                                : throw new EmailValidationException("name must be a string."))
                        : null;
                if (recorder.Preflight() is { } auditError)
                {
                    return auditError;
                }

                var updated = store.UpdateConnection(
                    scope.OrganizationId,
                    connectionId,
                    new EmailConnectionUpdate(
                        name, status, configJson,
                        ClearVerification: configJson is not null || status is not null),
                    current.Version,
                    DateTimeOffset.UtcNow);
                recorder.RecordMandatory(
                    context,
                    status == EmailConnectionStatuses.Disabled
                        ? EmailAuditEvents.ConnectionDisabled
                        : EmailAuditEvents.ConnectionChanged,
                    EmailAuditEvents.EmailCategory,
                    status == EmailConnectionStatuses.Disabled ? "disable" : "update",
                    "email_connection",
                    connectionId,
                    new Dictionary<string, object?>
                    {
                        ["connectionId"] = connectionId,
                        ["providerKind"] = updated.ProviderKind,
                        ["status"] = updated.Status,
                        ["version"] = updated.Version,
                    },
                    rollback: () => store.RestoreConnection(current));
                var dto = await ToSafeDtoAsync(updated, vault, context.RequestAborted).ConfigureAwait(false);
                EmailEndpointSupport.SaveIdempotency(
                    store, scope, context, key, body, StatusCodes.Status200OK,
                    JsonSerializer.Serialize(dto, EmailEndpointSupport.JsonOptions),
                    resourceId: connectionId);
                return EmailEndpointSupport.JsonWithEtag(
                    dto,
                    EmailEndpointSupport.Etag(connectionId, updated.Version));
            }));

        group.MapDelete("/connections/{connectionId}", async Task<IResult> (HttpContext context, string connectionId) =>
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

                var current = store.GetConnection(scope.OrganizationId, connectionId);
                if (current is null)
                {
                    return EmailProblems.NotFound(context);
                }

                if (!EmailEndpointSupport.IfMatchSatisfied(
                        context, EmailEndpointSupport.Etag(connectionId, current.Version)))
                {
                    return EmailProblems.PreconditionFailed(context);
                }

                if (recorder.Preflight() is { } auditError)
                {
                    return auditError;
                }

                var previousSecret = await TryResolveAsync(vault, scope.OrganizationId, connectionId, context.RequestAborted)
                    .ConfigureAwait(false);
                if (!string.IsNullOrWhiteSpace(previousSecret)
                    && providers.TryGetValue(current.ProviderKind, out var provider)
                    && provider is IEmailOAuthProvider oauthProvider)
                {
                    try
                    {
                        _ = await oauthProvider.RevokeAsync(
                                current, previousSecret, context.RequestAborted)
                            .ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        // Remote revocation is best effort; local removal still proceeds.
                    }
                }

                await vault.RemoveAsync(scope.OrganizationId, connectionId, context.RequestAborted)
                    .ConfigureAwait(false);
                EmailConnectionRecord revoked;
                try
                {
                    revoked = store.RevokeConnection(
                        scope.OrganizationId, connectionId, current.Version, DateTimeOffset.UtcNow);
                }
                catch
                {
                    await RestoreSecretAsync(vault, scope.OrganizationId, connectionId, previousSecret, context.RequestAborted)
                        .ConfigureAwait(false);
                    throw;
                }

                try
                {
                    recorder.RecordMandatory(
                        context,
                        EmailAuditEvents.ConnectionDisconnected,
                        EmailAuditEvents.EmailCategory,
                        "revoke",
                        "email_connection",
                        connectionId,
                        new Dictionary<string, object?>
                        {
                            ["connectionId"] = connectionId,
                            ["providerKind"] = revoked.ProviderKind,
                            ["status"] = revoked.Status,
                            ["version"] = revoked.Version,
                        },
                        rollback: () => store.RestoreConnection(current));
                }
                catch
                {
                    await RestoreSecretAsync(vault, scope.OrganizationId, connectionId, previousSecret, context.RequestAborted)
                        .ConfigureAwait(false);
                    throw;
                }

                var dto = await ToSafeDtoAsync(revoked, vault, context.RequestAborted).ConfigureAwait(false);
                EmailEndpointSupport.SaveIdempotency(
                    store, scope, context, key, body, StatusCodes.Status200OK,
                    JsonSerializer.Serialize(dto, EmailEndpointSupport.JsonOptions),
                    resourceId: connectionId);
                return EmailEndpointSupport.JsonWithEtag(
                    dto,
                    EmailEndpointSupport.Etag(connectionId, revoked.Version));
            }));

        group.MapPut("/connections/{connectionId}/secret", async Task<IResult> (HttpContext context, string connectionId) =>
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

                RejectUnknown(json, "secret");
                var secret = EmailValidation.ValidateSecretString(
                    OptionalString(json, "secret"));
                var current = store.GetConnection(scope.OrganizationId, connectionId);
                if (current is null)
                {
                    return EmailProblems.NotFound(context);
                }

                if (!EmailEndpointSupport.IfMatchSatisfied(
                        context, EmailEndpointSupport.Etag(connectionId, current.Version)))
                {
                    return EmailProblems.PreconditionFailed(context);
                }

                if (recorder.Preflight() is { } auditError)
                {
                    return auditError;
                }

                var previousSecret = await TryResolveAsync(vault, scope.OrganizationId, connectionId, context.RequestAborted)
                    .ConfigureAwait(false);
                var status = await vault.SetAsync(scope.OrganizationId, connectionId, secret, context.RequestAborted)
                    .ConfigureAwait(false);
                var credentialAction = previousSecret is null ? "set" : "rotated";
                EmailConnectionRecord updated;
                try
                {
                    updated = store.MarkSecretChanged(
                        scope.OrganizationId, connectionId, current.Version, DateTimeOffset.UtcNow);
                }
                catch
                {
                    await RestoreSecretAsync(vault, scope.OrganizationId, connectionId, previousSecret, context.RequestAborted)
                        .ConfigureAwait(false);
                    throw;
                }

                try
                {
                    recorder.RecordMandatory(
                        context,
                        EmailAuditEvents.SecretUpdated,
                        EmailAuditEvents.CredentialsCategory,
                        credentialAction,
                        "email_connection",
                        $"{scope.OrganizationId}/{connectionId}",
                        new Dictionary<string, object?>
                        {
                            ["connectionId"] = connectionId,
                            ["providerKind"] = updated.ProviderKind,
                            ["status"] = updated.Status,
                            ["version"] = updated.Version,
                            ["credentialAction"] = credentialAction,
                            ["secretSet"] = status.SecretSet,
                            ["removed"] = false,
                            ["restartRequired"] = status.RestartRequired,
                        },
                        rollback: () => store.RestoreConnection(current));
                }
                catch
                {
                    await RestoreSecretAsync(vault, scope.OrganizationId, connectionId, previousSecret, context.RequestAborted)
                        .ConfigureAwait(false);
                    throw;
                }

                var response = EmailDtoMapper.ToStatus(status);
                EmailEndpointSupport.SaveIdempotency(
                    store, scope, context, key, body, StatusCodes.Status200OK,
                    JsonSerializer.Serialize(response, EmailEndpointSupport.JsonOptions),
                    resourceId: connectionId);
                return EmailEndpointSupport.JsonWithEtag(
                    response,
                    EmailEndpointSupport.Etag(connectionId, updated.Version));
            }));

        group.MapDelete("/connections/{connectionId}/secret", async Task<IResult> (HttpContext context, string connectionId) =>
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

                var current = store.GetConnection(scope.OrganizationId, connectionId);
                if (current is null)
                {
                    return EmailProblems.NotFound(context);
                }

                if (!EmailEndpointSupport.IfMatchSatisfied(
                        context, EmailEndpointSupport.Etag(connectionId, current.Version)))
                {
                    return EmailProblems.PreconditionFailed(context);
                }

                if (recorder.Preflight() is { } auditError)
                {
                    return auditError;
                }

                var previousSecret = await TryResolveAsync(vault, scope.OrganizationId, connectionId, context.RequestAborted)
                    .ConfigureAwait(false);
                var status = await vault.RemoveAsync(scope.OrganizationId, connectionId, context.RequestAborted)
                    .ConfigureAwait(false);
                EmailConnectionRecord updated;
                try
                {
                    updated = store.MarkSecretChanged(
                        scope.OrganizationId, connectionId, current.Version, DateTimeOffset.UtcNow);
                }
                catch
                {
                    await RestoreSecretAsync(vault, scope.OrganizationId, connectionId, previousSecret, context.RequestAborted)
                        .ConfigureAwait(false);
                    throw;
                }

                try
                {
                    recorder.RecordMandatory(
                        context,
                        EmailAuditEvents.SecretUpdated,
                        EmailAuditEvents.CredentialsCategory,
                        "remove",
                        "email_connection",
                        $"{scope.OrganizationId}/{connectionId}",
                        new Dictionary<string, object?>
                        {
                            ["connectionId"] = connectionId,
                            ["providerKind"] = updated.ProviderKind,
                            ["status"] = updated.Status,
                            ["version"] = updated.Version,
                            ["credentialAction"] = "removed",
                            ["secretSet"] = false,
                            ["removed"] = previousSecret is not null,
                            ["restartRequired"] = status.RestartRequired,
                        },
                        rollback: () => store.RestoreConnection(current));
                }
                catch
                {
                    await RestoreSecretAsync(vault, scope.OrganizationId, connectionId, previousSecret, context.RequestAborted)
                        .ConfigureAwait(false);
                    throw;
                }

                var response = new EmailSecretStatusDto(false, status.RestartRequired, status.Warning);
                EmailEndpointSupport.SaveIdempotency(
                    store, scope, context, key, body, StatusCodes.Status200OK,
                    JsonSerializer.Serialize(response, EmailEndpointSupport.JsonOptions),
                    resourceId: connectionId);
                return EmailEndpointSupport.JsonWithEtag(
                    response,
                    EmailEndpointSupport.Etag(connectionId, updated.Version));
            }));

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
