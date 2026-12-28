namespace StoryForge.Email;

public static class EmailProviderKinds
{
    public const string LocalSmtpImap = "local_smtp_imap";
    public const string Gmail = "gmail";
    public const string MicrosoftGraph = "microsoft_graph";

    public static readonly IReadOnlyList<string> All =
        [LocalSmtpImap, Gmail, MicrosoftGraph];

    public static bool IsValid(string? value) => value is LocalSmtpImap or Gmail or MicrosoftGraph;
}

public static class EmailConnectionStatuses
{
    public const string Pending = "pending";
    public const string Active = "active";
    public const string NeedsReauth = "needs_reauth";
    public const string Disabled = "disabled";
    public const string Revoked = "revoked";

    public static bool IsValid(string? value) =>
        value is Pending or Active or NeedsReauth or Disabled or Revoked;

    public static bool IsManageable(string? value) => value is Pending or Disabled;
}

public static class EmailGrantStatuses
{
    public const string Active = "active";
    public const string Revoked = "revoked";

    public static bool IsValid(string? value) => value is Active or Revoked;
}

public static class EmailGrantOperations
{
    public const string Draft = "draft";
    public const string Send = "send";
    public const string Inbound = "inbound";

    public static readonly IReadOnlyList<string> All = [Draft, Send, Inbound];

    public static bool IsValid(string? value) => value is Draft or Send or Inbound;
}

public static class EmailLimits
{
    public const int SchemaVersion = 3;
    public const int MaxIdLength = 128;
    public const int MaxNameLength = 120;
    public const int MaxIdempotencyKeyLength = 128;
    public const int MaxConnectionsPerOrganization = 20;
    public const int MaxConfigBytes = 8192;
    public const int MaxSecretLength = 32768;
    public const int IdempotencyRetentionHours = 24;
    public const int OAuthStateLifetimeMinutes = 10;
    public const int MinGrantOperations = 1;
    public const int MaxGrantOperations = 3;
}

public static class EmailIds
{
    public static string NewConnectionId() => $"emc_{Guid.NewGuid():N}";
    public static string NewGrantId() => $"emg_{Guid.NewGuid():N}";
    public static string NewDraftId() => $"emd_{Guid.NewGuid():N}";
    public static string NewApprovalId() => $"ema_{Guid.NewGuid():N}";
    public static string NewSendId() => $"ems_{Guid.NewGuid():N}";
    public static string NewExceptionId() => $"eme_{Guid.NewGuid():N}";
    public static string NewSentMarker() => $"sf-{Guid.NewGuid():N}";
    public static string NewBindingId() => $"emb_{Guid.NewGuid():N}";
    public static string NewReceiptId() => $"emr_{Guid.NewGuid():N}";
    public static string NewTriggerId() => $"emt_{Guid.NewGuid():N}";
}

public sealed record EmailConnectionRecord(
    string OrganizationId,
    string ConnectionId,
    string Name,
    string ProviderKind,
    string Status,
    string ConfigJson,
    string SecretReference,
    string GrantedScopesJson,
    string CapabilitiesJson,
    string? AccountLabel,
    int Version,
    DateTimeOffset? VerifiedAt,
    DateTimeOffset? LastVerifiedAt,
    string? LastErrorCode,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? RevokedAt);

public sealed record EmailConnectionUpdate(
    string? Name,
    string? Status,
    string? ConfigJson,
    string? LastErrorCode = null,
    string? AccountLabel = null,
    string? GrantedScopesJson = null,
    string? CapabilitiesJson = null,
    bool ClearVerification = false);

public sealed record EmailConnectionGrantRecord(
    string OrganizationId,
    string GrantId,
    string ConnectionId,
    string ProjectId,
    IReadOnlyList<string> Operations,
    string Status,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? RevokedAt);

public sealed record EmailIdempotencyRecord(
    string OrganizationId,
    string Route,
    string IdempotencyKey,
    string RequestFingerprint,
    int ResponseStatus,
    string ResponseContentType,
    string? ResponseLocation,
    string? ResponseBody,
    string? ResourceId,
    DateTimeOffset CreatedAt);

public sealed record EmailMigrationRecord(int Version, string Name, DateTimeOffset AppliedAt);

public class EmailValidationException(string message) : Exception(message);

public class EmailConflictException(string message) : Exception(message);

public class EmailVersionConflictException() : Exception("The email resource version is stale.");

public class EmailNotFoundException(string message) : Exception(message);

public sealed class EmailSchemaVersionException(string message) : Exception(message);
