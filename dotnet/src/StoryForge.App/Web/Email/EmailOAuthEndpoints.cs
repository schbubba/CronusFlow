using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.Email;

namespace StoryForge.App.Web.Email;

internal sealed record EmailOAuthStartDto(
    string AuthorizationUrl,
    string State,
    string CodeChallenge,
    string CodeChallengeMethod,
    IReadOnlyList<string> Scopes,
    string ConsentText,
    string ReturnRoute);

internal sealed record EmailOAuthCallbackDto(
    EmailConnectionDto Connection,
    string ReturnRoute);

internal static class EmailOAuthEndpoints
{
    private const string GmailAuthorizationEndpoint = "https://accounts.google.com/o/oauth2/v2/auth";

    public static void Map(
        RouteGroupBuilder group,
        IEmailStore store,
        RbacService rbac,
        IEmailSecretVault vault,
        EmailOptions options,
        EmailOAuthStateStore oauthStates,
        EmailWorkflowService? workflow,
        EmailAuditRecorder recorder)
    {
        group.MapPost("/connections/{provider}/start",
            async Task<IResult> (HttpContext context, string provider) =>
                await EmailEndpointSupport.ExecuteAsync(context, async () =>
                {
                    if (!EmailEndpointSupport.TryResolveScope(
                            context, rbac, RbacPermissions.EmailConnectionsManage,
                            out var scope, out var error))
                    {
                        return error!;
                    }

                    var normalized = NormalizeProvider(provider);
                    if (normalized is null)
                    {
                        return EmailProblems.Validation(
                            context, "provider must be google/gmail or microsoft/graph.");
                    }

                    if (options.ProviderConfigurationError(normalized) is { } configurationError)
                    {
                        return EmailProblems.ProviderUnavailable(context, configurationError);
                    }

                    var body = await EmailEndpointSupport.ReadBodyAsync(context).ConfigureAwait(false);
                    if (!EmailEndpointSupport.TryParseObject(
                            context, body, allowEmpty: true, out var json, out var bodyError))
                    {
                        return bodyError!;
                    }

                    foreach (var property in json.EnumerateObject())
                    {
                        if (property.Name is not ("returnRoute" or "name" or "accountEmail"))
                        {
                            return EmailProblems.Validation(
                                context, $"Field '{property.Name}' is not allowed.");
                        }
                    }

                    string? returnRoute = null;
                    string? name = null;
                    string? accountEmail = null;
                    if (json.TryGetProperty("returnRoute", out var returnValue))
                    {
                        if (returnValue.ValueKind != JsonValueKind.String)
                        {
                            return EmailProblems.Validation(context, "returnRoute must be a string.");
                        }

                        returnRoute = returnValue.GetString();
                    }

                    if (json.TryGetProperty("name", out var nameValue))
                    {
                        if (nameValue.ValueKind != JsonValueKind.String)
                        {
                            return EmailProblems.Validation(context, "name must be a string.");
                        }

                        name = nameValue.GetString();
                    }

                    if (json.TryGetProperty("accountEmail", out var accountEmailValue))
                    {
                        if (accountEmailValue.ValueKind != JsonValueKind.String)
                        {
                            return EmailProblems.Validation(context, "accountEmail must be a string.");
                        }

                        accountEmail = accountEmailValue.GetString();
                    }

                    if (normalized == EmailProviderKinds.Gmail
                        && string.IsNullOrWhiteSpace(accountEmail))
                    {
                        return EmailProblems.Validation(
                            context,
                            "accountEmail is required for Gmail send-only OAuth so messages have a valid sender identity.");
                    }

                    var now = DateTimeOffset.UtcNow;
                    EmailOAuthStateEntry issue;
                    try
                    {
                        issue = oauthStates.Issue(
                            options,
                            normalized,
                            scope.Principal.Id,
                            scope.OrganizationId,
                            redirectUri: null,
                            returnRoute,
                            now,
                            lifetime: TimeSpan.FromMinutes(EmailLimits.OAuthStateLifetimeMinutes),
                            connectionName: name,
                            accountEmail: normalized == EmailProviderKinds.Gmail
                                ? accountEmail
                                : null);
                    }
                    catch (EmailOAuthStateException exception)
                    {
                        return EmailProblems.Create(
                            context, 400, exception.Code, "OAuth configuration error", exception.Message);
                    }
                    catch (EmailValidationException exception)
                    {
                        return EmailProblems.Validation(context, exception.Message);
                    }

                    var scopes = EmailOAuthScopes.Approved(options, normalized);
                    var challenge = EmailOAuthStateStore.CodeChallenge(issue.CodeVerifier);
                    var authorizationUrl = BuildAuthorizationUrl(
                        options, normalized, issue, challenge, scopes);
                    await Task.CompletedTask.ConfigureAwait(false);
                    return EmailEndpointSupport.JsonWithEtag(
                        new EmailOAuthStartDto(
                            authorizationUrl,
                            issue.State,
                            challenge,
                            "S256",
                            scopes,
                            ConsentText(normalized),
                            issue.ReturnRoute),
                        "\"email-oauth\"");
                }));

        group.MapGet("/connections/{provider}/callback",
            async Task<IResult> (HttpContext context, string provider) =>
                await EmailEndpointSupport.ExecuteAsync(context, async () =>
                {
                    if (!EmailEndpointSupport.TryResolveScope(
                            context, rbac, RbacPermissions.EmailConnectionsManage,
                            out var scope, out var error))
                    {
                        return error!;
                    }

                    var normalized = NormalizeProvider(provider);
                    if (normalized is null)
                    {
                        return EmailProblems.Validation(
                            context, "provider must be google/gmail or microsoft/graph.");
                    }

                    if (options.ProviderConfigurationError(normalized) is { } configurationError)
                    {
                        return EmailProblems.ProviderUnavailable(context, configurationError);
                    }

                    if (!string.IsNullOrWhiteSpace(context.Request.Query["error"].FirstOrDefault()))
                    {
                        return EmailProblems.Create(
                            context, 400, "email.oauth.consent-denied",
                            "Consent not granted", "The provider authorization was not granted.");
                    }

                    var code = context.Request.Query["code"].FirstOrDefault();
                    var state = context.Request.Query["state"].FirstOrDefault();
                    var approvedRedirect = normalized == EmailProviderKinds.Gmail
                        ? options.Google.RedirectUri
                        : options.Microsoft.RedirectUri;
                    if (string.IsNullOrWhiteSpace(code)
                        || !oauthStates.TryConsume(
                            state,
                            normalized,
                            approvedRedirect,
                            scope.Principal.Id,
                            scope.OrganizationId,
                            DateTimeOffset.UtcNow,
                            out var stateEntry)
                        || stateEntry is null)
                    {
                        return EmailProblems.Create(
                            context, 400, "email.oauth.invalid-state",
                            "Invalid OAuth state",
                            "The OAuth state is invalid, expired or already used.");
                    }

                    var providerInstance = workflow?.Providers.GetValueOrDefault(normalized) as IEmailOAuthProvider;
                    if (providerInstance is null)
                    {
                        return EmailProblems.ProviderUnavailable(
                            context, "The OAuth email provider is not available.");
                    }

                    EmailOAuthSecret secret;
                    try
                    {
                        secret = await providerInstance
                            .ExchangeAuthorizationCodeAsync(
                                code, stateEntry.CodeVerifier, stateEntry.RedirectUri,
                                context.RequestAborted)
                            .ConfigureAwait(false);
                    }
                    catch (EmailOAuthException exception)
                    {
                        var status = exception.Code == "email.oauth.not_configured"
                            ? StatusCodes.Status503ServiceUnavailable
                            : StatusCodes.Status400BadRequest;
                        return EmailProblems.Create(
                            context, status, exception.Code, "OAuth exchange failed",
                            exception.SafeMessage);
                    }

                    if (recorder.Preflight() is { } auditError)
                    {
                        return auditError;
                    }

                    var now = DateTimeOffset.UtcNow;
                    var connectionId = EmailIds.NewConnectionId();
                    var configJson = EmailValidation.CanonicalConfigJson(
                        normalized,
                        JsonDocument.Parse(normalized == EmailProviderKinds.MicrosoftGraph
                            ? JsonSerializer.Serialize(new { tenantId = options.Microsoft.TenantId })
                            : "{}").RootElement.Clone());
                    var defaultName = normalized == EmailProviderKinds.Gmail
                        ? "Gmail"
                        : "Microsoft Graph";
                    var name = stateEntry.ConnectionName ?? defaultName;
                    if (store.ListConnections(scope.OrganizationId)
                            .Any(item => string.Equals(item.Name, name, StringComparison.OrdinalIgnoreCase)))
                    {
                        name = $"{name} {connectionId[^6..]}";
                    }

                    var record = store.CreateConnection(new EmailConnectionRecord(
                        scope.OrganizationId,
                        connectionId,
                        name,
                        normalized,
                        EmailConnectionStatuses.Pending,
                        configJson,
                        EmailSecretReferences.ForConnection(scope.OrganizationId, connectionId),
                        JsonSerializer.Serialize(secret.GrantedScopes),
                        "[]",
                        secret.AccountLabel ?? stateEntry.AccountLabel,
                        1,
                        null,
                        null,
                        null,
                        now,
                        now,
                        null));
                    try
                    {
                        await vault.SetAsync(
                                scope.OrganizationId, connectionId, secret.ToJson(),
                                context.RequestAborted)
                            .ConfigureAwait(false);
                    }
                    catch (EmailVaultException)
                    {
                        store.DeleteConnectionForRollback(scope.OrganizationId, connectionId);
                        return EmailProblems.VaultUnavailable(context);
                    }

                    try
                    {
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
                                ["providerKind"] = normalized,
                                ["status"] = record.Status,
                                ["version"] = record.Version,
                                ["connectionCount"] = store.ListConnections(scope.OrganizationId).Count,
                            },
                            rollback: () => store.DeleteConnectionForRollback(scope.OrganizationId, connectionId));
                        recorder.RecordMandatory(
                            context,
                            EmailAuditEvents.ConnectionConnected,
                            EmailAuditEvents.EmailCategory,
                            "connect",
                            "email_connection",
                            connectionId,
                            new Dictionary<string, object?>
                            {
                                ["connectionId"] = connectionId,
                                ["providerKind"] = normalized,
                                ["status"] = record.Status,
                                ["version"] = record.Version,
                            },
                            rollback: () => store.DeleteConnectionForRollback(scope.OrganizationId, connectionId));
                    }
                    catch
                    {
                        await TryRemoveSecretAsync(vault, scope.OrganizationId, connectionId, context.RequestAborted)
                            .ConfigureAwait(false);
                        throw;
                    }

                    if (workflow is not null)
                    {
                        var verification = await workflow.VerifyConnectionAsync(
                                scope.OrganizationId,
                                scope.Principal.Id,
                                connectionId,
                                record.Version,
                                context.RequestAborted)
                            .ConfigureAwait(false);
                        if (!verification.Success)
                        {
                            var failed = store.GetConnection(scope.OrganizationId, connectionId)
                                ?? record;
                            return EmailEndpointSupport.JsonWithEtag(
                                new EmailOAuthCallbackDto(
                                    EmailDtoMapper.ToDto(failed, secretSet: true, vaultAvailable: true),
                                    stateEntry.ReturnRoute),
                                EmailEndpointSupport.Etag(connectionId, failed.Version));
                        }
                    }

                    var updated = store.GetConnection(scope.OrganizationId, connectionId) ?? record;
                    return EmailEndpointSupport.JsonWithEtag(
                        new EmailOAuthCallbackDto(
                            EmailDtoMapper.ToDto(updated, secretSet: true, vaultAvailable: true),
                            stateEntry.ReturnRoute),
                        EmailEndpointSupport.Etag(connectionId, updated.Version));
                }));
    }

    private static string? NormalizeProvider(string? provider) =>
        (provider ?? string.Empty).Trim().ToLowerInvariant() switch
        {
            "google" or "gmail" => EmailProviderKinds.Gmail,
            "microsoft" or "microsoft_graph" or "graph" => EmailProviderKinds.MicrosoftGraph,
            _ => null,
        };

    private static string BuildAuthorizationUrl(
        EmailOptions options,
        string provider,
        EmailOAuthStateEntry state,
        string challenge,
        IReadOnlyList<string> scopes)
    {
        var query = new StringBuilder();
        void Add(string name, string value)
        {
            if (query.Length > 0)
            {
                query.Append('&');
            }

            query.Append(Uri.EscapeDataString(name)).Append('=')
                .Append(Uri.EscapeDataString(value));
        }

        if (provider == EmailProviderKinds.Gmail)
        {
            Add("response_type", "code");
            Add("client_id", options.Google.ClientId);
            Add("redirect_uri", state.RedirectUri);
            Add("scope", string.Join(' ', scopes));
            Add("state", state.State);
            Add("code_challenge", challenge);
            Add("code_challenge_method", "S256");
            Add("access_type", "offline");
            Add("prompt", "consent");
            Add("include_granted_scopes", "false");
            return $"{GmailAuthorizationEndpoint}?{query}";
        }

        Add("response_type", "code");
        Add("client_id", options.Microsoft.ClientId);
        Add("redirect_uri", state.RedirectUri);
        Add("response_mode", "query");
        Add("scope", string.Join(' ', scopes));
        Add("state", state.State);
        Add("code_challenge", challenge);
        Add("code_challenge_method", "S256");
        Add("prompt", "select_account");
        var tenant = Uri.EscapeDataString(options.Microsoft.TenantId);
        return $"https://login.microsoftonline.com/{tenant}/oauth2/v2.0/authorize?{query}";
    }

    private static string ConsentText(string provider) => provider == EmailProviderKinds.Gmail
        ? "StoryForge will connect to the selected Gmail mailbox to send approved plain-text messages. "
            + "Inbound read is not requested unless the operator explicitly enabled the reviewed restricted scope. "
            + "Disconnecting revokes the stored token and stops future sends and polls; messages already in Gmail stay in Gmail."
        : "StoryForge will connect to the selected Microsoft 365 mailbox using delegated Mail.Send"
            + (provider == EmailProviderKinds.MicrosoftGraph ? " (and Mail.Read only when inbound read is enabled)" : string.Empty)
            + ". No application permissions or shared-mailbox permissions are requested. "
            + "Disconnecting revokes the stored token and stops future sends and polls; messages already in Exchange Online stay there.";

    private static async Task TryRemoveSecretAsync(
        IEmailSecretVault vault,
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken)
    {
        try
        {
            await vault.RemoveAsync(organizationId, connectionId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception)
        {
            // Best-effort rollback; the connection row is removed and the vault entry is orphaned.
        }
    }
}
