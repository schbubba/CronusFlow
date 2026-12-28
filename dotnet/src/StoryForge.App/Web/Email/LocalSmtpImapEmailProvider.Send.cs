using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using StoryForge.Email;

namespace StoryForge.App.Web.Email;

internal sealed partial class LocalSmtpImapEmailProvider
{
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
}
