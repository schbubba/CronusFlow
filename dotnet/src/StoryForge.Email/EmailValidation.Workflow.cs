using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace StoryForge.Email;

public static partial class EmailValidation
{
    private static readonly JsonSerializerOptions CanonicalJsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
    };

    private static readonly HashSet<string> AllowedAttachmentMediaTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "text/plain",
        "text/csv",
        "application/json",
        "application/pdf",
        "image/png",
        "image/jpeg",
        "application/zip",
    };

    public static string ValidateEmailAddress(string? value, string field)
    {
        var address = (value ?? string.Empty).Trim();
        if (address.Length is < 3 or > 254
            || address.Any(character => char.IsControl(character)
                || char.IsWhiteSpace(character))
            || address.Contains('<') || address.Contains('>')
            || address.Contains(',') || address.Contains(';'))
        {
            throw new EmailValidationException($"{field} must be a bounded email address.");
        }

        var at = address.IndexOf('@');
        if (at <= 0 || at != address.LastIndexOf('@') || at == address.Length - 1
            || address.StartsWith('.') || address.EndsWith('.')
            || address.Contains("..", StringComparison.Ordinal))
        {
            throw new EmailValidationException($"{field} must be a bounded email address.");
        }

        var domain = address[(at + 1)..];
        if (!domain.Contains('.') && !string.Equals(domain, "localhost", StringComparison.OrdinalIgnoreCase))
        {
            throw new EmailValidationException($"{field} must be a bounded email address.");
        }

        return address.ToLowerInvariant();
    }

    public static string NormalizeAddressList(
        IEnumerable<string?>? values,
        string field,
        int maximum)
    {
        var list = values?.Select(value => ValidateEmailAddress(value, field)).ToList() ?? [];
        if (list.Count > maximum || list.Count != list.Distinct(StringComparer.Ordinal).Count())
        {
            throw new EmailValidationException($"{field} has too many or duplicate recipients.");
        }

        return JsonSerializer.Serialize(list, CanonicalJsonOptions);
    }

    public static IReadOnlyList<string> ReadAddressList(string json, string field)
    {
        try
        {
            var list = JsonSerializer.Deserialize<List<string>>(json)
                ?? throw new EmailValidationException($"{field} is not valid.");
            if (list.Any(address => ValidateEmailAddress(address, field) != address))
            {
                throw new EmailValidationException($"{field} is not normalized.");
            }

            return list;
        }
        catch (JsonException)
        {
            throw new EmailValidationException($"{field} is not valid.");
        }
    }

    public static string ValidateSubject(string? value)
    {
        var subject = (value ?? string.Empty).Trim();
        if (subject.Length is < 1 or > EmailWorkflowLimits.MaxSubjectLength
            || subject.Any(character => character is '\r' or '\n' or '\0'
                || (char.IsControl(character) && character != '\t')))
        {
            throw new EmailValidationException("subject must be bounded printable text without line breaks.");
        }

        return subject;
    }

    public static string ValidateBodyText(string? value)
    {
        var body = value ?? string.Empty;
        var bytes = Encoding.UTF8.GetByteCount(body);
        if (bytes is < 1 or > EmailWorkflowLimits.MaxBodyBytes
            || body.Contains('\0'))
        {
            throw new EmailValidationException("bodyText must be 1 to 64 KiB of plain text.");
        }

        return body;
    }

    public static string NormalizeAttachments(
        IEnumerable<EmailDraftAttachment>? attachments,
        string projectId)
    {
        var list = attachments?.ToList() ?? [];
        if (list.Count > EmailWorkflowLimits.MaxAttachments)
        {
            throw new EmailValidationException("A draft may reference at most 5 attachments.");
        }

        long total = 0;
        var normalized = new List<EmailDraftAttachment>();
        foreach (var attachment in list)
        {
            if (attachment is null
                || !string.Equals(attachment.ProjectId, projectId, StringComparison.Ordinal)
                || string.IsNullOrWhiteSpace(attachment.ArtifactId)
                || attachment.Version < 1
                || attachment.ByteLength < 0
                || !IsSafeOptionalId(attachment.MediaType)
                || !AllowedAttachmentMediaTypes.Contains(attachment.MediaType))
            {
                throw new EmailValidationException(
                    "attachments must reference project artifacts with an allowed media type.");
            }

            _ = RequireSafeId(attachment.ArtifactId, "attachment.artifactId");
            var fileName = ValidateFileName(attachment.FileName);
            var sha = attachment.Sha256;
            if (!string.IsNullOrWhiteSpace(sha))
            {
                sha = sha.Trim().ToLowerInvariant();
                if (sha.Length != 64 || sha.Any(character => !char.IsAsciiHexDigit(character)))
                {
                    throw new EmailValidationException("attachment sha256 must be 64 hex characters.");
                }
            }

            total += attachment.ByteLength;
            normalized.Add(new EmailDraftAttachment(
                projectId,
                attachment.ArtifactId,
                attachment.Version,
                fileName,
                attachment.MediaType.Trim().ToLowerInvariant(),
                attachment.ByteLength,
                string.IsNullOrWhiteSpace(sha) ? null : sha));
        }

        if (total > EmailWorkflowLimits.MaxAttachmentBytes)
        {
            throw new EmailValidationException("Attachment bytes exceed the 15 MiB limit.");
        }

        return JsonSerializer.Serialize(normalized, CanonicalJsonOptions);
    }

    public static IReadOnlyList<EmailDraftAttachment> ReadAttachments(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<EmailDraftAttachment>>(json) ?? [];
        }
        catch (JsonException)
        {
            throw new EmailValidationException("attachments are not valid.");
        }
    }

    public static string ValidateFileName(string? value)
    {
        var name = (value ?? string.Empty).Trim();
        if (name.Length is < 1 or > 255
            || name is "." or ".."
            || name.Any(character => char.IsControl(character)
                || character is '/' or '\\' or ':' or '"' or '<' or '>' or '|'
                || character == '\0')
            || name.StartsWith('.') || name.EndsWith('.'))
        {
            throw new EmailValidationException("attachment filename must be bounded printable text.");
        }

        return name;
    }

    public static string? ValidateOptionalContextId(string? value, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return RequireSafeId(value.Trim(), field);
    }

    public static string ComputeDraftContentHash(
        string connectionId,
        string senderIdentity,
        string toJson,
        string ccJson,
        string bccJson,
        string subject,
        string bodyText,
        string attachmentsJson,
        string? runId,
        string? stepId,
        string? operationId,
        string? workItemId)
    {
        var attachments = ReadAttachments(attachmentsJson);
        var payload = new
        {
            connectionId,
            senderIdentity,
            to = ReadAddressList(toJson, "to"),
            cc = ReadAddressList(ccJson, "cc"),
            bcc = ReadAddressList(bccJson, "bcc"),
            subject,
            bodyText,
            attachments,
            runId,
            stepId,
            operationId,
            workItemId,
        };
        var canonical = JsonSerializer.Serialize(payload, CanonicalJsonOptions);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))
            .ToLowerInvariant();
    }

    public static bool IsSafeOptionalId(string? value) =>
        !string.IsNullOrWhiteSpace(value)
        && value.Length <= 128
        && value.All(character => char.IsAsciiLetterOrDigit(character)
            || character is '_' or '-' or '.' or ':');
}
