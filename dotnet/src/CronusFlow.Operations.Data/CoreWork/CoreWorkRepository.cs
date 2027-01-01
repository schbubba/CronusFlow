using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Operations.Data;

/// <summary>EF Core repository for Operations work items, commitments, teams and queues.</summary>
internal sealed partial class CoreWorkRepository
{
    private readonly string _databasePath;
    private readonly TrustedDataScopeSource _trustedScopes;
    private readonly object _gate = new();

    public CoreWorkRepository(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _databasePath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
        _trustedScopes = OperationsModuleDatabase.CreateHostTrustedScopeSource();
    }

    private OperationsDbContext Open(string organizationId)
    {
        var context = OperationsModuleDatabase.CreateDbContext(_databasePath);
        context.UseScope(DataScope.ForOrganization(organizationId));
        return context;
    }

    private OperationsDbContext OpenTrusted(string purpose = "background-worker")
    {
        var context = OperationsModuleDatabase.CreateDbContext(_databasePath);
        context.UseScope(_trustedScopes.CreateScope(purpose));
        return context;
    }

    private static string Timestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseTimestamp(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static DateTimeOffset? ParseNullableTimestamp(string? value) =>
        value is null ? null : ParseTimestamp(value);

    private static string? Timestamp(DateTimeOffset? value) =>
        value is null ? null : Timestamp(value.Value);

    private static void RequireOrganization(string organizationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(organizationId);
        if (organizationId.Length > 128)
        {
            throw new ArgumentException("organizationId is too long.", nameof(organizationId));
        }
    }

    private static string? OptionalText(string? value, int maxLength, string name)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (text.Length > maxLength || text.Contains('\0'))
        {
            throw new OperationsValidationException($"{name} must be at most {maxLength} characters.");
        }

        return text;
    }

    private static string? OptionalIdentifier(string? value, string name)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (!OperationsDefinitionValidator.IsSafeToken(text, 128))
        {
            throw new OperationsValidationException($"{name} must be a safe identifier.");
        }

        return text;
    }

    private static void RequireIdentifier(string? value, string name)
    {
        if (!OperationsDefinitionValidator.IsSafeToken(value, 200))
        {
            throw new OperationsValidationException($"{name} must be a safe identifier.");
        }
    }

    private static string RequireSafeToken(string? value, string name, int maxLength)
    {
        var text = value?.Trim() ?? string.Empty;
        if (!OperationsDefinitionValidator.IsSafeToken(text, maxLength))
        {
            throw new OperationsValidationException($"{name} must be a safe identifier.");
        }

        return text;
    }

    private static void EnsureExpectedUpdatedAt(DateTimeOffset current, DateTimeOffset? expected)
    {
        if (expected is not null && current != expected.Value)
        {
            throw new OperationsPreconditionFailedException(
                "The resource changed since it was read. Reload and try again.");
        }
    }

    private static void RequirePage(int limit, int offset)
    {
        if (limit is < 1 or > 500)
        {
            throw new OperationsValidationException("limit must be between 1 and 500.");
        }

        if (offset < 0)
        {
            throw new OperationsValidationException("offset must be zero or greater.");
        }
    }

    private static Dictionary<string, object?> ParseMetadata(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, object?>>(json, OperationsJson.Options) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static void SaveChanges(OperationsDbContext context)
    {
        try
        {
            context.SaveChanges();
        }
        catch (DbUpdateException exception)
        {
            throw TranslateUpdateException(exception);
        }
    }

    private static Exception TranslateUpdateException(DbUpdateException exception)
    {
        var text = exception.InnerException?.Message ?? exception.Message;
        if (text.Contains("UNIQUE constraint failed", StringComparison.OrdinalIgnoreCase))
        {
            return new OperationsConflictException("The operation conflicts with existing data.");
        }

        return new OperationsConflictException("The database constraint rejected the operation.");
    }

    private static string InsertTimeline(
        OperationsDbContext context,
        string organizationId,
        string? operationId,
        string entityType,
        string entityId,
        string eventType,
        OperationsActor actor,
        string summaryCode,
        object metadata,
        DateTimeOffset now,
        string? businessEventKey = null,
        string? businessSubjectType = null,
        string? businessSubjectId = null,
        string? businessSource = null,
        object? businessPayload = null,
        bool writeBusinessEvent = true)
    {
        var timelineId = OperationsIds.NewTimelineEntry();
        var metadataJson = JsonSerializer.Serialize(metadata, OperationsJson.Options);
        context.OperationTimelines.Add(new OperationTimelineEntity
        {
            TimelineId = timelineId,
            OrganizationId = organizationId,
            OperationId = operationId,
            EntityType = entityType,
            EntityId = entityId,
            EventType = eventType,
            ActorType = actor.Type,
            ActorId = actor.Id,
            SummaryCode = summaryCode,
            MetadataJson = metadataJson,
            OccurredAt = Timestamp(now),
        });

        if (writeBusinessEvent && BusinessEventTypes.IsValid(eventType))
        {
            var source = businessSource
                ?? (eventType.StartsWith("run.", StringComparison.Ordinal)
                    ? BusinessEventSources.Run
                    : BusinessEventSources.Internal);
            var payloadJson = businessPayload is null
                ? metadataJson
                : JsonSerializer.Serialize(businessPayload, OperationsJson.Options);
            InsertBusinessEvent(
                context,
                organizationId,
                eventType,
                businessSubjectType ?? entityType,
                businessSubjectId ?? entityId,
                source,
                ExtractCorrelationId(metadataJson),
                businessEventKey ?? $"cmd:{timelineId}:0:{eventType}",
                payloadJson,
                now);
        }

        return timelineId;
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
        DateTimeOffset occurredAt,
        DateTimeOffset? createdAt = null,
        bool countDuplicates = true)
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

        BusinessEventPayloadValidator.Validate(payloadJson);
        var existing = context.BusinessEvents
            .AsNoTracking()
            .Any(item => item.OrganizationId == organizationId && item.EventKey == eventKey);
        if (!existing)
        {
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
                CreatedAt = Timestamp(createdAt ?? DateTimeOffset.UtcNow),
            });
            return eventId;
        }

        if (!countDuplicates)
        {
            return null;
        }

        var recordedAt = Timestamp(createdAt ?? DateTimeOffset.UtcNow);
        var duplicate = context.BusinessEventDuplicates
            .SingleOrDefault(item => item.OrganizationId == organizationId && item.EventKey == eventKey);
        if (duplicate is null)
        {
            context.BusinessEventDuplicates.Add(new BusinessEventDuplicateEntity
            {
                OrganizationId = organizationId,
                EventKey = eventKey,
                EventType = eventType,
                DuplicateCount = 1,
                FirstDuplicateAt = recordedAt,
                LastDuplicateAt = recordedAt,
            });
        }
        else
        {
            duplicate.DuplicateCount++;
            duplicate.LastDuplicateAt = recordedAt;
        }

        return null;
    }

    private static void DeleteTimeline(
        OperationsDbContext context,
        string organizationId,
        string timelineId)
    {
        var timeline = context.OperationTimelines
            .SingleOrDefault(item => item.OrganizationId == organizationId && item.TimelineId == timelineId);
        if (timeline is null)
        {
            return;
        }

        context.OperationTimelines.Remove(timeline);
        if (BusinessEventTypes.IsValid(timeline.EventType))
        {
            var key = $"cmd:{timelineId}:0:{timeline.EventType}";
            var business = context.BusinessEvents
                .SingleOrDefault(item => item.OrganizationId == organizationId && item.EventKey == key);
            if (business is not null)
            {
                context.BusinessEventMaintenances.Add(new BusinessEventMaintenanceEntity { Singleton = 1 });
                context.SaveChanges();
                context.BusinessEvents.Remove(business);
                context.SaveChanges();
                var maintenance = context.BusinessEventMaintenances.SingleOrDefault();
                if (maintenance is not null)
                {
                    context.BusinessEventMaintenances.Remove(maintenance);
                }
            }
        }
    }

    private static string? ExtractCorrelationId(string metadataJson)
    {
        try
        {
            using var document = JsonDocument.Parse(metadataJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            foreach (var name in new[] { "correlationId", "requestKey", "outboxId" })
            {
                if (document.RootElement.TryGetProperty(name, out var value)
                    && value.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(value.GetString()))
                {
                    return value.GetString();
                }
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    private static void DeleteWorkItemEvent(OperationsDbContext context, string organizationId, string eventId)
    {
        var item = context.WorkItemEvents
            .SingleOrDefault(row => row.OrganizationId == organizationId && row.EventId == eventId);
        if (item is not null)
        {
            context.WorkItemEvents.Remove(item);
        }
    }
}
