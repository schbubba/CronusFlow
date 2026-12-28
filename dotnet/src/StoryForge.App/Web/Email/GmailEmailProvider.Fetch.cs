using System.Text;
using System.Text.Json;
using StoryForge.Email;

namespace StoryForge.App.Web.Email;

internal sealed partial class GmailEmailProvider
{
    public async Task<EmailProviderFetchResult> FetchAsync(
        EmailProviderFetchRequest request,
        LocalEmailHostAllowlist allowlist,
        CancellationToken cancellationToken)
    {
        if (!ApprovedScopes.Contains(EmailOAuthScopes.GmailReadOnly))
        {
            return Failure(
                "email.oauth.scope-not-approved",
                "Gmail inbound read is disabled until the restricted-scope review path is accepted.",
                request.UidValidity);
        }

        var maxBytes = Math.Clamp(
            request.MaxMessageBytes,
            EmailInboundLimits.MinMessageBytes,
            EmailInboundLimits.MaxMessageBytes);
        var maxMessages = Math.Clamp(request.MaxMessages, 1, EmailInboundLimits.MaxMessagesPerPoll);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(request.Timeout);
        try
        {
            var secret = EmailOAuthSupport.ParseStored(
                _options, EmailProviderKinds.Gmail, request.SecretJson);
            if (secret.NeedsRefresh(_clock()))
            {
                secret = await EmailOAuthSupport.RefreshAsync(
                        _http, _options, EmailProviderKinds.Gmail, TokenEndpoint, secret,
                        request.Timeout, linked.Token, request.PersistSecretAsync, _clientSecret)
                    .ConfigureAwait(false);
            }

            var messages = new List<EmailFetchedMessage>();
            var rejected = new List<EmailRejectedFetch>();
            if (!string.IsNullOrWhiteSpace(request.CanonicalId))
            {
                var id = ParseCanonicalId(request.CanonicalId);
                if (id is null)
                {
                    return Failure("email.fetch.invalid_identity",
                        "The Gmail message identity is invalid.", request.UidValidity);
                }

                await FetchOneAsync(
                        secret.AccessToken, id, request, maxBytes, messages, rejected, linked.Token)
                    .ConfigureAwait(false);
                return new EmailProviderFetchResult(
                    true, null, null, 0, messages, rejected, request.CursorJson ?? "{}");
            }

            var (ids, nextCursor) = await ListMessageIdsAsync(
                    secret.AccessToken, request, maxMessages, linked.Token)
                .ConfigureAwait(false);
            foreach (var id in ids)
            {
                await FetchOneAsync(
                        secret.AccessToken, id, request, maxBytes, messages, rejected, linked.Token)
                    .ConfigureAwait(false);
            }

            return new EmailProviderFetchResult(
                true, null, null, 0, messages, rejected, nextCursor);
        }
        catch (EmailOAuthException exception)
        {
            return Failure(exception.Code, exception.SafeMessage, request.UidValidity);
        }
        catch (EmailValidationException exception)
        {
            return Failure("email.validation", exception.Message, request.UidValidity);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Failure("provider.timeout", "The Gmail fetch timed out.", request.UidValidity);
        }
        catch (HttpRequestException)
        {
            return Failure("provider.network", "The Gmail API could not be reached.", request.UidValidity);
        }
    }

    private async Task<(IReadOnlyList<string> Ids, string NextCursor)> ListMessageIdsAsync(
        string accessToken,
        EmailProviderFetchRequest request,
        int maxMessages,
        CancellationToken cancellationToken)
    {
        string? historyId = null;
        if (!string.IsNullOrWhiteSpace(request.CursorJson))
        {
            try
            {
                using var cursor = JsonDocument.Parse(request.CursorJson);
                if (cursor.RootElement.TryGetProperty("historyId", out var value)
                    && value.ValueKind is JsonValueKind.String or JsonValueKind.Number)
                {
                    historyId = value.ValueKind == JsonValueKind.String
                        ? value.GetString()
                        : value.GetRawText();
                }
            }
            catch (JsonException)
            {
                historyId = null;
            }
        }

        if (!string.IsNullOrWhiteSpace(historyId))
        {
            var path = $"/users/me/history?startHistoryId={Uri.EscapeDataString(historyId)}"
                + $"&maxResults={maxMessages}&historyTypes=messageAdded";
            using var document = await GetJsonAsync(path, accessToken, cancellationToken)
                .ConfigureAwait(false);
            var ids = new List<string>();
            if (document.RootElement.TryGetProperty("history", out var history)
                && history.ValueKind == JsonValueKind.Array)
            {
                foreach (var entry in history.EnumerateArray())
                {
                    if (entry.TryGetProperty("messagesAdded", out var added)
                        && added.ValueKind == JsonValueKind.Array)
                    {
                        foreach (var item in added.EnumerateArray())
                        {
                            if (item.TryGetProperty("message", out var message)
                                && message.TryGetProperty("id", out var idValue)
                                && idValue.ValueKind == JsonValueKind.String
                                && !string.IsNullOrWhiteSpace(idValue.GetString())
                                && !ids.Contains(idValue.GetString()!, StringComparer.Ordinal))
                            {
                                ids.Add(idValue.GetString()!);
                            }
                        }
                    }

                    if (ids.Count >= maxMessages)
                    {
                        break;
                    }
                }
            }

            var nextHistory = document.RootElement.TryGetProperty("historyId", out var top)
                && top.ValueKind is JsonValueKind.String or JsonValueKind.Number
                    ? top.ValueKind == JsonValueKind.String ? top.GetString() : top.GetRawText()
                    : historyId;
            return (ids.Take(maxMessages).ToArray(), Cursor(historyId: nextHistory));
        }

        var label = string.IsNullOrWhiteSpace(request.Folder) ? "INBOX" : request.Folder.Trim();
        var listPath = $"/users/me/messages?maxResults={maxMessages}&labelIds={Uri.EscapeDataString(label)}";
        using var listed = await GetJsonAsync(listPath, accessToken, cancellationToken)
            .ConfigureAwait(false);
        var listedIds = new List<string>();
        if (listed.RootElement.TryGetProperty("messages", out var messages)
            && messages.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in messages.EnumerateArray())
            {
                if (item.TryGetProperty("id", out var idValue)
                    && idValue.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(idValue.GetString()))
                {
                    listedIds.Add(idValue.GetString()!);
                }

                if (listedIds.Count >= maxMessages)
                {
                    break;
                }
            }
        }

        var nextHistoryId = listed.RootElement.TryGetProperty("historyId", out var historyValue)
            && historyValue.ValueKind is JsonValueKind.String or JsonValueKind.Number
                ? historyValue.ValueKind == JsonValueKind.String
                    ? historyValue.GetString()
                    : historyValue.GetRawText()
                : null;
        if (string.IsNullOrWhiteSpace(nextHistoryId))
        {
            using var profile = await GetJsonAsync("/users/me/profile", accessToken, cancellationToken)
                .ConfigureAwait(false);
            if (profile.RootElement.TryGetProperty("historyId", out var profileHistory)
                && profileHistory.ValueKind is JsonValueKind.String or JsonValueKind.Number)
            {
                nextHistoryId = profileHistory.ValueKind == JsonValueKind.String
                    ? profileHistory.GetString()
                    : profileHistory.GetRawText();
            }
        }

        return (listedIds.Take(maxMessages).ToArray(), Cursor(historyId: nextHistoryId));
    }

    private async Task FetchOneAsync(
        string accessToken,
        string id,
        EmailProviderFetchRequest request,
        int maxBytes,
        List<EmailFetchedMessage> messages,
        List<EmailRejectedFetch> rejected,
        CancellationToken cancellationToken)
    {
        var canonical = $"gmail:{id}";
        var metadataPath = $"/users/me/messages/{Uri.EscapeDataString(id)}"
            + "?format=metadata"
            + "&metadataHeaders=From&metadataHeaders=To&metadataHeaders=Cc&metadataHeaders=Subject"
            + "&metadataHeaders=Message-ID&metadataHeaders=Authentication-Results"
            + "&metadataHeaders=Received-SPF&metadataHeaders=X-StoryForge-Sent-Marker"
            + "&metadataHeaders=Date";
        JsonDocument metadata;
        try
        {
            metadata = await GetJsonAsync(metadataPath, accessToken, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (EmailOAuthException exception) when (exception.Code == "provider.not_found")
        {
            rejected.Add(new EmailRejectedFetch(canonical, 0, "email.fetch.not_found", 0));
            return;
        }

        using (metadata)
        {
            var root = metadata.RootElement;
            var size = root.TryGetProperty("sizeEstimate", out var sizeValue)
                && sizeValue.TryGetInt32(out var parsedSize)
                    ? parsedSize
                    : 0;
            if (size > maxBytes)
            {
                rejected.Add(new EmailRejectedFetch(canonical, 0, "email.fetch.oversize", size));
                return;
            }

            if (root.TryGetProperty("payload", out var payload)
                && !IsPlainTextOnly(payload, out var reason))
            {
                rejected.Add(new EmailRejectedFetch(canonical, 0, reason, size));
                return;
            }
        }

        var fullPath = $"/users/me/messages/{Uri.EscapeDataString(id)}?format=full";
        using var full = await GetJsonAsync(fullPath, accessToken, cancellationToken)
            .ConfigureAwait(false);
        var fullRoot = full.RootElement;
        var headers = ReadHeaders(fullRoot, out var orderedHeaders);
        var threadId = fullRoot.TryGetProperty("threadId", out var threadValue)
            && threadValue.ValueKind == JsonValueKind.String
                ? threadValue.GetString()
                : null;
        var messageId = fullRoot.TryGetProperty("id", out var idValue)
            && idValue.ValueKind == JsonValueKind.String
                ? idValue.GetString()
                : id;
        var rawBody = ExtractTextBody(fullRoot, maxBytes, out var bodyError);
        if (rawBody is null)
        {
            rejected.Add(new EmailRejectedFetch(
                canonical, 0, bodyError ?? "email.mime.malformed", Encoding.UTF8.GetByteCount(rawBody ?? string.Empty)));
            return;
        }

        if (Encoding.UTF8.GetByteCount(rawBody) > maxBytes)
        {
            rejected.Add(new EmailRejectedFetch(
                canonical, 0, "email.fetch.oversize", Encoding.UTF8.GetByteCount(rawBody)));
            return;
        }

        var marker = headers.TryGetValue("X-StoryForge-Sent-Marker", out var markerValue)
            && !string.IsNullOrWhiteSpace(markerValue);
        var rfcId = headers.TryGetValue("Message-ID", out var rfcValue)
            && !string.IsNullOrWhiteSpace(rfcValue)
                ? rfcValue.Trim()
                : null;
        var subject = headers.TryGetValue("Subject", out var subjectValue)
            ? subjectValue.Trim()
            : string.Empty;
        var from = headers.TryGetValue("From", out var fromValue)
            ? ExtractAddress(fromValue)
            : string.Empty;
        var auth = EmailMime.EvaluateSenderAuthentication(
            orderedHeaders, from, _options.TrustedRelayAuthServIds);
        messages.Add(new EmailFetchedMessage(
            canonical,
            string.IsNullOrWhiteSpace(request.Folder) ? "INBOX" : request.Folder.Trim(),
            0,
            0,
            rfcId,
            marker || (rfcId is not null && request.SuppressedRfcMessageIds.Contains(rfcId)),
            subject.Length > 998 ? subject[..998] : subject,
            rawBody,
            from,
            auth.Result,
            auth.Evidence,
            Encoding.UTF8.GetByteCount(rawBody),
            messageId,
            threadId));
    }
}
