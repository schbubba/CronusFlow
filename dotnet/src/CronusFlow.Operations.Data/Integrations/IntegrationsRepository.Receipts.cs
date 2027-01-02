using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Operations.Data;

internal sealed partial class IntegrationsRepository
{
    public async Task<IntegrationEndpointRecord?> FindInboundEndpointAsync(
        string endpointId,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireIdentifier(endpointId, "endpointId");
            await using var context = OpenTrusted();
            var entity = await context.IntegrationInboundEndpoints
                .AsNoTracking()
                .SingleOrDefaultAsync(item => item.EndpointId == endpointId, cancellationToken)
                .ConfigureAwait(false);
            return entity is null ? null : ToRecord(entity);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<int> CountInboundRequestsAsync(
        string organizationId,
        string endpointId,
        DateTimeOffset since,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            RequireIdentifier(endpointId, "endpointId");
            var sinceText = Timestamp(since);
            await using var context = OpenOrganization(organizationId);
            var receivedAt = await context.IntegrationInboundReceipts
                .AsNoTracking()
                .Where(item => item.OrganizationId == organizationId
                    && item.EndpointId == endpointId)
                .Select(item => item.ReceivedAt)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            return receivedAt.Count(value => string.Compare(value, sinceText, StringComparison.Ordinal) >= 0);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<bool> HasInboundReceiptAsync(
        string organizationId,
        string endpointId,
        string providerEventId,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            RequireIdentifier(endpointId, "endpointId");
            RequireIdentifier(providerEventId, "providerEventId");
            await using var context = OpenOrganization(organizationId);
            return await ReadReceiptIdByDedupeAsync(
                    context, organizationId, endpointId, providerEventId, cancellationToken)
                .ConfigureAwait(false) is not null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IntegrationReceiptRecord> RecordInboundRejectedAsync(
        string organizationId,
        IntegrationEndpointRecord endpoint,
        string? providerEventId,
        string reasonCode,
        string? payloadHash,
        int payloadBytes,
        DateTimeOffset now,
        CancellationToken cancellationToken = default,
        int? rateLimitPerMinute = null)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            ArgumentNullException.ThrowIfNull(endpoint);
            var id = OperationsIds.NewIntegrationReceipt();
            await using var context = OpenOrganization(organizationId);
            await using var transaction = await context.Database
                .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            await EnforceInboundRateLimitAsync(
                    context,
                    organizationId,
                    endpoint.EndpointId,
                    now,
                    rateLimitPerMinute,
                    cancellationToken)
                .ConfigureAwait(false);
            context.IntegrationInboundReceipts.Add(new IntegrationInboundReceiptEntity
            {
                OrganizationId = organizationId,
                ReceiptId = id,
                EndpointId = endpoint.EndpointId,
                ConnectionId = endpoint.ConnectionId,
                ProviderEventId = providerEventId,
                Status = IntegrationReceiptStatuses.Rejected,
                ReasonCode = reasonCode,
                DedupeKey = null,
                PayloadHash = payloadHash,
                PayloadBytes = payloadBytes,
                ReceivedAt = Timestamp(now),
            });
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new IntegrationReceiptRecord(
                organizationId, id, endpoint.EndpointId, endpoint.ConnectionId,
                providerEventId, IntegrationReceiptStatuses.Rejected, reasonCode,
                null, payloadHash, payloadBytes, now);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IntegrationInboundResult> AcceptInboundEventAsync(
        string organizationId,
        IntegrationEndpointRecord endpoint,
        string providerEventId,
        string payloadHash,
        int payloadBytes,
        string eventType,
        DateTimeOffset now,
        CancellationToken cancellationToken = default,
        int? rateLimitPerMinute = null)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            ArgumentNullException.ThrowIfNull(endpoint);
            RequireIdentifier(providerEventId, "providerEventId");
            var dedupeKey = providerEventId;
            await using var context = OpenOrganization(organizationId);
            await using var transaction = await context.Database
                .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var existingReceiptId = await ReadReceiptIdByDedupeAsync(
                    context, organizationId, endpoint.EndpointId, dedupeKey, cancellationToken)
                .ConfigureAwait(false);
            if (existingReceiptId is not null)
            {
                var eventKey = $"integration:{endpoint.EndpointId}:{providerEventId}";
                await CountBusinessEventDuplicateIfExistsAsync(
                        context, organizationId, eventKey, "integration.event.received", now,
                        cancellationToken)
                    .ConfigureAwait(false);
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new IntegrationInboundResult(existingReceiptId, true, string.Empty, null);
            }

            await EnforceInboundRateLimitAsync(
                    context,
                    organizationId,
                    endpoint.EndpointId,
                    now,
                    rateLimitPerMinute,
                    cancellationToken)
                .ConfigureAwait(false);
            var receiptId = OperationsIds.NewIntegrationReceipt();
            context.IntegrationInboundReceipts.Add(new IntegrationInboundReceiptEntity
            {
                OrganizationId = organizationId,
                ReceiptId = receiptId,
                EndpointId = endpoint.EndpointId,
                ConnectionId = endpoint.ConnectionId,
                ProviderEventId = providerEventId,
                Status = IntegrationReceiptStatuses.Accepted,
                ReasonCode = null,
                DedupeKey = dedupeKey,
                PayloadHash = payloadHash,
                PayloadBytes = payloadBytes,
                ReceivedAt = Timestamp(now),
            });
            string? workItemId = null;
            if (endpoint.MappingType == IntegrationMappingTypes.WorkItemCreate)
            {
                workItemId = OperationsIds.NewWorkItem();
                var (priority, kind) = ReadEndpointMappingConfig(endpoint.MappingConfigJson);
                context.WorkItems.Add(new WorkItemEntity
                {
                    WorkItemId = workItemId,
                    OrganizationId = organizationId,
                    OperationId = null,
                    QueueId = null,
                    Kind = kind,
                    Title = $"Integration event: {eventType}",
                    Description = null,
                    Status = "open",
                    Priority = priority,
                    AssigneeType = null,
                    AssigneeId = null,
                    DueAt = null,
                    CompletionCriteriaJson = "[]",
                    BlockedReasonCode = null,
                    CancellationReasonCode = null,
                    Version = 1,
                    CreatedAt = Timestamp(now),
                    UpdatedAt = Timestamp(now),
                    CompletedAt = null,
                    CancelledAt = null,
                });
            }

            var safeEventType = OperationsDefinitionValidator.IsSafeToken(eventType, 100)
                ? eventType
                : "unknown";
            var payload = new Dictionary<string, object?>
            {
                ["endpointId"] = endpoint.EndpointId,
                ["providerEventId"] = providerEventId,
                ["eventType"] = safeEventType,
                ["mappingType"] = endpoint.MappingType,
            };
            if (workItemId is not null)
            {
                payload["workItemId"] = workItemId;
            }

            var payloadJson = JsonSerializer.Serialize(payload, OperationsJson.Options);
            var businessEventId = InsertBusinessEvent(
                context, organizationId,
                "integration.event.received", "integration_endpoint", endpoint.EndpointId,
                BusinessEventSources.Integration, providerEventId,
                $"integration:{endpoint.EndpointId}:{providerEventId}",
                payloadJson, now);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new IntegrationInboundResult(
                receiptId, false, businessEventId ?? string.Empty, workItemId);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<IntegrationReceiptRecord>> ListReceiptsAsync(
        string organizationId,
        string? endpointId = null,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            var bounded = Math.Clamp(limit, 1, 200);
            await using var context = OpenOrganization(organizationId);
            var query = context.IntegrationInboundReceipts
                .AsNoTracking()
                .Where(item => item.OrganizationId == organizationId);
            if (endpointId is not null)
            {
                query = query.Where(item => item.EndpointId == endpointId);
            }

            var items = await query
                .OrderByDescending(item => item.ReceivedAt)
                .ThenByDescending(item => item.ReceiptId)
                .Take(bounded)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            return items.Select(ToRecord).ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

}
