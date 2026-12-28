using System.Text;
using System.Text.Json;
using StoryForge.Email;

namespace StoryForge.App.Web.Email;

internal sealed partial class MicrosoftGraphEmailProvider
{
    public async Task<EmailProviderFetchResult> FetchAsync(
        EmailProviderFetchRequest request,
        LocalEmailHostAllowlist allowlist,
        CancellationToken cancellationToken)
    {
        if (!ApprovedScopes.Contains(EmailOAuthScopes.MicrosoftMailRead))
        {
            return Failure(
                "email.oauth.scope-not-approved",
                "Microsoft Graph inbound read is disabled until delegated Mail.Read is enabled.",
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
                _options, EmailProviderKinds.MicrosoftGraph, request.SecretJson);
            if (secret.NeedsRefresh(_clock()))
            {
                secret = await EmailOAuthSupport.RefreshAsync(
                        _http, _options, EmailProviderKinds.MicrosoftGraph, TokenEndpoint,
                        secret, request.Timeout, linked.Token, request.PersistSecretAsync, _clientSecret)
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
                        "The Microsoft Graph message identity is invalid.", request.UidValidity);
                }

                await FetchOneAsync(
                        secret.AccessToken, id, null, request,
                        maxBytes, messages, rejected, linked.Token)
                    .ConfigureAwait(false);
                return new EmailProviderFetchResult(
                    true, null, null, 0, messages, rejected, request.CursorJson ?? "{}");
            }

            var url = ResolveDeltaUrl(request.CursorJson, maxMessages);
            using var document = await GetJsonAsync(url, secret.AccessToken, linked.Token)
                .ConfigureAwait(false);
            var items = new List<JsonElement>();
            if (document.RootElement.TryGetProperty("value", out var value)
                && value.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in value.EnumerateArray())
                {
                    items.Add(item.Clone());
                    if (items.Count >= maxMessages)
                    {
                        break;
                    }
                }
            }

            foreach (var item in items)
            {
                var id = item.TryGetProperty("id", out var idValue)
                    && idValue.ValueKind == JsonValueKind.String
                        ? idValue.GetString()
                        : null;
                if (string.IsNullOrWhiteSpace(id))
                {
                    continue;
                }

                await FetchOneAsync(
                        secret.AccessToken, id, item, request,
                        maxBytes, messages, rejected, linked.Token)
                    .ConfigureAwait(false);
            }

            return new EmailProviderFetchResult(
                true, null, null, 0, messages, rejected, NextCursor(document, request.CursorJson));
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
            return Failure("provider.timeout", "The Microsoft Graph fetch timed out.", request.UidValidity);
        }
        catch (HttpRequestException)
        {
            return Failure("provider.network", "The Microsoft Graph API could not be reached.", request.UidValidity);
        }
    }

    private async Task FetchOneAsync(
        string accessToken,
        string id,
        JsonElement? listed,
        EmailProviderFetchRequest request,
        int maxBytes,
        List<EmailFetchedMessage> messages,
        List<EmailRejectedFetch> rejected,
        CancellationToken cancellationToken)
    {
        var canonical = $"graph:{id}";
        var size = listed is { } summary
            && summary.TryGetProperty("size", out var sizeValue)
            && sizeValue.TryGetInt32(out var parsedSize)
                ? parsedSize
                : 0;
        var hasAttachments = listed is { } summaryAttachments
            && summaryAttachments.TryGetProperty("hasAttachments", out var attachValue)
            && attachValue.ValueKind == JsonValueKind.True;
        if (hasAttachments)
        {
            rejected.Add(new EmailRejectedFetch(canonical, 0, "email.fetch.attachments_not_allowed", size));
            return;
        }

        if (size > maxBytes)
        {
            rejected.Add(new EmailRejectedFetch(canonical, 0, "email.fetch.oversize", size));
            return;
        }

        JsonDocument detail;
        try
        {
            detail = await GetJsonAsync(
                    $"/me/messages/{Uri.EscapeDataString(id)}"
                    + "?$select=id,internetMessageId,conversationId,subject,from,body,"
                    + "internetMessageHeaders,receivedDateTime,size,hasAttachments",
                    accessToken, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (EmailOAuthException exception) when (exception.Code == "provider.not_found")
        {
            rejected.Add(new EmailRejectedFetch(canonical, 0, "email.fetch.not_found", size));
            return;
        }

        using (detail)
        {
            var root = detail.RootElement;
            var detailAttachments = root.TryGetProperty("hasAttachments", out var detailAttach)
                && detailAttach.ValueKind == JsonValueKind.True;
            var detailSize = root.TryGetProperty("size", out var detailSizeValue)
                && detailSizeValue.TryGetInt32(out var parsedDetailSize)
                    ? parsedDetailSize
                    : size;
            if (detailAttachments)
            {
                rejected.Add(new EmailRejectedFetch(
                    canonical, 0, "email.fetch.attachments_not_allowed", detailSize));
                return;
            }

            if (detailSize > maxBytes)
            {
                rejected.Add(new EmailRejectedFetch(
                    canonical, 0, "email.fetch.oversize", detailSize));
                return;
            }

            string bodyText;
            if (!root.TryGetProperty("body", out var bodyElement)
                || bodyElement.ValueKind != JsonValueKind.Object)
            {
                rejected.Add(new EmailRejectedFetch(canonical, 0, "email.mime.malformed", detailSize));
                return;
            }

            var contentType = bodyElement.TryGetProperty("contentType", out var typeValue)
                ? (typeValue.GetString() ?? string.Empty).Trim().ToLowerInvariant()
                : string.Empty;
            var content = bodyElement.TryGetProperty("content", out var contentValue)
                ? contentValue.GetString() ?? string.Empty
                : string.Empty;
            bodyText = contentType switch
            {
                "text" or "text/plain" => content,
                "html" or "text/html" => EmailMime.HtmlToText(content, maxBytes),
                _ => string.Empty,
            };
            if (string.IsNullOrWhiteSpace(bodyText)
                || Encoding.UTF8.GetByteCount(bodyText) > maxBytes)
            {
                rejected.Add(new EmailRejectedFetch(
                    canonical, 0,
                    string.IsNullOrWhiteSpace(bodyText) ? "email.fetch.unsupported_part" : "email.fetch.oversize",
                    detailSize));
                return;
            }

            var headers = ReadHeaders(root, out var orderedHeaders);
            var marker = headers.TryGetValue("X-StoryForge-Sent-Marker", out var markerValue)
                && !string.IsNullOrWhiteSpace(markerValue);
            var rfcId = root.TryGetProperty("internetMessageId", out var rfcValue)
                && rfcValue.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(rfcValue.GetString())
                    ? rfcValue.GetString()!.Trim()
                    : headers.TryGetValue("Message-ID", out var headerRfc)
                        ? headerRfc.Trim()
                        : null;
            var subject = root.TryGetProperty("subject", out var subjectValue)
                && subjectValue.ValueKind == JsonValueKind.String
                    ? subjectValue.GetString() ?? string.Empty
                    : headers.TryGetValue("Subject", out var subjectHeader)
                        ? subjectHeader
                        : string.Empty;
            var from = ExtractFrom(root, headers);
            var auth = EmailMime.EvaluateSenderAuthentication(
                orderedHeaders, from, _options.TrustedRelayAuthServIds);
            var threadId = root.TryGetProperty("conversationId", out var threadValue)
                && threadValue.ValueKind == JsonValueKind.String
                    ? threadValue.GetString()
                    : null;
            var messageId = root.TryGetProperty("id", out var messageValue)
                && messageValue.ValueKind == JsonValueKind.String
                    ? messageValue.GetString() ?? id
                    : id;
            messages.Add(new EmailFetchedMessage(
                canonical,
                "INBOX",
                0,
                0,
                rfcId,
                marker || (rfcId is not null && request.SuppressedRfcMessageIds.Contains(rfcId)),
                subject.Length > 998 ? subject[..998] : subject,
                bodyText,
                from,
                auth.Result,
                auth.Evidence,
                Encoding.UTF8.GetByteCount(bodyText),
                messageId,
                threadId));
        }
    }

    private static string ResolveDeltaUrl(string? cursorJson, int maxMessages)
    {
        var select = "id,internetMessageId,conversationId,subject,from,hasAttachments,size,"
            + "receivedDateTime,internetMessageHeaders";
        var initial = $"{GraphBase}/me/mailFolders/inbox/messages/delta"
            + $"?$select={Uri.EscapeDataString(select)}&$top={maxMessages}";
        if (string.IsNullOrWhiteSpace(cursorJson))
        {
            return initial;
        }

        try
        {
            using var document = JsonDocument.Parse(cursorJson);
            if (document.RootElement.TryGetProperty("url", out var urlValue)
                && urlValue.ValueKind == JsonValueKind.String
                && IsGraphUri(urlValue.GetString()))
            {
                return urlValue.GetString()!;
            }
        }
        catch (JsonException)
        {
            // Fall back to the initial bounded delta query.
        }

        return initial;
    }

    private static string NextCursor(JsonDocument document, string? existing)
    {
        foreach (var name in new[] { "@odata.nextLink", "@odata.deltaLink" })
        {
            if (document.RootElement.TryGetProperty(name, out var value)
                && value.ValueKind == JsonValueKind.String
                && IsGraphUri(value.GetString()))
            {
                return JsonSerializer.Serialize(new { url = value.GetString() });
            }
        }

        return string.IsNullOrWhiteSpace(existing) ? "{}" : existing;
    }

    private static bool IsGraphUri(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && string.Equals(uri.Host, "graph.microsoft.com", StringComparison.OrdinalIgnoreCase);

    private static Dictionary<string, string> ReadHeaders(
        JsonElement root,
        out List<KeyValuePair<string, string>> ordered)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        ordered = [];
        if (root.TryGetProperty("internetMessageHeaders", out var headers)
            && headers.ValueKind == JsonValueKind.Array)
        {
            foreach (var header in headers.EnumerateArray())
            {
                if (header.TryGetProperty("name", out var name)
                    && header.TryGetProperty("value", out var value)
                    && name.GetString() is { Length: > 0 and <= 128 } nameText
                    && value.GetString() is { Length: <= 4096 } valueText)
                {
                    ordered.Add(new KeyValuePair<string, string>(nameText, valueText));
                    if (!result.ContainsKey(nameText))
                    {
                        result[nameText] = valueText;
                    }
                }
            }
        }

        return result;
    }

    private static string ExtractFrom(JsonElement root, IReadOnlyDictionary<string, string> headers)
    {
        if (root.TryGetProperty("from", out var from)
            && from.ValueKind == JsonValueKind.Object
            && from.TryGetProperty("emailAddress", out var emailAddress)
            && emailAddress.ValueKind == JsonValueKind.Object
            && emailAddress.TryGetProperty("address", out var addressValue)
            && addressValue.ValueKind == JsonValueKind.String)
        {
            try
            {
                return EmailValidation.ValidateEmailAddress(addressValue.GetString(), "from");
            }
            catch (EmailValidationException)
            {
                // Fall through to headers.
            }
        }

        if (headers.TryGetValue("From", out var header))
        {
            var start = header.LastIndexOf('<');
            var end = header.LastIndexOf('>');
            var candidate = start >= 0 && end > start ? header[(start + 1)..end].Trim() : header.Trim();
            try
            {
                return EmailValidation.ValidateEmailAddress(candidate, "from");
            }
            catch (EmailValidationException)
            {
            }
        }

        return string.Empty;
    }

    private static string? ParseCanonicalId(string canonicalId)
    {
        if (!canonicalId.StartsWith("graph:", StringComparison.Ordinal))
        {
            return null;
        }

        var id = canonicalId["graph:".Length..];
        return id.Length is > 0 and <= 256
            && id.All(character => char.IsAsciiLetterOrDigit(character)
                || character is '-' or '_' or ':' or '.')
                ? id
                : null;
    }
}
