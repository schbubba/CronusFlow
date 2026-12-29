using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StoryForge.Data;

namespace StoryForge.Operations.Data;

internal sealed partial class AutomationOutboxRepository
{
    private readonly string _databasePath;
    private readonly TrustedDataScopeSource _trustedScopes;

    public AutomationOutboxRepository(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _databasePath = Path.GetFullPath(databasePath);
        _trustedScopes = OperationsModuleDatabase.CreateHostTrustedScopeSource();
    }

    public string DatabasePath => _databasePath;

    private OperationsDbContext CreateOrgContext(string organizationId)
    {
        var context = OperationsModuleDatabase.CreateDbContext(_databasePath);
        context.UseScope(_trustedScopes.CreateScope("background-worker", organizationId));
        return context;
    }

    private OperationsDbContext CreateTrustedContext()
    {
        var context = OperationsModuleDatabase.CreateDbContext(_databasePath);
        context.UseScope(_trustedScopes.CreateScope("background-worker"));
        return context;
    }

    private static string Timestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseTimestamp(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static DateTimeOffset? ParseNullableTimestamp(string? value) =>
        value is null ? null : ParseTimestamp(value);

    private static void RequireOrganization(string? organizationId)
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

    private static string RequireSafeToken(string? value, string name, int maxLength = 128)
    {
        var text = value?.Trim();
        if (!OperationsDefinitionValidator.IsSafeToken(text, maxLength))
        {
            throw new OperationsValidationException($"{name} must be a safe identifier.");
        }

        return text!;
    }

    private static void RequireState(string? value, string name)
    {
        if (!OperationsDefinitionValidator.IsSafeToken(value, 64))
        {
            throw new OperationsValidationException($"{name} must be a safe state identifier.");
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

    private static string NormalizeActorType(string? actorType)
    {
        var value = actorType?.Trim();
        if (value is not ("human" or "service"))
        {
            throw new OperationsValidationException("actorType must be human or service.");
        }

        return value;
    }

    private static string RequireRunToken(string? value, string name)
    {
        var text = value?.Trim();
        if (!OperationsDefinitionValidator.IsSafeToken(text, 200))
        {
            throw new OperationsValidationException(
                $"{name} is required and must be a safe identifier.");
        }

        return text!;
    }

    private static string RequireRunRequestKey(string value)
    {
        var text = value.Trim();
        if (!OperationsDefinitionValidator.IsSafeToken(text, 128))
        {
            throw new OperationsValidationException(
                "requestKey must be a bounded safe identifier.");
        }

        return text;
    }

    private static string RequireRunText(string? value, string name, int maxLength)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > maxLength || text.Contains('\0'))
        {
            throw new OperationsValidationException(
                $"{name} is required and must be at most {maxLength} characters.");
        }

        return text;
    }

    private static string? NormalizeRunJson(string? json, string name, bool allowNull)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            if (allowNull)
            {
                return null;
            }

            throw new OperationsValidationException($"{name} must be a JSON object.");
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new OperationsValidationException($"{name} must be a JSON object.");
            }

            return document.RootElement.GetRawText();
        }
        catch (JsonException)
        {
            throw new OperationsValidationException($"{name} must be valid JSON.");
        }
    }

    private static (DateTimeOffset? Due, DateTimeOffset? Start, DateTimeOffset? End)
        NormalizeCommitmentDue(
            DateTimeOffset? dueAt,
            DateTimeOffset? serviceWindowStart,
            DateTimeOffset? serviceWindowEnd)
    {
        var hasDue = dueAt is not null;
        var hasStart = serviceWindowStart is not null;
        var hasEnd = serviceWindowEnd is not null;
        if (hasDue && (hasStart || hasEnd))
        {
            throw new OperationsValidationException(
                "Provide dueAt or a service window, not both.");
        }

        if (!hasDue && (!hasStart || !hasEnd))
        {
            throw new OperationsValidationException(
                "Provide dueAt or both serviceWindowStart and serviceWindowEnd.");
        }

        if (hasStart && hasEnd && serviceWindowEnd!.Value <= serviceWindowStart!.Value)
        {
            throw new OperationsValidationException(
                "serviceWindowEnd must be later than serviceWindowStart.");
        }

        return (
            dueAt?.ToUniversalTime(),
            serviceWindowStart?.ToUniversalTime(),
            serviceWindowEnd?.ToUniversalTime());
    }

    private static string RequireTimeZone(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return OperationsTimeZones.Default;
        }

        return OperationsTimeZones.RequireIana(value);
    }

    private static string RequireReportField(JsonElement fields, string key)
    {
        var value = PlannedString(fields, key);
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new OperationsValidationException("action.invalid-fields");
        }

        return value;
    }

    private static int RequireReportInteger(JsonElement fields, string key)
    {
        if (fields.ValueKind != JsonValueKind.Object
            || !fields.TryGetProperty(key, out var value)
            || value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt32(out var number)
            || number <= 0)
        {
            throw new OperationsValidationException("action.invalid-fields");
        }

        return number;
    }

    private static string RequiredString(JsonElement obj, string key)
    {
        if (obj.ValueKind == JsonValueKind.Object
            && obj.TryGetProperty(key, out var value)
            && value.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(value.GetString()))
        {
            return value.GetString()!;
        }

        throw new OperationsValidationException("action.invalid-fields");
    }

    private static string? PlannedString(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object
            && obj.TryGetProperty(key, out var value)
            && value.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(value.GetString())
                ? value.GetString()!.Trim()
                : null;

    private static string? ResultString(JsonElement obj, string key) =>
        PlannedString(obj, key);

    private static int PlannedInteger(
        JsonElement obj,
        string key,
        int defaultValue,
        int minimum,
        int maximum)
    {
        if (obj.ValueKind != JsonValueKind.Object
            || !obj.TryGetProperty(key, out var value)
            || value.ValueKind == JsonValueKind.Null)
        {
            return defaultValue;
        }

        if (value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt32(out var number)
            || number < minimum
            || number > maximum)
        {
            throw new OperationsValidationException("action.invalid-fields");
        }

        return number;
    }

    private static DateTimeOffset? PlannedTimestamp(JsonElement obj, string key)
    {
        var value = PlannedString(obj, key);
        if (value is null)
        {
            return null;
        }

        return DateTimeOffset.TryParse(
            value,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed
            : throw new OperationsValidationException("action.invalid-fields");
    }

    private static string NormalizeKind(string? value)
    {
        var kind = string.IsNullOrWhiteSpace(value)
            ? "task"
            : value.Trim().ToLowerInvariant();
        if (!OperationsDefinitionValidator.IsSafeToken(kind, 64))
        {
            throw new OperationsValidationException("kind must be a safe identifier.");
        }

        return kind;
    }

    private static string NormalizeWorkItemPriority(string? value)
    {
        var priority = string.IsNullOrWhiteSpace(value)
            ? WorkItemPriorities.Normal
            : value.Trim().ToLowerInvariant();
        if (!WorkItemPriorities.IsValid(priority))
        {
            throw new OperationsValidationException(
                "priority must be low, normal, high or urgent.");
        }

        return priority;
    }

    private static string NormalizeRequiredWorkItemStatus(string? value, string name)
    {
        var status = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!WorkItemStates.IsValid(status))
        {
            throw new OperationsValidationException(
                $"{name} must be open, assigned, in_progress, blocked, waiting_for_decision, done or cancelled.");
        }

        return status;
    }

    private static string NormalizeAssigneeType(string? value)
    {
        var type = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!WorkItemAssigneeTypes.IsValid(type))
        {
            throw new OperationsValidationException(
                "assigneeType must be person, team or queue.");
        }

        return type;
    }

    private static string RequireAssigneeId(string? value) =>
        RequireSafeToken(value, "assigneeId", 200);

    private static string RequireWorkItemTitle(string? value)
    {
        var title = value?.Trim() ?? string.Empty;
        if (title.Length == 0 || title.Length > 200 || title.Contains('\0'))
        {
            throw new OperationsValidationException(
                "title is required and must be at most 200 characters.");
        }

        return title;
    }

    private static string RequirePartyName(string? value)
    {
        var name = value?.Trim() ?? string.Empty;
        if (name.Length == 0 || name.Length > 200 || name.Contains('\0'))
        {
            throw new OperationsValidationException("displayName is required.");
        }

        return name;
    }

    private static string RequirePartyKind(string? value)
    {
        var kind = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!PartyKinds.IsValid(kind))
        {
            throw new OperationsValidationException("kind must be person or organization.");
        }

        return kind;
    }

    private static string RequireSavedViewName(string? value)
    {
        var name = value?.Trim();
        if (string.IsNullOrWhiteSpace(name) || name.Length > 120 || name.Any(char.IsControl))
        {
            throw new OperationsValidationException(
                "name is required and must be at most 120 characters.");
        }

        return name;
    }

    private static string RequireSavedViewType(string? value)
    {
        var type = value?.Trim().ToLowerInvariant();
        if (!SavedViewTypes.IsValid(type))
        {
            throw new OperationsValidationException("viewType is not valid.");
        }

        return type!;
    }

    private static string NormalizeJsonObject(JsonElement? value, string name)
    {
        if (value is null || value.Value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return "{}";
        }

        if (value.Value.ValueKind != JsonValueKind.Object)
        {
            throw new OperationsValidationException($"{name} must be a JSON object.");
        }

        var json = value.Value.GetRawText();
        if (json.Length > 4096)
        {
            throw new OperationsValidationException($"{name} is too large.");
        }

        return json;
    }

    private static string SerializeElement(JsonElement value) => value.GetRawText();

    private static JsonElement ParseJson(string value)
    {
        using var document = JsonDocument.Parse(value);
        return document.RootElement.Clone();
    }

    private static void InsertWorkItemAudit(
        OperationsDbContext context,
        string organizationId,
        string workItemId,
        string? operationId,
        string eventType,
        OperationsActor actor,
        Dictionary<string, object?> metadata,
        DateTimeOffset now,
        object? businessPayload = null,
        bool writeBusinessEvent = true)
    {
        InsertWorkItemEvent(
            context, organizationId, workItemId, operationId, eventType, actor, eventType, metadata, now);
        InsertTimeline(
            context,
            organizationId,
            operationId,
            "work_item",
            workItemId,
            eventType,
            actor,
            eventType,
            metadata,
            now,
            businessPayload: businessPayload,
            writeBusinessEvent: writeBusinessEvent);
    }

    private static string InsertWorkItemEvent(
        OperationsDbContext context,
        string organizationId,
        string workItemId,
        string? operationId,
        string eventType,
        OperationsActor actor,
        string summaryCode,
        object metadata,
        DateTimeOffset now)
    {
        var eventId = OperationsIds.NewWorkItemEvent();
        context.WorkItemEvents.Add(new WorkItemEventEntity
        {
            EventId = eventId,
            OrganizationId = organizationId,
            WorkItemId = workItemId,
            OperationId = operationId,
            EventType = eventType,
            ActorType = actor.Type,
            ActorId = actor.Id,
            SummaryCode = summaryCode,
            MetadataJson = JsonSerializer.Serialize(metadata, OperationsJson.Options),
            OccurredAt = Timestamp(now),
        });
        return eventId;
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

            return null;
        }
        catch (JsonException)
        {
            return null;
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
        DateTimeOffset occurredAt,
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

        RequireEventReference(subjectType, "subjectType");
        RequireEventReference(subjectId, "subjectId");
        RequireEventKey(eventKey);
        if (correlationId is not null && correlationId.Length > 256)
        {
            throw new OperationsValidationException(
                "correlationId is too long for a business event.");
        }

        BusinessEventPayloadValidator.Validate(payloadJson);
        var existing = context.BusinessEvents.Local
                .Any(item => item.OrganizationId == organizationId && item.EventKey == eventKey)
            || context.BusinessEvents
                .AsNoTracking()
                .Any(item => item.OrganizationId == organizationId && item.EventKey == eventKey);
        if (existing)
        {
            if (countDuplicates)
            {
                CountBusinessEventDuplicateIfExists(
                    context, organizationId, eventKey, eventType, DateTimeOffset.UtcNow);
            }

            return null;
        }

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
            CreatedAt = Timestamp(DateTimeOffset.UtcNow),
        });
        return eventId;
    }

    private static void CountBusinessEventDuplicateIfExists(
        OperationsDbContext context,
        string organizationId,
        string eventKey,
        string eventType,
        DateTimeOffset now)
    {
        var exists = context.BusinessEvents
            .AsNoTracking()
            .Any(item => item.OrganizationId == organizationId && item.EventKey == eventKey);
        if (!exists)
        {
            return;
        }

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
            return;
        }

        duplicate.DuplicateCount++;
        duplicate.LastDuplicateAt = Timestamp(now);
    }

    private static DateTimeOffset ResolveReportTriggeredAt(
        OperationsDbContext context,
        string organizationId,
        string ruleRunId,
        DateTimeOffset fallback)
    {
        var run = context.RuleRuns
            .AsNoTracking()
            .SingleOrDefault(item => item.OrganizationId == organizationId && item.RuleRunId == ruleRunId);
        if (run is null)
        {
            return fallback;
        }

        if (run.TriggerId is not null)
        {
            var trigger = context.Triggers
                .AsNoTracking()
                .SingleOrDefault(item => item.OrganizationId == organizationId && item.TriggerId == run.TriggerId);
            if (trigger?.ClaimedScheduledFor is not null)
            {
                return ParseTimestamp(trigger.ClaimedScheduledFor);
            }

            if (trigger?.NextDueAt is not null)
            {
                return ParseTimestamp(trigger.NextDueAt);
            }
        }

        if (run.EventId is not null)
        {
            var businessEvent = context.BusinessEvents
                .AsNoTracking()
                .SingleOrDefault(item => item.OrganizationId == organizationId && item.EventId == run.EventId);
            if (businessEvent is not null)
            {
                return ParseTimestamp(businessEvent.OccurredAt);
            }
        }

        return fallback;
    }
}
