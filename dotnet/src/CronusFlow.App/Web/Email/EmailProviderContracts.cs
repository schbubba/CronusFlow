using System.Text.Json;
using CronusFlow.Email;

namespace CronusFlow.App.Web.Email;

internal sealed record EmailProviderCapabilities(
    bool Verify,
    bool Send,
    bool Fetch,
    bool ReturnsProviderMessageId);

internal enum EmailProviderSendOutcome
{
    Accepted,
    PreHandoffRetryable,
    PreHandoffFailed,
    PostHandoffRejected,
    Unknown,
}

internal sealed record EmailProviderSendResult(
    EmailProviderSendOutcome Outcome,
    string? ErrorCode,
    string? SafeError,
    string? ProviderMessageId,
    string? ProviderThreadId,
    string? RfcMessageId,
    TimeSpan? RetryAfter)
{
    public static EmailProviderSendResult Accepted(
        string? providerMessageId,
        string? providerThreadId,
        string? rfcMessageId) =>
        new(EmailProviderSendOutcome.Accepted, null, null,
            providerMessageId, providerThreadId, rfcMessageId, null);

    public static EmailProviderSendResult PreHandoffRetryable(
        string code,
        string safeError,
        TimeSpan? retryAfter = null) =>
        new(EmailProviderSendOutcome.PreHandoffRetryable, code, safeError,
            null, null, null, retryAfter);

    public static EmailProviderSendResult PreHandoffFailed(string code, string safeError) =>
        new(EmailProviderSendOutcome.PreHandoffFailed, code, safeError, null, null, null, null);

    public static EmailProviderSendResult PostHandoffRejected(string code, string safeError) =>
        new(EmailProviderSendOutcome.PostHandoffRejected, code, safeError, null, null, null, null);

    public static EmailProviderSendResult UnknownResult(string code, string safeError) =>
        new(EmailProviderSendOutcome.Unknown, code, safeError, null, null, null, null);
}

internal sealed record EmailProviderVerifyResult(
    bool Success,
    string? ErrorCode,
    string? SafeError,
    string? AccountLabel,
    IReadOnlyList<string> Capabilities,
    string? AuthEvidence = null,
    string? UpdatedSecretJson = null);

internal sealed record EmailProviderAttachment(
    string FileName,
    string MediaType,
    byte[] Content);

internal sealed record EmailProviderSendRequest(
    EmailConnectionRecord Connection,
    string SecretJson,
    EmailDraftVersionRecord Version,
    IReadOnlyList<EmailDraftAttachment> Attachments,
    IReadOnlyList<EmailProviderAttachment> AttachmentContents,
    string SentMarker,
    TimeSpan Timeout,
    Func<CancellationToken, Task> BeforeHandoff,
    string? LeaseOwner = null,
    Func<string, Task>? PersistSecretAsync = null);

internal sealed record EmailProviderFetchRequest(
    EmailConnectionRecord Connection,
    string SecretJson,
    string Folder,
    int UidValidity,
    int LastUid,
    int MaxMessageBytes,
    int MaxMessages,
    TimeSpan Timeout,
    IReadOnlyCollection<string> SuppressedSentMarkers,
    IReadOnlyCollection<string> SuppressedRfcMessageIds,
    string? CursorJson = null,
    string? CanonicalId = null,
    Func<string, Task>? PersistSecretAsync = null);

internal sealed record EmailFetchedMessage(
    string CanonicalId,
    string Folder,
    int UidValidity,
    int Uid,
    string? RfcMessageId,
    bool HasCronusFlowSentMarker,
    string Subject,
    string TextBody,
    string SenderAddress,
    string SenderAuthResult,
    string SenderAuthEvidence,
    int RawSize,
    string? ProviderMessageId = null,
    string? ProviderThreadId = null);

internal sealed record EmailRejectedFetch(
    string CanonicalId,
    int Uid,
    string ReasonCode,
    int Size);

internal sealed record EmailProviderFetchResult(
    bool Success,
    string? ErrorCode,
    string? SafeError,
    int UidValidity,
    IReadOnlyList<EmailFetchedMessage> Messages,
    IReadOnlyList<EmailRejectedFetch> Rejected,
    string? NextCursorJson = null);

internal interface IEmailProvider
{
    string ProviderKind { get; }

    EmailProviderCapabilities Capabilities { get; }

    Task<EmailProviderVerifyResult> VerifyAsync(
        EmailConnectionRecord connection,
        string secretJson,
        TimeSpan timeout,
        LocalEmailHostAllowlist allowlist,
        CancellationToken cancellationToken);

    Task<EmailProviderSendResult> SendAsync(
        EmailProviderSendRequest request,
        LocalEmailHostAllowlist allowlist,
        CancellationToken cancellationToken);

    Task<EmailProviderFetchResult> FetchAsync(
        EmailProviderFetchRequest request,
        LocalEmailHostAllowlist allowlist,
        CancellationToken cancellationToken);
}

/// <summary>Optional OAuth provider operations used by the host consent routes.</summary>
internal interface IEmailOAuthProvider : IEmailProvider
{
    IReadOnlyList<string> ApprovedScopes { get; }

    Task<EmailOAuthSecret> ExchangeAuthorizationCodeAsync(
        string code,
        string codeVerifier,
        string redirectUri,
        CancellationToken cancellationToken);

    Task<bool> RevokeAsync(
        EmailConnectionRecord connection,
        string secretJson,
        CancellationToken cancellationToken);
}

internal sealed class EmailOAuthException(string code, string safeMessage) : Exception(safeMessage)
{
    public string Code { get; } = code;

    public string SafeMessage { get; } = safeMessage;
}

internal static class LocalEmailConfigParser
{
    public static LocalEmailConfig Parse(EmailConnectionRecord connection)
    {
        try
        {
            using var document = JsonDocument.Parse(connection.ConfigJson);
            var root = document.RootElement;
            return new LocalEmailConfig(
                root.GetProperty("smtpHost").GetString()!,
                root.GetProperty("smtpPort").GetInt32(),
                root.GetProperty("imapHost").GetString()!,
                root.GetProperty("imapPort").GetInt32(),
                root.GetProperty("tlsMode").GetString()!,
                root.GetProperty("fromAddress").GetString()!,
                root.TryGetProperty("fromName", out var name) ? name.GetString() : null,
                root.TryGetProperty("folder", out var folder) ? folder.GetString() : null);
        }
        catch (Exception exception) when (exception is JsonException or KeyNotFoundException)
        {
            throw new EmailValidationException("The local email connection configuration is invalid.");
        }
    }

    public static LocalEmailSecret ParseSecret(string secretJson)
    {
        try
        {
            using var document = JsonDocument.Parse(secretJson);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new EmailValidationException("The email credential bundle must be a JSON object.");
            }

            var username = root.TryGetProperty("username", out var user)
                ? user.GetString()
                : null;
            var password = root.TryGetProperty("password", out var shared)
                ? shared.GetString()
                : null;
            var smtpPassword = root.TryGetProperty("smtpPassword", out var smtp)
                ? smtp.GetString()
                : password;
            var imapPassword = root.TryGetProperty("imapPassword", out var imap)
                ? imap.GetString()
                : password;
            if (string.IsNullOrWhiteSpace(username)
                || username.Length > 320
                || username.Any(char.IsControl)
                || string.IsNullOrWhiteSpace(smtpPassword)
                || smtpPassword.Length > EmailLimits.MaxSecretLength
                || smtpPassword.Any(char.IsControl)
                || string.IsNullOrWhiteSpace(imapPassword)
                || imapPassword.Length > EmailLimits.MaxSecretLength
                || imapPassword.Any(char.IsControl))
            {
                throw new EmailValidationException("The local email credential bundle is incomplete.");
            }

            return new LocalEmailSecret(username, smtpPassword, imapPassword);
        }
        catch (JsonException)
        {
            throw new EmailValidationException("The email credential bundle is not valid JSON.");
        }
    }
}

internal sealed record LocalEmailConfig(
    string SmtpHost,
    int SmtpPort,
    string ImapHost,
    int ImapPort,
    string TlsMode,
    string FromAddress,
    string? FromName,
    string? Folder);

internal sealed record LocalEmailSecret(
    string Username,
    string SmtpPassword,
    string ImapPassword)
{
    public override string ToString() => "LocalEmailSecret(redacted)";
}

internal sealed class LocalEmailHostAllowlist
{
    private readonly HashSet<string> _entries;

    public LocalEmailHostAllowlist(IReadOnlyList<string> entries)
    {
        _entries = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in entries)
        {
            var trimmed = entry.Trim().ToLowerInvariant();
            if (trimmed.Contains('*') || trimmed.Contains('/') || trimmed.Contains('@')
                || trimmed.Contains("://"))
            {
                throw new ArgumentException("Email LocalHosts entries must be exact host:port values.");
            }

            _entries.Add(trimmed);
        }
    }

    public LocalEmailHostAllowlist(EmailOptions options)
        : this(options.LocalHosts)
    {
    }

    public bool IsAllowed(string host, int port) =>
        _entries.Contains($"{host.Trim().ToLowerInvariant()}:{port}");

    public void Validate(LocalEmailConfig config)
    {
        if (!IsAllowed(config.SmtpHost, config.SmtpPort)
            || !IsAllowed(config.ImapHost, config.ImapPort))
        {
            throw new EmailValidationException(
                "The SMTP or IMAP host:port is not in the operator allowlist.");
        }

        if (config.SmtpPort is not (465 or 587)
            || config.ImapPort is not (993 or 143))
        {
            throw new EmailValidationException(
                "Local SMTP/IMAP requires TLS ports 465/993 or STARTTLS ports 587/143.");
        }

        if ((config.SmtpPort == 465 && config.TlsMode != "implicit")
            || (config.SmtpPort == 587 && config.TlsMode != "starttls")
            || (config.ImapPort == 993 && config.TlsMode != "implicit")
            || (config.ImapPort == 143 && config.TlsMode != "starttls"))
        {
            throw new EmailValidationException(
                "The configured TLS mode does not match the SMTP/IMAP ports.");
        }
    }
}
