using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using StoryForge.Email;

namespace StoryForge.App.Web.Email;

/// <summary>
/// Optional Gmail API adapter. It is disabled unless the host operator enables
/// and configures Gmail, requests only the approved scopes, sends through
/// messages.send, and polls bounded messages without fetching attachment bytes.
/// Live Google verification/CASA and account limits remain external evidence.
/// </summary>
internal sealed class GmailEmailProvider : IEmailOAuthProvider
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

    private async Task<JsonDocument> GetJsonAsync(
        string path,
        string accessToken,
        CancellationToken cancellationToken)
    {
        using var request = NewRequest(HttpMethod.Get, path, accessToken);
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
                "provider.invalid_response", "The Gmail API returned an invalid response.");
        }

        return root;
    }

    private static HttpRequestMessage NewRequest(HttpMethod method, string path, string accessToken)
    {
        var request = new HttpRequestMessage(method, $"{ApiBase}{path}");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        return request;
    }

    private static bool IsPlainTextOnly(JsonElement payload, out string reason)
    {
        reason = string.Empty;
        if (payload.ValueKind != JsonValueKind.Object)
        {
            return true;
        }

        var count = 0;
        var result = InspectParts(payload, ref count, out var failure);
        if (!result)
        {
            reason = failure;
            return false;
        }

        if (count > 20)
        {
            reason = "email.fetch.too_many_parts";
            return false;
        }

        return true;
    }

    private static bool InspectParts(JsonElement part, ref int count, out string reason)
    {
        reason = string.Empty;
        count++;
        if (count > 20)
        {
            reason = "email.fetch.too_many_parts";
            return false;
        }

        var mime = part.TryGetProperty("mimeType", out var mimeValue)
            ? (mimeValue.GetString() ?? string.Empty).Trim().ToLowerInvariant()
            : string.Empty;
        var filename = part.TryGetProperty("filename", out var filenameValue)
            ? (filenameValue.GetString() ?? string.Empty).Trim()
            : string.Empty;
        if (filename.Length > 0
            || mime is "application/octet-stream" or "image/png" or "image/jpeg"
                or "application/pdf" or "application/zip")
        {
            reason = "email.fetch.attachments_not_allowed";
            return false;
        }

        if (part.TryGetProperty("headers", out var headers)
            && headers.ValueKind == JsonValueKind.Array)
        {
            foreach (var header in headers.EnumerateArray())
            {
                if (header.TryGetProperty("name", out var nameValue)
                    && string.Equals(nameValue.GetString(), "Content-Disposition",
                        StringComparison.OrdinalIgnoreCase)
                    && header.TryGetProperty("value", out var value)
                    && (value.GetString() ?? string.Empty)
                        .StartsWith("attachment", StringComparison.OrdinalIgnoreCase))
                {
                    reason = "email.fetch.attachments_not_allowed";
                    return false;
                }
            }
        }

        if (part.TryGetProperty("parts", out var parts) && parts.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in parts.EnumerateArray())
            {
                if (!InspectParts(child, ref count, out reason))
                {
                    return false;
                }
            }

            return true;
        }

        if (mime.Length > 0 && mime is not ("text/plain" or "text/html"))
        {
            reason = mime == "multipart/mixed"
                ? "email.fetch.attachments_not_allowed"
                : "email.fetch.unsupported_part";
            return false;
        }

        return true;
    }

    private static string? ExtractTextBody(JsonElement root, int maxBytes, out string? error)
    {
        error = null;
        if (!root.TryGetProperty("payload", out var payload))
        {
            error = "email.mime.malformed";
            return null;
        }

        string? plain = null;
        string? html = null;
        CollectBody(payload, ref plain, ref html);
        if (!string.IsNullOrWhiteSpace(plain))
        {
            return plain;
        }

        if (!string.IsNullOrWhiteSpace(html))
        {
            return EmailMime.HtmlToText(html, maxBytes);
        }

        error = "email.mime.malformed";
        return null;
    }

    private static void CollectBody(JsonElement part, ref string? plain, ref string? html)
    {
        var mime = part.TryGetProperty("mimeType", out var mimeValue)
            ? (mimeValue.GetString() ?? string.Empty).Trim().ToLowerInvariant()
            : string.Empty;
        if (part.TryGetProperty("body", out var body)
            && body.ValueKind == JsonValueKind.Object
            && body.TryGetProperty("data", out var dataValue)
            && dataValue.ValueKind == JsonValueKind.String)
        {
            var text = DecodeBase64Url(dataValue.GetString()!);
            if (mime is "text/plain" or "" && plain is null)
            {
                plain = text;
            }
            else if (mime == "text/html" && html is null)
            {
                html = text;
            }
        }

        if (part.TryGetProperty("parts", out var parts) && parts.ValueKind == JsonValueKind.Array)
        {
            foreach (var child in parts.EnumerateArray())
            {
                CollectBody(child, ref plain, ref html);
            }
        }
    }

    private static string DecodeBase64Url(string value)
    {
        try
        {
            var normalized = value.Replace('-', '+').Replace('_', '/');
            normalized = normalized.PadRight(normalized.Length + ((4 - normalized.Length % 4) % 4), '=');
            return Encoding.UTF8.GetString(Convert.FromBase64String(normalized));
        }
        catch (FormatException)
        {
            return string.Empty;
        }
    }

    private static Dictionary<string, string> ReadHeaders(
        JsonElement root,
        out List<KeyValuePair<string, string>> ordered)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        ordered = [];
        if (root.TryGetProperty("payload", out var payload)
            && payload.TryGetProperty("headers", out var headers)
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

    private static string ExtractAddress(string header)
    {
        var start = header.LastIndexOf('<');
        var end = header.LastIndexOf('>');
        var candidate = start >= 0 && end > start
            ? header[(start + 1)..end].Trim()
            : header.Trim();
        try
        {
            return EmailValidation.ValidateEmailAddress(candidate, "from");
        }
        catch (EmailValidationException)
        {
            return string.Empty;
        }
    }

    private static string? ParseCanonicalId(string canonicalId)
    {
        if (!canonicalId.StartsWith("gmail:", StringComparison.Ordinal))
        {
            return null;
        }

        var id = canonicalId["gmail:".Length..];
        return id.Length is > 0 and <= 256
            && id.All(character => char.IsAsciiLetterOrDigit(character)
                || character is '-' or '_' or ':' or '.')
                ? id
                : null;
    }

    private static string Cursor(string? historyId) =>
        string.IsNullOrWhiteSpace(historyId)
            ? "{}"
            : JsonSerializer.Serialize(new { historyId });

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
                "The Gmail credentials were rejected or expired.", false, null);
        }

        if (status == 429)
        {
            return ("provider.rate_limited",
                "The Gmail API rate limit or quota was reached.", true, retryAfter);
        }

        if (status == 403)
        {
            if (reason is not null && (reason.Contains("RateLimit", StringComparison.OrdinalIgnoreCase)
                || reason.Contains("Quota", StringComparison.OrdinalIgnoreCase)))
            {
                return ("provider.rate_limited",
                    "The Gmail API rate limit or quota was reached.", true, retryAfter);
            }

            if (reason is not null && reason.Contains("Scope", StringComparison.OrdinalIgnoreCase)
                || reason == "insufficientPermissions")
            {
                return ("email.oauth.scope-not-approved",
                    "Gmail denied the request because the approved scope is missing.", false, null);
            }

            return ("provider.permission_denied",
                "Gmail denied the request for this mailbox.", false, null);
        }

        if (status == 404)
        {
            return ("provider.not_found", "The Gmail resource was not found.", false, null);
        }

        if (status >= 500 || status == 408)
        {
            return ("provider.unavailable", "The Gmail API is temporarily unavailable.", true, retryAfter);
        }

        return ("provider.rejected", "Gmail rejected the request.", false, null);
    }
}
