using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Operations.Data;

internal sealed partial class ResourcesRepository
{
    private const int MaxResourceExceptions = 200;
    private const int MaxReservationItems = 16;
    private const int MaxReservationDurationDays = 366;
    private const int MaxAvailabilityRangeDays = 93;
    private const int MaxReservationHoldMinutes = 10080;
    private const int MaxResourceTypeKeyLength = 64;

    private readonly string _databasePath;
    private readonly TrustedDataScopeSource _trustedScopes;
    private readonly object _gate = new();

    public ResourcesRepository(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _databasePath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
        _trustedScopes = OperationsModuleDatabase.CreateHostTrustedScopeSource();
    }

    private OperationsDbContext OrganizationContext(string organizationId)
    {
        var context = OperationsModuleDatabase.CreateDbContext(_databasePath);
        context.UseScope(DataScope.ForOrganization(organizationId));
        return context;
    }

    private OperationsDbContext TrustedContext()
    {
        var context = OperationsModuleDatabase.CreateDbContext(_databasePath);
        context.UseScope(_trustedScopes.CreateScope("background-worker"));
        return context;
    }

    private static DateTimeOffset ParseTimestamp(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static string Timestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset? ParseNullableTimestamp(string? value) =>
        value is null ? null : ParseTimestamp(value);

    private static string? TimestampNullable(DateTimeOffset? value) =>
        value is null ? null : Timestamp(value.Value);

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

    private static string? NormalizeOptionalId(string? value, string name)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        RequireIdentifier(text, name);
        return text;
    }

    private static string? OptionalText(string? value, int maxLength, string name)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (text.Length > maxLength || text.Any(char.IsControl))
        {
            throw new OperationsValidationException(
                $"{name} must be at most {maxLength} characters without control characters.");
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

    private static IReadOnlyList<T> ReadJsonList<T>(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<T>>(json, OperationsJson.Options) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static bool JsonEquals<T>(T left, T right) =>
        string.Equals(
            JsonSerializer.Serialize(left, OperationsJson.Options),
            JsonSerializer.Serialize(right, OperationsJson.Options),
            StringComparison.Ordinal);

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

    private static void InsertBusinessEvent(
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

        BusinessEventPayloadValidator.Validate(payloadJson);
        if (context.BusinessEvents.Any(item =>
                item.OrganizationId == organizationId && item.EventKey == eventKey))
        {
            CountDuplicate(context, organizationId, eventKey, eventType, occurredAt);
            return;
        }

        context.BusinessEvents.Add(new BusinessEventEntity
        {
            EventId = OperationsIds.NewBusinessEvent(),
            OrganizationId = organizationId,
            EventType = eventType,
            SubjectType = subjectType,
            SubjectId = subjectId,
            Source = source,
            CorrelationId = correlationId,
            EventKey = eventKey,
            PayloadJson = payloadJson,
            OccurredAt = Timestamp(occurredAt),
            CreatedAt = Timestamp(DateTimeOffset.UtcNow),
        });
    }

    private static void CountDuplicate(
        OperationsDbContext context,
        string organizationId,
        string eventKey,
        string eventType,
        DateTimeOffset now)
    {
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
                FirstDuplicateAt = Timestamp(now),
                LastDuplicateAt = Timestamp(now),
            });
        }
        else
        {
            duplicate.DuplicateCount += 1;
            duplicate.LastDuplicateAt = Timestamp(now);
        }
    }

    private static string? ExtractCorrelationId(string metadataJson)
    {
        try
        {
            using var document = JsonDocument.Parse(metadataJson);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("correlationId", out var value)
                && value.ValueKind == JsonValueKind.String)
            {
                var text = value.GetString();
                return string.IsNullOrWhiteSpace(text) ? null : text;
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    private static void HandleConstraint(DbUpdateException exception)
    {
        var message = exception.InnerException?.Message ?? exception.Message;
        if (message.Contains("immutable", StringComparison.OrdinalIgnoreCase)
            || message.Contains("append-only", StringComparison.OrdinalIgnoreCase))
        {
            throw new OperationsConflictException(
                "The operation conflicts with immutable or append-only persisted data.");
        }

        throw new OperationsConflictException(
            "The operation conflicts with existing persisted data.");
    }

    private static void SaveChanges(OperationsDbContext context)
    {
        try
        {
            context.SaveChanges();
        }
        catch (DbUpdateException exception)
        {
            HandleConstraint(exception);
        }
    }

    private static Task SaveChangesAsync(OperationsDbContext context, CancellationToken cancellationToken) =>
        context.SaveChangesAsync(cancellationToken);
}
