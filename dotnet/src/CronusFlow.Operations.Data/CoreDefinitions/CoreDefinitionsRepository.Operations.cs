using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Operations.Data;

internal sealed partial class CoreDefinitionsRepository
{
    public OperationRecord CreateOperation(
        string organizationId,
        string operationTypeKey,
        int? typeVersion,
        string? title,
        string? description,
        string? priority,
        string? coordinatorUserId,
        string? partyId,
        System.Text.Json.JsonElement? fields,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireTypeKeyValue(operationTypeKey);
        var cleanTitle = RequireOperationTitle(title);
        var cleanDescription = OptionalText(description, 2000, "description");
        var cleanPriority = NormalizePriority(priority);
        var cleanCoordinator = OptionalIdentifier(coordinatorUserId, "coordinatorUserId");
        var cleanParty = OptionalIdentifier(partyId, "partyId");
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var definition = GetPublishedOperationTypeVersion(
                context,
                organizationId,
                operationTypeKey,
                typeVersion)
                ?? throw new OperationsValidationException(
                    $"Operation type '{operationTypeKey}' has no published version.");
            if (cleanParty is not null && !PartyExists(context, organizationId, cleanParty))
            {
                throw new OperationsValidationException("partyId was not found in the organization.");
            }

            var payload = OperationsPayloadValidator.Validate(definition.Schema.Fields, fields, "fields");
            var operationId = OperationsIds.NewOperation();
            var state = definition.Schema.InitialState;
            context.Operations.Add(new OperationEntity
            {
                OperationId = operationId,
                OrganizationId = organizationId,
                OperationTypeKey = operationTypeKey,
                OperationTypeVersion = definition.Version,
                Title = cleanTitle,
                Description = cleanDescription,
                State = state,
                Priority = cleanPriority,
                CoordinatorUserId = cleanCoordinator,
                PartyId = cleanParty,
                FieldsJson = payload.Json,
                CreatedAt = Timestamp(now),
                UpdatedAt = Timestamp(now),
            });
            InsertTimeline(
                context,
                organizationId,
                operationId,
                "operation",
                operationId,
                "operation.created",
                actor,
                "operation.created",
                new Dictionary<string, object?>
                {
                    ["operationTypeKey"] = operationTypeKey,
                    ["typeVersion"] = definition.Version,
                    ["state"] = state,
                },
                now);
            context.SaveChanges();
            transaction.Commit();
            return new OperationRecord(
                operationId,
                organizationId,
                operationTypeKey,
                definition.Version,
                cleanTitle,
                cleanDescription,
                state,
                cleanPriority,
                cleanCoordinator,
                cleanParty,
                payload.Json,
                null,
                null,
                now,
                now,
                null,
                null);
        }
    }

    public OperationRecord? GetOperation(string organizationId, string operationId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            return ReadOperationRow(context, organizationId, operationId);
        }
    }

    public IReadOnlyList<OperationRecord> ListOperations(
        string organizationId,
        string? state = null,
        string? operationTypeKey = null,
        int limit = 50,
        int offset = 0)
    {
        RequireOrganization(organizationId);
        if (state is not null)
        {
            RequireState(state, "state");
        }

        if (operationTypeKey is not null)
        {
            RequireTypeKeyValue(operationTypeKey);
        }

        var boundedLimit = Math.Clamp(limit, 1, 200);
        var boundedOffset = Math.Max(offset, 0);
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            return context.Operations.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId
                    && (state == null || item.State == state)
                    && (operationTypeKey == null || item.OperationTypeKey == operationTypeKey))
                .OrderByDescending(item => item.UpdatedAt)
                .ThenBy(item => item.OperationId)
                .Skip(boundedOffset)
                .Take(boundedLimit)
                .ToList()
                .Select(ReadOperation)
                .ToArray();
        }
    }

    public OperationChangeResult? UpdateOperation(
        string organizationId,
        string operationId,
        OperationUpdateInput input,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        ArgumentNullException.ThrowIfNull(input);
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var entity = context.Operations.SingleOrDefault(item =>
                item.OrganizationId == organizationId && item.OperationId == operationId);
            if (entity is null)
            {
                return null;
            }

            var current = ReadOperation(entity);
            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            if (OperationPriorities.IsTerminal(current.State))
            {
                throw new OperationsConflictException("A closed or cancelled operation cannot be updated.");
            }

            var definition = GetOperationTypeVersion(
                context,
                organizationId,
                current.OperationTypeKey,
                current.OperationTypeVersion)
                ?? throw new InvalidOperationException("The operation definition version is missing.");
            var changedFields = new List<string>();
            var title = current.Title;
            if (input.Title is not null)
            {
                var value = RequireOperationTitle(input.Title);
                if (value != title)
                {
                    title = value;
                    changedFields.Add("title");
                }
            }

            var description = current.Description;
            if (input.Description is not null)
            {
                var value = OptionalText(input.Description, 2000, "description");
                if (value != description)
                {
                    description = value;
                    changedFields.Add("description");
                }
            }

            var priority = current.Priority;
            if (input.Priority is not null)
            {
                var value = NormalizePriority(input.Priority);
                if (value != priority)
                {
                    priority = value;
                    changedFields.Add("priority");
                }
            }

            var coordinator = current.CoordinatorUserId;
            if (input.CoordinatorUserId is not null)
            {
                var value = OptionalIdentifier(input.CoordinatorUserId, "coordinatorUserId");
                if (value != coordinator)
                {
                    coordinator = value;
                    changedFields.Add("coordinatorUserId");
                }
            }

            var party = current.PartyId;
            if (input.PartyId is not null)
            {
                var value = OptionalIdentifier(input.PartyId, "partyId");
                if (value is not null && !PartyExists(context, organizationId, value))
                {
                    throw new OperationsValidationException("partyId was not found in the organization.");
                }

                if (value != party)
                {
                    party = value;
                    changedFields.Add("partyId");
                }
            }

            var fieldsJson = current.FieldsJson;
            if (input.Fields is not null)
            {
                var payload = OperationsPayloadValidator.Validate(definition.Schema.Fields, input.Fields, "fields");
                if (!OperationsPayloadValidator.JsonEquals(payload.Json, current.FieldsJson))
                {
                    fieldsJson = payload.Json;
                    changedFields.Add("fields");
                }
            }

            if (changedFields.Count == 0)
            {
                transaction.Commit();
                return new OperationChangeResult(
                    current, current, [], current.State, current.State, null, false);
            }

            entity.Title = title;
            entity.Description = description;
            entity.Priority = priority;
            entity.CoordinatorUserId = coordinator;
            entity.PartyId = party;
            entity.FieldsJson = fieldsJson;
            entity.UpdatedAt = Timestamp(now);
            var timelineId = InsertTimeline(
                context,
                organizationId,
                operationId,
                "operation",
                operationId,
                "operation.updated",
                actor,
                "operation.updated",
                new Dictionary<string, object?> { ["changedFields"] = changedFields },
                now);
            context.SaveChanges();
            transaction.Commit();
            var updated = current with
            {
                Title = title,
                Description = description,
                Priority = priority,
                CoordinatorUserId = coordinator,
                PartyId = party,
                FieldsJson = fieldsJson,
                UpdatedAt = now,
            };
            return new OperationChangeResult(
                current, updated, changedFields, current.State, current.State, timelineId, true);
        }
    }

    public OperationChangeResult? TransitionOperation(
        string organizationId,
        string operationId,
        string? targetState,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        var target = targetState?.Trim() ?? string.Empty;
        if (!OperationsDefinitionValidator.IsSafeToken(target, 64))
        {
            throw new OperationsValidationException("state is required and must be a safe identifier.");
        }

        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var entity = context.Operations.SingleOrDefault(item =>
                item.OrganizationId == organizationId && item.OperationId == operationId);
            if (entity is null)
            {
                return null;
            }

            var current = ReadOperation(entity);
            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            if (OperationPriorities.IsTerminal(current.State))
            {
                throw new OperationsConflictException("A closed or cancelled operation cannot transition.");
            }

            if (target is OperationStates.Closed or OperationStates.Cancelled)
            {
                throw new OperationsConflictException(
                    "Use the close or cancel route to close or cancel an operation.");
            }

            var definition = GetOperationTypeVersion(
                context,
                organizationId,
                current.OperationTypeKey,
                current.OperationTypeVersion)
                ?? throw new InvalidOperationException("The operation definition version is missing.");
            if (!definition.Schema.States.Contains(target, StringComparer.Ordinal))
            {
                throw new OperationsValidationException("state is not declared by the operation type.");
            }

            if (!definition.Schema.Transitions.TryGetValue(current.State, out var allowed)
                || !allowed.Contains(target, StringComparer.Ordinal))
            {
                throw new OperationsConflictException(
                    $"The operation cannot transition from '{current.State}' to '{target}'.");
            }

            entity.State = target;
            entity.UpdatedAt = Timestamp(now);
            var timelineId = InsertTimeline(
                context,
                organizationId,
                operationId,
                "operation",
                operationId,
                "operation.state_changed",
                actor,
                "operation.updated",
                new Dictionary<string, object?>
                {
                    ["priorState"] = current.State,
                    ["newState"] = target,
                },
                now);
            context.SaveChanges();
            transaction.Commit();
            var updated = current with { State = target, UpdatedAt = now };
            return new OperationChangeResult(
                current, updated, ["state"], current.State, target, timelineId, true);
        }
    }

    public OperationChangeResult? CloseOperation(
        string organizationId,
        string operationId,
        string? outcomeCode,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        var outcome = OperationsDefinitionValidator.OptionalSafeToken(outcomeCode, "outcomeCode");
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var entity = context.Operations.SingleOrDefault(item =>
                item.OrganizationId == organizationId && item.OperationId == operationId);
            if (entity is null)
            {
                return null;
            }

            var current = ReadOperation(entity);
            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            if (OperationPriorities.IsTerminal(current.State))
            {
                throw new OperationsConflictException("The operation is already closed or cancelled.");
            }

            var definition = GetOperationTypeVersion(
                context,
                organizationId,
                current.OperationTypeKey,
                current.OperationTypeVersion)
                ?? throw new InvalidOperationException("The operation definition version is missing.");
            if (!definition.Schema.States.Contains(OperationStates.Closed, StringComparer.Ordinal)
                || !definition.Schema.Transitions.TryGetValue(current.State, out var allowed)
                || !allowed.Contains(OperationStates.Closed, StringComparer.Ordinal))
            {
                throw new OperationsConflictException(
                    $"The operation cannot close from state '{current.State}'.");
            }

            entity.State = OperationStates.Closed;
            entity.OutcomeCode = outcome;
            entity.ClosedAt = Timestamp(now);
            entity.UpdatedAt = Timestamp(now);
            var metadata = new Dictionary<string, object?>
            {
                ["priorState"] = current.State,
                ["state"] = OperationStates.Closed,
            };
            if (outcome is not null)
            {
                metadata["outcomeCode"] = outcome;
            }

            var timelineId = InsertTimeline(
                context,
                organizationId,
                operationId,
                "operation",
                operationId,
                "operation.closed",
                actor,
                "operation.closed",
                metadata,
                now);
            context.SaveChanges();
            transaction.Commit();
            var updated = current with
            {
                State = OperationStates.Closed,
                OutcomeCode = outcome,
                ClosedAt = now,
                UpdatedAt = now,
            };
            return new OperationChangeResult(
                current,
                updated,
                outcome is null ? ["state"] : ["state", "outcomeCode"],
                current.State,
                OperationStates.Closed,
                timelineId,
                true);
        }
    }

    public OperationChangeResult? CancelOperation(
        string organizationId,
        string operationId,
        string? reasonCode,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        var reason = reasonCode?.Trim();
        if (!OperationsDefinitionValidator.IsSafeToken(reason, 64))
        {
            throw new OperationsValidationException("reasonCode is required and must be a safe identifier.");
        }

        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var entity = context.Operations.SingleOrDefault(item =>
                item.OrganizationId == organizationId && item.OperationId == operationId);
            if (entity is null)
            {
                return null;
            }

            var current = ReadOperation(entity);
            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            if (OperationPriorities.IsTerminal(current.State))
            {
                throw new OperationsConflictException("The operation is already closed or cancelled.");
            }

            var definition = GetOperationTypeVersion(
                context,
                organizationId,
                current.OperationTypeKey,
                current.OperationTypeVersion)
                ?? throw new InvalidOperationException("The operation definition version is missing.");
            if (!definition.Schema.States.Contains(OperationStates.Cancelled, StringComparer.Ordinal)
                || !definition.Schema.Transitions.TryGetValue(current.State, out var allowed)
                || !allowed.Contains(OperationStates.Cancelled, StringComparer.Ordinal))
            {
                throw new OperationsConflictException(
                    $"The operation cannot cancel from state '{current.State}'.");
            }

            entity.State = OperationStates.Cancelled;
            entity.CancellationReasonCode = reason;
            entity.CancelledAt = Timestamp(now);
            entity.UpdatedAt = Timestamp(now);
            var timelineId = InsertTimeline(
                context,
                organizationId,
                operationId,
                "operation",
                operationId,
                "operation.cancelled",
                actor,
                "operation.cancelled",
                new Dictionary<string, object?>
                {
                    ["priorState"] = current.State,
                    ["reasonCode"] = reason,
                },
                now);
            context.SaveChanges();
            transaction.Commit();
            var updated = current with
            {
                State = OperationStates.Cancelled,
                CancellationReasonCode = reason,
                CancelledAt = now,
                UpdatedAt = now,
            };
            return new OperationChangeResult(
                current,
                updated,
                ["state", "cancellationReasonCode"],
                current.State,
                OperationStates.Cancelled,
                timelineId,
                true);
        }
    }

    public void RestoreOperation(OperationRecord previous, string? timelineId)
    {
        ArgumentNullException.ThrowIfNull(previous);
        lock (_gate)
        {
            using var context = CreateContext(previous.OrganizationId);
            using var transaction = context.Database.BeginTransaction();
            var entity = context.Operations.SingleOrDefault(item =>
                item.OrganizationId == previous.OrganizationId && item.OperationId == previous.OperationId);
            if (entity is not null)
            {
                entity.OperationTypeKey = previous.OperationTypeKey;
                entity.OperationTypeVersion = previous.OperationTypeVersion;
                entity.Title = previous.Title;
                entity.Description = previous.Description;
                entity.State = previous.State;
                entity.Priority = previous.Priority;
                entity.CoordinatorUserId = previous.CoordinatorUserId;
                entity.PartyId = previous.PartyId;
                entity.FieldsJson = previous.FieldsJson;
                entity.OutcomeCode = previous.OutcomeCode;
                entity.CancellationReasonCode = previous.CancellationReasonCode;
                entity.CreatedAt = Timestamp(previous.CreatedAt);
                entity.UpdatedAt = Timestamp(previous.UpdatedAt);
                entity.ClosedAt = TimestampOrNull(previous.ClosedAt);
                entity.CancelledAt = TimestampOrNull(previous.CancelledAt);
            }

            if (timelineId is not null)
            {
                DeleteTimeline(context, previous.OrganizationId, timelineId);
                context.SaveChanges();
            }
            else
            {
                context.SaveChanges();
            }

            transaction.Commit();
        }
    }

    public void DeleteCreatedOperation(string organizationId, string operationId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            using var transaction = context.Database.BeginTransaction();
            context.OperationTimelines
                .Where(item => item.OrganizationId == organizationId && item.OperationId == operationId)
                .ExecuteDelete();
            context.Operations
                .Where(item => item.OrganizationId == organizationId && item.OperationId == operationId)
                .ExecuteDelete();
            transaction.Commit();
        }
    }

    private static string RequireOperationTitle(string? value)
    {
        var title = value?.Trim() ?? string.Empty;
        if (title.Length == 0 || title.Length > 200)
        {
            throw new OperationsValidationException(
                "title is required and must be at most 200 characters.");
        }

        return title;
    }

    private static string NormalizePriority(string? value)
    {
        var priority = string.IsNullOrWhiteSpace(value)
            ? OperationPriorities.Normal
            : value.Trim().ToLowerInvariant();
        if (!OperationPriorities.IsValid(priority))
        {
            throw new OperationsValidationException("priority must be low, normal, high or urgent.");
        }

        return priority;
    }
}
