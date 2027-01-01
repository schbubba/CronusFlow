using Microsoft.AspNetCore.Http;
using CronusFlow.App.Audit;
using CronusFlow.Email;

namespace CronusFlow.App.Web.Email;

internal static class EmailAuditEvents
{
    public const string EmailCategory = "email";
    public const string CredentialsCategory = "credentials";

    public const string ConnectionCreated = "email.connection.created";
    public const string ConnectionChanged = "email.connection.changed";
    public const string ConnectionVerified = "email.connection.verified";
    public const string ConnectionConnected = "email.connection.connected";
    public const string ConnectionDisconnected = "email.connection.disconnected";
    public const string ConnectionDisabled = "email.connection.disabled";
    public const string SecretUpdated = "email.secret.updated";
    public const string GrantChanged = "email.connection.grant.changed";
    public const string GrantRevoked = "email.connection.grant.revoked";
    public const string DraftCreated = "email.draft.created";
    public const string DraftChanged = "email.draft.changed";
    public const string DraftSubmitted = "email.draft.submitted";
    public const string DraftApproved = "email.draft.approved";
    public const string DraftRejected = "email.draft.rejected";
    public const string DraftCancelled = "email.draft.cancelled";
    public const string SendQueued = "email.send.queued";
    public const string SendSucceeded = "email.send.succeeded";
    public const string SendFailed = "email.send.failed";
    public const string SendUnknown = "email.send.unknown";
    public const string SendRetried = "email.send.retried";
    public const string SendAuditGap = "email.send.audit_gap";
    public const string SendExceptionResolved = "email.send_exception.resolved";
    public const string CleanupCompleted = "email.cleanup.completed";
    public const string InboundBindingChanged = "email.inbound_binding.changed";
    public const string InboundReceiptAccepted = "email.inbound.receipt.accepted";
    public const string InboundReceiptDuplicate = "email.inbound.receipt.duplicate";
    public const string InboundReceiptRejected = "email.inbound.receipt.rejected";
    public const string InboundReceiptQuarantined = "email.inbound.receipt.quarantined";
    public const string InboundReceiptReleased = "email.inbound.receipt.released";
    public const string InboundReceiptReleaseRejected = "email.inbound.receipt.release_rejected";
    public const string TriggerStarted = "email.trigger.started";
    public const string TriggerFailed = "email.trigger.failed";
    public const string TriggerRetried = "email.trigger.retried";
}

/// <summary>
/// Mandatory audit writer for email management. Metadata is limited to a
/// closed allowlist of ids, statuses, versions, counts and booleans; addresses,
/// subjects, message content, tokens and secret values are never accepted.
/// </summary>
internal sealed class EmailAuditRecorder
{
    private static readonly HashSet<string> AllowedMetadataKeys = new(StringComparer.Ordinal)
    {
        "connectionId",
        "grantId",
        "projectId",
        "providerKind",
        "status",
        "version",
        "operations",
        "secretSet",
        "removed",
        "restartRequired",
        "credentialAction",
        "reasonCode",
        "connectionCount",
        "draftId",
        "sendId",
        "exceptionId",
        "approvalId",
        "draftVersion",
        "handoffPhase",
        "decision",
        "attemptCount",
        "recipientCount",
        "attachmentCount",
        "byteSize",
        "errorCode",
        "errorFamily",
        "expiredApprovals",
        "expiredDrafts",
        "purgedDraftBodies",
        "deletedSends",
        "deletedExceptions",
        "retryCount",
        "contentHashPrefix",
    };

    private readonly AuditTrail? _audit;

    public EmailAuditRecorder(AuditTrail? audit) => _audit = audit;

    public IResult? Preflight() => AuditEndpointSupport.EnsureAvailable(_audit);

    public void RecordMandatory(
        HttpContext context,
        string eventType,
        string category,
        string action,
        string targetType,
        string targetId,
        IReadOnlyDictionary<string, object?> metadata,
        Action? rollback = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(metadata);
        foreach (var key in metadata.Keys)
        {
            if (!AllowedMetadataKeys.Contains(key))
            {
                rollback?.Invoke();
                throw new EmailValidationException("Audit metadata contains an unapproved field.");
            }
        }

        if (_audit is null)
        {
            rollback?.Invoke();
            throw new AuditUnavailableException("Audit is not configured.");
        }

        AuditEndpointSupport.Record(
            context,
            _audit,
            eventType,
            category,
            action,
            "success",
            "info",
            targetType,
            targetId,
            metadata,
            rollback: rollback,
            actorType: "human");
    }
}
