using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CronusFlow.Email;

namespace CronusFlow.App.Web.Email;

/// <summary>
/// Optional Microsoft Graph adapter using delegated Auth Code + PKCE. It
/// requests delegated Mail.Send (and Mail.Read only when inbound is enabled),
/// never requests application permissions or Mail.Send.Shared/Mail.ReadWrite,
/// and never calls the attachment content endpoint.
/// </summary>
internal sealed partial class MicrosoftGraphEmailProvider : IEmailOAuthProvider
{
    private const string GraphBase = "https://graph.microsoft.com/v1.0";

    private readonly EmailOptions _options;
    private readonly HttpClient _http;
    private readonly Func<DateTimeOffset> _clock;
    private readonly string? _clientSecret;

    public MicrosoftGraphEmailProvider(
        EmailOptions options,
        HttpClient? http = null,
        Func<DateTimeOffset>? clock = null,
        string? clientSecret = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _http = http ?? new HttpClient();
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _clientSecret = clientSecret;
    }

    public string ProviderKind => EmailProviderKinds.MicrosoftGraph;

    public EmailProviderCapabilities Capabilities =>
        new(Verify: true, Send: true,
            Fetch: ApprovedScopes.Contains(EmailOAuthScopes.MicrosoftMailRead),
            ReturnsProviderMessageId: false);

    public IReadOnlyList<string> ApprovedScopes =>
        EmailOAuthScopes.Approved(_options, EmailProviderKinds.MicrosoftGraph);

    private string TokenEndpoint =>
        $"https://login.microsoftonline.com/{Uri.EscapeDataString(_options.Microsoft.TenantId)}/oauth2/v2.0/token";

    public Task<EmailOAuthSecret> ExchangeAuthorizationCodeAsync(
        string code,
        string codeVerifier,
        string redirectUri,
        CancellationToken cancellationToken) =>
        EmailOAuthSupport.TokenExchangeAsync(
            _http,
            _options,
            EmailProviderKinds.MicrosoftGraph,
            TokenEndpoint,
            new Dictionary<string, string>
            {
                ["code"] = code,
                ["redirect_uri"] = redirectUri,
                ["grant_type"] = "authorization_code",
                ["code_verifier"] = codeVerifier,
            },
            fallbackRefreshToken: null,
            TimeSpan.FromSeconds(EmailWorkflowLimits.SendTimeoutSeconds),
            cancellationToken,
            clientSecret: _clientSecret);

    public async Task<bool> RevokeAsync(
        EmailConnectionRecord connection,
        string secretJson,
        CancellationToken cancellationToken)
    {
        try
        {
            var secret = EmailOAuthSecret.Parse(secretJson, EmailProviderKinds.MicrosoftGraph);
            using var request = new HttpRequestMessage(
                HttpMethod.Post, $"{GraphBase}/me/revokeSignInSessions");
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", secret.AccessToken);
            using var response = await _http
                .SendAsync(request, cancellationToken)
                .ConfigureAwait(false);
            return response.IsSuccessStatusCode || response.StatusCode == HttpStatusCode.BadRequest;
        }
        catch (Exception exception) when (exception is EmailValidationException
            or HttpRequestException or OperationCanceledException)
        {
            return false;
        }
    }

    public async Task<EmailProviderVerifyResult> VerifyAsync(
        EmailConnectionRecord connection,
        string secretJson,
        TimeSpan timeout,
        LocalEmailHostAllowlist allowlist,
        CancellationToken cancellationToken)
    {
        try
        {
            if (_options.ProviderConfigurationError(EmailProviderKinds.MicrosoftGraph) is { } configurationError)
            {
                return new EmailProviderVerifyResult(
                    false, "email.oauth.not_configured", configurationError, null, []);
            }

            var secret = EmailOAuthSupport.ParseStored(
                _options, EmailProviderKinds.MicrosoftGraph, secretJson);
            string? updatedJson = null;
            if (secret.NeedsRefresh(_clock()))
            {
                secret = await EmailOAuthSupport.RefreshAsync(
                        _http, _options, EmailProviderKinds.MicrosoftGraph, TokenEndpoint,
                        secret, timeout, cancellationToken, clientSecret: _clientSecret)
                    .ConfigureAwait(false);
                updatedJson = secret.ToJson();
            }

            var label = secret.AccountLabel
                ?? EmailOAuthSupport.ClaimValue(
                    secret.AccessToken, "upn", "unique_name", "preferred_username", "email");
            if (string.IsNullOrWhiteSpace(label) || label.Length > 200 || label.Any(char.IsControl))
            {
                return new EmailProviderVerifyResult(
                    false, "provider.invalid_response",
                    "The delegated Microsoft identity has no mailbox label.", null, []);
            }

            var capabilities = new List<string> { "verify", "send" };
            if (ApprovedScopes.Contains(EmailOAuthScopes.MicrosoftMailRead))
            {
                capabilities.Add("fetch");
            }

            return new EmailProviderVerifyResult(
                true, null, null, label, capabilities, "graph.delegated_verified", updatedJson);
        }
        catch (EmailOAuthException exception)
        {
            return new EmailProviderVerifyResult(false, exception.Code, exception.SafeMessage, null, []);
        }
        catch (EmailValidationException exception)
        {
            return new EmailProviderVerifyResult(false, "email.validation", exception.Message, null, []);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new EmailProviderVerifyResult(
                false, "provider.timeout", "The Microsoft Graph request timed out.", null, []);
        }
        catch (HttpRequestException)
        {
            return new EmailProviderVerifyResult(
                false, "provider.network", "The Microsoft Graph API could not be reached.", null, []);
        }
    }
}
