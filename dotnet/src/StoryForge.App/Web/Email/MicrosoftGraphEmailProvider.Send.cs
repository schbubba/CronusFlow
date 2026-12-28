using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StoryForge.Email;

namespace StoryForge.App.Web.Email;

internal sealed partial class MicrosoftGraphEmailProvider
{
    public async Task<EmailProviderSendResult> SendAsync(
        EmailProviderSendRequest request,
        LocalEmailHostAllowlist allowlist,
        CancellationToken cancellationToken)
    {
        EmailOAuthSecret secret;
        string rfcMessageId;
        JsonObject payload;
        try
        {
            if (_options.ProviderConfigurationError(EmailProviderKinds.MicrosoftGraph) is { } configurationError)
            {
                return EmailProviderSendResult.PreHandoffFailed(
                    "email.oauth.not_configured", configurationError);
            }

            secret = EmailOAuthSupport.ParseStored(
                _options, EmailProviderKinds.MicrosoftGraph, request.SecretJson);
            var to = EmailValidation.ReadAddressList(request.Version.ToJson, "to");
            var cc = EmailValidation.ReadAddressList(request.Version.CcJson, "cc");
            var bcc = EmailValidation.ReadAddressList(request.Version.BccJson, "bcc");
            if (to.Concat(cc).Concat(bcc).Count() > EmailWorkflowLimits.MaxRecipients)
            {
                return EmailProviderSendResult.PreHandoffFailed(
                    "email.validation", "Recipient count exceeds 50.");
            }

            var domain = (request.Connection.AccountLabel ?? secret.AccountLabel ?? "storyforge.local")
                .Split('@').LastOrDefault() ?? "storyforge.local";
            if (domain.Length == 0 || domain.Any(character => !char.IsAsciiLetterOrDigit(character)
                && character is not ('.' or '-')))
            {
                domain = "storyforge.local";
            }

            rfcMessageId = $"<{Guid.NewGuid():N}@{domain}>";
            payload = BuildSendPayload(request, to, cc, bcc, rfcMessageId);
        }
        catch (EmailOAuthException exception)
        {
            return EmailProviderSendResult.PreHandoffFailed(exception.Code, exception.SafeMessage);
        }
        catch (EmailValidationException exception)
        {
            return EmailProviderSendResult.PreHandoffFailed("email.validation", exception.Message);
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(request.Timeout);
        try
        {
            if (secret.NeedsRefresh(_clock()))
            {
                secret = await EmailOAuthSupport.RefreshAsync(
                        _http, _options, EmailProviderKinds.MicrosoftGraph, TokenEndpoint,
                        secret, request.Timeout, linked.Token, request.PersistSecretAsync, _clientSecret)
                    .ConfigureAwait(false);
            }

            using var httpRequest = NewRequest(HttpMethod.Post, "/me/sendMail", secret.AccessToken);
            httpRequest.Content = new StringContent(
                payload.ToJsonString(), Encoding.UTF8, "application/json");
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
                    "The Microsoft Graph request timed out after handoff; the message may have been accepted.");
            }
            catch (HttpRequestException)
            {
                return EmailProviderSendResult.UnknownResult(
                    "provider.unknown",
                    "The Microsoft Graph connection was lost after handoff; the message may have been accepted.");
            }

            using (response)
            {
                using var document = await EmailOAuthSupport
                    .TryReadJsonAsync(response, linked.Token)
                    .ConfigureAwait(false);
                if (response.IsSuccessStatusCode)
                {
                    var id = document is not null
                        && document.RootElement.TryGetProperty("id", out var idValue)
                        && idValue.ValueKind == JsonValueKind.String
                            ? idValue.GetString()
                            : null;
                    var threadId = document is not null
                        && document.RootElement.TryGetProperty("conversationId", out var threadValue)
                        && threadValue.ValueKind == JsonValueKind.String
                            ? threadValue.GetString()
                            : null;
                    return EmailProviderSendResult.Accepted(id, threadId, rfcMessageId);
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

    private static JsonObject BuildSendPayload(
        EmailProviderSendRequest request,
        IReadOnlyList<string> to,
        IReadOnlyList<string> cc,
        IReadOnlyList<string> bcc,
        string rfcMessageId)
    {
        var message = new JsonObject
        {
            ["subject"] = request.Version.Subject,
            ["body"] = new JsonObject
            {
                ["contentType"] = "Text",
                ["content"] = request.Version.BodyText,
            },
            ["toRecipients"] = Recipients(to),
            ["internetMessageHeaders"] = new JsonArray(
                new JsonObject
                {
                    ["name"] = "X-StoryForge-Sent-Marker",
                    ["value"] = request.SentMarker,
                },
                new JsonObject
                {
                    ["name"] = "Message-ID",
                    ["value"] = rfcMessageId,
                }),
        };
        if (cc.Count > 0)
        {
            message["ccRecipients"] = Recipients(cc);
        }

        if (bcc.Count > 0)
        {
            message["bccRecipients"] = Recipients(bcc);
        }

        if (request.Attachments.Count > 0)
        {
            var attachments = new JsonArray();
            for (var index = 0; index < request.Attachments.Count; index++)
            {
                var meta = request.Attachments[index];
                var content = request.AttachmentContents[index];
                attachments.Add(new JsonObject
                {
                    ["@odata.type"] = "#microsoft.graph.fileAttachment",
                    ["name"] = meta.FileName,
                    ["contentType"] = meta.MediaType,
                    ["contentBytes"] = Convert.ToBase64String(content.Content),
                });
            }

            message["attachments"] = attachments;
        }

        return new JsonObject
        {
            ["message"] = message,
            ["saveToSentItems"] = true,
        };
    }

    private static JsonArray Recipients(IReadOnlyList<string> addresses)
    {
        var array = new JsonArray();
        foreach (var address in addresses)
        {
            array.Add(new JsonObject
            {
                ["emailAddress"] = new JsonObject { ["address"] = address },
            });
        }

        return array;
    }
}
