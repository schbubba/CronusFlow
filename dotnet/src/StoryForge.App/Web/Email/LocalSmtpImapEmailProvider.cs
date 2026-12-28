using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using StoryForge.Email;

namespace StoryForge.App.Web.Email;

/// <summary>
/// Bounded local SMTP/IMAP adapter. It uses only the .NET base class library,
/// enforces the operator allowlist and TLS, and never logs or returns secrets.
/// </summary>
internal sealed class LocalSmtpImapEmailProvider : IEmailProvider
{
    private readonly Func<System.Security.Cryptography.X509Certificates.X509Certificate2?, System.Net.Security.SslPolicyErrors, bool>? _certificateOverride;
    private readonly Func<int, int>? _connectPortSelector;

    private readonly IReadOnlyList<string> _trustedAuthServIds;

    public LocalSmtpImapEmailProvider(
        Func<System.Security.Cryptography.X509Certificates.X509Certificate2?, System.Net.Security.SslPolicyErrors, bool>? certificateOverride = null,
        Func<int, int>? connectPortSelector = null,
        IReadOnlyList<string>? trustedAuthServIds = null)
    {
        _certificateOverride = certificateOverride;
        // Test seam: maps the validated standard config ports to unprivileged
        // loopback servers. Production passes null and connects to the config port.
        _connectPortSelector = connectPortSelector;
        _trustedAuthServIds = trustedAuthServIds ?? [];
    }

    public string ProviderKind => EmailProviderKinds.LocalSmtpImap;

    public EmailProviderCapabilities Capabilities =>
        new(Verify: true, Send: true, Fetch: true, ReturnsProviderMessageId: true);

    public async Task<EmailProviderVerifyResult> VerifyAsync(
        EmailConnectionRecord connection,
        string secretJson,
        TimeSpan timeout,
        LocalEmailHostAllowlist allowlist,
        CancellationToken cancellationToken)
    {
        try
        {
            var config = LocalEmailConfigParser.Parse(connection);
            allowlist.Validate(config);
            var secret = LocalEmailConfigParser.ParseSecret(secretJson);
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            linked.CancelAfter(timeout);
            using (var smtp = await OpenSmtpAsync(config, secret, linked.Token, _certificateOverride).ConfigureAwait(false))
            {
                await smtp.SendAsync("QUIT", linked.Token).ConfigureAwait(false);
            }

            using (var imap = await OpenImapAsync(config, secret, config.Folder ?? "INBOX", linked.Token, _certificateOverride)
                       .ConfigureAwait(false))
            {
                await imap.CommandAsync("LOGOUT", linked.Token).ConfigureAwait(false);
            }

            return new EmailProviderVerifyResult(
                true,
                null,
                null,
                secret.Username,
                ["send", "fetch", "verify", "plain_text_v1"]);
        }
        catch (EmailProviderFailure failure)
        {
            return new EmailProviderVerifyResult(false, failure.Code, failure.SafeMessage, null, []);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new EmailProviderVerifyResult(
                false, "provider.timeout", "The mail server did not respond in time.", null, []);
        }
        catch (EmailValidationException exception)
        {
            return new EmailProviderVerifyResult(false, "email.validation", exception.Message, null, []);
        }
        catch (Exception)
        {
            return new EmailProviderVerifyResult(
                false, "connection.unavailable", "The mail server could not be reached.", null, []);
        }
    }

    public async Task<EmailProviderSendResult> SendAsync(
        EmailProviderSendRequest request,
        LocalEmailHostAllowlist allowlist,
        CancellationToken cancellationToken)
    {
        LocalEmailConfig config;
        LocalEmailSecret secret;
        try
        {
            config = LocalEmailConfigParser.Parse(request.Connection);
            allowlist.Validate(config);
            secret = LocalEmailConfigParser.ParseSecret(request.SecretJson);
        }
        catch (EmailValidationException exception)
        {
            return EmailProviderSendResult.PreHandoffFailed("email.validation", exception.Message);
        }

        string message;
        string rfcMessageId;
        try
        {
            var to = EmailValidation.ReadAddressList(request.Version.ToJson, "to");
            var cc = EmailValidation.ReadAddressList(request.Version.CcJson, "cc");
            var bcc = EmailValidation.ReadAddressList(request.Version.BccJson, "bcc");
            if (to.Concat(cc).Concat(bcc).Count() > EmailWorkflowLimits.MaxRecipients)
            {
                return EmailProviderSendResult.PreHandoffFailed(
                    "email.validation", "Recipient count exceeds 50.");
            }

            message = EmailMime.BuildPlainTextMessage(
                config,
                request.Version,
                to,
                cc,
                bcc,
                request.Attachments,
                request.AttachmentContents,
                request.SentMarker);
            rfcMessageId = ExtractMessageId(message) ?? $"<{Guid.NewGuid():N}@storyforge.local>";
        }
        catch (EmailValidationException exception)
        {
            return EmailProviderSendResult.PreHandoffFailed("email.validation", exception.Message);
        }

        if (Encoding.UTF8.GetByteCount(message) > 20 * 1024 * 1024)
        {
            return EmailProviderSendResult.PreHandoffFailed(
                "message.too_large", "The message exceeds the provider size limit.");
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(request.Timeout);
        SmtpConnection? smtp = null;
        try
        {
            smtp = await OpenSmtpAsync(config, secret, linked.Token, _certificateOverride).ConfigureAwait(false);
            var recipients = EmailValidation.ReadAddressList(request.Version.ToJson, "to")
                .Concat(EmailValidation.ReadAddressList(request.Version.CcJson, "cc"))
                .Concat(EmailValidation.ReadAddressList(request.Version.BccJson, "bcc"))
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            var sizeResponse = await smtp.SendAsync(
                $"MAIL FROM:<{config.FromAddress}>" + (smtp.SizeLimit is { } limit ? $" SIZE={Encoding.UTF8.GetByteCount(message)}" : string.Empty),
                linked.Token).ConfigureAwait(false);
            if (sizeResponse.Code is >= 400 and < 500)
            {
                return EmailProviderSendResult.PreHandoffRetryable(
                    "provider.retryable", "The mail server temporarily refused the sender.");
            }

            if (sizeResponse.Code >= 500)
            {
                return EmailProviderSendResult.PreHandoffFailed(
                    "provider.rejected", "The mail server rejected the sender or message size.");
            }

            foreach (var recipient in recipients)
            {
                var response = await smtp.SendAsync($"RCPT TO:<{recipient}>", linked.Token)
                    .ConfigureAwait(false);
                if (response.Code is >= 400 and < 500)
                {
                    return EmailProviderSendResult.PreHandoffRetryable(
                        "provider.retryable", "The mail server temporarily refused a recipient.");
                }

                if (response.Code >= 500)
                {
                    return EmailProviderSendResult.PreHandoffFailed(
                        "provider.rejected", "The mail server rejected a recipient.");
                }
            }

            try
            {
                await request.BeforeHandoff(linked.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                return EmailProviderSendResult.PreHandoffFailed(
                    "email.send.handoff_not_persisted",
                    "The handoff checkpoint could not be saved; the message was not sent.");
            }

            var dataResponse = await smtp.SendAsync("DATA", linked.Token).ConfigureAwait(false);
            if (dataResponse.Code >= 400)
            {
                return EmailProviderSendResult.PreHandoffRetryable(
                    "provider.retryable", "The mail server refused the DATA command.");
            }

            var stuffed = DotStuff(message);
            await smtp.WriteRawAsync(stuffed + ".\r\n", linked.Token).ConfigureAwait(false);
            SmtpResponse final;
            try
            {
                final = await smtp.ReadResponseAsync(linked.Token).ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is OperationCanceledException or IOException or SocketException)
            {
                return EmailProviderSendResult.UnknownResult(
                    "provider.unknown",
                    "The connection was lost after DATA; the mail server may have accepted the message.");
            }

            if (final.Code == 250)
            {
                var providerId = ExtractQueueId(final.Text) ?? $"smtp:{rfcMessageId}";
                try
                {
                    await smtp.SendAsync("QUIT", linked.Token).ConfigureAwait(false);
                }
                catch (Exception)
                {
                    // The message was accepted; a QUIT failure does not change the outcome.
                }

                return EmailProviderSendResult.Accepted(providerId, null, rfcMessageId);
            }

            return final.Code is >= 400 and < 500
                ? EmailProviderSendResult.PostHandoffRejected(
                    "provider.rejected", "The mail server rejected the message after DATA.")
                : EmailProviderSendResult.PostHandoffRejected(
                    "provider.rejected", "The mail server did not accept the message.");
        }
        catch (EmailProviderFailure failure)
        {
            return EmailProviderSendResult.PreHandoffFailed(failure.Code, failure.SafeMessage);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return smtp is { HandoffSent: true }
                ? EmailProviderSendResult.UnknownResult(
                    "provider.unknown",
                    "The SMTP attempt timed out after handoff; the message may have been accepted.")
                : EmailProviderSendResult.PreHandoffRetryable(
                    "provider.timeout", "The mail server did not respond in time.");
        }
        catch (Exception exception) when (
            exception is IOException or SocketException or AuthenticationException or SslException)
        {
            return smtp is { HandoffSent: true }
                ? EmailProviderSendResult.UnknownResult(
                    "provider.unknown",
                    "The connection was lost after handoff; the message may have been accepted.")
                : EmailProviderSendResult.PreHandoffRetryable(
                    "provider.network", "The mail server could not be reached.");
        }
        finally
        {
            smtp?.Dispose();
        }
    }

    public async Task<EmailProviderFetchResult> FetchAsync(
        EmailProviderFetchRequest request,
        LocalEmailHostAllowlist allowlist,
        CancellationToken cancellationToken)
    {
        LocalEmailConfig config;
        LocalEmailSecret secret;
        try
        {
            config = LocalEmailConfigParser.Parse(request.Connection);
            allowlist.Validate(config);
            secret = LocalEmailConfigParser.ParseSecret(request.SecretJson);
        }
        catch (EmailValidationException exception)
        {
            return new EmailProviderFetchResult(
                false, "email.validation", exception.Message, request.UidValidity, [], []);
        }

        var maxBytes = Math.Clamp(request.MaxMessageBytes, 256 * 1024, 1024 * 1024);
        var maxMessages = Math.Clamp(request.MaxMessages, 1, 50);
        var folder = request.Folder;
        int? targetUid = null;
        int? targetValidity = null;
        if (!string.IsNullOrWhiteSpace(request.CanonicalId))
        {
            if (!TryParseCanonicalId(request.CanonicalId, out var canonicalFolder, out var validity, out var uid))
            {
                return new EmailProviderFetchResult(
                    false, "email.fetch.invalid_identity",
                    "The IMAP message identity is invalid.", request.UidValidity, [], []);
            }

            folder = canonicalFolder;
            targetValidity = validity;
            targetUid = uid;
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(request.Timeout);
        ImapConnection? imap = null;
        try
        {
            imap = await OpenImapAsync(config, secret, folder, linked.Token, _certificateOverride)
                .ConfigureAwait(false);
            var uidValidity = imap.UidValidity;
            if (targetValidity is not null && targetValidity.Value != uidValidity)
            {
                return new EmailProviderFetchResult(
                    true, null, null, uidValidity, [], []);
            }

            var lastUid = targetUid is not null
                ? targetUid.Value - 1
                : request.UidValidity == uidValidity ? request.LastUid : 0;
            var messages = new List<EmailFetchedMessage>();
            var rejected = new List<EmailRejectedFetch>();
            var preflight = await imap.CommandAsync(
                $"UID FETCH {lastUid + 1}:* (UID RFC822.SIZE BODYSTRUCTURE)",
                linked.Token).ConfigureAwait(false);
            if (preflight.Tagged.Code != "OK")
            {
                return new EmailProviderFetchResult(
                    false, "provider.imap_fetch_failed", "The mailbox fetch failed.",
                    uidValidity, [], []);
            }

            var candidates = ParseFetchMetadata(preflight)
                .Where(item => targetUid is null || item.Uid == targetUid.Value)
                .OrderBy(item => item.Uid)
                .Take(maxMessages * 3)
                .ToArray();
            var processed = 0;
            foreach (var candidate in candidates)
            {
                if (processed >= maxMessages)
                {
                    break;
                }

                var canonical = $"imap:{folder}:{uidValidity}:{candidate.Uid}";
                if (candidate.Size > maxBytes)
                {
                    rejected.Add(new EmailRejectedFetch(
                        canonical, candidate.Uid, "email.fetch.oversize", candidate.Size));
                    processed++;
                    continue;
                }

                if (!candidate.PlainTextOnly)
                {
                    rejected.Add(new EmailRejectedFetch(
                        canonical, candidate.Uid, "email.fetch.attachments_not_allowed",
                        candidate.Size));
                    processed++;
                    continue;
                }

                var fetch = await imap.CommandAsync(
                    $"UID FETCH {candidate.Uid} (UID BODY.PEEK[])",
                    linked.Token).ConfigureAwait(false);
                if (fetch.Tagged.Code != "OK")
                {
                    rejected.Add(new EmailRejectedFetch(
                        canonical, candidate.Uid, "email.fetch.body_failed", candidate.Size));
                    processed++;
                    continue;
                }

                var raw = ExtractLiteral(fetch);
                if (raw is null)
                {
                    rejected.Add(new EmailRejectedFetch(
                        canonical, candidate.Uid, "email.mime.malformed", candidate.Size));
                    processed++;
                    continue;
                }

                if (!EmailMime.TryParseBoundedMessage(
                        raw, maxBytes, out var parsed, out var errorCode, _trustedAuthServIds)
                    || parsed is null)
                {
                    rejected.Add(new EmailRejectedFetch(
                        canonical, candidate.Uid, errorCode ?? "email.mime.malformed",
                        candidate.Size));
                    processed++;
                    continue;
                }

                if (parsed.HasStoryForgeSentMarker
                    || (parsed.RfcMessageId is not null
                        && request.SuppressedRfcMessageIds.Contains(parsed.RfcMessageId)))
                {
                    continue;
                }

                messages.Add(new EmailFetchedMessage(
                    canonical,
                    folder,
                    uidValidity,
                    candidate.Uid,
                    parsed.RfcMessageId,
                    parsed.HasStoryForgeSentMarker,
                    parsed.Subject,
                    parsed.TextBody,
                    parsed.FromAddress,
                    parsed.SenderAuthResult,
                    parsed.SenderAuthEvidence,
                    candidate.Size));
                processed++;
            }

            try
            {
                await imap.CommandAsync("LOGOUT", linked.Token).ConfigureAwait(false);
            }
            catch (Exception)
            {
                // Fetch outcome is already known.
            }

            return new EmailProviderFetchResult(
                true, null, null, uidValidity, messages, rejected);
        }
        catch (EmailProviderFailure failure)
        {
            return new EmailProviderFetchResult(
                false, failure.Code, failure.SafeMessage, request.UidValidity, [], []);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new EmailProviderFetchResult(
                false, "provider.timeout", "The mail server did not respond in time.",
                request.UidValidity, [], []);
        }
        catch (Exception)
        {
            return new EmailProviderFetchResult(
                false, "connection.unavailable", "The mail server could not be reached.",
                request.UidValidity, [], []);
        }
        finally
        {
            imap?.Dispose();
        }
    }

    private async Task<SmtpConnection> OpenSmtpAsync(
        LocalEmailConfig config,
        LocalEmailSecret secret,
        CancellationToken cancellationToken,
        Func<System.Security.Cryptography.X509Certificates.X509Certificate2?, SslPolicyErrors, bool>? certificateOverride)
    {
        var smtp = new SmtpConnection();
        try
        {
            await smtp.ConnectAsync(
                config.SmtpHost,
                _connectPortSelector?.Invoke(config.SmtpPort) ?? config.SmtpPort,
                implicitTls: config.TlsMode == "implicit",
                cancellationToken,
                certificateOverride).ConfigureAwait(false);
            var greeting = await smtp.ReadResponseAsync(cancellationToken).ConfigureAwait(false);
            if (greeting.Code != 220)
            {
                throw new EmailProviderFailure(
                    "connection.smtp_failed", "The SMTP server did not accept the connection.");
            }

            var ehloHost = config.FromAddress.Split('@').LastOrDefault() ?? "localhost";
            if (!config.TlsMode.Equals("implicit", StringComparison.Ordinal))
            {
                var ehlo = await smtp.SendAsync($"EHLO {ehloHost}", cancellationToken)
                    .ConfigureAwait(false);
                if (ehlo.Code != 250)
                {
                    throw new EmailProviderFailure(
                        "connection.smtp_failed", "The SMTP EHLO failed.");
                }

                var startTls = await smtp.SendAsync("STARTTLS", cancellationToken)
                    .ConfigureAwait(false);
                if (startTls.Code != 220)
                {
                    throw new EmailProviderFailure(
                        "connection.tls_required", "The SMTP server refused STARTTLS.");
                }

                await smtp.UpgradeToTlsAsync(config.SmtpHost, cancellationToken, certificateOverride).ConfigureAwait(false);
                var ehloTls = await smtp.SendAsync($"EHLO {ehloHost}", cancellationToken)
                    .ConfigureAwait(false);
                if (ehloTls.Code != 250)
                {
                    throw new EmailProviderFailure(
                        "connection.smtp_failed", "The SMTP EHLO after TLS failed.");
                }
            }

            var auth = await smtp.SendAsync("AUTH LOGIN", cancellationToken).ConfigureAwait(false);
            if (auth.Code != 334)
            {
                throw new EmailProviderFailure(
                    "connection.auth_failed", "The SMTP server refused authentication.");
            }

            var user = await smtp.SendAsync(
                Convert.ToBase64String(Encoding.UTF8.GetBytes(secret.Username)),
                cancellationToken).ConfigureAwait(false);
            if (user.Code != 334)
            {
                throw new EmailProviderFailure(
                    "connection.auth_failed", "The SMTP authentication failed.");
            }

            var pass = await smtp.SendAsync(
                Convert.ToBase64String(Encoding.UTF8.GetBytes(secret.SmtpPassword)),
                cancellationToken).ConfigureAwait(false);
            if (pass.Code != 235)
            {
                throw new EmailProviderFailure(
                    "connection.auth_failed", "The SMTP authentication failed.");
            }

            return smtp;
        }
        catch
        {
            smtp.Dispose();
            throw;
        }
    }

    private async Task<ImapConnection> OpenImapAsync(
        LocalEmailConfig config,
        LocalEmailSecret secret,
        string folder,
        CancellationToken cancellationToken,
        Func<System.Security.Cryptography.X509Certificates.X509Certificate2?, SslPolicyErrors, bool>? certificateOverride)
    {
        var imap = new ImapConnection();
        try
        {
            await imap.ConnectAsync(
                config.ImapHost,
                _connectPortSelector?.Invoke(config.ImapPort) ?? config.ImapPort,
                implicitTls: config.TlsMode == "implicit",
                cancellationToken,
                certificateOverride).ConfigureAwait(false);
            var greeting = await imap.ReadLineAsync(cancellationToken).ConfigureAwait(false);
            if (!greeting.StartsWith("* OK", StringComparison.OrdinalIgnoreCase))
            {
                throw new EmailProviderFailure(
                    "connection.imap_failed", "The IMAP server did not accept the connection.");
            }

            if (!config.TlsMode.Equals("implicit", StringComparison.Ordinal))
            {
                var startTls = await imap.CommandAsync("STARTTLS", cancellationToken)
                    .ConfigureAwait(false);
                if (startTls.Tagged.Code != "OK")
                {
                    throw new EmailProviderFailure(
                        "connection.tls_required", "The IMAP server refused STARTTLS.");
                }

                await imap.UpgradeToTlsAsync(config.ImapHost, cancellationToken, certificateOverride).ConfigureAwait(false);
            }

            var login = await imap.CommandAsync(
                $"LOGIN \"{EscapeImap(secret.Username)}\" \"{EscapeImap(secret.ImapPassword)}\"",
                cancellationToken).ConfigureAwait(false);
            if (login.Tagged.Code != "OK")
            {
                throw new EmailProviderFailure(
                    "connection.auth_failed", "The IMAP authentication failed.");
            }

            if (!EmailValidation.IsSafeOptionalId(folder) && folder.Any(char.IsControl))
            {
                throw new EmailProviderFailure(
                    "email.validation", "The IMAP folder is not valid.");
            }

            var select = await imap.CommandAsync(
                $"SELECT \"{EscapeImap(folder)}\"",
                cancellationToken).ConfigureAwait(false);
            if (select.Tagged.Code != "OK")
            {
                throw new EmailProviderFailure(
                    "connection.imap_failed", "The IMAP SELECT failed.");
            }

            var validity = 0;
            foreach (var line in select.Lines)
            {
                var marker = line.IndexOf("UIDVALIDITY", StringComparison.OrdinalIgnoreCase);
                if (marker >= 0)
                {
                    var rest = line[(marker + "UIDVALIDITY".Length)..]
                        .TrimStart(' ', ']');
                    var parts = rest.Split([' ', ']'], StringSplitOptions.RemoveEmptyEntries);
                    if (parts.Length > 0 && int.TryParse(parts[0], out var parsed))
                    {
                        validity = parsed;
                    }
                }
            }

            imap.UidValidity = validity;
            return imap;
        }
        catch
        {
            imap.Dispose();
            throw;
        }
    }

    private static bool TryParseCanonicalId(
        string canonicalId,
        out string folder,
        out int uidValidity,
        out int uid)
    {
        folder = string.Empty;
        uidValidity = 0;
        uid = 0;
        if (!canonicalId.StartsWith("imap:", StringComparison.Ordinal))
        {
            return false;
        }

        var parts = canonicalId.Split(':');
        if (parts.Length < 4)
        {
            return false;
        }

        if (!int.TryParse(parts[^1], out uid) || uid <= 0
            || !int.TryParse(parts[^2], out uidValidity) || uidValidity <= 0)
        {
            return false;
        }

        folder = string.Join(':', parts[1..^2]);
        return folder.Length is > 0 and <= 200 && !folder.Any(char.IsControl);
    }

    private static string EscapeImap(string value) =>
        value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("\r", string.Empty, StringComparison.Ordinal)
            .Replace("\n", string.Empty, StringComparison.Ordinal);

    private static string DotStuff(string message)
    {
        var normalized = message.Replace("\r\n", "\n", StringComparison.Ordinal)
            .Replace("\r", "\n", StringComparison.Ordinal)
            .Replace("\n", "\r\n", StringComparison.Ordinal);
        var builder = new StringBuilder();
        var atLineStart = true;
        foreach (var character in normalized)
        {
            if (atLineStart && character == '.')
            {
                builder.Append('.');
            }

            builder.Append(character);
            atLineStart = character == '\n';
        }

        if (!builder.ToString().EndsWith("\r\n", StringComparison.Ordinal))
        {
            builder.Append("\r\n");
        }

        return builder.ToString();
    }

    private static string? ExtractMessageId(string message)
    {
        using var reader = new StringReader(message);
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0)
            {
                break;
            }

            if (line.StartsWith("Message-ID:", StringComparison.OrdinalIgnoreCase))
            {
                return line["Message-ID:".Length..].Trim();
            }
        }

        return null;
    }

    private static string? ExtractQueueId(string response)
    {
        var index = response.IndexOf("queued as ", StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            return null;
        }

        var rest = response[(index + "queued as ".Length)..]
            .Split([' ', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries)
            .FirstOrDefault();
        return string.IsNullOrWhiteSpace(rest) ? null : $"smtp:{rest}";
    }

    private static IReadOnlyList<FetchMetadata> ParseFetchMetadata(ImapResponse response)
    {
        var results = new List<FetchMetadata>();
        foreach (var line in response.Lines)
        {
            if (!line.Contains("FETCH", StringComparison.OrdinalIgnoreCase)
                || !line.Contains("UID", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var uid = ParseNumberAfter(line, "UID");
            var size = ParseNumberAfter(line, "RFC822.SIZE");
            if (uid is null || size is null)
            {
                continue;
            }

            var upper = line.ToUpperInvariant();
            var plain = upper.Contains("\"TEXT\" \"PLAIN\"", StringComparison.Ordinal)
                && !upper.Contains("MULTIPART", StringComparison.Ordinal)
                && !upper.Contains("ATTACHMENT", StringComparison.Ordinal)
                && !upper.Contains("\"MIXED\"", StringComparison.Ordinal)
                && !upper.Contains("\"APPLICATION\"", StringComparison.Ordinal)
                && !upper.Contains("\"IMAGE\"", StringComparison.Ordinal);
            results.Add(new FetchMetadata(uid.Value, size.Value, plain));
        }

        return results;
    }

    private static int? ParseNumberAfter(string line, string token)
    {
        var index = line.IndexOf(token, StringComparison.OrdinalIgnoreCase);
        if (index < 0)
        {
            return null;
        }

        var rest = line[(index + token.Length)..].TrimStart(' ', ']');
        var end = 0;
        while (end < rest.Length && char.IsAsciiDigit(rest[end]))
        {
            end++;
        }

        return end > 0 && int.TryParse(rest[..end], out var value) ? value : null;
    }

    private static string? ExtractLiteral(ImapResponse response) =>
        response.Literals.FirstOrDefault();

    private sealed record FetchMetadata(int Uid, int Size, bool PlainTextOnly);

    private sealed class EmailProviderFailure(string code, string safeMessage) : Exception(safeMessage)
    {
        public string Code { get; } = code;

        public string SafeMessage { get; } = safeMessage;
    }

    private sealed class SslException(string message) : Exception(message);

    private sealed record SmtpResponse(int Code, string Text);

    private sealed class SmtpConnection : IDisposable
    {
        private TcpClient? _client;
        private Stream? _stream;

        public bool HandoffSent { get; set; }

        public int? SizeLimit { get; private set; }

        public async Task ConnectAsync(
            string host,
            int port,
            bool implicitTls,
            CancellationToken cancellationToken,
            Func<System.Security.Cryptography.X509Certificates.X509Certificate2?, SslPolicyErrors, bool>? certificateOverride)
        {
            _client = new TcpClient();
            try
            {
                await _client.ConnectAsync(host, port, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is SocketException or OperationCanceledException)
            {
                throw new EmailProviderFailure(
                    "connection.unavailable", "The mail server could not be reached.");
            }

            _stream = _client.GetStream();
            if (implicitTls)
            {
                await UpgradeToTlsAsync(host, cancellationToken, certificateOverride).ConfigureAwait(false);
            }
        }

        public async Task UpgradeToTlsAsync(
            string host,
            CancellationToken cancellationToken,
            Func<System.Security.Cryptography.X509Certificates.X509Certificate2?, SslPolicyErrors, bool>? certificateOverride)
        {
            try
            {
                var ssl = new SslStream(_stream!, leaveInnerStreamOpen: false);
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = host,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    RemoteCertificateValidationCallback = certificateOverride is null
                        ? null
                        : (_, certificate, _, errors) =>
                            certificateOverride(certificate as System.Security.Cryptography.X509Certificates.X509Certificate2, errors),
                }, cancellationToken).ConfigureAwait(false);
                _stream = ssl;
            }
            catch (AuthenticationException)
            {
                throw new EmailProviderFailure(
                    "connection.tls_failed", "The mail server certificate could not be validated.");
            }
        }

        public async Task<SmtpResponse> SendAsync(string command, CancellationToken cancellationToken)
        {
            await WriteLineAsync(command, cancellationToken).ConfigureAwait(false);
            return await ReadResponseAsync(cancellationToken).ConfigureAwait(false);
        }

        public async Task WriteLineAsync(string value, CancellationToken cancellationToken)
        {
            if (value.Any(character => character is '\r' or '\n'))
            {
                throw new EmailProviderFailure(
                    "email.validation", "SMTP command contains control characters.");
            }

            var bytes = Encoding.UTF8.GetBytes(value + "\r\n");
            await _stream!.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        public async Task WriteRawAsync(string value, CancellationToken cancellationToken)
        {
            HandoffSent = true;
            var bytes = Encoding.UTF8.GetBytes(value);
            await _stream!.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        public async Task<SmtpResponse> ReadResponseAsync(CancellationToken cancellationToken)
        {
            var lines = new List<string>();
            var code = 0;
            while (true)
            {
                var line = await ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line.Length < 3 || !int.TryParse(line[..3], out code))
                {
                    throw new EmailProviderFailure(
                        "connection.smtp_failed", "The SMTP server returned an invalid response.");
                }

                lines.Add(line.Length > 4 ? line[4..] : string.Empty);
                if (line.Length <= 3 || line[3] != '-')
                {
                    break;
                }
            }

            var text = string.Join(' ', lines);
            if (code == 250)
            {
                var sizeIndex = text.IndexOf("SIZE", StringComparison.OrdinalIgnoreCase);
                if (sizeIndex >= 0)
                {
                    var rest = text[(sizeIndex + 4)..].TrimStart();
                    var end = 0;
                    while (end < rest.Length && char.IsAsciiDigit(rest[end]))
                    {
                        end++;
                    }

                    if (end > 0 && int.TryParse(rest[..end], out var size))
                    {
                        SizeLimit = size;
                    }
                }
            }

            return new SmtpResponse(code, text);
        }

        private async Task<string> ReadLineAsync(CancellationToken cancellationToken)
        {
            var buffer = new List<byte>();
            var single = new byte[1];
            while (buffer.Count <= 65536)
            {
                var read = await _stream!.ReadAsync(single, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    throw new IOException("The SMTP connection closed.");
                }

                if (single[0] == '\n')
                {
                    break;
                }

                if (single[0] != '\r')
                {
                    buffer.Add(single[0]);
                }
            }

            return Encoding.UTF8.GetString(buffer.ToArray());
        }

        public void Dispose()
        {
            _stream?.Dispose();
            _client?.Dispose();
        }
    }

    private sealed record ImapTagged(string Tag, string Code, string Text);

    private sealed record ImapResponse(
        ImapTagged Tagged,
        IReadOnlyList<string> Lines,
        IReadOnlyList<string> Literals);

    private sealed class ImapConnection : IDisposable
    {
        private TcpClient? _client;
        private Stream? _stream;
        private int _tag;

        public int UidValidity { get; set; }

        public async Task ConnectAsync(
            string host,
            int port,
            bool implicitTls,
            CancellationToken cancellationToken,
            Func<System.Security.Cryptography.X509Certificates.X509Certificate2?, SslPolicyErrors, bool>? certificateOverride)
        {
            _client = new TcpClient();
            try
            {
                await _client.ConnectAsync(host, port, cancellationToken).ConfigureAwait(false);
            }
            catch (Exception exception) when (exception is SocketException or OperationCanceledException)
            {
                throw new EmailProviderFailure(
                    "connection.unavailable", "The mail server could not be reached.");
            }

            _stream = _client.GetStream();
            if (implicitTls)
            {
                await UpgradeToTlsAsync(host, cancellationToken, certificateOverride).ConfigureAwait(false);
            }
        }

        public async Task UpgradeToTlsAsync(
            string host,
            CancellationToken cancellationToken,
            Func<System.Security.Cryptography.X509Certificates.X509Certificate2?, SslPolicyErrors, bool>? certificateOverride)
        {
            try
            {
                var ssl = new SslStream(_stream!, leaveInnerStreamOpen: false);
                await ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                {
                    TargetHost = host,
                    EnabledSslProtocols = SslProtocols.Tls12 | SslProtocols.Tls13,
                    RemoteCertificateValidationCallback = certificateOverride is null
                        ? null
                        : (_, certificate, _, errors) =>
                            certificateOverride(certificate as System.Security.Cryptography.X509Certificates.X509Certificate2, errors),
                }, cancellationToken).ConfigureAwait(false);
                _stream = ssl;
            }
            catch (AuthenticationException)
            {
                throw new EmailProviderFailure(
                    "connection.tls_failed", "The mail server certificate could not be validated.");
            }
        }

        public async Task<ImapResponse> CommandAsync(
            string command,
            CancellationToken cancellationToken)
        {
            _tag++;
            var tag = $"A{_tag}";
            await WriteLineAsync($"{tag} {command}", cancellationToken).ConfigureAwait(false);
            return await ReadUntilTaggedAsync(tag, cancellationToken).ConfigureAwait(false);
        }

        public async Task<string> SendAsync(string command, CancellationToken cancellationToken) =>
            (await CommandAsync(command, cancellationToken).ConfigureAwait(false)).Tagged.Code;

        public async Task<string> ReadLineAsync(CancellationToken cancellationToken)
        {
            var buffer = new List<byte>();
            var single = new byte[1];
            while (buffer.Count <= 1024 * 1024)
            {
                var read = await _stream!.ReadAsync(single, cancellationToken).ConfigureAwait(false);
                if (read == 0)
                {
                    throw new IOException("The IMAP connection closed.");
                }

                if (single[0] == '\n')
                {
                    break;
                }

                if (single[0] != '\r')
                {
                    buffer.Add(single[0]);
                }
            }

            return Encoding.UTF8.GetString(buffer.ToArray());
        }

        private async Task WriteLineAsync(string value, CancellationToken cancellationToken)
        {
            if (value.Any(character => character is '\r' or '\n'))
            {
                throw new EmailProviderFailure(
                    "email.validation", "IMAP command contains control characters.");
            }

            var bytes = Encoding.UTF8.GetBytes(value + "\r\n");
            await _stream!.WriteAsync(bytes, cancellationToken).ConfigureAwait(false);
            await _stream.FlushAsync(cancellationToken).ConfigureAwait(false);
        }

        private async Task<ImapResponse> ReadUntilTaggedAsync(
            string tag,
            CancellationToken cancellationToken)
        {
            var lines = new List<string>();
            var literals = new List<string>();
            while (true)
            {
                var line = await ReadLineAsync(cancellationToken).ConfigureAwait(false);
                if (line.StartsWith(tag + " ", StringComparison.Ordinal))
                {
                    var rest = line[(tag.Length + 1)..];
                    var space = rest.IndexOf(' ');
                    var code = space < 0 ? rest : rest[..space];
                    var text = space < 0 ? string.Empty : rest[(space + 1)..];
                    return new ImapResponse(new ImapTagged(tag, code, text), lines, literals);
                }

                if (line.Length > 0 && line[^1] == '}')
                {
                    var open = line.LastIndexOf('{');
                    if (open >= 0
                        && int.TryParse(line[(open + 1)..^1], out var length)
                        && length >= 0 && length <= 4 * 1024 * 1024)
                    {
                        var bytes = new byte[length];
                        var read = 0;
                        while (read < length)
                        {
                            var count = await _stream!.ReadAsync(
                                bytes.AsMemory(read, length - read), cancellationToken)
                                .ConfigureAwait(false);
                            if (count == 0)
                            {
                                throw new IOException("The IMAP connection closed.");
                            }

                            read += count;
                        }

                        literals.Add(Encoding.UTF8.GetString(bytes));
                        // Consume the CRLF after the literal and any continuation line.
                        var trailing = await ReadLineAsync(cancellationToken).ConfigureAwait(false);
                        if (trailing.Length > 0)
                        {
                            lines.Add(line + trailing);
                        }

                        continue;
                    }
                }

                lines.Add(line);
            }
        }

        public void Dispose()
        {
            _stream?.Dispose();
            _client?.Dispose();
        }
    }
}
