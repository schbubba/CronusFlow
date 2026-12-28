using System.Text.Json;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Webhooks;

namespace StoryForge.App.Web.Webhooks;

/// <summary>
/// Host run lifecycle observer for platform webhook events. It captures the
/// approved run transitions with a safe envelope and idempotent key. If
/// webhooks.db is unavailable, the safe transition is spooled and replayed on
/// host start, like the Operations run observer.
/// </summary>
internal sealed class WebhooksRunObserver : IWorkflowRunLifecycleObserver
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    private readonly IWebhooksStore _store;
    private readonly WebhooksAuditRecorder _audit;
    private readonly int _retentionDays;
    private readonly string _spoolPath;
    private readonly object _spoolGate = new();

    public WebhooksRunObserver(
        IWebhooksStore store,
        AuditTrail? audit,
        string dataDirectory,
        int retentionDays = WebhookRetention.DefaultDays)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        _store = store;
        _audit = new WebhooksAuditRecorder(audit);
        _retentionDays = WebhookRetention.ValidateDays(retentionDays);
        Directory.CreateDirectory(dataDirectory);
        _spoolPath = Path.Combine(dataDirectory, "webhooks-run-events.ndjson");
    }

    public string SpoolPath => _spoolPath;

    public void RunTransitionCommitted(WorkflowRunLifecycleNotification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);
        if (string.IsNullOrWhiteSpace(notification.OrganizationId)
            || WebhookEventCatalogue.Find(notification.EventType)?.Source
                != WebhookEventCatalogue.SourceRun)
        {
            return;
        }

        var item = ToSafeTransition(notification);
        try
        {
            Handle(item);
        }
        catch (Exception)
        {
            AppendSpool(item);
        }
    }

    /// <summary>Replays spooled run transitions into webhooks.db on host start.</summary>
    public int ReplaySpool()
    {
        lock (_spoolGate)
        {
            if (!File.Exists(_spoolPath))
            {
                return 0;
            }

            var replayed = 0;
            var remaining = new List<string>();
            foreach (var line in File.ReadAllLines(_spoolPath))
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                SafeTransition? item;
                try
                {
                    item = JsonSerializer.Deserialize<SafeTransition>(line, Json);
                }
                catch (JsonException)
                {
                    AppendInvalid(line);
                    continue;
                }

                if (item is null
                    || string.IsNullOrWhiteSpace(item.OrganizationId)
                    || WebhookEventCatalogue.Find(item.EventType)?.Source
                        != WebhookEventCatalogue.SourceRun)
                {
                    AppendInvalid(line);
                    continue;
                }

                try
                {
                    Handle(item);
                    replayed++;
                }
                catch (Exception)
                {
                    remaining.Add(line);
                }
            }

            if (remaining.Count == 0)
            {
                File.Delete(_spoolPath);
            }
            else
            {
                File.WriteAllLines(_spoolPath, remaining);
                HostPermissions.RestrictFile(_spoolPath);
            }

            return replayed;
        }
    }

    private void Handle(SafeTransition item)
    {
        var now = DateTimeOffset.UtcNow;
        var organizationId = WebhookValidation.RequireSafeId(
            item.OrganizationId, "organizationId");
        var projectId = string.IsNullOrWhiteSpace(item.ProjectId)
            ? null
            : WebhookValidation.RequireSafeId(item.ProjectId, "projectId");
        var runId = WebhookValidation.RequireSafeId(item.RunId, "runId");
        if (item.Invalid)
        {
            AuditDropped(item, runId, WebhookEnvelope.DropPayloadInvalid);
            return;
        }

        var data = new Dictionary<string, object?>
        {
            ["runSequence"] = item.Sequence,
        };
        if (!string.IsNullOrWhiteSpace(item.Status))
        {
            data["status"] = item.Status;
        }

        if (!string.IsNullOrWhiteSpace(item.WaitingStepId))
        {
            data["waitingStepId"] = item.WaitingStepId;
        }

        using var dataDocument = JsonDocument.Parse(JsonSerializer.Serialize(data, Json));
        var eventId = WebhookIds.NewEventId();
        var built = WebhookEnvelope.Build(
            eventId,
            item.EventType,
            item.OccurredAt,
            organizationId,
            projectId,
            "run",
            runId,
            correlationId: null,
            dataDocument.RootElement.Clone());
        if (!built.Success)
        {
            AuditDropped(
                item,
                runId,
                built.DropReason ?? WebhookEnvelope.DropPayloadInvalid);
            return;
        }

        _store.CaptureEvent(
            new WebhookEventRecord(
                eventId,
                organizationId,
                projectId,
                item.EventType,
                WebhookLimits.SchemaVersion,
                $"run:{runId}:{item.Sequence}",
                "run",
                runId,
                built.PayloadJson!,
                item.OccurredAt,
                now,
                WebhookRetention.ExpiryFrom(now, _retentionDays)),
            now,
            _retentionDays);
    }

    private static SafeTransition ToSafeTransition(WorkflowRunLifecycleNotification notification)
    {
        using var payload = ParsePayload(notification.PayloadJson);
        var status = SafeStatus(notification.Status, notification.EventType);
        string? waitingStepId = null;
        var invalid = false;
        if (notification.EventType == "run.waiting_for_approval"
            && payload is not null
            && payload.RootElement.ValueKind == JsonValueKind.Object
            && payload.RootElement.TryGetProperty("stepId", out var stepElement)
            && stepElement.ValueKind != JsonValueKind.Null)
        {
            waitingStepId = ReadSafe(payload, "stepId");
            invalid = waitingStepId is null;
        }

        return new SafeTransition(
            notification.OrganizationId!,
            string.IsNullOrWhiteSpace(notification.ProjectId)
                || !WebhookSecretReferences.IsSafeId(notification.ProjectId)
                    ? null
                    : notification.ProjectId,
            notification.RunId,
            notification.Sequence,
            notification.EventType,
            status,
            waitingStepId,
            notification.OccurredAt,
            invalid);
    }

    private void AuditDropped(
        SafeTransition item,
        string runId,
        string reasonCode)
    {
        try
        {
            _audit.RecordDroppedBackground(
                WebhooksAuditEvents.EventDropped,
                WebhooksAuditEvents.WebhooksCategory,
                "drop",
                "webhook_event",
                runId,
                new Dictionary<string, object?>
                {
                    ["eventType"] = item.EventType,
                    ["subjectType"] = "run",
                    ["subjectId"] = runId,
                    ["source"] = WebhookEventCatalogue.SourceRun,
                    ["reasonCode"] = reasonCode,
                    ["sequence"] = item.Sequence,
                },
                requestId: runId);
        }
        catch (AuditUnavailableException)
        {
            // Do not stall run delivery or spool replay when audit and its
            // outbox are both unavailable; the invalid payload is still dropped.
        }
    }

    private static JsonDocument? ParsePayload(string? payloadJson)
    {
        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            return null;
        }

        try
        {
            return JsonDocument.Parse(payloadJson);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string? ReadSafe(JsonDocument? payload, string name)
    {
        if (payload is null
            || payload.RootElement.ValueKind != JsonValueKind.Object
            || !payload.RootElement.TryGetProperty(name, out var value)
            || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var text = value.GetString()?.Trim();
        if (string.IsNullOrWhiteSpace(text))
        {
            return null;
        }

        return WebhookSecretReferences.IsSafeId(text) ? text : null;
    }

    private static string? SafeStatus(string? status, string eventType)
    {
        var candidate = string.IsNullOrWhiteSpace(status)
            ? eventType switch
            {
                "run.queued" => "queued",
                "run.started" => "running",
                "run.waiting_for_approval" => "waiting_for_approval",
                "run.resumed" => "running",
                "run.changes_requested" => "running",
                "run.succeeded" => "succeeded",
                "run.failed" => "failed",
                "run.cancelled" => "cancelled",
                _ => null,
            }
            : status.Trim();
        return candidate is not null
            && candidate.Length <= 64
            && candidate.All(character =>
                char.IsAsciiLetterOrDigit(character) || character is '_' or '-' or '.')
                ? candidate
                : null;
    }

    private void AppendSpool(SafeTransition item)
    {
        var line = JsonSerializer.Serialize(item, Json);
        lock (_spoolGate)
        {
            try
            {
                File.AppendAllText(_spoolPath, line + Environment.NewLine);
                HostPermissions.RestrictFile(_spoolPath);
            }
            catch (Exception)
            {
                // The run transition stays committed even when the spool fails.
            }
        }
    }

    private void AppendInvalid(string line)
    {
        try
        {
            var invalidPath = _spoolPath + ".invalid";
            File.AppendAllText(invalidPath, line + Environment.NewLine);
            HostPermissions.RestrictFile(invalidPath);
        }
        catch (Exception)
        {
        }
    }

    private sealed record SafeTransition(
        string OrganizationId,
        string? ProjectId,
        string RunId,
        long Sequence,
        string EventType,
        string? Status,
        string? WaitingStepId,
        DateTimeOffset OccurredAt,
        bool Invalid = false);
}
