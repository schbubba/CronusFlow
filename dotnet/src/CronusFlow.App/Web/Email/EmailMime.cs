using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using CronusFlow.Email;

namespace CronusFlow.App.Web.Email;

internal sealed record ParsedEmailMessage(
    string? RfcMessageId,
    string Subject,
    string TextBody,
    string FromAddress,
    bool HasCronusFlowSentMarker,
    string SenderAuthResult,
    string SenderAuthEvidence,
    bool HasAttachments);

internal static partial class EmailMime
{
    private const string CrLf = "\r\n";

    [GeneratedRegex("^[A-Za-z0-9.!#$%&'*+/=?^_`{|}~-]+@[A-Za-z0-9.-]+$", RegexOptions.CultureInvariant)]
    private static partial Regex AddressRegex();

    public static string EncodeHeaderText(string value)
    {
        if (value.Any(character => character is '\r' or '\n' or '\0' || char.IsControl(character)))
        {
            throw new EmailValidationException("Header text contains control characters.");
        }

        return value.All(character => character is >= ' ' and <= '~')
            ? value
            : $"=?UTF-8?B?{Convert.ToBase64String(Encoding.UTF8.GetBytes(value))}?=";
    }

    public static string EncodeFileName2231(string fileName)
    {
        _ = EmailValidation.ValidateFileName(fileName);
        return Uri.EscapeDataString(fileName)
            .Replace("+", "%20", StringComparison.Ordinal);
    }

    public static string BuildPlainTextMessage(
        LocalEmailConfig config,
        EmailDraftVersionRecord version,
        IReadOnlyList<string> to,
        IReadOnlyList<string> cc,
        IReadOnlyList<string> bcc,
        IReadOnlyList<EmailDraftAttachment> attachments,
        IReadOnlyList<EmailProviderAttachment> attachmentContents,
        string sentMarker) =>
        BuildPlainTextMessage(
            config.FromAddress,
            config.FromName,
            version,
            to,
            cc,
            bcc,
            attachments,
            attachmentContents,
            sentMarker);

    public static string BuildPlainTextMessage(
        string fromAddress,
        string? fromName,
        EmailDraftVersionRecord version,
        IReadOnlyList<string> to,
        IReadOnlyList<string> cc,
        IReadOnlyList<string> bcc,
        IReadOnlyList<EmailDraftAttachment> attachments,
        IReadOnlyList<EmailProviderAttachment> attachmentContents,
        string sentMarker)
    {
        _ = EmailValidation.ValidateSubject(version.Subject);
        _ = EmailValidation.ValidateBodyText(version.BodyText);
        if (attachments.Count != attachmentContents.Count)
        {
            throw new EmailValidationException("Attachment metadata and content counts do not match.");
        }

        var safeFrom = EmailValidation.ValidateEmailAddress(fromAddress, "from");
        var fromHeader = string.IsNullOrWhiteSpace(fromName)
            ? safeFrom
            : $"\"{EncodeHeaderText(fromName)}\" <{safeFrom}>";
        var messageId = $"<{Guid.NewGuid():N}@{safeFrom.Split('@').LastOrDefault() ?? "cronusflow.local"}>";
        var builder = new StringBuilder();
        void Header(string name, string value)
        {
            if (name.Any(char.IsControl) || value.Any(character => character is '\r' or '\n' or '\0'))
            {
                throw new EmailValidationException("MIME header injection was refused.");
            }

            builder.Append(name).Append(": ").Append(value).Append(CrLf);
        }

        Header("From", fromHeader);
        Header("To", string.Join(", ", to));
        if (cc.Count > 0)
        {
            Header("Cc", string.Join(", ", cc));
        }

        Header("Subject", EncodeHeaderText(version.Subject));
        Header("Date", DateTimeOffset.UtcNow.ToString("R"));
        Header("Message-ID", messageId);
        Header("MIME-Version", "1.0");
        Header("X-StoryForge-Sent-Marker", sentMarker);
        if (attachments.Count == 0)
        {
            Header("Content-Type", "text/plain; charset=utf-8");
            Header("Content-Transfer-Encoding", "base64");
            builder.Append(CrLf);
            builder.Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(version.BodyText), Base64FormattingOptions.InsertLineBreaks));
            builder.Append(CrLf);
            return builder.ToString();
        }

        var boundary = "sf-" + Guid.NewGuid().ToString("N");
        Header("Content-Type", $"multipart/mixed; boundary=\"{boundary}\"");
        builder.Append(CrLf);
        builder.Append("--").Append(boundary).Append(CrLf);
        builder.Append("Content-Type: text/plain; charset=utf-8").Append(CrLf);
        builder.Append("Content-Transfer-Encoding: base64").Append(CrLf);
        builder.Append(CrLf);
        builder.Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(version.BodyText), Base64FormattingOptions.InsertLineBreaks)).Append(CrLf);

        for (var index = 0; index < attachments.Count; index++)
        {
            var meta = attachments[index];
            var content = attachmentContents[index];
            _ = EmailValidation.ValidateFileName(meta.FileName);
            var encodedName = EncodeFileName2231(meta.FileName);
            builder.Append("--").Append(boundary).Append(CrLf);
            builder.Append("Content-Type: ").Append(meta.MediaType)
                .Append("; name*=UTF-8''").Append(encodedName).Append(CrLf);
            builder.Append("Content-Disposition: attachment; filename*=UTF-8''")
                .Append(encodedName).Append(CrLf);
            builder.Append("Content-Transfer-Encoding: base64").Append(CrLf);
            builder.Append(CrLf);
            builder.Append(Convert.ToBase64String(content.Content, Base64FormattingOptions.InsertLineBreaks)).Append(CrLf);
        }

        builder.Append("--").Append(boundary).Append("--").Append(CrLf);
        return builder.ToString();
    }

    public static string? ReadMessageId(string message)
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
                var value = line["Message-ID:".Length..].Trim();
                return value.Length > 0 && value.Length <= 512 ? value : null;
            }
        }

        return null;
    }

    public static string HtmlToText(string? html, int maxBytes)
    {
        if (string.IsNullOrWhiteSpace(html))
        {
            return string.Empty;
        }

        var text = Regex.Replace(html, "(?is)<(script|style|form|iframe|object|embed|svg)[^>]*>.*?</\\1>", " ", RegexOptions.CultureInvariant);
        text = Regex.Replace(text, "(?is)<[^>]+>", " ", RegexOptions.CultureInvariant);
        text = WebUtility.HtmlDecode(text);
        text = Regex.Replace(text, @"[ \t\r\n]+", " ", RegexOptions.CultureInvariant).Trim();
        if (Encoding.UTF8.GetByteCount(text) > maxBytes)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            var length = Math.Min(bytes.Length, maxBytes);
            while (length > 0 && (bytes[length - 1] & 0xC0) == 0x80)
            {
                length--;
            }

            text = Encoding.UTF8.GetString(bytes, 0, length);
        }

        return text;
    }

    public static bool TryParseBoundedMessage(
        string raw,
        int maxBytes,
        out ParsedEmailMessage? message,
        out string? errorCode,
        IReadOnlyList<string>? trustedAuthServIds = null)
    {
        message = null;
        errorCode = null;
        var bytes = Encoding.UTF8.GetByteCount(raw);
        if (bytes > maxBytes)
        {
            errorCode = "email.fetch.oversize";
            return false;
        }

        var separator = raw.IndexOf("\r\n\r\n", StringComparison.Ordinal);
        var separatorLength = 4;
        if (separator < 0)
        {
            separator = raw.IndexOf("\n\n", StringComparison.Ordinal);
            separatorLength = 2;
        }

        if (separator < 0)
        {
            errorCode = "email.mime.malformed";
            return false;
        }

        var headerText = raw[..separator];
        var body = raw[(separator + separatorLength)..];
        var headers = ParseHeaders(headerText, out var orderedHeaders);
        if (headers is null || raw.Count(character => character == '\0') > 0)
        {
            errorCode = "email.mime.malformed";
            return false;
        }

        var contentType = headers.TryGetValue("Content-Type", out var ct)
            ? ct
            : "text/plain; charset=utf-8";
        if (contentType.Contains("multipart/", StringComparison.OrdinalIgnoreCase)
            && (contentType.Contains("mixed", StringComparison.OrdinalIgnoreCase)
                || contentType.Contains("related", StringComparison.OrdinalIgnoreCase)))
        {
            errorCode = "email.fetch.attachments_not_allowed";
            return false;
        }

        if (!contentType.Contains("text/plain", StringComparison.OrdinalIgnoreCase)
            || contentType.Contains("text/html", StringComparison.OrdinalIgnoreCase))
        {
            errorCode = "email.mime.plain_text_only";
            return false;
        }

        string text;
        var encoding = headers.TryGetValue("Content-Transfer-Encoding", out var transfer)
            ? transfer.Trim().ToLowerInvariant()
            : "7bit";
        try
        {
            text = encoding switch
            {
                "base64" => Encoding.UTF8.GetString(Convert.FromBase64String(body)),
                "quoted-printable" => DecodeQuotedPrintable(body),
                "7bit" or "8bit" or "binary" => body,
                _ => throw new FormatException(),
            };
        }
        catch (Exception exception) when (exception is FormatException or DecoderFallbackException)
        {
            errorCode = "email.mime.malformed";
            return false;
        }

        if (Encoding.UTF8.GetByteCount(text) > maxBytes)
        {
            errorCode = "email.fetch.oversize";
            return false;
        }

        var rfcId = headers.TryGetValue("Message-ID", out var id) ? id.Trim() : null;
        var subject = headers.TryGetValue("Subject", out var rawSubject)
            ? DecodeHeaderText(rawSubject)
            : string.Empty;
        var from = headers.TryGetValue("From", out var rawFrom) ? rawFrom : string.Empty;
        var address = ExtractAddress(from);
        var auth = EvaluateSenderAuthentication(
            orderedHeaders,
            address,
            trustedAuthServIds ?? []);
        message = new ParsedEmailMessage(
            string.IsNullOrWhiteSpace(rfcId) ? null : rfcId,
            subject,
            text,
            address,
            headers.ContainsKey("X-StoryForge-Sent-Marker"),
            auth.Result,
            auth.Evidence,
            headers.ContainsKey("Content-Disposition"));
        return true;
    }

    private static Dictionary<string, string>? ParseHeaders(
        string headerText,
        out List<KeyValuePair<string, string>> ordered)
    {
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var orderedLocal = new List<KeyValuePair<string, string>>();
        ordered = orderedLocal;
        string? currentName = null;
        var currentValue = new StringBuilder();
        void Record()
        {
            if (currentName is null)
            {
                return;
            }

            var value = currentValue.ToString();
            orderedLocal.Add(new KeyValuePair<string, string>(currentName, value));
            result.TryAdd(currentName, value);
        }
        foreach (var rawLine in headerText.Split('\n'))
        {
            var line = rawLine.TrimEnd('\r');
            if (line.Length == 0)
            {
                continue;
            }

            if (line.Length > 4096)
            {
                return null;
            }

            if (line[0] is ' ' or '\t')
            {
                if (currentName is null)
                {
                    return null;
                }

                currentValue.Append(' ').Append(line.Trim());
                continue;
            }

            Record();

            var colon = line.IndexOf(':');
            if (colon <= 0)
            {
                return null;
            }

            var name = line[..colon].Trim();
            if (name.Any(character => !(char.IsAsciiLetterOrDigit(character)
                || character is '-' or '_')))
            {
                return null;
            }

            currentName = name;
            currentValue.Clear().Append(line[(colon + 1)..].Trim());
        }

        Record();
        return result;
    }

    private static string DecodeHeaderText(string value)
    {
        var output = new StringBuilder();
        var index = 0;
        while (index < value.Length)
        {
            var start = value.IndexOf("=?", index, StringComparison.Ordinal);
            if (start < 0)
            {
                output.Append(value[index..]);
                break;
            }

            output.Append(value[index..start]);
            var end = value.IndexOf("?=", start + 2, StringComparison.Ordinal);
            if (end < 0)
            {
                output.Append(value[start..]);
                break;
            }

            var token = value[(start + 2)..end];
            var parts = token.Split('?', 3);
            if (parts.Length == 3
                && parts[0].Equals("UTF-8", StringComparison.OrdinalIgnoreCase)
                && parts[1].Equals("B", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    output.Append(Encoding.UTF8.GetString(Convert.FromBase64String(parts[2])));
                }
                catch (FormatException)
                {
                    output.Append(value[start..(end + 2)]);
                }
            }
            else
            {
                output.Append(value[start..(end + 2)]);
            }

            index = end + 2;
        }

        return output.ToString();
    }

    private static string DecodeQuotedPrintable(string value)
    {
        var cleaned = value.Replace("=\r\n", string.Empty, StringComparison.Ordinal)
            .Replace("=\n", string.Empty, StringComparison.Ordinal);
        var bytes = new List<byte>();
        for (var index = 0; index < cleaned.Length; index++)
        {
            var character = cleaned[index];
            if (character == '=' && index + 2 < cleaned.Length
                && byte.TryParse(cleaned.AsSpan(index + 1, 2),
                    System.Globalization.NumberStyles.HexNumber,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var parsed))
            {
                bytes.Add(parsed);
                index += 2;
            }
            else
            {
                bytes.Add((byte)character);
            }
        }

        return Encoding.UTF8.GetString(bytes.ToArray());
    }

    private static string ExtractAddress(string header)
    {
        var start = header.LastIndexOf('<');
        var end = header.LastIndexOf('>');
        var candidate = start >= 0 && end > start
            ? header[(start + 1)..end].Trim()
            : header.Trim();
        return AddressRegex().IsMatch(candidate) ? candidate.ToLowerInvariant() : string.Empty;
    }

    /// <summary>
    /// Evaluates sender authentication only from a topmost transport Received
    /// header and the first Authentication-Results header whose authserv-id is
    /// operator-trusted, and only when the authenticated From domain aligns
    /// with the message From address. Forged or duplicate lower headers never
    /// override the transport-added evidence.
    /// </summary>
    public static (string Result, string Evidence) EvaluateSenderAuthentication(
        IReadOnlyList<KeyValuePair<string, string>> orderedHeaders,
        string fromAddress,
        IReadOnlyList<string> trustedAuthServIds)
    {
        var trusted = trustedAuthServIds
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim().ToLowerInvariant())
            .ToArray();
        if (trusted.Length == 0)
        {
            return ("unavailable", "auth.not_configured");
        }

        if (orderedHeaders.Count == 0)
        {
            return ("unavailable", "auth.untrusted_origin");
        }

        var top = orderedHeaders[0];
        if (!string.Equals(top.Key, "Received", StringComparison.OrdinalIgnoreCase)
            || !trusted.Any(id => top.Value.Contains(id, StringComparison.OrdinalIgnoreCase)))
        {
            return ("unavailable", "auth.untrusted_origin");
        }

        var authHeader = orderedHeaders
            .FirstOrDefault(pair => string.Equals(
                pair.Key, "Authentication-Results", StringComparison.OrdinalIgnoreCase))
            .Value;
        if (string.IsNullOrWhiteSpace(authHeader))
        {
            return ("unavailable", "auth.no_auth_evidence");
        }

        var semicolon = authHeader.IndexOf(';');
        var authServ = (semicolon < 0 ? authHeader : authHeader[..semicolon])
            .Trim().ToLowerInvariant();
        if (!trusted.Contains(authServ, StringComparer.Ordinal))
        {
            return ("unavailable", "auth.untrusted_relay");
        }

        var lower = semicolon < 0 ? string.Empty : authHeader[(semicolon + 1)..].ToLowerInvariant();
        var spf = MatchAuth(lower, "spf");
        var dkim = MatchAuth(lower, "dkim");
        var dmarc = MatchAuth(lower, "dmarc");
        var fromDomain = fromAddress.Contains('@', StringComparison.Ordinal)
            ? fromAddress[(fromAddress.LastIndexOf('@') + 1)..].Trim().ToLowerInvariant()
            : string.Empty;
        var headerFrom = MatchAuthDomain(lower, "header.from");
        var dkimDomain = MatchAuthDomain(lower, "header.d");
        var alignedFrom = fromDomain.Length > 0 && DomainAligned(headerFrom, fromDomain);
        var alignedDkim = fromDomain.Length > 0 && DomainAligned(dkimDomain, fromDomain);
        var pass = alignedFrom
            && ((dmarc == "pass")
                || (spf == "pass" && dkim == "pass" && alignedDkim));
        var fail = spf is "fail" or "softfail" or "permerror"
            || dmarc is "fail" or "reject";
        var evidence = $"authserv={authServ};spf={spf};dkim={dkim};dmarc={dmarc}";
        if (evidence.Length > 128)
        {
            evidence = evidence[..128];
        }

        return (pass ? "pass" : fail ? "fail" : "unavailable", evidence);
    }

    private static bool DomainAligned(string domain, string fromDomain)
    {
        if (domain.Length == 0)
        {
            return false;
        }

        return string.Equals(domain, fromDomain, StringComparison.Ordinal)
            || fromDomain.EndsWith("." + domain, StringComparison.Ordinal)
            || domain.EndsWith("." + fromDomain, StringComparison.Ordinal);
    }

    private static string MatchAuthDomain(string header, string name)
    {
        var match = Regex.Match(
            header,
            $@"\b{Regex.Escape(name)}=([a-z0-9.-]+)",
            RegexOptions.CultureInvariant);
        return match.Success ? match.Groups[1].Value.TrimEnd('.') : string.Empty;
    }

    private static string MatchAuth(string header, string mechanism)
    {
        var match = Regex.Match(header, $@"\b{mechanism}=([a-z]+)", RegexOptions.CultureInvariant);
        return match.Success ? match.Groups[1].Value : "none";
    }
}
