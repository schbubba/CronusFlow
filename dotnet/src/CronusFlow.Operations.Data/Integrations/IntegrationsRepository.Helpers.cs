using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Operations.Data;

internal sealed partial class IntegrationsRepository
{
    private static TResult Run<TResult>(Task<TResult> task) =>
        task.ConfigureAwait(false).GetAwaiter().GetResult();

    private static void Run(Task task) =>
        task.ConfigureAwait(false).GetAwaiter().GetResult();

    private OperationsDbContext OpenOrganization(string organizationId)
    {
        var context = OperationsModuleDatabase.CreateDbContext(_databasePath);
        context.UseScope(DataScope.ForOrganization(organizationId));
        return context;
    }

    private OperationsDbContext OpenTrusted()
    {
        var context = OperationsModuleDatabase.CreateDbContext(_databasePath);
        context.UseScope(_trustedScopes.CreateScope("background-worker"));
        return context;
    }

    private static async Task<IntegrationConnectionRecord?> ReadConnectionByIdAsync(
        OperationsDbContext context,
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken)
    {
        var entity = await context.IntegrationConnections
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.ConnectionId == connectionId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    private static async Task<IntegrationGrantRecord?> ReadGrantByIdAsync(
        OperationsDbContext context,
        string organizationId,
        string grantId,
        CancellationToken cancellationToken)
    {
        var entity = await context.IntegrationConnectionGrants
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.GrantId == grantId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    private static async Task<IntegrationEndpointRecord?> ReadEndpointByIdAsync(
        OperationsDbContext context,
        string organizationId,
        string endpointId,
        CancellationToken cancellationToken)
    {
        var entity = await context.IntegrationInboundEndpoints
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.EndpointId == endpointId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    private static async Task<IntegrationActionRecord?> ReadActionByIdAsync(
        OperationsDbContext context,
        string organizationId,
        string actionId,
        CancellationToken cancellationToken)
    {
        var entity = await context.IntegrationActionOutboxes
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.ActionId == actionId,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    private static async Task<IntegrationActionRecord?> ReadActionByKeyAsync(
        OperationsDbContext context,
        string organizationId,
        string connectionId,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        var entity = await context.IntegrationActionOutboxes
            .AsNoTracking()
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId
                    && item.ConnectionId == connectionId
                    && item.IdempotencyKey == idempotencyKey,
                cancellationToken)
            .ConfigureAwait(false);
        return entity is null ? null : ToRecord(entity);
    }

    private static async Task<string?> ReadReceiptIdByDedupeAsync(
        OperationsDbContext context,
        string organizationId,
        string endpointId,
        string dedupeKey,
        CancellationToken cancellationToken)
    {
        var receiptId = await context.IntegrationInboundReceipts
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.EndpointId == endpointId
                && item.DedupeKey == dedupeKey)
            .Select(item => item.ReceiptId)
            .FirstOrDefaultAsync(cancellationToken)
            .ConfigureAwait(false);
        return receiptId;
    }

    private static async Task<bool> HasActiveGrantAsync(
        OperationsDbContext context,
        string organizationId,
        string connectionId,
        string granteeType,
        string granteeId,
        string operation,
        CancellationToken cancellationToken)
    {
        var rows = await context.IntegrationConnectionGrants
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.ConnectionId == connectionId
                && item.GranteeType == granteeType
                && item.GranteeId == granteeId
                && item.Status == IntegrationGrantStatuses.Active)
            .Select(item => item.OperationsJson)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows.Any(json => OperationsContains(json, operation));
    }

    private static async Task<bool> HasAnyActiveGrantForOperationAsync(
        OperationsDbContext context,
        string organizationId,
        string connectionId,
        string operation,
        CancellationToken cancellationToken)
    {
        var rows = await context.IntegrationConnectionGrants
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.ConnectionId == connectionId
                && item.Status == IntegrationGrantStatuses.Active)
            .Select(item => item.OperationsJson)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows.Any(json => OperationsContains(json, operation));
    }

    private static bool OperationsContains(string json, string operation)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            return document.RootElement.EnumerateArray()
                .Any(item => item.ValueKind == JsonValueKind.String
                    && string.Equals(item.GetString(), operation, StringComparison.Ordinal));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static async Task CountBusinessEventDuplicateIfExistsAsync(
        OperationsDbContext context,
        string organizationId,
        string eventKey,
        string eventType,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var exists = await context.BusinessEvents
            .AsNoTracking()
            .AnyAsync(
                item => item.OrganizationId == organizationId && item.EventKey == eventKey,
                cancellationToken)
            .ConfigureAwait(false);
        if (!exists)
        {
            return;
        }

        var nowText = Timestamp(now);
        var duplicate = await context.BusinessEventDuplicates
            .SingleOrDefaultAsync(
                item => item.OrganizationId == organizationId && item.EventKey == eventKey,
                cancellationToken)
            .ConfigureAwait(false);
        if (duplicate is null)
        {
            context.BusinessEventDuplicates.Add(new BusinessEventDuplicateEntity
            {
                OrganizationId = organizationId,
                EventKey = eventKey,
                EventType = eventType,
                DuplicateCount = 1,
                FirstDuplicateAt = nowText,
                LastDuplicateAt = nowText,
            });
        }
        else
        {
            duplicate.DuplicateCount += 1;
            duplicate.LastDuplicateAt = nowText;
        }
    }

    private static string? InsertBusinessEvent(
        OperationsDbContext context,
        string organizationId,
        string eventType,
        string subjectType,
        string subjectId,
        string source,
        string? correlationId,
        string eventKey,
        string payloadJson,
        DateTimeOffset occurredAt)
    {
        if (!BusinessEventTypes.IsValid(eventType))
        {
            throw new OperationsValidationException(
                $"Business event type '{eventType}' is not in the approved registry.");
        }

        if (!BusinessEventSources.IsValid(source))
        {
            throw new OperationsValidationException(
                $"Business event source '{source}' is not valid.");
        }

        RequireEventReference(subjectType, "subjectType");
        RequireEventReference(subjectId, "subjectId");
        RequireEventKey(eventKey);
        if (correlationId is not null && correlationId.Length > 256)
        {
            throw new OperationsValidationException(
                "correlationId is too long for a business event.");
        }

        BusinessEventPayloadValidator.Validate(payloadJson);
        var eventId = OperationsIds.NewBusinessEvent();
        context.BusinessEvents.Add(new BusinessEventEntity
        {
            EventId = eventId,
            OrganizationId = organizationId,
            EventType = eventType,
            SubjectType = subjectType,
            SubjectId = subjectId,
            Source = source,
            CorrelationId = correlationId,
            EventKey = eventKey,
            PayloadJson = payloadJson,
            OccurredAt = Timestamp(occurredAt),
            CreatedAt = Timestamp(occurredAt),
        });
        return eventId;
    }

    private static string NormalizeEndpointMappingConfig(JsonElement? config, string mappingType)
    {
        var json = IntegrationValidation.NormalizeSafeConfig(config, EndpointMappingConfigKeys);
        var (priority, kind) = ReadEndpointMappingConfig(json);
        if (mappingType == IntegrationMappingTypes.WorkItemCreate)
        {
            if (!WorkItemPriorities.IsValid(priority) || !OperationsDefinitionValidator.IsSafeToken(kind, 64))
            {
                throw new OperationsValidationException(
                    "mappingConfig priority or kind is invalid.");
            }
        }

        return json;
    }

    private static (string Priority, string Kind) ReadEndpointMappingConfig(string json)
    {
        var priority = WorkItemPriorities.Normal;
        var kind = "task";
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    if (property.Value.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    var value = property.Value.GetString();
                    if (property.Name == "priority" && !string.IsNullOrWhiteSpace(value))
                    {
                        priority = value.Trim().ToLowerInvariant();
                    }
                    else if (property.Name == "kind" && !string.IsNullOrWhiteSpace(value))
                    {
                        kind = value.Trim().ToLowerInvariant();
                    }
                }
            }
        }
        catch (JsonException)
        {
        }

        return (priority, kind);
    }

    private static string NormalizeActionPayload(JsonElement? payload)
    {
        if (payload is null || payload.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return "{}";
        }

        if (payload.Value.ValueKind != JsonValueKind.Object)
        {
            throw new OperationsValidationException("payload must be a JSON object.");
        }

        var json = payload.Value.GetRawText();
        BusinessEventPayloadValidator.Validate(json);
        return json;
    }

    private static IntegrationConnectionRecord ToRecord(IntegrationConnectionEntity entity) =>
        new(
            entity.OrganizationId, entity.ConnectionId, entity.Name, entity.AdapterKind,
            entity.Status, entity.SecretReference, entity.ConfigJson, entity.Version,
            ParseTimestamp(entity.CreatedAt), ParseTimestamp(entity.UpdatedAt));

    private static IntegrationGrantRecord ToRecord(IntegrationConnectionGrantEntity entity) =>
        new(
            entity.OrganizationId, entity.GrantId, entity.ConnectionId, entity.GranteeType,
            entity.GranteeId, entity.OperationsJson, entity.Status, entity.Version,
            ParseTimestamp(entity.CreatedAt), ParseTimestamp(entity.UpdatedAt));

    private static IntegrationEndpointRecord ToRecord(IntegrationInboundEndpointEntity entity) =>
        new(
            entity.OrganizationId, entity.EndpointId, entity.ConnectionId, entity.Name,
            entity.MappingType, entity.MappingConfigJson, entity.Status, entity.MaxBodyBytes,
            entity.RateLimitPerMinute, entity.ReplayWindowSeconds, entity.Version,
            ParseTimestamp(entity.CreatedAt), ParseTimestamp(entity.UpdatedAt));

    private static IntegrationReceiptRecord ToRecord(IntegrationInboundReceiptEntity entity) =>
        new(
            entity.OrganizationId, entity.ReceiptId, entity.EndpointId, entity.ConnectionId,
            entity.ProviderEventId, entity.Status, entity.ReasonCode, entity.DedupeKey,
            entity.PayloadHash, checked((int)entity.PayloadBytes), ParseTimestamp(entity.ReceivedAt));

    private static IntegrationActionRecord ToRecord(IntegrationActionOutboxEntity entity) =>
        new(
            entity.OrganizationId, entity.ActionId, entity.ConnectionId, entity.Operation,
            entity.RuleId, entity.SourceEventId, entity.SourceType, entity.SourceId,
            entity.TargetJson, entity.RequestJson, entity.IdempotencyKey, entity.Status,
            entity.Attempts, entity.TimeoutSeconds, entity.LeaseOwner,
            entity.LeaseExpiresAt is null ? null : ParseTimestamp(entity.LeaseExpiresAt),
            entity.NextAttemptAt is null ? null : ParseTimestamp(entity.NextAttemptAt),
            entity.LastErrorCode, entity.LastError, entity.ExternalId,
            entity.ExternalFreshnessAt is null ? null : ParseTimestamp(entity.ExternalFreshnessAt),
            entity.ResponseJson, entity.ExceptionWorkItemId,
            ParseTimestamp(entity.CreatedAt), ParseTimestamp(entity.UpdatedAt),
            entity.CompletedAt is null ? null : ParseTimestamp(entity.CompletedAt));

    private static IntegrationActionExceptionRecord ToRecord(IntegrationActionExceptionEntity entity) =>
        new(
            entity.OrganizationId, entity.ExceptionId, entity.ActionId, entity.ConnectionId,
            entity.WorkItemId, entity.Status, entity.ReasonCode, entity.Detail,
            entity.ResolutionNote, ParseTimestamp(entity.CreatedAt),
            ParseTimestamp(entity.UpdatedAt),
            entity.ResolvedAt is null ? null : ParseTimestamp(entity.ResolvedAt));

    private static bool IsUniqueViolation(DbUpdateException exception) =>
        exception.GetBaseException().Message.Contains(
            "UNIQUE constraint failed", StringComparison.OrdinalIgnoreCase);

    private static void RequireOrganization(string organizationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(organizationId);
        if (organizationId.Length > 128)
        {
            throw new ArgumentException("organizationId is too long.", nameof(organizationId));
        }
    }

    private static void RequireIdentifier(string? value, string name)
    {
        if (!OperationsDefinitionValidator.IsSafeToken(value, 200))
        {
            throw new OperationsValidationException($"{name} must be a safe identifier.");
        }
    }

    private static void RequireEventReference(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > 128
            || value.Any(character =>
                !(char.IsAsciiLetterOrDigit(character)
                    || character is '.' or '_' or '-' or ':')))
        {
            throw new OperationsValidationException($"{name} is invalid.");
        }
    }

    private static void RequireEventKey(string value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > 256
            || value.Any(character =>
                !(char.IsAsciiLetterOrDigit(character)
                    || character is '.' or '_' or '-' or ':')))
        {
            throw new OperationsValidationException("eventKey is invalid.");
        }
    }

    private static async Task EnforceInboundRateLimitAsync(
        OperationsDbContext context,
        string organizationId,
        string endpointId,
        DateTimeOffset now,
        int? rateLimitPerMinute,
        CancellationToken cancellationToken)
    {
        if (rateLimitPerMinute is null)
        {
            return;
        }

        var sinceText = Timestamp(now.AddMinutes(-1));
        var receivedAt = await context.IntegrationInboundReceipts
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.EndpointId == endpointId)
            .Select(item => item.ReceivedAt)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (receivedAt.Count(value =>
                string.Compare(value, sinceText, StringComparison.Ordinal) >= 0)
            >= rateLimitPerMinute.Value)
        {
            throw new OperationsRateLimitedException();
        }
    }

    private static string Timestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseTimestamp(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
