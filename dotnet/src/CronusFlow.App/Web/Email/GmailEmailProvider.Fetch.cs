using System.Text;
using System.Text.Json;
using CronusFlow.Email;

namespace CronusFlow.App.Web.Email;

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
        var cursor = ParseFetchCursor(request.CursorJson);
        if (cursor.PendingIds.Count > 0)
        {
            return ConsumePendingIds(cursor, maxMessages);
        }

        if (!string.IsNullOrWhiteSpace(cursor.HistoryId))
        {
            return await ListHistoryMessageIdsAsync(
                    accessToken, maxMessages, cursor, cancellationToken)
                .ConfigureAwait(false);
        }

        return await ListInitialMessageIdsAsync(
                accessToken, request, maxMessages, cursor, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<(IReadOnlyList<string> Ids, string NextCursor)> ListHistoryMessageIdsAsync(
        string accessToken,
        int maxMessages,
        GmailFetchCursor cursor,
        CancellationToken cancellationToken)
    {
        var path = $"/users/me/history?startHistoryId={Uri.EscapeDataString(cursor.HistoryId!)}"
            + $"&maxResults={maxMessages}&historyTypes=messageAdded";
        if (!string.IsNullOrWhiteSpace(cursor.PageToken))
        {
            path += $"&pageToken={Uri.EscapeDataString(cursor.PageToken)}";
        }

        using var document = await GetJsonAsync(path, accessToken, cancellationToken)
            .ConfigureAwait(false);
        var ids = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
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
                            && seen.Add(idValue.GetString()!))
                        {
                            ids.Add(idValue.GetString()!);
                        }
                    }
                }
            }
        }

        var nextPageToken = ReadPageToken(document.RootElement);
        var latestHistoryId = ReadHistoryId(document.RootElement);
        if (string.IsNullOrWhiteSpace(latestHistoryId))
        {
            latestHistoryId = cursor.PendingHistoryId;
        }

        if (string.IsNullOrWhiteSpace(latestHistoryId))
        {
            latestHistoryId = cursor.HistoryId;
        }

        return BuildPageResult(ids, maxMessages, cursor.HistoryId, nextPageToken, latestHistoryId);
    }

    private async Task<(IReadOnlyList<string> Ids, string NextCursor)> ListInitialMessageIdsAsync(
        string accessToken,
        EmailProviderFetchRequest request,
        int maxMessages,
        GmailFetchCursor cursor,
        CancellationToken cancellationToken)
    {
        var label = string.IsNullOrWhiteSpace(request.Folder) ? "INBOX" : request.Folder.Trim();
        var historyAtStart = cursor.PendingHistoryId;
        if (string.IsNullOrWhiteSpace(historyAtStart))
        {
            // Real Gmail /messages list responses do not include historyId. Capture
            // the baseline before the first page so messages arriving during
            // pagination are not skipped by later history polls.
            using var profile = await GetJsonAsync("/users/me/profile", accessToken, cancellationToken)
                .ConfigureAwait(false);
            historyAtStart = ReadHistoryId(profile.RootElement);
        }

        var listPath = $"/users/me/messages?maxResults={maxMessages}&labelIds={Uri.EscapeDataString(label)}";
        if (!string.IsNullOrWhiteSpace(cursor.PageToken))
        {
            listPath += $"&pageToken={Uri.EscapeDataString(cursor.PageToken)}";
        }

        using var listed = await GetJsonAsync(listPath, accessToken, cancellationToken)
            .ConfigureAwait(false);
        var listedIds = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        if (listed.RootElement.TryGetProperty("messages", out var messages)
            && messages.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in messages.EnumerateArray())
            {
                if (item.TryGetProperty("id", out var idValue)
                    && idValue.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(idValue.GetString())
                    && seen.Add(idValue.GetString()!))
                {
                    listedIds.Add(idValue.GetString()!);
                }
            }
        }

        var nextPageToken = ReadPageToken(listed.RootElement);
        if (string.IsNullOrWhiteSpace(historyAtStart))
        {
            historyAtStart = ReadHistoryId(listed.RootElement);
        }

        return BuildPageResult(listedIds, maxMessages, cursor.HistoryId, nextPageToken, historyAtStart);
    }

    private static (IReadOnlyList<string> Ids, string NextCursor) BuildPageResult(
        IReadOnlyList<string> ids,
        int maxMessages,
        string? currentHistoryId,
        string? nextPageToken,
        string? latestHistoryId)
    {
        var batch = ids.Take(maxMessages).ToArray();
        var remaining = ids.Skip(maxMessages).ToArray();
        var complete = remaining.Length == 0 && string.IsNullOrWhiteSpace(nextPageToken);
        var next = new GmailFetchCursor(
            complete ? latestHistoryId : currentHistoryId,
            complete ? null : nextPageToken,
            complete ? null : latestHistoryId,
            remaining);
        return (batch, SerializeFetchCursor(next));
    }

    private static (IReadOnlyList<string> Ids, string NextCursor) ConsumePendingIds(
        GmailFetchCursor cursor,
        int maxMessages)
    {
        var ids = cursor.PendingIds.Take(maxMessages).ToArray();
        var remaining = cursor.PendingIds.Skip(maxMessages).ToArray();
        GmailFetchCursor next;
        if (remaining.Length > 0)
        {
            next = cursor with { PendingIds = remaining };
        }
        else if (!string.IsNullOrWhiteSpace(cursor.PageToken))
        {
            next = cursor with { PendingIds = [] };
        }
        else
        {
            var historyId = string.IsNullOrWhiteSpace(cursor.PendingHistoryId)
                ? cursor.HistoryId
                : cursor.PendingHistoryId;
            next = new GmailFetchCursor(historyId, null, null, []);
        }

        return (ids, SerializeFetchCursor(next));
    }

    private static GmailFetchCursor ParseFetchCursor(string? cursorJson)
    {
        if (string.IsNullOrWhiteSpace(cursorJson))
        {
            return new GmailFetchCursor(null, null, null, []);
        }

        try
        {
            using var document = JsonDocument.Parse(cursorJson);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return new GmailFetchCursor(null, null, null, []);
            }

            var pendingIds = new List<string>();
            if (root.TryGetProperty("pendingIds", out var pending)
                && pending.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in pending.EnumerateArray())
                {
                    if (item.ValueKind == JsonValueKind.String
                        && !string.IsNullOrWhiteSpace(item.GetString()))
                    {
                        pendingIds.Add(item.GetString()!);
                    }
                }
            }

            return new GmailFetchCursor(
                ReadHistoryId(root),
                ReadCursorString(root, "pageToken"),
                ReadCursorString(root, "pendingHistoryId"),
                pendingIds);
        }
        catch (JsonException)
        {
            return new GmailFetchCursor(null, null, null, []);
        }
    }

    private static string SerializeFetchCursor(GmailFetchCursor cursor)
    {
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(cursor.HistoryId))
        {
            payload["historyId"] = cursor.HistoryId;
        }

        if (!string.IsNullOrWhiteSpace(cursor.PageToken))
        {
            payload["pageToken"] = cursor.PageToken;
        }

        if (!string.IsNullOrWhiteSpace(cursor.PendingHistoryId))
        {
            payload["pendingHistoryId"] = cursor.PendingHistoryId;
        }

        if (cursor.PendingIds.Count > 0)
        {
            payload["pendingIds"] = cursor.PendingIds;
        }

        return payload.Count == 0 ? "{}" : JsonSerializer.Serialize(payload);
    }

    private static string? ReadCursorString(JsonElement root, string name) =>
        root.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(value.GetString())
                ? value.GetString()
                : null;

    private static string? ReadHistoryId(JsonElement root)
    {
        if (!root.TryGetProperty("historyId", out var value)
            || value.ValueKind is not (JsonValueKind.String or JsonValueKind.Number))
        {
            return null;
        }

        var historyId = value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : value.GetRawText();
        return string.IsNullOrWhiteSpace(historyId) ? null : historyId;
    }

    private static string? ReadPageToken(JsonElement root) =>
        ReadCursorString(root, "nextPageToken");

    private sealed record GmailFetchCursor(
        string? HistoryId,
        string? PageToken,
        string? PendingHistoryId,
        IReadOnlyList<string> PendingIds);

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
