using System.Globalization;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using StoryForge.Data;

namespace StoryForge.Operations.Data;

internal sealed partial class CoreDefinitionsRepository : ICoreDefinitionsOperationsRepository
{
    private readonly string _databasePath;
    private readonly TrustedDataScopeSource _trustedScopes;
    private readonly object _gate = new();

    public CoreDefinitionsRepository(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _databasePath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(_databasePath)!);
        _trustedScopes = OperationsModuleDatabase.CreateHostTrustedScopeSource();
    }

    public string DatabasePath => _databasePath;

    public int SchemaVersion => OperationsModuleDatabase.LegacySchemaVersion;

    private OperationsDbContext CreateContext(string? organizationId = null, string? trusted = null)
    {
        var context = OperationsModuleDatabase.CreateDbContext(_databasePath);
        if (organizationId is not null)
        {
            context.UseScope(DataScope.ForOrganization(organizationId));
        }
        else
        {
            context.UseScope(_trustedScopes.CreateScope(trusted ?? "recovery"));
        }

        return context;
    }

    private static string Timestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseTimestamp(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static DateTimeOffset? ParseNullableTimestamp(string? value) =>
        value is null ? null : ParseTimestamp(value);

    private static string? TimestampOrNull(DateTimeOffset? value) =>
        value is null ? null : Timestamp(value.Value);

    private static void RequireOrganization(string organizationId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(organizationId);
        if (organizationId.Length > 128)
        {
            throw new ArgumentException("organizationId is too long.", nameof(organizationId));
        }
    }

    private static void RequireScope(string organizationId, string idempotencyKey)
    {
        RequireOrganization(organizationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(idempotencyKey);
        if (idempotencyKey.Length > 128
            || idempotencyKey.Any(character =>
                !(char.IsAsciiLetterOrDigit(character)
                    || character is '.' or '_' or '-' or ':')))
        {
            throw new ArgumentException(
                "idempotencyKey has an unsupported character.",
                nameof(idempotencyKey));
        }
    }

    private static void RequireIdentifier(string? value, string name)
    {
        if (!OperationsDefinitionValidator.IsSafeToken(value, 200))
        {
            throw new OperationsValidationException($"{name} must be a safe identifier.");
        }
    }

    private static void RequireState(string? value, string name)
    {
        if (!OperationsDefinitionValidator.IsSafeToken(value, 64))
        {
            throw new OperationsValidationException($"{name} must be a safe state identifier.");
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

    private static void EnsureExpectedUpdatedAt(DateTimeOffset current, DateTimeOffset? expected)
    {
        if (expected is not null && current != expected.Value)
        {
            throw new OperationsPreconditionFailedException(
                "The resource changed since it was read. Reload and try again.");
        }
    }

    private static string RequireTypeKeyValue(string? value)
    {
        if (!OperationsDefinitionValidator.IsTypeKey(value))
        {
            throw new ArgumentException("typeKey is not a valid definition type key.", nameof(value));
        }

        return value!;
    }

    public void Initialize()
    {
        var directory = Path.GetDirectoryName(_databasePath)!;
        var coordinator = new StoryForgeMigrationCoordinator(
            new StoryForgeDataOptions(StoryForgeDataProvider.Sqlite, directory));
        coordinator.MigrateAsync([OperationsModuleDatabase.CreateDescriptor()], CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult();
    }

    public IReadOnlyList<OperationsMigrationRecord> AppliedMigrations()
    {
        lock (_gate)
        {
            using var context = CreateContext(trusted: "recovery");
            return context.Migrations
                .AsNoTracking()
                .OrderBy(item => item.Version)
                .ToList()
                .Select(item => new OperationsMigrationRecord(item.Version, item.Name, item.AppliedAt))
                .ToArray();
        }
    }

    public bool TryGetIdempotency(
        string organizationId,
        string idempotencyKey,
        out OperationsIdempotencyRecord record)
    {
        RequireScope(organizationId, idempotencyKey);
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            var entity = context.OperationsIdempotencyKeys
                .AsNoTracking()
                .SingleOrDefault(item =>
                    item.OrganizationId == organizationId && item.IdempotencyKey == idempotencyKey);
            if (entity is null)
            {
                record = null!;
                return false;
            }

            record = ToIdempotencyRecord(entity);
            return true;
        }
    }

    public void SaveIdempotency(OperationsIdempotencyRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        RequireScope(record.OrganizationId, record.IdempotencyKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(record.RequestFingerprint);
        ArgumentOutOfRangeException.ThrowIfLessThan(record.ResponseStatus, 100);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(record.ResponseStatus, 599);
        lock (_gate)
        {
            using var context = CreateContext(record.OrganizationId);
            using var transaction = context.Database.BeginTransaction();
            var entity = context.OperationsIdempotencyKeys
                .SingleOrDefault(item =>
                    item.OrganizationId == record.OrganizationId
                    && item.IdempotencyKey == record.IdempotencyKey);
            if (entity is null)
            {
                entity = new OperationsIdempotencyKeyEntity
                {
                    OrganizationId = record.OrganizationId,
                    IdempotencyKey = record.IdempotencyKey,
                };
                context.OperationsIdempotencyKeys.Add(entity);
            }

            entity.RequestFingerprint = record.RequestFingerprint;
            entity.ResponseStatus = record.ResponseStatus;
            entity.ResponseContentType = record.ResponseContentType;
            entity.ResponseLocation = record.ResponseLocation;
            entity.ResponseBody = record.ResponseBody;
            entity.ResourceId = record.ResourceId;
            entity.CreatedAt = Timestamp(record.CreatedAt);
            context.SaveChanges();
            transaction.Commit();
        }
    }

    private static OperationsIdempotencyRecord ToIdempotencyRecord(OperationsIdempotencyKeyEntity entity) =>
        new(
            entity.OrganizationId,
            entity.IdempotencyKey,
            entity.RequestFingerprint,
            entity.ResponseStatus,
            entity.ResponseContentType,
            entity.ResponseLocation,
            entity.ResponseBody,
            entity.ResourceId,
            ParseTimestamp(entity.CreatedAt));

    public int PurgeIdempotencyBefore(string organizationId, DateTimeOffset cutoff)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            var clean = Timestamp(cutoff);
            return context.OperationsIdempotencyKeys
                .Where(item => item.OrganizationId == organizationId && string.Compare(item.CreatedAt, clean) < 0)
                .ExecuteDelete();
        }
    }

    public int PurgeAllIdempotencyBefore(DateTimeOffset cutoff)
    {
        lock (_gate)
        {
            using var context = CreateContext(trusted: "background-worker");
            var clean = Timestamp(cutoff);
            return context.OperationsIdempotencyKeys
                .Where(item => string.Compare(item.CreatedAt, clean) < 0)
                .ExecuteDelete();
        }
    }

    public int PurgeOrganization(string organizationId)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var context = CreateContext(trusted: "organization-purge");
            using var transaction = context.Database.BeginTransaction();
            context.BusinessEventMaintenances.Add(new BusinessEventMaintenanceEntity { Singleton = 1 });
            context.SaveChanges();
            var removed = PurgeTables(context, organizationId);
            context.BusinessEventMaintenances.RemoveRange(context.BusinessEventMaintenances.ToList());
            context.SaveChanges();
            transaction.Commit();
            return removed;
        }
    }

    public int PurgeAllData()
    {
        lock (_gate)
        {
            using var context = CreateContext(trusted: "organization-purge");
            using var transaction = context.Database.BeginTransaction();
            context.BusinessEventMaintenances.Add(new BusinessEventMaintenanceEntity { Singleton = 1 });
            context.SaveChanges();
            var removed = PurgeTables(context, organizationId: null);
            context.BusinessEventMaintenances.RemoveRange(context.BusinessEventMaintenances.ToList());
            context.SaveChanges();
            transaction.Commit();
            return removed;
        }
    }

    private static int PurgeTables(OperationsDbContext context, string? organizationId)
    {
        int Delete<T>(DbSet<T> set) where T : class, IOrganizationScopedEntity =>
            organizationId is null
                ? set.ExecuteDelete()
                : set.Where(item => item.OrganizationId == organizationId).ExecuteDelete();

        var removed = 0;
        removed += Delete(context.OperationsSavedViews);
        removed += Delete(context.IntegrationActionExceptions);
        removed += Delete(context.IntegrationActionOutboxes);
        removed += Delete(context.IntegrationInboundReceipts);
        removed += Delete(context.IntegrationInboundEndpoints);
        removed += Delete(context.IntegrationConnectionGrants);
        removed += Delete(context.IntegrationConnections);
        removed += Delete(context.Reservations);
        removed += Delete(context.ReservationSets);
        removed += Delete(context.Resources);
        removed += Delete(context.ResourceTypes);
        removed += Delete(context.CommitmentBreaches);
        removed += Delete(context.CommitmentRiskPolicies);
        removed += Delete(context.Calendars);
        removed += Delete(context.OrganizationTimeZones);
        removed += Delete(context.OperationsReportOutboxes);
        removed += Delete(context.TriggerFires);
        removed += Delete(context.RuleRunActions);
        removed += Delete(context.RuleRuns);
        removed += Delete(context.RuleEventCursors);
        removed += Delete(context.Triggers);
        removed += Delete(context.RuleVersions);
        removed += Delete(context.Rules);
        removed += Delete(context.AutomationIdentityDesignations);
        removed += Delete(context.BusinessEventDuplicates);
        removed += Delete(context.BusinessEvents);
        removed += Delete(context.OperationsIdempotencyKeys);
        removed += Delete(context.OperationsOutboxes);
        removed += Delete(context.OperationRunInboxes);
        removed += Delete(context.OperationRunStates);
        removed += Delete(context.OperationTypeVersions);
        removed += Delete(context.RecordTypeVersions);
        removed += Delete(context.OperationLinks);
        removed += Delete(context.OperationTimelines);
        removed += Delete(context.Records);
        removed += Delete(context.RecordRelations);
        removed += Delete(context.RecordIndexes);
        removed += Delete(context.Commitments);
        removed += Delete(context.Operations);
        removed += Delete(context.Parties);
        removed += Delete(context.WorkItemDecisions);
        removed += Delete(context.WorkItemEvents);
        removed += Delete(context.WorkItemDependencies);
        removed += Delete(context.WorkItems);
        removed += Delete(context.TeamMembers);
        removed += Delete(context.Teams);
        removed += Delete(context.QueueMembers);
        removed += Delete(context.Queues);
        return removed;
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
            var payload = businessPayload is null
                ? metadataJson
                : JsonSerializer.Serialize(businessPayload, OperationsJson.Options);
            InsertBusinessEvent(
                context,
                organizationId,
                eventType,
                businessSubjectType ?? entityType,
                businessSubjectId ?? entityId,
                businessSource ?? (eventType.StartsWith("run.", StringComparison.Ordinal)
                    ? BusinessEventSources.Run
                    : BusinessEventSources.Internal),
                ExtractCorrelationId(metadataJson),
                businessEventKey ?? $"cmd:{timelineId}:0:{eventType}",
                payload,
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
            throw new OperationsValidationException($"Business event source '{source}' is not valid.");
        }

        RequireEventReference(subjectType, "subjectType");
        RequireEventReference(subjectId, "subjectId");
        RequireEventKey(eventKey);
        if (correlationId is not null && correlationId.Length > 256)
        {
            throw new OperationsValidationException("correlationId is too long for a business event.");
        }

        BusinessEventPayloadValidator.Validate(payloadJson);
        var existing = context.BusinessEvents
            .AsNoTracking()
            .Any(item => item.OrganizationId == organizationId && item.EventKey == eventKey);
        var recordedAt = createdAt ?? DateTimeOffset.UtcNow;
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
                CreatedAt = Timestamp(recordedAt),
            });
            return eventId;
        }

        if (!countDuplicates)
        {
            return null;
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
                FirstDuplicateAt = Timestamp(recordedAt),
                LastDuplicateAt = Timestamp(recordedAt),
            });
        }
        else
        {
            duplicate.DuplicateCount++;
            duplicate.LastDuplicateAt = Timestamp(recordedAt);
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

        var eventType = timeline.EventType;
        context.OperationTimelines.Remove(timeline);
        if (!BusinessEventTypes.IsValid(eventType))
        {
            return;
        }

        context.BusinessEventMaintenances.Add(new BusinessEventMaintenanceEntity { Singleton = 1 });
        var eventKey = $"cmd:{timelineId}:0:{eventType}";
        var businessEvent = context.BusinessEvents
            .SingleOrDefault(item => item.OrganizationId == organizationId && item.EventKey == eventKey);
        if (businessEvent is not null)
        {
            context.BusinessEvents.Remove(businessEvent);
        }

        context.SaveChanges();
        context.BusinessEventMaintenances.RemoveRange(context.BusinessEventMaintenances.ToList());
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

    private static OperationRecord ReadOperation(OperationEntity entity) =>
        new(
            entity.OperationId!,
            entity.OrganizationId,
            entity.OperationTypeKey,
            entity.OperationTypeVersion,
            entity.Title,
            entity.Description,
            entity.State,
            entity.Priority,
            entity.CoordinatorUserId,
            entity.PartyId,
            entity.FieldsJson,
            entity.OutcomeCode,
            entity.CancellationReasonCode,
            ParseTimestamp(entity.CreatedAt),
            ParseTimestamp(entity.UpdatedAt),
            ParseNullableTimestamp(entity.ClosedAt),
            ParseNullableTimestamp(entity.CancelledAt));

    private static OperationRecord? ReadOperationRow(
        OperationsDbContext context,
        string organizationId,
        string operationId)
    {
        var entity = context.Operations
            .AsNoTracking()
            .SingleOrDefault(item => item.OrganizationId == organizationId && item.OperationId == operationId);
        return entity is null ? null : ReadOperation(entity);
    }

    private static bool PartyExists(
        OperationsDbContext context,
        string organizationId,
        string partyId) =>
        context.Parties.AsNoTracking().Any(item =>
            item.OrganizationId == organizationId && item.PartyId == partyId);

    private static RecordRecord? ReadRecordRow(
        OperationsDbContext context,
        string organizationId,
        string recordId)
    {
        var entity = context.Records.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.RecordId == recordId);
        return entity is null ? null : ReadRecord(entity);
    }

    private static RecordRecord ReadRecord(RecordEntity entity) =>
        new(
            entity.RecordId!,
            entity.OrganizationId,
            entity.RecordTypeKey,
            entity.RecordTypeVersion,
            entity.OperationId,
            entity.State,
            entity.FieldsJson,
            entity.OwnerUserId,
            ParseTimestamp(entity.CreatedAt),
            ParseTimestamp(entity.UpdatedAt));
}
