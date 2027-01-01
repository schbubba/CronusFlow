using System.Net;
using System.Net.Http.Headers;
using CronusFlow.Email;

namespace CronusFlow.App.Web.Email;

/// <summary>
/// Optional Gmail API adapter. It is disabled unless the host operator enables
/// and configures Gmail, requests only the approved scopes, sends through
/// messages.send, and polls bounded messages without fetching attachment bytes.
/// Live Google verification/CASA and account limits remain external evidence.
/// </summary>
internal sealed partial class GmailEmailProvider : IEmailOAuthProvider
{
    private const string ApiBase = "https://gmail.googleapis.com/gmail/v1";
    private const string TokenEndpoint = "https://oauth2.googleapis.com/token";
    private const string TokenInfoEndpoint = "https://oauth2.googleapis.com/tokeninfo";
    private const string RevokeEndpoint = "https://oauth2.googleapis.com/revoke";

    private readonly EmailOptions _options;
    private readonly HttpClient _http;
    private readonly Func<DateTimeOffset> _clock;
    private readonly string? _clientSecret;

    public GmailEmailProvider(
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

    public string ProviderKind => EmailProviderKinds.Gmail;

    public EmailProviderCapabilities Capabilities =>
        new(Verify: true, Send: true,
            Fetch: ApprovedScopes.Contains(EmailOAuthScopes.GmailReadOnly),
            ReturnsProviderMessageId: true);

    public IReadOnlyList<string> ApprovedScopes =>
        EmailOAuthScopes.Approved(_options, EmailProviderKinds.Gmail);

    public Task<EmailOAuthSecret> ExchangeAuthorizationCodeAsync(
        string code,
        string codeVerifier,
        string redirectUri,
        CancellationToken cancellationToken) =>
        EmailOAuthSupport.TokenExchangeAsync(
            _http,
            _options,
            EmailProviderKinds.Gmail,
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
            var secret = EmailOAuthSecret.Parse(secretJson, EmailProviderKinds.Gmail);
            var token = secret.RefreshToken ?? secret.AccessToken;
            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                $"{RevokeEndpoint}?token={Uri.EscapeDataString(token)}");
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
}
