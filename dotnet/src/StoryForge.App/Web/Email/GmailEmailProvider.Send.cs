using System.Text;
using System.Text.Json;
using StoryForge.Email;

namespace StoryForge.App.Web.Email;

internal sealed partial class GmailEmailProvider
{
    public async Task<EmailProviderSendResult> SendAsync(
        EmailProviderSendRequest request,
        LocalEmailHostAllowlist allowlist,
        CancellationToken cancellationToken)
    {
        EmailOAuthSecret secret;
        string message;
        string rfcMessageId;
        try
        {
            if (_options.ProviderConfigurationError(EmailProviderKinds.Gmail) is { } configurationError)
            {
                return EmailProviderSendResult.PreHandoffFailed(
                    "email.oauth.not_configured", configurationError);
            }

            secret = EmailOAuthSupport.ParseStored(
                _options, EmailProviderKinds.Gmail, request.SecretJson);
            var to = EmailValidation.ReadAddressList(request.Version.ToJson, "to");
            var cc = EmailValidation.ReadAddressList(request.Version.CcJson, "cc");
            var bcc = EmailValidation.ReadAddressList(request.Version.BccJson, "bcc");
            if (to.Concat(cc).Concat(bcc).Count() > EmailWorkflowLimits.MaxRecipients)
            {
                return EmailProviderSendResult.PreHandoffFailed(
                    "email.validation", "Recipient count exceeds 50.");
            }

            var fromAddress = request.Connection.AccountLabel ?? secret.AccountLabel;
            string validFrom;
            try
            {
                validFrom = EmailValidation.ValidateEmailAddress(fromAddress, "accountEmail");
            }
            catch (EmailValidationException)
            {
                return EmailProviderSendResult.PreHandoffFailed(
                    "provider.identity_unavailable",
                    "The Gmail connection needs a valid connected account email address before sending.");
            }

            message = EmailMime.BuildPlainTextMessage(
                validFrom, null, request.Version, to, cc, bcc,
                request.Attachments, request.AttachmentContents, request.SentMarker);
            rfcMessageId = EmailMime.ReadMessageId(message)
                ?? $"<{Guid.NewGuid():N}@storyforge.local>";
        }
        catch (EmailOAuthException exception)
        {
            return EmailProviderSendResult.PreHandoffFailed(exception.Code, exception.SafeMessage);
        }
        catch (EmailValidationException exception)
        {
            return EmailProviderSendResult.PreHandoffFailed("email.validation", exception.Message);
        }

        if (Encoding.UTF8.GetByteCount(message) > 20 * 1024 * 1024)
        {
            return EmailProviderSendResult.PreHandoffFailed(
                "message.too_large", "The message exceeds the Gmail API size limit.");
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(request.Timeout);
        try
        {
            if (secret.NeedsRefresh(_clock()))
            {
                secret = await EmailOAuthSupport.RefreshAsync(
                        _http, _options, EmailProviderKinds.Gmail, TokenEndpoint, secret,
                        request.Timeout, linked.Token, request.PersistSecretAsync, _clientSecret)
                    .ConfigureAwait(false);
            }

            var raw = Convert.ToBase64String(Encoding.UTF8.GetBytes(message))
                .Replace('+', '-').Replace('/', '_').TrimEnd('=');
            using var content = new StringContent(
                JsonSerializer.Serialize(new { raw }),
                Encoding.UTF8,
                "application/json");
            using var httpRequest = NewRequest(
                HttpMethod.Post, "/users/me/messages/send", secret.AccessToken);
            httpRequest.Content = content;

            try
            {
                await request.BeforeHandoff(linked.Token).ConfigureAwait(false);
            }
            catch
            {
                return EmailProviderSendResult.PreHandoffFailed(
                    "email.send.handoff_not_persisted",
                    "The handoff checkpoint could not be saved; the message was not sent.");
            }

            HttpResponseMessage response;
            try
            {
                response = await _http.SendAsync(httpRequest, linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return EmailProviderSendResult.UnknownResult(
                    "provider.unknown",
                    "The Gmail request timed out after handoff; the message may have been accepted.");
            }
            catch (HttpRequestException)
            {
                return EmailProviderSendResult.UnknownResult(
                    "provider.unknown",
                    "The Gmail connection was lost after handoff; the message may have been accepted.");
            }

            using (response)
            {
                using var document = await EmailOAuthSupport
                    .TryReadJsonAsync(response, linked.Token)
                    .ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    if (document is null
                        || !document.RootElement.TryGetProperty("id", out var idValue)
                        || idValue.ValueKind != JsonValueKind.String
                        || string.IsNullOrWhiteSpace(idValue.GetString()))
                    {
                        return EmailProviderSendResult.UnknownResult(
                            "provider.unknown",
                            "Gmail accepted the request but returned an invalid response.");
                    }

                    var threadId = document.RootElement.TryGetProperty("threadId", out var threadValue)
                        && threadValue.ValueKind == JsonValueKind.String
                            ? threadValue.GetString()
                            : null;
                    return EmailProviderSendResult.Accepted(
                        idValue.GetString(), threadId, rfcMessageId);
                }

                var failure = MapHttpFailure(response, document?.RootElement);
                if (failure.Retryable)
                {
                    return EmailProviderSendResult.PreHandoffRetryable(
                        failure.Code, failure.SafeMessage, failure.RetryAfter);
                }

                return EmailProviderSendResult.PreHandoffFailed(failure.Code, failure.SafeMessage);
            }
        }
        catch (EmailOAuthException exception)
        {
            return EmailProviderSendResult.PreHandoffFailed(exception.Code, exception.SafeMessage);
        }
    }
}
