namespace StoryForge.Email;

public static class EmailInboundBindingStatuses
{
    public const string Active = "active";
    public const string Disabled = "disabled";

    public static bool IsValid(string? value) => value is Active or Disabled;
}

public static class EmailInboundReceiptStatuses
{
    public const string Accepted = "accepted";
    public const string Duplicate = "duplicate";
    public const string Rejected = "rejected";
    public const string Quarantined = "quarantined";

    public static bool IsValid(string? value) =>
        value is Accepted or Duplicate or Rejected or Quarantined;
}

public static class EmailInboundSenderAuthResults
{
    public const string Pass = "pass";
    public const string Fail = "fail";
    public const string Unavailable = "unavailable";

    public static bool IsValid(string? value) =>
        value is Pass or Fail or Unavailable;
}

public static class EmailInboundReasons
{
    public const string SenderNotAllowed = "sender.not_allowed";
    public const string SenderAuthFailed = "sender.auth_failed";
    public const string SenderAuthUnavailable = "sender.auth_unavailable";
    public const string LoopSelfSent = "loop.self_sent";
    public const string EventConflict = "event.conflict";
    public const string MappingFailed = "mapping.failed";
    public const string InputInvalid = "input.invalid";
    public const string AuthOverrideApplied = "auth.override_applied";
    public const string HumanRejected = "human.rejected";
    public const string TriggerUnavailable = "trigger.unavailable";
    public const string ConnectionDisabled = "connection.disabled";
    public const string EndpointDisabled = "endpoint.disabled";
}

public static class EmailTriggerStatuses
{
    public const string Pending = "pending";
    public const string Dispatching = "dispatching";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";

    public static bool IsValid(string? value) =>
        value is Pending or Dispatching or Succeeded or Failed;
}

public static class EmailInboundLimits
{
    public const int MinMessageBytes = 256 * 1024;
    public const int MaxMessageBytes = 1024 * 1024;
    public const int DefaultMessageBytes = 256 * 1024;
    public const int MaxMessagesPerPoll = 50;
    public const int MinPollIntervalSeconds = 60;
    public const int MaxPollIntervalSeconds = 3600;
    public const int DefaultPollIntervalSeconds = 300;
    public const int MaxAllowlistEntries = 50;
    public const int MaxMappingBytes = 16384;
    public const int MaxTriggerAttempts = 5;
    public const int TriggerLeaseSeconds = 120;
    public const int TriggerTimeoutSeconds = 30;
    public const int MaxTriggersPerMinute = 60;
    public const int ReceiptRetentionDays = 30;
}

public sealed record EmailInboundBindingRecord(
    string OrganizationId,
    string BindingId,
    string ConnectionId,
    string Name,
    string ProjectId,
    string WorkflowId,
    string WorkflowVersion,
    string ServiceIdentityId,
    string MappingJson,
    string SenderAllowlistJson,
    string SenderAuthPolicy,
    int MaxMessageBytes,
    int MaxMessagesPerPoll,
    int ProcessingIntervalSeconds,
    string Status,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record EmailInboundCursorRecord(
    string OrganizationId,
    string BindingId,
    string ConnectionId,
    string MailboxKey,
    string ProviderCursorJson,
    int UidValidity,
    int LastUid,
    DateTimeOffset? LastPollAt,
    DateTimeOffset? LastSuccessAt,
    string? LastErrorCode,
    int Version,
    DateTimeOffset UpdatedAt);

public sealed record EmailInboundReceiptRecord(
    string OrganizationId,
    string ReceiptId,
    string ConnectionId,
    string BindingId,
    string MailboxKey,
    string ProviderMessageId,
    string? RfcMessageId,
    string PayloadHash,
    string SenderAuthResult,
    string SenderAuthEvidence,
    string Status,
    string? ReasonCode,
    string? TriggerId,
    string? ReviewNote,
    string? ReviewedByUserId,
    DateTimeOffset? ReviewedAt,
    DateTimeOffset ReceivedAt,
    DateTimeOffset ExpiresAt);

public sealed record EmailTriggerJobRecord(
    string OrganizationId,
    string TriggerId,
    string ReceiptId,
    string BindingId,
    string ProjectId,
    string WorkflowId,
    string WorkflowVersion,
    string ServiceIdentityId,
    string RequestKey,
    string MappedInputsJson,
    string Status,
    int Attempts,
    int MaxAttempts,
    string? LeaseOwner,
    DateTimeOffset? LeaseExpiresAt,
    DateTimeOffset NextAttemptAt,
    string? RunId,
    string? LastErrorCode,
    string? LastError,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CompletedAt,
    DateTimeOffset ExpiresAt);

public static class EmailInboundIds
{
    public static string RequestKey(string bindingId, string providerMessageId)
    {
        var payload = $"{bindingId}\n{providerMessageId}";
        var hash = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes(payload));
        return $"email-trigger:{Convert.ToHexString(hash).ToLowerInvariant()}";
    }
}
