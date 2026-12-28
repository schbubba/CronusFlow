using System.Text.Json;
using StoryForge.App.Audit;
using StoryForge.Email;

namespace StoryForge.App.Web.Email;

internal class EmailWorkflowAudit
{
    private static readonly HashSet<string> AllowedKeys = new(StringComparer.Ordinal)
    {
        "draftId", "sendId", "exceptionId", "connectionId", "approvalId", "grantId",
        "projectId", "providerKind", "status", "version", "draftVersion", "operations",
        "secretSet", "removed", "restartRequired", "credentialAction", "reasonCode",
        "connectionCount", "attemptCount", "recipientCount", "attachmentCount",
        "byteSize", "handoffPhase", "decision", "expiredApprovals", "expiredDrafts",
        "purgedDraftBodies", "deletedSends", "deletedExceptions", "retryCount",
        "contentHashPrefix", "errorCode", "errorFamily", "bindingId", "receiptId",
        "triggerId", "runId", "senderAuthResult", "acceptedCount", "duplicateCount",
        "quarantinedCount", "rejectedCount", "deletedReceipts", "deletedTriggers",
        "reviewedByUserId", "overrideApplied", "inboundStatus",
    };

    private readonly AuditTrail? _audit;

    public EmailWorkflowAudit(AuditTrail? audit) => _audit = audit;

    public bool Enabled => _audit is { Enabled: true };

    public virtual void RequireAvailable()
    {
        if (_audit is null || !_audit.Enabled)
        {
            throw new AuditUnavailableException("Audit is not configured.");
        }

        _audit.RequireAvailable();
    }

    public virtual void Record(
        string eventType,
        string action,
        string targetType,
        string targetId,
        IReadOnlyDictionary<string, object?> metadata,
        string? actorUserId = null,
        string actorType = "human",
        bool bestEffort = false,
        string outcome = "success",
        string severity = "info")
    {
        foreach (var key in metadata.Keys)
        {
            if (!AllowedKeys.Contains(key))
            {
                throw new EmailValidationException("Audit metadata contains an unapproved field.");
            }
        }

        if (_audit is null || !_audit.Enabled)
        {
            if (bestEffort)
            {
                return;
            }

            throw new AuditUnavailableException("Audit is not configured.");
        }

        var actor = string.Equals(actorType, "human", StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(actorUserId)
                ? new AuditActorRef("human", actorUserId, actorUserId)
                : new AuditActorRef(actorType, actorUserId, "StoryForge host");
        var submission = new AuditEventSubmission(
            AuditContract.SchemaVersion,
            null,
            eventType,
            EmailAuditEvents.EmailCategory,
            DateTimeOffset.UtcNow,
            outcome,
            severity,
            actor,
            null,
            new AuditTargetRef(targetType, targetId),
            action,
            null,
            JsonSerializer.SerializeToElement(metadata, AuditContract.Json),
            new AuditSourceRef(AuditService.HostProducer));
        if (bestEffort)
        {
            _audit.RecordBestEffort(submission);
            return;
        }

        _audit.Record(submission);
    }
}
