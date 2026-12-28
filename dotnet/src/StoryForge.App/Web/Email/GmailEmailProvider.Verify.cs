using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using StoryForge.Email;

namespace StoryForge.App.Web.Email;

internal sealed partial class GmailEmailProvider
{
    public async Task<EmailProviderVerifyResult> VerifyAsync(
        EmailConnectionRecord connection,
        string secretJson,
        TimeSpan timeout,
        LocalEmailHostAllowlist allowlist,
        CancellationToken cancellationToken)
    {
        try
        {
            if (_options.ProviderConfigurationError(EmailProviderKinds.Gmail) is { } configurationError)
            {
                return new EmailProviderVerifyResult(
                    false, "email.oauth.not_configured", configurationError, null, []);
            }

            var secret = EmailOAuthSupport.ParseStored(_options, EmailProviderKinds.Gmail, secretJson);
            string? updatedJson = null;
            if (secret.NeedsRefresh(_clock()))
            {
                secret = await EmailOAuthSupport.RefreshAsync(
                        _http, _options, EmailProviderKinds.Gmail, TokenEndpoint, secret,
                        timeout, cancellationToken, clientSecret: _clientSecret)
                    .ConfigureAwait(false);
                updatedJson = secret.ToJson();
            }

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            linked.CancelAfter(timeout);
            var hasInboundRead = ApprovedScopes.Contains(EmailOAuthScopes.GmailReadOnly);
            string? label;
            string evidence;
            if (hasInboundRead)
            {
                using var request = NewRequest(HttpMethod.Get, "/users/me/profile", secret.AccessToken);
                using var response = await _http.SendAsync(request, linked.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    var failure = MapHttpFailure(response, responseBody: null);
                    return new EmailProviderVerifyResult(
                        false, failure.Code, failure.SafeMessage, null, []);
                }

                using var document = await EmailOAuthSupport
                    .TryReadJsonAsync(response, linked.Token)
                    .ConfigureAwait(false);
                label = document is not null
                    && document.RootElement.TryGetProperty("emailAddress", out var addressValue)
                        ? addressValue.GetString()
                        : secret.AccountLabel;
                evidence = "gmail.profile_verified";
            }
            else
            {
                // gmail.send cannot call users.getProfile (it needs a read scope),
                // so send-only connections validate the active token and approved
                // scope set through Google's OAuth token-info endpoint instead.
                using var request = new HttpRequestMessage(
                    HttpMethod.Get,
                    $"{TokenInfoEndpoint}?access_token={Uri.EscapeDataString(secret.AccessToken)}");
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                using var response = await _http.SendAsync(request, linked.Token).ConfigureAwait(false);
                using var document = await EmailOAuthSupport
                    .TryReadJsonAsync(response, linked.Token)
                    .ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    if (response.StatusCode is HttpStatusCode.BadRequest or HttpStatusCode.Unauthorized)
                    {
                        return new EmailProviderVerifyResult(
                            false, "connection.auth_failed",
                            "The Gmail credentials were rejected or expired.", null, []);
                    }

                    var failure = MapHttpFailure(response, document?.RootElement);
                    return new EmailProviderVerifyResult(
                        false, failure.Code, failure.SafeMessage, null, []);
                }

                var tokenScopes = document is not null
                    && document.RootElement.TryGetProperty("scope", out var scopeValue)
                    && scopeValue.ValueKind == JsonValueKind.String
                        ? (scopeValue.GetString() ?? string.Empty)
                            .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                        : [];
                if (!EmailOAuthScopes.ScopeSetMatches(tokenScopes, ApprovedScopes))
                {
                    return new EmailProviderVerifyResult(
                        false, "email.oauth.scope-not-approved",
                        "The Google token scopes do not match the approved Gmail scope set.", null, []);
                }

                label = secret.AccountLabel
                    ?? (document is not null
                        && document.RootElement.TryGetProperty("email", out var emailValue)
                        && emailValue.ValueKind == JsonValueKind.String
                            ? emailValue.GetString()
                            : null)
                    ?? connection.AccountLabel;
                evidence = "gmail.token_verified";
            }

            label ??= connection.AccountLabel ?? secret.AccountLabel;
            var validLabel = false;
            if (!string.IsNullOrWhiteSpace(label) && label.Length <= 200 && !label.Any(char.IsControl))
            {
                try
                {
                    _ = EmailValidation.ValidateEmailAddress(label, "accountEmail");
                    validLabel = true;
                }
                catch (EmailValidationException)
                {
                    validLabel = false;
                }
            }

            if (!validLabel)
            {
                return new EmailProviderVerifyResult(
                    false, "provider.identity_unavailable",
                    "The Gmail connection needs the connected account email address for send-only access.", null, []);
            }

            var capabilities = new List<string> { "verify", "send" };
            if (hasInboundRead)
            {
                capabilities.Add("fetch");
            }

            return new EmailProviderVerifyResult(
                true, null, null, label, capabilities, evidence, updatedJson);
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
                false, "provider.timeout", "The Gmail request timed out.", null, []);
        }
        catch (HttpRequestException)
        {
            return new EmailProviderVerifyResult(
                false, "provider.network", "The Gmail API could not be reached.", null, []);
        }
    }
}
