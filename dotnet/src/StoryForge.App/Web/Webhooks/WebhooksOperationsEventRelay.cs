using System.Text.Json;
using StoryForge.App.Audit;
using StoryForge.Operations;
using StoryForge.Webhooks;

namespace StoryForge.App.Web.Webhooks;

/// <summary>
/// Host relay from the immutable Operations business-event log into platform
/// webhook event capture. It only reads operations.db, publishes the closed
/// catalogue allowlist, and advances one durable cursor per organization after
/// the capture batch commits. Replayed batches are idempotent by ops:{eventId}.
/// </summary>
internal sealed class WebhooksOperationsEventRelay
{
    public const string CursorSource = "operations";
    private const int PageLimit = 200;
    private const int MaxPagesPerOrganization = 10;

    private readonly IOperationsStore _operations;
    private readonly IWebhooksStore _webhooks;
    private readonly WebhooksAuditRecorder _audit;
    private readonly int _retentionDays;
    private readonly Func<DateTimeOffset> _clock;

    public WebhooksOperationsEventRelay(
        IOperationsStore operations,
        IWebhooksStore webhooks,
        AuditTrail? audit,
        int retentionDays = WebhookRetention.DefaultDays,
        Func<DateTimeOffset>? clock = null)
    {
        ArgumentNullException.ThrowIfNull(operations);
        ArgumentNullException.ThrowIfNull(webhooks);
        _operations = operations;
        _webhooks = webhooks;
        _audit = new WebhooksAuditRecorder(audit);
        _retentionDays = WebhookRetention.ValidateDays(retentionDays);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
    }

    public int RelayOnce(CancellationToken cancellationToken = default)
    {
        var processed = 0;
        foreach (var organizationId in _operations.ListBusinessEventOrganizationIds())
        {
            cancellationToken.ThrowIfCancellationRequested();
            var cursor = _webhooks.GetEventCursor(organizationId, CursorSource);
            for (var pageIndex = 0; pageIndex < MaxPagesPerOrganization; pageIndex++)
            {
                var page = _operations.ListBusinessEventsPage(
                    organizationId, afterSequence: cursor, limit: PageLimit);
                if (page.Items.Count == 0)
                {
                    break;
                }

                foreach (var businessEvent in page.Items)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    cursor = Math.Max(cursor, businessEvent.Sequence);
                    var catalogueEntry = WebhookEventCatalogue.Find(businessEvent.EventType);
                    if (catalogueEntry is null
                        || catalogueEntry.Source != WebhookEventCatalogue.SourceOperations)
                    {
                        continue;
                    }

                    var now = _clock();
                    JsonElement data;
                    try
                    {
                        using var document = JsonDocument.Parse(businessEvent.PayloadJson);
                        data = document.RootElement.Clone();
                    }
                    catch (JsonException)
                    {
                        AuditDropped(businessEvent, "payload.invalid");
                        continue;
                    }

                    var correlationId = string.IsNullOrWhiteSpace(businessEvent.CorrelationId)
                        || !WebhookSecretReferences.IsSafeId(businessEvent.CorrelationId)
                            ? null
                            : businessEvent.CorrelationId;
                    var eventId = WebhookIds.NewEventId();
                    var built = WebhookEnvelope.Build(
                        eventId,
                        businessEvent.EventType,
                        businessEvent.OccurredAt,
                        organizationId,
                        projectId: null,
                        businessEvent.SubjectType,
                        businessEvent.SubjectId,
                        correlationId,
                        data);
                    if (!built.Success)
                    {
                        AuditDropped(
                            businessEvent,
                            built.DropReason ?? WebhookEnvelope.DropPayloadInvalid);
                        continue;
                    }

                    _webhooks.CaptureEvent(
                        new WebhookEventRecord(
                            eventId,
                            organizationId,
                            ProjectId: null,
                            businessEvent.EventType,
                            WebhookLimits.SchemaVersion,
                            $"ops:{businessEvent.EventId}",
                            businessEvent.SubjectType,
                            businessEvent.SubjectId,
                            built.PayloadJson!,
                            businessEvent.OccurredAt,
                            now,
                            WebhookRetention.ExpiryFrom(now, _retentionDays)),
                        now,
                        _retentionDays);
                    processed++;
                }

                _webhooks.SaveEventCursor(
                    organizationId, CursorSource, cursor, _clock());
                if (page.Items.Count < PageLimit)
                {
                    break;
                }
            }
        }

        return processed;
    }

    public async Task RunLoopAsync(TimeSpan interval, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                RelayOnce(cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception)
            {
                // A transient storage failure must not stop the host loop;
                // the next tick replays from the last committed cursor.
            }

            try
            {
                await Task.Delay(interval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private void AuditDropped(
        BusinessEventRecord businessEvent,
        string reasonCode)
    {
        try
        {
            _audit.RecordDroppedBackground(
                WebhooksAuditEvents.EventDropped,
                WebhooksAuditEvents.WebhooksCategory,
                "drop",
                "webhook_event",
                businessEvent.EventId,
                new Dictionary<string, object?>
                {
                    ["eventType"] = businessEvent.EventType,
                    ["subjectType"] = businessEvent.SubjectType,
                    ["subjectId"] = businessEvent.SubjectId,
                    ["source"] = WebhookEventCatalogue.SourceOperations,
                    ["reasonCode"] = reasonCode,
                    ["sequence"] = businessEvent.Sequence,
                },
                requestId: businessEvent.EventId);
        }
        catch (AuditUnavailableException)
        {
            // A dropped event has no pending row to keep; do not stall later
            // events when the audit store and its outbox are both unavailable.
        }
    }
}
