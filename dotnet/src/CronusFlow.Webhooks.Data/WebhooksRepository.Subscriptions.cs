using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Webhooks.Data;

internal sealed partial class WebhooksRepository
{
    public async Task<WebhookSubscriptionRecord> CreateSubscriptionAsync(
        WebhookSubscriptionRecord record,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        var organizationId = WebhookStoreRules.RequireOrganization(record.OrganizationId);
        var subscriptionId = WebhookValidation.RequireSafeId(record.SubscriptionId, "subscriptionId");
        var name = WebhookValidation.NormalizeName(record.Name);
        var projectId = WebhookStoreRules.OptionalProjectId(record.ProjectId);
        var targetUrl = WebhookStoreRules.NormalizeTargetUrl(record.TargetUrl);
        var eventTypes = WebhookValidation.NormalizeEventTypes(record.EventTypes);
        var schemaVersion = WebhookValidation.ValidateSchemaVersion(record.SchemaVersion);
        if (!WebhookSecretReferences.IsValidForSubscription(record.SecretReference, organizationId, subscriptionId))
        {
            throw new WebhookValidationException(
                "secretReference must be a canonical vault://webhooks/subscriptions reference for this subscription.");
        }

        var status = WebhookStoreRules.NormalizeManageableStatus(record.Status);
        var version = record.Version < 1 ? 1 : record.Version;
        var createdAt = record.CreatedAt.ToUniversalTime();
        var updatedAt = record.UpdatedAt.ToUniversalTime();
        var secretUpdatedAt = WebhookValidation.ValidateSecretUpdatedAt(record.SecretUpdatedAt);
        if (record.DeletedAt is not null)
        {
            throw new WebhookValidationException("A new subscription cannot be deleted.");
        }

        UseOrganizationScope(organizationId);
        _context.Subscriptions.Add(new WebhookSubscriptionEntity
        {
            OrganizationId = organizationId,
            SubscriptionId = subscriptionId,
            Name = name,
            ProjectId = projectId,
            TargetUrl = targetUrl,
            EventTypesJson = System.Text.Json.JsonSerializer.Serialize(eventTypes),
            SchemaVersion = schemaVersion,
            SecretReference = record.SecretReference,
            Status = status,
            Version = version,
            SecretUpdatedAt = secretUpdatedAt,
            CreatedAt = createdAt,
            UpdatedAt = updatedAt,
            DeletedAt = null,
        });
        await SaveAsync(
            cancellationToken,
            $"A webhook subscription named '{name}' already exists.").ConfigureAwait(false);
        return record with
        {
            OrganizationId = organizationId,
            SubscriptionId = subscriptionId,
            Name = name,
            ProjectId = projectId,
            TargetUrl = targetUrl,
            EventTypes = eventTypes,
            SchemaVersion = schemaVersion,
            Status = status,
            Version = version,
            SecretUpdatedAt = secretUpdatedAt,
            CreatedAt = createdAt,
            UpdatedAt = updatedAt,
            DeletedAt = null,
        };
    }

    public async Task<WebhookSubscriptionRecord?> GetSubscriptionAsync(
        string organizationId,
        string subscriptionId,
        bool includeDeleted,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        subscriptionId = WebhookStoreRules.RequireId(subscriptionId, "subscriptionId");
        UseOrganizationScope(organizationId);
        var entity = await _context.Subscriptions
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.SubscriptionId == subscriptionId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null || (!includeDeleted && entity.Status == WebhookSubscriptionStatuses.Deleted))
        {
            return null;
        }

        return ToRecord(entity);
    }

    public async Task<IReadOnlyList<WebhookSubscriptionRecord>> ListSubscriptionsAsync(
        string organizationId,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        UseOrganizationScope(organizationId);
        var rows = await _context.Subscriptions
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.Status != WebhookSubscriptionStatuses.Deleted)
            .OrderBy(item => item.CreatedAt)
            .ThenBy(item => item.SubscriptionId)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows.Select(ToRecord).ToArray();
    }

    public async Task<WebhookSubscriptionRecord?> UpdateSubscriptionAsync(
        string organizationId,
        string subscriptionId,
        WebhookSubscriptionUpdate update,
        int expectedVersion,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(update);
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        subscriptionId = WebhookStoreRules.RequireId(subscriptionId, "subscriptionId");
        if (expectedVersion < 1)
        {
            throw new WebhookValidationException("expectedVersion must be positive.");
        }

        UseOrganizationScope(organizationId);
        var entity = await _context.Subscriptions
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.SubscriptionId == subscriptionId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null || entity.Status == WebhookSubscriptionStatuses.Deleted)
        {
            return null;
        }

        if (entity.Version != expectedVersion)
        {
            throw new WebhookVersionConflictException("The webhook subscription changed since it was read.");
        }

        var name = update.Name is null ? entity.Name : WebhookValidation.NormalizeName(update.Name);
        var targetUrl = update.TargetUrl is null
            ? entity.TargetUrl
            : WebhookStoreRules.NormalizeTargetUrl(update.TargetUrl);
        var eventTypes = update.EventTypes is null
            ? System.Text.Json.JsonSerializer.Deserialize<string[]>(entity.EventTypesJson) ?? []
            : WebhookValidation.NormalizeEventTypes(update.EventTypes);
        var schemaVersion = update.SchemaVersion is null
            ? entity.SchemaVersion
            : WebhookValidation.ValidateSchemaVersion(update.SchemaVersion);
        var status = update.Status is null
            ? entity.Status
            : WebhookStoreRules.NormalizeManageableStatus(update.Status);
        entity.Name = name;
        entity.TargetUrl = targetUrl;
        entity.EventTypesJson = System.Text.Json.JsonSerializer.Serialize(eventTypes);
        entity.SchemaVersion = schemaVersion;
        entity.Status = status;
        entity.Version += 1;
        entity.UpdatedAt = now.ToUniversalTime();
        await SaveAsync(
            cancellationToken,
            $"A webhook subscription named '{name}' already exists.").ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<WebhookSubscriptionRecord?> DeleteSubscriptionAsync(
        string organizationId,
        string subscriptionId,
        int expectedVersion,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        subscriptionId = WebhookStoreRules.RequireId(subscriptionId, "subscriptionId");
        UseOrganizationScope(organizationId);
        var entity = await _context.Subscriptions
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.SubscriptionId == subscriptionId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null || entity.Status == WebhookSubscriptionStatuses.Deleted)
        {
            return null;
        }

        if (entity.Version != expectedVersion)
        {
            throw new WebhookVersionConflictException("The webhook subscription changed since it was read.");
        }

        var nowUtc = now.ToUniversalTime();
        entity.Status = WebhookSubscriptionStatuses.Deleted;
        entity.Version += 1;
        entity.UpdatedAt = nowUtc;
        entity.DeletedAt = nowUtc;
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task<WebhookSubscriptionRecord?> SetSubscriptionSecretStateAsync(
        string organizationId,
        string subscriptionId,
        DateTimeOffset? secretUpdatedAt,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        subscriptionId = WebhookStoreRules.RequireId(subscriptionId, "subscriptionId");
        secretUpdatedAt = WebhookValidation.ValidateSecretUpdatedAt(secretUpdatedAt);
        UseOrganizationScope(organizationId);
        var entity = await _context.Subscriptions
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.SubscriptionId == subscriptionId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null || entity.Status == WebhookSubscriptionStatuses.Deleted)
        {
            return null;
        }

        entity.SecretUpdatedAt = secretUpdatedAt;
        entity.Version += 1;
        entity.UpdatedAt = now.ToUniversalTime();
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return ToRecord(entity);
    }

    public async Task RestoreSubscriptionAsync(
        WebhookSubscriptionRecord record,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        UseTrustedScope("restore");
        var existing = await _context.Subscriptions
            .SingleOrDefaultAsync(
                item => item.OrganizationId == record.OrganizationId
                    && item.SubscriptionId == record.SubscriptionId,
                cancellationToken)
            .ConfigureAwait(false);
        if (existing is null)
        {
            _context.Subscriptions.Add(new WebhookSubscriptionEntity
            {
                OrganizationId = record.OrganizationId,
                SubscriptionId = record.SubscriptionId,
                Name = record.Name,
                ProjectId = record.ProjectId,
                TargetUrl = record.TargetUrl,
                EventTypesJson = System.Text.Json.JsonSerializer.Serialize(record.EventTypes),
                SchemaVersion = record.SchemaVersion,
                SecretReference = record.SecretReference,
                Status = record.Status,
                Version = record.Version,
                SecretUpdatedAt = record.SecretUpdatedAt,
                CreatedAt = record.CreatedAt,
                UpdatedAt = record.UpdatedAt,
                DeletedAt = record.DeletedAt,
            });
        }
        else
        {
            existing.Name = record.Name;
            existing.ProjectId = record.ProjectId;
            existing.TargetUrl = record.TargetUrl;
            existing.EventTypesJson = System.Text.Json.JsonSerializer.Serialize(record.EventTypes);
            existing.SchemaVersion = record.SchemaVersion;
            existing.SecretReference = record.SecretReference;
            existing.Status = record.Status;
            existing.Version = record.Version;
            existing.SecretUpdatedAt = record.SecretUpdatedAt;
            existing.CreatedAt = record.CreatedAt;
            existing.UpdatedAt = record.UpdatedAt;
            existing.DeletedAt = record.DeletedAt;
        }

        await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task DeleteSubscriptionForRollbackAsync(
        string organizationId,
        string subscriptionId,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        subscriptionId = WebhookStoreRules.RequireId(subscriptionId, "subscriptionId");
        UseTrustedScope("restore", organizationId);
        var entity = await _context.Subscriptions
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.SubscriptionId == subscriptionId,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is not null)
        {
            _context.Subscriptions.Remove(entity);
            await SaveAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<WebhookIdempotencyRecord?> GetIdempotencyAsync(
        string organizationId,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        idempotencyKey = WebhookStoreRules.RequireIdempotencyKey(idempotencyKey);
        UseOrganizationScope(organizationId);
        var entity = await _context.IdempotencyKeys
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.IdempotencyKey == idempotencyKey,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    public async Task SaveIdempotencyAsync(
        WebhookIdempotencyRecord record,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(record);
        var organizationId = WebhookStoreRules.RequireOrganization(record.OrganizationId);
        var key = WebhookStoreRules.RequireIdempotencyKey(record.IdempotencyKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(record.RequestFingerprint);
        ArgumentOutOfRangeException.ThrowIfLessThan(record.ResponseStatus, 100);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(record.ResponseStatus, 599);
        UseOrganizationScope(organizationId);
        var entity = await _context.IdempotencyKeys
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.IdempotencyKey == key,
                cancellationToken)
            .ConfigureAwait(false);
        if (entity is null)
        {
            _context.IdempotencyKeys.Add(new WebhookIdempotencyEntity
            {
                OrganizationId = organizationId,
                IdempotencyKey = key,
                RequestFingerprint = record.RequestFingerprint,
                ResponseStatus = record.ResponseStatus,
                ResponseContentType = record.ResponseContentType,
                ResponseLocation = record.ResponseLocation,
                ResponseBody = record.ResponseBody,
                ResourceId = record.ResourceId,
                CreatedAt = record.CreatedAt.ToUniversalTime(),
            });
        }
        else
        {
            entity.RequestFingerprint = record.RequestFingerprint;
            entity.ResponseStatus = record.ResponseStatus;
            entity.ResponseContentType = record.ResponseContentType;
            entity.ResponseLocation = record.ResponseLocation;
            entity.ResponseBody = record.ResponseBody;
            entity.ResourceId = record.ResourceId;
            entity.CreatedAt = record.CreatedAt.ToUniversalTime();
        }

        await SaveAsync(cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> PurgeIdempotencyBeforeAsync(
        string organizationId,
        DateTimeOffset cutoff,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        UseOrganizationScope(organizationId);
        var cutoffUtc = cutoff.ToUniversalTime();
        var rows = await _context.IdempotencyKeys
            .Where(item => item.OrganizationId == organizationId && item.CreatedAt < cutoffUtc)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        _context.IdempotencyKeys.RemoveRange(rows);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return rows.Count;
    }

    public async Task<int> PurgeAllIdempotencyBeforeAsync(
        DateTimeOffset cutoff,
        CancellationToken cancellationToken)
    {
        UseTrustedScope("organization-purge");
        var cutoffUtc = cutoff.ToUniversalTime();
        var rows = await _context.IdempotencyKeys
            .Where(item => item.CreatedAt < cutoffUtc)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        _context.IdempotencyKeys.RemoveRange(rows);
        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return rows.Count;
    }

    public async Task<int> PurgeOrganizationAsync(
        string organizationId,
        CancellationToken cancellationToken)
    {
        organizationId = WebhookStoreRules.RequireOrganization(organizationId);
        UseTrustedScope("organization-purge", organizationId);
        return await PurgeAsync(organizationId, cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> PurgeAllDataAsync(CancellationToken cancellationToken)
    {
        UseTrustedScope("organization-purge");
        return await PurgeAsync(null, cancellationToken).ConfigureAwait(false);
    }

    public async Task<int> PurgeAsync(string? organizationId, CancellationToken cancellationToken)
    {
        var removed = 0;
        var idempotency = organizationId is null
            ? _context.IdempotencyKeys
            : _context.IdempotencyKeys.Where(item => item.OrganizationId == organizationId);
        var idempotencyRows = await idempotency.ToListAsync(cancellationToken).ConfigureAwait(false);
        removed += idempotencyRows.Count;
        _context.IdempotencyKeys.RemoveRange(idempotencyRows);

        var exceptions = organizationId is null
            ? _context.DeliveryExceptions
            : _context.DeliveryExceptions.Where(item => item.OrganizationId == organizationId);
        var exceptionRows = await exceptions.ToListAsync(cancellationToken).ConfigureAwait(false);
        removed += exceptionRows.Count;
        _context.DeliveryExceptions.RemoveRange(exceptionRows);

        var deliveries = organizationId is null
            ? _context.Deliveries
            : _context.Deliveries.Where(item => item.OrganizationId == organizationId);
        var deliveryRows = await deliveries.ToListAsync(cancellationToken).ConfigureAwait(false);
        removed += deliveryRows.Count;
        _context.Deliveries.RemoveRange(deliveryRows);

        var events = organizationId is null
            ? _context.Events
            : _context.Events.Where(item => item.OrganizationId == organizationId);
        var eventRows = await events.ToListAsync(cancellationToken).ConfigureAwait(false);
        removed += eventRows.Count;
        _context.Events.RemoveRange(eventRows);

        var cursors = organizationId is null
            ? _context.EventCursors
            : _context.EventCursors.Where(item => item.OrganizationId == organizationId);
        var cursorRows = await cursors.ToListAsync(cancellationToken).ConfigureAwait(false);
        removed += cursorRows.Count;
        _context.EventCursors.RemoveRange(cursorRows);

        var triggers = organizationId is null
            ? _context.InboundTriggers
            : _context.InboundTriggers.Where(item => item.OrganizationId == organizationId);
        var triggerRows = await triggers.ToListAsync(cancellationToken).ConfigureAwait(false);
        removed += triggerRows.Count;
        _context.InboundTriggers.RemoveRange(triggerRows);

        var receipts = organizationId is null
            ? _context.InboundReceipts
            : _context.InboundReceipts.Where(item => item.OrganizationId == organizationId);
        var receiptRows = await receipts.ToListAsync(cancellationToken).ConfigureAwait(false);
        removed += receiptRows.Count;
        _context.InboundReceipts.RemoveRange(receiptRows);

        var endpoints = organizationId is null
            ? _context.InboundEndpoints
            : _context.InboundEndpoints.Where(item => item.OrganizationId == organizationId);
        var endpointRows = await endpoints.ToListAsync(cancellationToken).ConfigureAwait(false);
        removed += endpointRows.Count;
        _context.InboundEndpoints.RemoveRange(endpointRows);

        var subscriptions = organizationId is null
            ? _context.Subscriptions
            : _context.Subscriptions.Where(item => item.OrganizationId == organizationId);
        var subscriptionRows = await subscriptions.ToListAsync(cancellationToken).ConfigureAwait(false);
        removed += subscriptionRows.Count;
        _context.Subscriptions.RemoveRange(subscriptionRows);

        await SaveAsync(cancellationToken).ConfigureAwait(false);
        return removed;
    }
}
