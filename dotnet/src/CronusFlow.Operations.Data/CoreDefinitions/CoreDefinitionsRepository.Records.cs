using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Operations.Data;

internal sealed partial class CoreDefinitionsRepository
{
    private const int MaxRecordIndexFilters = 16;
    private const int MaxIndexFilterValueLength = 20000;

    public RecordCreateResult? CreateRecord(
        string organizationId,
        string operationId,
        string recordTypeKey,
        int? typeVersion,
        string? state,
        System.Text.Json.JsonElement? data,
        IReadOnlyList<RecordRelationInput>? relations,
        string? ownerUserId,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        RequireTypeKeyValue(recordTypeKey);
        var cleanOwner = OptionalIdentifier(ownerUserId, "ownerUserId");
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            using var transaction = context.Database.BeginTransaction();
            if (ReadOperationRow(context, organizationId, operationId) is null)
            {
                return null;
            }

            var definition = GetPublishedRecordTypeVersion(
                context,
                organizationId,
                recordTypeKey,
                typeVersion)
                ?? throw new OperationsValidationException(
                    $"Record type '{recordTypeKey}' has no published version.");
            var initialState = definition.Schema.InitialState;
            if (state is not null)
            {
                RequireState(state, "state");
                if (!definition.Schema.States.Contains(state, StringComparer.Ordinal))
                {
                    throw new OperationsValidationException("state is not declared by the record type.");
                }

                if (state != initialState)
                {
                    throw new OperationsValidationException(
                        "A new record must start in the initial state.");
                }
            }

            var payload = OperationsPayloadValidator.Validate(definition.Schema.Fields, data, "data");
            var relationRecords = ValidateRecordRelations(
                context,
                organizationId,
                definition.Schema,
                relations ?? []);
            var recordId = OperationsIds.NewRecord();
            context.Records.Add(new RecordEntity
            {
                RecordId = recordId,
                OrganizationId = organizationId,
                RecordTypeKey = definition.TypeKey,
                RecordTypeVersion = definition.Version,
                OperationId = operationId,
                State = initialState,
                FieldsJson = payload.Json,
                OwnerUserId = cleanOwner,
                CreatedAt = Timestamp(now),
                UpdatedAt = Timestamp(now),
            });
            AddRelations(context, organizationId, recordId, relationRecords, now);
            AddIndex(context, organizationId, recordId, payload.Index);
            var timelineId = InsertTimeline(
                context,
                organizationId,
                operationId,
                "record",
                recordId,
                "record.created",
                actor,
                "record.created",
                new Dictionary<string, object?>
                {
                    ["recordTypeKey"] = definition.TypeKey,
                    ["recordTypeVersion"] = definition.Version,
                    ["state"] = initialState,
                },
                now);
            context.SaveChanges();
            transaction.Commit();
            var record = new RecordRecord(
                recordId,
                organizationId,
                definition.TypeKey,
                definition.Version,
                operationId,
                initialState,
                payload.Json,
                cleanOwner,
                now,
                now);
            return new RecordCreateResult(
                new RecordSnapshot(record, relationRecords, payload.Index),
                timelineId);
        }
    }

    public RecordSnapshot? GetRecord(string organizationId, string operationId, string recordId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        RequireIdentifier(recordId, "recordId");
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            var entity = context.Records.AsNoTracking().SingleOrDefault(item =>
                item.OrganizationId == organizationId
                && item.OperationId == operationId
                && item.RecordId == recordId);
            if (entity is null)
            {
                return null;
            }

            var record = ReadRecord(entity);
            return new RecordSnapshot(
                record,
                ReadRecordRelations(context, organizationId, recordId),
                ReadRecordIndex(context, organizationId, recordId));
        }
    }

    public IReadOnlyList<RecordSnapshot> ListRecords(
        string organizationId,
        string operationId,
        string? recordTypeKey = null,
        string? state = null,
        int limit = 50,
        int offset = 0,
        IReadOnlyList<OperationsIndexFilter>? indexFilters = null)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        if (recordTypeKey is not null)
        {
            RequireTypeKeyValue(recordTypeKey);
        }

        if (state is not null)
        {
            RequireState(state, "state");
        }

        var normalizedFilters = NormalizeRecordIndexFilters(indexFilters);
        var boundedLimit = Math.Clamp(limit, 1, 200);
        var boundedOffset = Math.Max(offset, 0);
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            var query = context.Records.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId
                    && item.OperationId == operationId
                    && (recordTypeKey == null || item.RecordTypeKey == recordTypeKey)
                    && (state == null || item.State == state));
            foreach (var filter in normalizedFilters)
            {
                var field = filter.FieldName;
                var value = filter.Value;
                var matchingIds = context.RecordIndexes
                    .Where(index => index.OrganizationId == organizationId
                        && index.FieldName == field
                        && index.ValueText == value)
                    .Select(index => index.RecordId);
                query = query.Where(record => matchingIds.Contains(record.RecordId));
            }

            var entities = query
                .OrderByDescending(item => item.UpdatedAt)
                .ThenBy(item => item.RecordId)
                .Skip(boundedOffset)
                .Take(boundedLimit)
                .ToList();
            return entities.Select(entity =>
            {
                var record = ReadRecord(entity);
                return new RecordSnapshot(
                    record,
                    ReadRecordRelations(context, organizationId, record.RecordId),
                    ReadRecordIndex(context, organizationId, record.RecordId));
            }).ToArray();
        }
    }

    public RecordChangeResult? UpdateRecord(
        string organizationId,
        string operationId,
        string recordId,
        System.Text.Json.JsonElement? data,
        string? state,
        IReadOnlyList<RecordRelationInput>? relations,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        RequireIdentifier(recordId, "recordId");
        if (state is not null)
        {
            RequireState(state, "state");
        }

        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var entity = context.Records.SingleOrDefault(item =>
                item.OrganizationId == organizationId
                && item.OperationId == operationId
                && item.RecordId == recordId);
            if (entity is null)
            {
                return null;
            }

            var current = ReadRecord(entity);
            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            var definition = GetRecordTypeVersion(
                context,
                organizationId,
                current.RecordTypeKey,
                current.RecordTypeVersion)
                ?? throw new InvalidOperationException("The record type version is missing.");
            if (definition.State != OperationsDefinitionStates.Published)
            {
                throw new OperationsConflictException(
                    "The record type version is disabled and cannot accept updates.");
            }

            var previousSnapshot = new RecordSnapshot(
                current,
                ReadRecordRelations(context, organizationId, recordId),
                ReadRecordIndex(context, organizationId, recordId));
            var changedFields = new List<string>();
            var fieldsJson = current.FieldsJson;
            IReadOnlyList<OperationsIndexEntry>? nextIndex = null;
            if (data is not null)
            {
                var payload = OperationsPayloadValidator.Validate(definition.Schema.Fields, data, "data");
                if (!OperationsPayloadValidator.JsonEquals(payload.Json, current.FieldsJson))
                {
                    var changedNames = OperationsPayloadValidator.ChangedFieldNames(
                        definition.Schema.Fields,
                        current.FieldsJson,
                        payload.Json);
                    if (changedNames.Count == 0)
                    {
                        changedFields.Add("fields");
                    }
                    else
                    {
                        changedFields.AddRange(changedNames);
                    }

                    fieldsJson = payload.Json;
                    nextIndex = payload.Index;
                }
            }

            var nextState = current.State;
            if (state is not null && state != current.State)
            {
                if (!definition.Schema.States.Contains(state, StringComparer.Ordinal))
                {
                    throw new OperationsValidationException(
                        "state is not declared by the record type.");
                }

                if (!definition.Schema.Transitions.TryGetValue(current.State, out var allowed)
                    || !allowed.Contains(state, StringComparer.Ordinal))
                {
                    throw new OperationsConflictException(
                        $"The record cannot transition from '{current.State}' to '{state}'.");
                }

                nextState = state;
                changedFields.Add("state");
            }

            IReadOnlyList<RecordRelationRecord>? nextRelations = null;
            if (relations is not null)
            {
                nextRelations = ValidateRecordRelations(context, organizationId, definition.Schema, relations);
                if (!RelationSetsEqual(previousSnapshot.Relations, nextRelations))
                {
                    changedFields.Add("relations");
                }
                else
                {
                    nextRelations = null;
                }
            }

            if (changedFields.Count == 0)
            {
                transaction.Commit();
                return new RecordChangeResult(
                    previousSnapshot,
                    previousSnapshot,
                    [],
                    string.Empty,
                    false);
            }

            entity.State = nextState;
            entity.FieldsJson = fieldsJson;
            entity.UpdatedAt = Timestamp(now);
            if (nextIndex is not null)
            {
                context.RecordIndexes
                    .Where(item => item.OrganizationId == organizationId && item.RecordId == recordId)
                    .ExecuteDelete();
                AddIndex(context, organizationId, recordId, nextIndex);
            }

            if (nextRelations is not null)
            {
                context.RecordRelations
                    .Where(item => item.OrganizationId == organizationId && item.RecordId == recordId)
                    .ExecuteDelete();
                AddRelations(context, organizationId, recordId, nextRelations, now);
            }

            var timelineId = InsertTimeline(
                context,
                organizationId,
                operationId,
                "record",
                recordId,
                "record.updated",
                actor,
                "record.updated",
                new Dictionary<string, object?> { ["changedFields"] = changedFields },
                now);
            context.SaveChanges();
            transaction.Commit();
            var updated = current with
            {
                State = nextState,
                FieldsJson = fieldsJson,
                UpdatedAt = now,
            };
            var currentSnapshot = new RecordSnapshot(
                updated,
                nextRelations ?? previousSnapshot.Relations,
                nextIndex ?? previousSnapshot.Index);
            return new RecordChangeResult(
                previousSnapshot,
                currentSnapshot,
                changedFields,
                timelineId,
                true);
        }
    }

    public void RestoreRecord(RecordSnapshot previous, string? timelineId)
    {
        ArgumentNullException.ThrowIfNull(previous);
        var record = previous.Record;
        lock (_gate)
        {
            using var context = CreateContext(record.OrganizationId);
            using var transaction = context.Database.BeginTransaction();
            var entity = context.Records.SingleOrDefault(item =>
                item.OrganizationId == record.OrganizationId && item.RecordId == record.RecordId);
            if (entity is not null)
            {
                entity.RecordTypeKey = record.RecordTypeKey;
                entity.RecordTypeVersion = record.RecordTypeVersion;
                entity.OperationId = record.OperationId;
                entity.State = record.State;
                entity.FieldsJson = record.FieldsJson;
                entity.OwnerUserId = record.OwnerUserId;
                entity.CreatedAt = Timestamp(record.CreatedAt);
                entity.UpdatedAt = Timestamp(record.UpdatedAt);
            }

            context.RecordRelations
                .Where(item => item.OrganizationId == record.OrganizationId && item.RecordId == record.RecordId)
                .ExecuteDelete();
            AddRelations(context, record.OrganizationId, record.RecordId, previous.Relations, record.UpdatedAt);
            context.RecordIndexes
                .Where(item => item.OrganizationId == record.OrganizationId && item.RecordId == record.RecordId)
                .ExecuteDelete();
            AddIndex(context, record.OrganizationId, record.RecordId, previous.Index);
            if (!string.IsNullOrWhiteSpace(timelineId))
            {
                DeleteTimeline(context, record.OrganizationId, timelineId);
                context.SaveChanges();
            }
            else
            {
                context.SaveChanges();
            }

            transaction.Commit();
        }
    }

    private static IReadOnlyList<RecordRelationRecord> ReadRecordRelations(
        OperationsDbContext context,
        string organizationId,
        string recordId) =>
        context.RecordRelations.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && item.RecordId == recordId)
            .OrderBy(item => item.RelationName)
            .ThenBy(item => item.TargetType)
            .ThenBy(item => item.TargetId)
            .ToList()
            .Select(item => new RecordRelationRecord(
                item.RelationName,
                item.TargetType,
                item.TargetId,
                item.TargetTypeKey))
            .ToArray();

    private static IReadOnlyList<OperationsIndexEntry> ReadRecordIndex(
        OperationsDbContext context,
        string organizationId,
        string recordId) =>
        context.RecordIndexes.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && item.RecordId == recordId)
            .OrderBy(item => item.FieldName)
            .ToList()
            .Select(item => new OperationsIndexEntry(item.FieldName, item.ValueText))
            .ToArray();

    private static void AddRelations(
        OperationsDbContext context,
        string organizationId,
        string recordId,
        IReadOnlyList<RecordRelationRecord> relations,
        DateTimeOffset now)
    {
        foreach (var relation in relations)
        {
            context.RecordRelations.Add(new RecordRelationEntity
            {
                OrganizationId = organizationId,
                RecordId = recordId,
                RelationName = relation.RelationName,
                TargetType = relation.TargetType,
                TargetId = relation.TargetId,
                TargetTypeKey = relation.TargetTypeKey,
                CreatedAt = Timestamp(now),
            });
        }
    }

    private static void AddIndex(
        OperationsDbContext context,
        string organizationId,
        string recordId,
        IReadOnlyList<OperationsIndexEntry> index)
    {
        foreach (var entry in index)
        {
            context.RecordIndexes.Add(new RecordIndexEntity
            {
                OrganizationId = organizationId,
                RecordId = recordId,
                FieldName = entry.FieldName,
                ValueText = entry.Value,
            });
        }
    }

    private static IReadOnlyList<OperationsIndexFilter> NormalizeRecordIndexFilters(
        IReadOnlyList<OperationsIndexFilter>? indexFilters)
    {
        if (indexFilters is null || indexFilters.Count == 0)
        {
            return [];
        }

        if (indexFilters.Count > MaxRecordIndexFilters)
        {
            throw new OperationsValidationException(
                $"At most {MaxRecordIndexFilters} indexed field filters are allowed.");
        }

        var seen = new HashSet<string>(StringComparer.Ordinal);
        var normalized = new List<OperationsIndexFilter>();
        foreach (var filter in indexFilters)
        {
            if (filter is null)
            {
                throw new OperationsValidationException("Indexed field filter must not be null.");
            }

            var fieldName = filter.FieldName?.Trim() ?? string.Empty;
            if (!OperationsDefinitionValidator.IsSafeToken(fieldName, 64))
            {
                throw new OperationsValidationException("Indexed field names must be safe identifiers.");
            }

            if (!seen.Add(fieldName))
            {
                throw new OperationsValidationException("Each indexed field can only be filtered once.");
            }

            var value = filter.Value;
            if (value is null)
            {
                throw new OperationsValidationException("Indexed field filter value is required.");
            }

            if (value.Length > MaxIndexFilterValueLength)
            {
                throw new OperationsValidationException("Indexed field filter value is too long.");
            }

            normalized.Add(new OperationsIndexFilter(fieldName, value));
        }

        return normalized;
    }

    private static bool RelationSetsEqual(
        IReadOnlyList<RecordRelationRecord> left,
        IReadOnlyList<RecordRelationRecord> right)
    {
        static string Key(RecordRelationRecord relation) =>
            $"{relation.RelationName}\u001f{relation.TargetType}\u001f{relation.TargetId}";
        return left.Select(Key).OrderBy(value => value, StringComparer.Ordinal)
            .SequenceEqual(
                right.Select(Key).OrderBy(value => value, StringComparer.Ordinal),
                StringComparer.Ordinal);
    }

    private static IReadOnlyList<RecordRelationRecord> ValidateRecordRelations(
        OperationsDbContext context,
        string organizationId,
        RecordTypeDefinitionSchema schema,
        IReadOnlyList<RecordRelationInput> requested)
    {
        if (requested.Count > 64)
        {
            throw new OperationsValidationException("A record can contain at most 64 relations.");
        }

        var definitions = schema.Relations.ToDictionary(relation => relation.Name, StringComparer.Ordinal);
        var values = new List<RecordRelationRecord>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var input in requested)
        {
            if (input is null)
            {
                throw new OperationsValidationException("relations must not contain null entries.");
            }

            var relationName = input.Relation?.Trim() ?? string.Empty;
            if (!definitions.TryGetValue(relationName, out var definition))
            {
                throw new OperationsValidationException(
                    $"Relation '{relationName}' is not declared by the record type.");
            }

            var targetType = input.TargetType?.Trim() ?? string.Empty;
            if (targetType != definition.Target)
            {
                throw new OperationsValidationException(
                    $"Relation '{relationName}' must target {definition.Target}.");
            }

            var targetId = input.TargetId?.Trim() ?? string.Empty;
            if (!OperationsDefinitionValidator.IsSafeToken(targetId, 200))
            {
                throw new OperationsValidationException(
                    $"Relation '{relationName}' requires a safe targetId.");
            }

            string? targetTypeKey = null;
            switch (targetType)
            {
                case "record":
                {
                    var target = ReadRecordRow(context, organizationId, targetId)
                        ?? throw new OperationsValidationException(
                            $"Relation '{relationName}' target record was not found.");
                    if (definition.TargetTypeKey is not null
                        && target.RecordTypeKey != definition.TargetTypeKey)
                    {
                        throw new OperationsValidationException(
                            $"Relation '{relationName}' target record has the wrong type.");
                    }

                    targetTypeKey = target.RecordTypeKey;
                    break;
                }
                case "party":
                    if (!PartyExists(context, organizationId, targetId))
                    {
                        throw new OperationsValidationException(
                            $"Relation '{relationName}' target party was not found.");
                    }

                    break;
                case "operation":
                    if (ReadOperationRow(context, organizationId, targetId) is null)
                    {
                        throw new OperationsValidationException(
                            $"Relation '{relationName}' target operation was not found.");
                    }

                    break;
                case "user":
                case "resource":
                    break;
                default:
                    throw new OperationsValidationException(
                        $"Relation '{relationName}' has an unsupported target type.");
            }

            var key = $"{relationName}\u001f{targetType}\u001f{targetId}";
            if (!seen.Add(key))
            {
                throw new OperationsValidationException("relations contains a duplicate entry.");
            }

            values.Add(new RecordRelationRecord(relationName, targetType, targetId, targetTypeKey));
        }

        foreach (var definition in schema.Relations)
        {
            var count = values.Count(value => value.RelationName == definition.Name);
            if (count > 1 && definition.Cardinality != "many")
            {
                throw new OperationsValidationException(
                    $"Relation '{definition.Name}' allows at most one target.");
            }

            if (definition.Required && count == 0)
            {
                throw new OperationsValidationException($"Relation '{definition.Name}' is required.");
            }
        }

        return values;
    }
}
