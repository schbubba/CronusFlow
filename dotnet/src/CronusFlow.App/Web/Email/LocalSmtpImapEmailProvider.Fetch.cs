using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Text;
using CronusFlow.Email;

namespace CronusFlow.App.Web.Email;

internal sealed partial class LocalSmtpImapEmailProvider
{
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

                if (parsed.HasCronusFlowSentMarker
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
                    parsed.HasCronusFlowSentMarker,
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
}
