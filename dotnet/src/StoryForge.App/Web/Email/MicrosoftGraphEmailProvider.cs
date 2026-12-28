using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StoryForge.Email;

namespace StoryForge.App.Web.Email;

/// <summary>
/// Optional Microsoft Graph adapter using delegated Auth Code + PKCE. It
/// requests delegated Mail.Send (and Mail.Read only when inbound is enabled),
/// never requests application permissions or Mail.Send.Shared/Mail.ReadWrite,
/// and never calls the attachment content endpoint.
/// </summary>
internal sealed class MicrosoftGraphEmailProvider : IEmailOAuthProvider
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

    private async Task<JsonDocument> GetJsonAsync(
        string url,
        string accessToken,
        CancellationToken cancellationToken)
    {
        var target = url.StartsWith("https://", StringComparison.OrdinalIgnoreCase)
            ? url
            : $"{GraphBase}{url}";
        using var request = new HttpRequestMessage(HttpMethod.Get, target);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        using var response = await _http.SendAsync(request, cancellationToken).ConfigureAwait(false);
        var root = await EmailOAuthSupport.TryReadJsonAsync(response, cancellationToken)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            var failure = MapHttpFailure(response, root?.RootElement);
            root?.Dispose();
            throw new EmailOAuthException(failure.Code, failure.SafeMessage);
        }

        if (root is null)
        {
            throw new EmailOAuthException(
                "provider.invalid_response", "Microsoft Graph returned an invalid response.");
        }

        return root;
    }

    private static HttpRequestMessage NewRequest(HttpMethod method, string path, string accessToken)
    {
        var request = new HttpRequestMessage(method, $"{GraphBase}{path}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }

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

    private static EmailProviderFetchResult Failure(string code, string safeError, int uidValidity) =>
        new(false, code, safeError, uidValidity, [], [], null);

    private static (string Code, string SafeMessage, bool Retryable, TimeSpan? RetryAfter)
        MapHttpFailure(HttpResponseMessage response, JsonElement? responseBody)
    {
        var retryAfter = EmailOAuthSupport.ParseRetryAfter(response);
        var reason = responseBody is { } root
            ? EmailOAuthSupport.ReadErrorCode(root)
            : null;
        var status = (int)response.StatusCode;
        if (status == 401)
        {
            return ("connection.auth_failed",
                "The Microsoft Graph credentials were rejected or expired.", false, null);
        }

        if (status == 429)
        {
            return ("provider.rate_limited",
                "Microsoft Graph throttled the request; retry after the indicated delay.", true, retryAfter);
        }

        if (status == 403)
        {
            if (reason is not null && (reason.Contains("Authorization_RequestDenied",
                    StringComparison.OrdinalIgnoreCase)
                || reason.Contains("consent", StringComparison.OrdinalIgnoreCase)))
            {
                return ("provider.consent_required",
                    "Microsoft Graph requires tenant admin consent for the delegated scope.", false, null);
            }

            if (reason is not null && reason.Contains("scope", StringComparison.OrdinalIgnoreCase))
            {
                return ("email.oauth.scope-not-approved",
                    "Microsoft Graph denied the request because the approved delegated scope is missing.",
                    false, null);
            }

            return ("provider.permission_denied",
                "Microsoft Graph denied the request for this mailbox.", false, null);
        }

        if (status == 404)
        {
            return ("provider.not_found", "The Microsoft Graph resource was not found.", false, null);
        }

        if (status >= 500 || status == 408)
        {
            return ("provider.unavailable",
                "Microsoft Graph is temporarily unavailable.", true, retryAfter);
        }

        return ("provider.rejected", "Microsoft Graph rejected the request.", false, null);
    }
}
