using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Webhooks.Data;

internal sealed partial class WebhooksRepository
{
    public async Task<WebhookEventCaptureResult> CaptureEventAsync(
        WebhookEventRecord record,
        DateTimeOffset now,
        int retentionDays,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        var organizationId = WebhookStoreRules.RequireOrganization(record.OrganizationId);
        var projectId = WebhookStoreRules.OptionalProjectId(record.ProjectId);
        var eventId = WebhookValidation.RequireSafeId(record.EventId, "eventId");
        if (!WebhookEventCatalogue.Contains(record.EventType))
        {
            throw new WebhookValidationException(
                $"eventType '{record.EventType}' is not in the approved catalogue.");
        }

        var schemaVersion = WebhookValidation.ValidateSchemaVersion(record.SchemaVersion);
        var eventKey = WebhookStoreRules.RequireEventKey(record.EventKey);
        var subjectType = WebhookValidation.RequireSafeId(record.SubjectType, "subjectType");
        var subjectId = WebhookValidation.RequireSafeId(record.SubjectId, "subjectId");
        var payloadJson = WebhookStoreRules.ValidateEventPayload(record.PayloadJson);
        var occurredAt = record.OccurredAt.ToUniversalTime();
        var capturedAt = now.ToUniversalTime();
        var expiresAt = WebhookRetention.ExpiryFrom(capturedAt, retentionDays);

        UseOrganizationScope(organizationId);
        await using var transaction = await _context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        var existing = await _context.Events
            .AsNoTracking()
            .SingleOrDefaultAsync(item => item.EventKey == eventKey, cancellationToken)
            .ConfigureAwait(false);
        if (existing is not null)
        {
            var existingDeliveries = await _context.Deliveries
                .AsNoTracking()
                .Where(item => item.OrganizationId == existing.OrganizationId
                    && item.EventId == existing.EventId)
                .OrderBy(item => item.CreatedAt)
                .ThenBy(item => item.DeliveryId)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new WebhookEventCaptureResult(
                ToRecord(existing),
                existingDeliveries.Select(ToRecord).ToArray(),
                CreatedEvent: false);
        }

        var captured = record with
        {
            EventId = eventId,
            OrganizationId = organizationId,
            ProjectId = projectId,
            SchemaVersion = schemaVersion,
            EventKey = eventKey,
            SubjectType = subjectType,
            SubjectId = subjectId,
            PayloadJson = payloadJson,
            OccurredAt = occurredAt,
            CapturedAt = capturedAt,
            ExpiresAt = expiresAt,
        };
        _context.Events.Add(new WebhookEventEntity
        {
            EventId = captured.EventId,
            OrganizationId = captured.OrganizationId,
            ProjectId = captured.ProjectId,
            EventType = captured.EventType,
            SchemaVersion = captured.SchemaVersion,
            EventKey = captured.EventKey,
            SubjectType = captured.SubjectType,
            SubjectId = captured.SubjectId,
            PayloadJson = captured.PayloadJson,
            OccurredAt = captured.OccurredAt,
            CapturedAt = captured.CapturedAt,
            ExpiresAt = captured.ExpiresAt,
        });

        var subscriptions = await _context.Subscriptions
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.Status == WebhookSubscriptionStatuses.Active)
            .OrderBy(item => item.SubscriptionId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        var deliveries = new List<WebhookDeliveryRecord>();
        foreach (var subscriptionEntity in subscriptions)
        {
            var subscription = ToRecord(subscriptionEntity);
            if (subscription.SchemaVersion != schemaVersion
                || !subscription.EventTypes.Contains(captured.EventType, StringComparer.Ordinal))
            {
                continue;
            }

            if (subscription.ProjectId is not null
                && !string.Equals(subscription.ProjectId, captured.ProjectId, StringComparison.Ordinal))
            {
                continue;
            }

            var delivery = NewPendingDelivery(subscription, captured, capturedAt, expiresAt);
            _context.Deliveries.Add(ToEntity(delivery));
            deliveries.Add(delivery);
        }

        try
        {
            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new WebhookEventCaptureResult(captured, deliveries, CreatedEvent: true);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            _context.ChangeTracker.Clear();
            var raced = await _context.Events
                .AsNoTracking()
                .SingleOrDefaultAsync(item => item.EventKey == eventKey, cancellationToken)
                .ConfigureAwait(false);
            if (raced is null)
            {
                throw new WebhookConflictException("The webhook event conflicts with the current data.");
            }

            var racedDeliveries = await _context.Deliveries
                .AsNoTracking()
                .Where(item => item.OrganizationId == raced.OrganizationId
                    && item.EventId == raced.EventId)
                .OrderBy(item => item.CreatedAt)
                .ThenBy(item => item.DeliveryId)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            return new WebhookEventCaptureResult(
                ToRecord(raced),
                racedDeliveries.Select(ToRecord).ToArray(),
                CreatedEvent: false);
        }
    }

    public async Task<WebhookEventRecord?> GetEventAsync(
        string organizationId,
        string eventId,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        eventId = WebhookStoreRules.RequireId(eventId, "eventId");
        UseOrganizationScope(organizationId);
        var entity = await _context.Events
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.EventId == eventId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<WebhookDeliveryRecord?> GetDeliveryAsync(
        string organizationId,
        string deliveryId,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        deliveryId = WebhookStoreRules.RequireId(deliveryId, "deliveryId");
        UseOrganizationScope(organizationId);
        var entity = await _context.Deliveries
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.DeliveryId == deliveryId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<WebhookDeliveryPageRecord> ListDeliveriesAsync(
        string organizationId,
        WebhookDeliveryFilter filter,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        var subscriptionId = string.IsNullOrWhiteSpace(filter.SubscriptionId)
            ? null
            : WebhookStoreRules.RequireId(filter.SubscriptionId, "subscriptionId");
        var status = string.IsNullOrWhiteSpace(filter.Status)
            ? null
            : filter.Status.Trim().ToLowerInvariant();
        if (status is not null && !WebhookDeliveryStatuses.IsValid(status))
        {
            throw new WebhookValidationException(
                "status must be pending, dispatching, succeeded, failed or unknown.");
        }

        var createdAfter = filter.CreatedAfter?.ToUniversalTime();
        var createdBefore = filter.CreatedBefore?.ToUniversalTime();
        if (createdAfter is not null && createdBefore is not null && createdAfter > createdBefore)
        {
            throw new WebhookValidationException(
                "createdAfter must not be later than createdBefore.");
        }

        if (filter.Limit < 1 || filter.Limit > WebhookLimits.MaxListLimit)
        {
            throw new WebhookValidationException(
                $"limit must be 1-{WebhookLimits.MaxListLimit}.");
        }

        DateTimeOffset? cursorCreatedAt = null;
        string? cursorDeliveryId = null;
        if (!string.IsNullOrWhiteSpace(filter.Cursor))
        {
            if (!WebhookDeliveryCursor.TryDecode(filter.Cursor, out var decodedAt, out var decodedId))
            {
                throw new WebhookValidationException("cursor is invalid.");
            }

            cursorCreatedAt = decodedAt;
            cursorDeliveryId = decodedId;
        }

        UseOrganizationScope(organizationId);
        var query = _context.Deliveries
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (subscriptionId is not null)
        {
            query = query.Where(item => item.SubscriptionId == subscriptionId);
        }

        if (status is not null)
        {
            query = query.Where(item => item.Status == status);
        }

        if (createdAfter is not null)
        {
            query = query.Where(item => item.CreatedAt >= createdAfter.Value);
        }

        if (createdBefore is not null)
        {
            query = query.Where(item => item.CreatedAt <= createdBefore.Value);
        }

        if (cursorCreatedAt is not null)
        {
            var cursorAt = cursorCreatedAt.Value;
            var cursorId = cursorDeliveryId!;
            query = query.Where(item =>
                item.CreatedAt < cursorAt
                || (item.CreatedAt == cursorAt && string.Compare(item.DeliveryId, cursorId) < 0));
        }

        var rows = await query
            .OrderByDescending(item => item.CreatedAt)
            .ThenByDescending(item => item.DeliveryId)
            .Take(filter.Limit + 1)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (rows.Count <= filter.Limit)
        {
            return new WebhookDeliveryPageRecord(rows.Select(ToRecord).ToArray(), null);
        }

        var page = rows.Take(filter.Limit).Select(ToRecord).ToArray();
        return new WebhookDeliveryPageRecord(
            page,
            WebhookDeliveryCursor.Encode(page[^1].CreatedAt, page[^1].DeliveryId));
    }

    public async Task<WebhookDeliveryExceptionRecord?> GetDeliveryExceptionAsync(
        string organizationId,
        string exceptionId,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        exceptionId = WebhookStoreRules.RequireId(exceptionId, "exceptionId");
        UseOrganizationScope(organizationId);
        var entity = await _context.DeliveryExceptions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.ExceptionId == exceptionId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task<WebhookDeliveryExceptionRecord?> GetDeliveryExceptionByDeliveryAsync(
        string organizationId,
        string deliveryId,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        deliveryId = WebhookStoreRules.RequireId(deliveryId, "deliveryId");
        UseOrganizationScope(organizationId);
        var entity = await _context.DeliveryExceptions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.DeliveryId == deliveryId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    private static WebhookDeliveryRecord NewPendingDelivery(
        WebhookSubscriptionRecord subscription,
        WebhookEventRecord captured,
        DateTimeOffset now,
        DateTimeOffset expiresAt) =>
        new(
            WebhookIds.NewDeliveryId(),
            captured.OrganizationId,
            subscription.SubscriptionId,
            captured.EventId,
            WebhookIds.DeliveryIdempotencyKey(subscription.SubscriptionId, captured.EventId),
            WebhookDeliveryStatuses.Pending,
            0,
            WebhookLimits.DefaultDeliveryTimeoutSeconds,
            null,
            null,
            now,
            null,
            null,
            null,
            now,
            now,
            null,
            expiresAt);

    public async Task RestoreDeliveryAsync(
        WebhookDeliveryRecord record,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        UseTrustedScope("restore");
        var existing = await _context.Deliveries
            .SingleOrDefaultAsync(item => item.DeliveryId == record.DeliveryId, cancellationToken)
            .ConfigureAwait(false);
        if (existing is null)
        {
            _context.Deliveries.Add(ToEntity(record));
        }
        else
        {
            _context.Entry(existing).CurrentValues.SetValues(ToEntity(record));
        }

        await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task RestoreDeliveryExceptionAsync(
        WebhookDeliveryExceptionRecord record,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        UseTrustedScope("restore");
        var existing = await _context.DeliveryExceptions
            .SingleOrDefaultAsync(item => item.ExceptionId == record.ExceptionId, cancellationToken)
            .ConfigureAwait(false);
        if (existing is null)
        {
            _context.DeliveryExceptions.Add(ToEntity(record));
        }
        else
        {
            _context.Entry(existing).CurrentValues.SetValues(ToEntity(record));
        }

        await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> PurgeExpiredAsync(
        DateTimeOffset now,
        int retentionDays,
        int batchSize,
        CancellationToken cancellationToken)
    {
        var nowUtc = now.ToUniversalTime();
        var cutoff = nowUtc.AddDays(-WebhookRetention.ValidateDays(retentionDays));
        if (batchSize < 1 || batchSize > 1000)
        {
            throw new WebhookValidationException("batchSize must be 1-1000.");
        }

        UseTrustedScope("organization-purge");
        await using var transaction = await _context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        var removed = 0;

        removed += await DeleteBatchesAsync(async () =>
        {
            var rows = await _context.Deliveries
                .Where(item => item.ExpiresAt <= nowUtc
                    && (item.Status == WebhookDeliveryStatuses.Succeeded
                        || item.Status == WebhookDeliveryStatuses.Failed
                        || (item.Status == WebhookDeliveryStatuses.Unknown
                            && !_context.DeliveryExceptions.Any(exception =>
                                exception.OrganizationId == item.OrganizationId
                                && exception.DeliveryId == item.DeliveryId
                                && exception.Status == WebhookDeliveryExceptionStatuses.Open))))
                .Take(batchSize)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            _context.Deliveries.RemoveRange(rows);
            return rows.Count;
        }, cancellationToken).ConfigureAwait(false);

        removed += await DeleteBatchesAsync(async () =>
        {
            var rows = await _context.DeliveryExceptions
                .Where(item => item.Status == WebhookDeliveryExceptionStatuses.Resolved
                    && item.ResolvedAt <= cutoff
                    && !_context.Deliveries.Any(delivery =>
                        delivery.OrganizationId == item.OrganizationId
                        && delivery.DeliveryId == item.DeliveryId))
                .Take(batchSize)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            _context.DeliveryExceptions.RemoveRange(rows);
            return rows.Count;
        }, cancellationToken).ConfigureAwait(false);

        removed += await DeleteBatchesAsync(async () =>
        {
            var rows = await _context.Events
                .Where(item => item.ExpiresAt <= nowUtc
                    && !_context.Deliveries.Any(delivery => delivery.EventId == item.EventId))
                .Take(batchSize)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            _context.Events.RemoveRange(rows);
            return rows.Count;
        }, cancellationToken).ConfigureAwait(false);

        removed += await DeleteBatchesAsync(async () =>
        {
            var rows = await _context.Subscriptions
                .Where(item => item.Status == WebhookSubscriptionStatuses.Deleted
                    && !_context.Deliveries.Any(delivery =>
                        delivery.OrganizationId == item.OrganizationId
                        && delivery.SubscriptionId == item.SubscriptionId)
                    && !_context.DeliveryExceptions.Any(exception =>
                        exception.OrganizationId == item.OrganizationId
                        && exception.SubscriptionId == item.SubscriptionId))
                .Take(batchSize)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            _context.Subscriptions.RemoveRange(rows);
            return rows.Count;
        }, cancellationToken).ConfigureAwait(false);

        removed += await DeleteBatchesAsync(async () =>
        {
            var rows = await _context.InboundTriggers
                .Where(item => item.ExpiresAt <= nowUtc
                    && (item.Status == WebhookInboundTriggerStatuses.Succeeded
                        || item.Status == WebhookInboundTriggerStatuses.Failed))
                .Take(batchSize)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            _context.InboundTriggers.RemoveRange(rows);
            return rows.Count;
        }, cancellationToken).ConfigureAwait(false);

        removed += await DeleteBatchesAsync(async () =>
        {
            var rows = await _context.InboundReceipts
                .Where(item => item.ExpiresAt <= nowUtc
                    && !_context.InboundTriggers.Any(trigger =>
                        trigger.OrganizationId == item.OrganizationId
                        && (trigger.ReceiptId == item.ReceiptId || trigger.TriggerId == item.TriggerId)))
                .Take(batchSize)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            _context.InboundReceipts.RemoveRange(rows);
            return rows.Count;
        }, cancellationToken).ConfigureAwait(false);

        removed += await DeleteBatchesAsync(async () =>
        {
            var rows = await _context.InboundEndpoints
                .Where(item => item.Status == WebhookInboundEndpointStatuses.Deleted
                    && !_context.InboundReceipts.Any(receipt =>
                        receipt.OrganizationId == item.OrganizationId
                        && receipt.EndpointId == item.EndpointId)
                    && !_context.InboundTriggers.Any(trigger =>
                        trigger.OrganizationId == item.OrganizationId
                        && trigger.EndpointId == item.EndpointId))
                .Take(batchSize)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            _context.InboundEndpoints.RemoveRange(rows);
            return rows.Count;
        }, cancellationToken).ConfigureAwait(false);

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return removed;
    }

    public async Task<int> DeleteBatchesAsync(
        Func<Task<int>> nextBatch,
        CancellationToken cancellationToken)
    {
        var removed = 0;
        for (var round = 0; round < 100; round++)
        {
            await Task.Yield();
            cancellationToken.ThrowIfCancellationRequested();
            var affected = await nextBatch().ConfigureAwait(false);
            removed += affected;
            if (affected == 0)
            {
                break;
            }

            await _context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }

        return removed;
    }

    public async Task<long> GetEventCursorAsync(
        string organizationId,
        string source,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        source = WebhookStoreRules.RequireCursorSource(source);
        UseOrganizationScope(organizationId);
        var entity = await _context.EventCursors
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.Source == source,
                cancellationToken)
            .ConfigureAwait(false);
        return entity?.LastSequence ?? 0;
    }

    public async Task SaveEventCursorAsync(
        string organizationId,
        string source,
        long lastSequence,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        source = WebhookStoreRules.RequireCursorSource(source);
        if (lastSequence < 0)
        {
            throw new WebhookValidationException("lastSequence must not be negative.");
        }

        UseOrganizationScope(organizationId);
        var entity = await _context.EventCursors
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.Source == source,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            _context.EventCursors.Add(new WebhookEventCursorEntity
            {
                OrganizationId = organizationId,
                Source = source,
                LastSequence = lastSequence,
                UpdatedAt = now.ToUniversalTime(),
            });
        }
        else
        {
            entity.LastSequence = lastSequence;
            entity.UpdatedAt = now.ToUniversalTime();
        }

        await SaveAsync(cancellationToken).ConfigureAwait(false);
    }
}
