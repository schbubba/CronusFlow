using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Operations.Data;

internal sealed partial class ResourcesRepository
{
    public ReservationSetRecord HoldReservationSet(
        string organizationId,
        ReservationSetCreateInput input,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(actor);
        lock (_gate)
        {
            using var context = OrganizationContext(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var result = HoldReservationSetInternal(context, organizationId, input, actor, now);
            SaveChanges(context);
            transaction.Commit();
            return result;
        }
    }

    public ReservationSetRecord? GetReservationSet(string organizationId, string reservationSetId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(reservationSetId, "reservationSetId");
        lock (_gate)
        {
            using var context = OrganizationContext(organizationId);
            return LoadReservationSet(context, organizationId, reservationSetId);
        }
    }

    public IReadOnlyList<ReservationSetRecord> ListReservationSets(
        string organizationId,
        string? resourceId = null,
        DateTimeOffset? from = null,
        DateTimeOffset? to = null,
        string? status = null,
        DateTimeOffset? asOf = null,
        int limit = 200)
    {
        RequireOrganization(organizationId);
        if (limit < 1 || limit > 200)
        {
            throw new OperationsValidationException("limit must be between 1 and 200.");
        }

        var cleanResource = NormalizeOptionalId(resourceId, "resourceId");
        var cleanStatus = string.IsNullOrWhiteSpace(status) ? null : RequireReservationStatus(status);
        var fromUtc = from?.ToUniversalTime();
        var toUtc = to?.ToUniversalTime();
        var asOfUtc = asOf?.ToUniversalTime();
        if (fromUtc is not null && toUtc is not null && toUtc <= fromUtc)
        {
            throw new OperationsValidationException("to must be later than from.");
        }

        lock (_gate)
        {
            using var context = OrganizationContext(organizationId);
            var sets = context.ReservationSets.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId
                    && (cleanStatus == null || item.Status == cleanStatus))
                .ToList();
            var reservations = context.Reservations.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId)
                .ToList()
                .GroupBy(item => item.ReservationSetId, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
            var fromText = fromUtc is null ? null : Timestamp(fromUtc.Value);
            var toText = toUtc is null ? null : Timestamp(toUtc.Value);
            var asOfText = asOfUtc is null ? null : Timestamp(asOfUtc.Value);
            var result = new List<ReservationSetRecord>();
            foreach (var set in sets.OrderByDescending(item => item.UpdatedAt, StringComparer.Ordinal)
                         .ThenByDescending(item => item.ReservationSetId, StringComparer.Ordinal))
            {
                var items = reservations.TryGetValue(set.ReservationSetId!, out var found) ? found : [];
                if (!items.Any(item =>
                        (cleanResource is null || item.ResourceId == cleanResource)
                        && (fromText is null || string.CompareOrdinal(item.EndAt, fromText) > 0)
                        && (toText is null || string.CompareOrdinal(item.StartAt, toText) < 0)))
                {
                    continue;
                }

                if (asOfText is not null && set.Status == "held" && set.HoldExpiresAt is not null
                    && string.CompareOrdinal(set.HoldExpiresAt, asOfText) <= 0)
                {
                    continue;
                }

                result.Add(ToReservationSetRecord(set, items));
                if (result.Count >= limit)
                {
                    break;
                }
            }

            return result;
        }
    }

    public ReservationSetChangeResult? ConfirmReservationSet(
        string organizationId,
        string reservationSetId,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now) =>
        RunReservationCommand(
            organizationId, reservationSetId, expectedVersion, actor, now,
            "confirm", null, null, null, null);

    public ReservationSetChangeResult? MoveReservationSet(
        string organizationId,
        string reservationSetId,
        DateTimeOffset? startAt,
        DateTimeOffset? endAt,
        int? holdMinutes,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now) =>
        RunReservationCommand(
            organizationId, reservationSetId, expectedVersion, actor, now,
            "move", startAt, endAt, holdMinutes, null);

    public ReservationSetChangeResult? CancelReservationSet(
        string organizationId,
        string reservationSetId,
        string? reasonCode,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now) =>
        RunReservationCommand(
            organizationId, reservationSetId, expectedVersion, actor, now,
            "cancel", null, null, null, reasonCode);

    public ReservationSetChangeResult? FulfillReservationSet(
        string organizationId,
        string reservationSetId,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now) =>
        RunReservationCommand(
            organizationId, reservationSetId, expectedVersion, actor, now,
            "fulfill", null, null, null, null);

    public ReservationSetChangeResult? MarkReservationSetNoShow(
        string organizationId,
        string reservationSetId,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now) =>
        RunReservationCommand(
            organizationId, reservationSetId, expectedVersion, actor, now,
            "no_show", null, null, null, null);

    public int ExpireReservationHolds(string organizationId, DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = OrganizationContext(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var expired = ExpireReservationHoldsInternal(context, organizationId, nowUtc);
            SaveChanges(context);
            transaction.Commit();
            return expired;
        }
    }

    public int ExpireReservationHolds(DateTimeOffset now)
    {
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = TrustedContext();
            using var transaction = context.Database.BeginTransaction();
            var nowText = Timestamp(nowUtc);
            var organizations = context.ReservationSets.AsNoTracking()
                .Where(item => item.Status == "held")
                .ToList()
                .Where(item => item.HoldExpiresAt is not null
                    && string.CompareOrdinal(item.HoldExpiresAt, nowText) <= 0)
                .Select(item => item.OrganizationId)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            var expired = 0;
            foreach (var organizationId in organizations)
            {
                expired += ExpireReservationHoldsInternal(context, organizationId, nowUtc);
            }

            SaveChanges(context);
            transaction.Commit();
            return expired;
        }
    }

    public void RemoveReservationSetForRollback(string organizationId, string reservationSetId)
    {
        RequireOrganization(organizationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(reservationSetId);
        lock (_gate)
        {
            using var context = TrustedContext();
            RemoveReservationSetRows(context, organizationId, reservationSetId);
            SaveChanges(context);
        }
    }

    public void RestoreReservationSet(string organizationId, ReservationSetRecord previous)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(previous);
        lock (_gate)
        {
            using var context = TrustedContext();
            using var transaction = context.Database.BeginTransaction();
            RemoveReservationSetRows(context, organizationId, previous.ReservationSetId);
            SaveChanges(context);
            var restored = previous with { OrganizationId = organizationId };
            InsertReservationSetRow(context, restored);
            foreach (var item in restored.Items)
            {
                InsertReservationRow(context, item with
                {
                    OrganizationId = organizationId,
                    ReservationSetId = restored.ReservationSetId,
                });
            }

            SaveChanges(context);
            transaction.Commit();
        }
    }

    private ReservationSetRecord HoldReservationSetInternal(
        OperationsDbContext context,
        string organizationId,
        ReservationSetCreateInput input,
        OperationsActor actor,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(actor);
        var nowUtc = now.ToUniversalTime();
        ExpireReservationHoldsInternal(context, organizationId, nowUtc);
        var items = input.Items ?? [];
        if (items.Count == 0 || items.Count > MaxReservationItems)
        {
            throw new OperationsValidationException(
                $"A reservation set must contain between 1 and {MaxReservationItems} items.");
        }

        var operationId = NormalizeOptionalId(input.OperationId, "operationId");
        var commitmentId = NormalizeOptionalId(input.CommitmentId, "commitmentId");
        var workItemId = NormalizeOptionalId(input.WorkItemId, "workItemId");
        if (operationId is not null && !context.Operations.Any(item =>
                item.OrganizationId == organizationId && item.OperationId == operationId))
        {
            throw new OperationsNotFoundException("operation", operationId);
        }

        if (commitmentId is not null && !context.Commitments.Any(item =>
                item.OrganizationId == organizationId && item.CommitmentId == commitmentId))
        {
            throw new OperationsNotFoundException("commitment", commitmentId);
        }

        if (workItemId is not null && !context.WorkItems.Any(item =>
                item.OrganizationId == organizationId && item.WorkItemId == workItemId))
        {
            throw new OperationsNotFoundException("work_item", workItemId);
        }

        var holdMinutes = input.HoldMinutes ?? 15;
        if (holdMinutes < 1 || holdMinutes > MaxReservationHoldMinutes)
        {
            throw new OperationsValidationException(
                $"holdMinutes must be between 1 and {MaxReservationHoldMinutes}.");
        }

        var seenResources = new HashSet<string>(StringComparer.Ordinal);
        var prepared = new List<PreparedReservation>();
        foreach (var item in items)
        {
            if (item is null)
            {
                throw new OperationsValidationException("Reservation items cannot be null.");
            }

            var resourceId = NormalizeOptionalId(item.ResourceId, "resourceId")
                ?? throw new OperationsValidationException("resourceId is required.");
            if (!seenResources.Add(resourceId))
            {
                throw new OperationsValidationException(
                    "A reservation set cannot contain the same resource twice.");
            }

            if (item.StartAt is null || item.EndAt is null)
            {
                throw new OperationsValidationException(
                    "startAt and endAt are required for every reservation item.");
            }

            var start = item.StartAt.Value.ToUniversalTime();
            var end = item.EndAt.Value.ToUniversalTime();
            ValidateReservationInterval(start, end);
            var resource = LoadResource(context, organizationId, resourceId)
                ?? throw new OperationsNotFoundException("resource", resourceId);
            if (resource.Status != OperationsResourceStatuses.Active)
            {
                throw new OperationsValidationException(
                    $"Resource '{resourceId}' is disabled and cannot be reserved.");
            }

            var quantity = item.Quantity ?? 1;
            if (quantity < 1 || quantity > resource.Capacity)
            {
                throw new OperationsValidationException(
                    $"quantity must be between 1 and the capacity of resource '{resourceId}'.");
            }

            var calendar = resource.CalendarId is null
                ? null
                : LoadCalendar(context, organizationId, resource.CalendarId);
            if (resource.CalendarId is not null && calendar is null)
            {
                throw new OperationsValidationException(
                    $"The calendar for resource '{resourceId}' was not found.");
            }

            var blockedStart = start.AddSeconds(-resource.SetupBufferSeconds);
            var blockedEnd = end.AddSeconds(resource.TeardownBufferSeconds);
            if (!IsBlockedIntervalOpen(resource, calendar, blockedStart, blockedEnd))
            {
                throw new OperationsReservationConflictException(resourceId, []);
            }

            FindCompetingReservations(
                context, organizationId, resource, blockedStart, blockedEnd,
                quantity, resource.MinGapSeconds, nowUtc, excludeSetId: null);
            prepared.Add(new PreparedReservation(
                resource, quantity, start, end, blockedStart, blockedEnd));
        }

        var setId = OperationsIds.NewReservationSet();
        var holdExpiresAt = nowUtc.AddMinutes(holdMinutes);
        var records = new List<ReservationRecord>();
        foreach (var item in prepared)
        {
            records.Add(new ReservationRecord(
                OperationsIds.NewReservation(), organizationId, setId,
                item.Resource.ResourceId, item.Resource.ResourceTypeId,
                operationId, commitmentId, workItemId, item.Quantity,
                item.StartAt, item.EndAt, item.BlockedStartAt, item.BlockedEndAt,
                OperationsReservationStatuses.Held, 1, holdExpiresAt,
                item.Resource.SetupBufferSeconds, item.Resource.TeardownBufferSeconds,
                item.Resource.MinGapSeconds, nowUtc, nowUtc));
        }

        var set = new ReservationSetRecord(
            setId, organizationId, OperationsReservationStatuses.Held, 1,
            operationId, commitmentId, workItemId, holdExpiresAt,
            nowUtc, nowUtc, null, null, null, records);
        InsertReservationSetRow(context, set);
        foreach (var record in records)
        {
            InsertReservationRow(context, record);
        }

        WriteReservationEvent(
            context, set, OperationsReservationStatuses.Held,
            "reservation.created", "held", null, actor, nowUtc);
        return set;
    }

    private ReservationSetChangeResult? RunReservationCommand(
        string organizationId,
        string reservationSetId,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now,
        string command,
        DateTimeOffset? startAt,
        DateTimeOffset? endAt,
        int? holdMinutes,
        string? reasonCode)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(reservationSetId, "reservationSetId");
        ArgumentNullException.ThrowIfNull(actor);
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var context = OrganizationContext(organizationId);
            using var transaction = context.Database.BeginTransaction();
            ExpireReservationHoldsInternal(context, organizationId, nowUtc);
            SaveChanges(context);
            var setEntity = context.ReservationSets
                .SingleOrDefault(item => item.OrganizationId == organizationId
                    && item.ReservationSetId == reservationSetId);
            if (setEntity is null)
            {
                transaction.Commit();
                return null;
            }

            var itemEntities = context.Reservations
                .Where(item => item.OrganizationId == organizationId
                    && item.ReservationSetId == reservationSetId)
                .OrderBy(item => item.ResourceId).ThenBy(item => item.ReservationId)
                .ToList();
            var current = ToReservationSetRecord(setEntity, itemEntities);
            if (expectedVersion is not null && current.Version != expectedVersion.Value)
            {
                throw new OperationsPreconditionFailedException(
                    "The reservation changed since it was read. Reload and try again.");
            }

            ReservationSetRecord updated;
            var changed = new List<string>();
            string eventType;
            string changeType;
            var newHoldExpires = current.HoldExpiresAt;
            DateTimeOffset? cancelledAt = current.CancelledAt;
            DateTimeOffset? fulfilledAt = current.FulfilledAt;
            DateTimeOffset? noShowAt = current.NoShowAt;
            var newStatus = current.Status;
            switch (command)
            {
                case "confirm":
                    if (current.Status != OperationsReservationStatuses.Held)
                    {
                        throw new OperationsConflictException(
                            "Only held reservations can be confirmed.", "reservation.state");
                    }

                    newStatus = OperationsReservationStatuses.Confirmed;
                    newHoldExpires = null;
                    changed.Add("status");
                    changed.Add("holdExpiresAt");
                    eventType = "reservation.changed";
                    changeType = "confirmed";
                    break;
                case "move":
                {
                    if (current.Status is not (OperationsReservationStatuses.Held
                        or OperationsReservationStatuses.Confirmed))
                    {
                        throw new OperationsConflictException(
                            "Only held or confirmed reservations can be moved.", "reservation.state");
                    }

                    if (startAt is null || endAt is null)
                    {
                        throw new OperationsValidationException(
                            "startAt and endAt are required to move a reservation.");
                    }

                    var newStart = startAt.Value.ToUniversalTime();
                    var newEnd = endAt.Value.ToUniversalTime();
                    ValidateReservationInterval(newStart, newEnd);
                    if (current.Status == OperationsReservationStatuses.Confirmed && holdMinutes is not null)
                    {
                        throw new OperationsValidationException(
                            "holdMinutes is only allowed for held reservations.");
                    }

                    if (current.Status == OperationsReservationStatuses.Held && holdMinutes is not null)
                    {
                        RequireHoldMinutes(holdMinutes.Value);
                        newHoldExpires = nowUtc.AddMinutes(holdMinutes.Value);
                    }

                    var movedItems = new List<ReservationRecord>();
                    foreach (var item in current.Items)
                    {
                        var resource = LoadResource(context, organizationId, item.ResourceId)
                            ?? throw new OperationsNotFoundException("resource", item.ResourceId);
                        if (resource.Status != OperationsResourceStatuses.Active)
                        {
                            throw new OperationsValidationException(
                                $"Resource '{resource.ResourceId}' is disabled and cannot be reserved.");
                        }

                        var calendar = resource.CalendarId is null
                            ? null
                            : LoadCalendar(context, organizationId, resource.CalendarId);
                        if (resource.CalendarId is not null && calendar is null)
                        {
                            throw new OperationsValidationException(
                                $"The calendar for resource '{resource.ResourceId}' was not found.");
                        }

                        var blockedStart = newStart.AddSeconds(-resource.SetupBufferSeconds);
                        var blockedEnd = newEnd.AddSeconds(resource.TeardownBufferSeconds);
                        if (!IsBlockedIntervalOpen(resource, calendar, blockedStart, blockedEnd))
                        {
                            throw new OperationsReservationConflictException(resource.ResourceId, []);
                        }

                        FindCompetingReservations(
                            context, organizationId, resource, blockedStart, blockedEnd,
                            item.Quantity, resource.MinGapSeconds, nowUtc, reservationSetId);
                        movedItems.Add(item with
                        {
                            StartAt = newStart,
                            EndAt = newEnd,
                            BlockedStartAt = blockedStart,
                            BlockedEndAt = blockedEnd,
                            SetupBufferSeconds = resource.SetupBufferSeconds,
                            TeardownBufferSeconds = resource.TeardownBufferSeconds,
                            MinGapSeconds = resource.MinGapSeconds,
                        });
                    }

                    var anyMoveChange = movedItems.Any(newItem =>
                    {
                        var old = current.Items.First(item =>
                            string.Equals(item.ReservationId, newItem.ReservationId, StringComparison.Ordinal));
                        return old.StartAt != newItem.StartAt || old.EndAt != newItem.EndAt;
                    }) || current.HoldExpiresAt != newHoldExpires;
                    if (!anyMoveChange)
                    {
                        transaction.Commit();
                        return new ReservationSetChangeResult(current, current, [], false);
                    }

                    var version = current.Version + 1;
                    updated = current with
                    {
                        Version = version,
                        HoldExpiresAt = newHoldExpires,
                        UpdatedAt = nowUtc,
                        Items = movedItems.Select(item => item with
                        {
                            Version = version,
                            HoldExpiresAt = newHoldExpires,
                            UpdatedAt = nowUtc,
                        }).ToArray(),
                    };
                    changed.Add("startAt");
                    changed.Add("endAt");
                    if (current.HoldExpiresAt != newHoldExpires) changed.Add("holdExpiresAt");
                    PersistReservationUpdate(context, setEntity, itemEntities, updated);
                    WriteReservationEvent(
                        context, updated, current.Status, "reservation.changed", "moved",
                        null, actor, nowUtc);
                    SaveChanges(context);
                    transaction.Commit();
                    return new ReservationSetChangeResult(current, updated, changed, true);
                }
                case "cancel":
                {
                    if (current.Status is not (OperationsReservationStatuses.Held
                        or OperationsReservationStatuses.Confirmed))
                    {
                        throw new OperationsConflictException(
                            "Only held or confirmed reservations can be cancelled.", "reservation.state");
                    }

                    var cleanReason = OperationsCalendarValidation.OptionalReasonCode(reasonCode);
                    newStatus = OperationsReservationStatuses.Cancelled;
                    newHoldExpires = null;
                    cancelledAt = nowUtc;
                    changed.Add("status");
                    eventType = "reservation.cancelled";
                    changeType = "cancelled";
                    var version = current.Version + 1;
                    updated = current with
                    {
                        Status = newStatus,
                        Version = version,
                        HoldExpiresAt = null,
                        UpdatedAt = nowUtc,
                        CancelledAt = cancelledAt,
                        Items = current.Items.Select(item => item with
                        {
                            Status = newStatus,
                            Version = version,
                            HoldExpiresAt = null,
                            UpdatedAt = nowUtc,
                        }).ToArray(),
                    };
                    PersistReservationUpdate(context, setEntity, itemEntities, updated);
                    WriteReservationEvent(
                        context, updated, current.Status, eventType, changeType,
                        cleanReason, actor, nowUtc);
                    SaveChanges(context);
                    transaction.Commit();
                    return new ReservationSetChangeResult(current, updated, changed, true);
                }
                case "fulfill":
                    if (current.Status != OperationsReservationStatuses.Confirmed)
                    {
                        throw new OperationsConflictException(
                            "Only confirmed reservations can be fulfilled.", "reservation.state");
                    }

                    newStatus = OperationsReservationStatuses.Fulfilled;
                    newHoldExpires = null;
                    fulfilledAt = nowUtc;
                    changed.Add("status");
                    eventType = "reservation.changed";
                    changeType = "fulfilled";
                    break;
                case "no_show":
                    if (current.Status != OperationsReservationStatuses.Confirmed)
                    {
                        throw new OperationsConflictException(
                            "Only confirmed reservations can be marked no-show.", "reservation.state");
                    }

                    newStatus = OperationsReservationStatuses.NoShow;
                    newHoldExpires = null;
                    noShowAt = nowUtc;
                    changed.Add("status");
                    eventType = "reservation.changed";
                    changeType = "no_show";
                    break;
                default:
                    throw new OperationsValidationException("Unknown reservation command.");
            }

            var nextVersion = current.Version + 1;
            updated = current with
            {
                Status = newStatus,
                Version = nextVersion,
                HoldExpiresAt = newHoldExpires,
                UpdatedAt = nowUtc,
                CancelledAt = cancelledAt,
                FulfilledAt = fulfilledAt,
                NoShowAt = noShowAt,
                Items = current.Items.Select(item => item with
                {
                    Status = newStatus,
                    Version = nextVersion,
                    HoldExpiresAt = newHoldExpires,
                    UpdatedAt = nowUtc,
                }).ToArray(),
            };
            PersistReservationUpdate(context, setEntity, itemEntities, updated);
            WriteReservationEvent(
                context, updated, current.Status, eventType, changeType, null, actor, nowUtc);
            SaveChanges(context);
            transaction.Commit();
            return new ReservationSetChangeResult(current, updated, changed, true);
        }
    }

    private static void FindCompetingReservations(
        OperationsDbContext context,
        string organizationId,
        ResourceRecord resource,
        DateTimeOffset candidateBlockedStart,
        DateTimeOffset candidateBlockedEnd,
        int candidateQuantity,
        int candidateMinGapSeconds,
        DateTimeOffset nowUtc,
        string? excludeSetId)
    {
        var candidateOccupiedStart = candidateBlockedStart.AddSeconds(-candidateMinGapSeconds);
        var candidateOccupiedEnd = candidateBlockedEnd.AddSeconds(candidateMinGapSeconds);
        var lower = Timestamp(candidateOccupiedStart.AddDays(-15));
        var upper = Timestamp(candidateOccupiedEnd.AddDays(15));
        var nowText = Timestamp(nowUtc);
        var rows = context.Reservations.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.ResourceId == resource.ResourceId
                && (excludeSetId == null || item.ReservationSetId != excludeSetId))
            .ToList()
            .Where(item => (item.Status == "confirmed"
                    || (item.Status == "held" && item.HoldExpiresAt is not null
                        && string.CompareOrdinal(item.HoldExpiresAt, nowText) > 0))
                && string.CompareOrdinal(item.BlockedStartAt, upper) < 0
                && string.CompareOrdinal(item.BlockedEndAt, lower) > 0)
            .OrderBy(item => item.BlockedStartAt, StringComparer.Ordinal)
            .ThenBy(item => item.ReservationId, StringComparer.Ordinal)
            .ToList();
        var competing = new List<string>();
        var total = 0;
        foreach (var row in rows)
        {
            var blockedStart = ParseTimestamp(row.BlockedStartAt);
            var blockedEnd = ParseTimestamp(row.BlockedEndAt);
            var occupiedStart = blockedStart.AddSeconds(-row.MinGapSeconds);
            var occupiedEnd = blockedEnd.AddSeconds(row.MinGapSeconds);
            if (occupiedStart < candidateOccupiedEnd && occupiedEnd > candidateOccupiedStart)
            {
                competing.Add(row.ReservationId!);
                total += row.Quantity;
            }
        }

        if (total + candidateQuantity > resource.Capacity)
        {
            throw new OperationsReservationConflictException(
                resource.ResourceId, competing.Take(100).ToArray());
        }
    }

    private static int ExpireReservationHoldsInternal(
        OperationsDbContext context,
        string organizationId,
        DateTimeOffset nowUtc)
    {
        var nowText = Timestamp(nowUtc);
        var sets = context.ReservationSets
            .Where(item => item.OrganizationId == organizationId
                && item.Status == "held")
            .ToList()
            .Where(item => item.HoldExpiresAt is not null
                && string.CompareOrdinal(item.HoldExpiresAt, nowText) <= 0)
            .OrderBy(item => item.UpdatedAt, StringComparer.Ordinal)
            .ThenBy(item => item.ReservationSetId, StringComparer.Ordinal)
            .ToList();
        var expired = 0;
        foreach (var setEntity in sets)
        {
            var itemEntities = context.Reservations
                .Where(item => item.OrganizationId == organizationId
                    && item.ReservationSetId == setEntity.ReservationSetId)
                .OrderBy(item => item.ResourceId).ThenBy(item => item.ReservationId)
                .ToList();
            var current = ToReservationSetRecord(setEntity, itemEntities);
            if (current.Status != OperationsReservationStatuses.Held)
            {
                continue;
            }

            var newVersion = current.Version + 1;
            var updated = current with
            {
                Status = OperationsReservationStatuses.Expired,
                Version = newVersion,
                UpdatedAt = nowUtc,
                Items = current.Items.Select(item => item with
                {
                    Status = OperationsReservationStatuses.Expired,
                    Version = item.Version + 1,
                    UpdatedAt = nowUtc,
                }).ToArray(),
            };
            PersistReservationUpdate(context, setEntity, itemEntities, updated);
            WriteReservationEvent(
                context, updated, OperationsReservationStatuses.Held,
                "reservation.changed", "expired", null,
                new OperationsActor("system", null), nowUtc);
            expired++;
        }

        return expired;
    }

    private static void PersistReservationUpdate(
        OperationsDbContext context,
        ReservationSetEntity setEntity,
        IReadOnlyList<ReservationEntity> itemEntities,
        ReservationSetRecord updated)
    {
        setEntity.Status = updated.Status;
        setEntity.Version = updated.Version;
        setEntity.HoldExpiresAt = TimestampNullable(updated.HoldExpiresAt);
        setEntity.UpdatedAt = Timestamp(updated.UpdatedAt);
        setEntity.CancelledAt = TimestampNullable(updated.CancelledAt);
        setEntity.FulfilledAt = TimestampNullable(updated.FulfilledAt);
        setEntity.NoShowAt = TimestampNullable(updated.NoShowAt);
        var byId = itemEntities.ToDictionary(item => item.ReservationId!, StringComparer.Ordinal);
        foreach (var item in updated.Items)
        {
            if (!byId.TryGetValue(item.ReservationId, out var entity))
            {
                continue;
            }

            entity.Status = item.Status;
            entity.Version = item.Version;
            entity.StartAt = Timestamp(item.StartAt);
            entity.EndAt = Timestamp(item.EndAt);
            entity.BlockedStartAt = Timestamp(item.BlockedStartAt);
            entity.BlockedEndAt = Timestamp(item.BlockedEndAt);
            entity.HoldExpiresAt = TimestampNullable(item.HoldExpiresAt);
            entity.SetupBufferSeconds = item.SetupBufferSeconds;
            entity.TeardownBufferSeconds = item.TeardownBufferSeconds;
            entity.MinGapSeconds = item.MinGapSeconds;
            entity.UpdatedAt = Timestamp(item.UpdatedAt);
            context.Reservations.Update(entity);
        }

        context.ReservationSets.Update(setEntity);
    }

    private static void WriteReservationEvent(
        OperationsDbContext context,
        ReservationSetRecord set,
        string? priorStatus,
        string eventType,
        string changeType,
        string? reasonCode,
        OperationsActor actor,
        DateTimeOffset now)
    {
        var metadata = new Dictionary<string, object?>
        {
            ["reservationSetId"] = set.ReservationSetId,
            ["reservationIds"] = set.Items.Select(item => item.ReservationId).ToArray(),
            ["resourceIds"] = set.Items.Select(item => item.ResourceId).ToArray(),
            ["status"] = set.Status,
            ["changeType"] = changeType,
            ["version"] = set.Version,
            ["startAt"] = Timestamp(set.Items[0].StartAt),
            ["endAt"] = Timestamp(set.Items[0].EndAt),
        };
        if (priorStatus is not null) metadata["priorStatus"] = priorStatus;
        if (set.Items.Count == 1) metadata["quantity"] = set.Items[0].Quantity;
        if (set.HoldExpiresAt is not null) metadata["holdExpiresAt"] = Timestamp(set.HoldExpiresAt.Value);
        if (set.OperationId is not null) metadata["operationId"] = set.OperationId;
        if (set.CommitmentId is not null) metadata["commitmentId"] = set.CommitmentId;
        if (set.WorkItemId is not null) metadata["workItemId"] = set.WorkItemId;
        if (reasonCode is not null) metadata["reasonCode"] = reasonCode;
        var eventKey = eventType == "reservation.created"
            ? $"reservation.created:{set.ReservationSetId}"
            : $"{eventType}:{set.ReservationSetId}:{set.Version}";
        InsertTimeline(
            context, set.OrganizationId, set.OperationId, "reservation",
            set.ReservationSetId, eventType, actor, eventType, metadata, now,
            businessEventKey: eventKey, businessSubjectType: "reservation",
            businessSubjectId: set.ReservationSetId, businessPayload: metadata);
    }

    private static ReservationSetRecord? LoadReservationSet(
        OperationsDbContext context,
        string organizationId,
        string reservationSetId)
    {
        var entity = context.ReservationSets.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.ReservationSetId == reservationSetId);
        if (entity is null)
        {
            return null;
        }

        var items = context.Reservations.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.ReservationSetId == reservationSetId)
            .OrderBy(item => item.ResourceId).ThenBy(item => item.ReservationId)
            .ToList();
        return ToReservationSetRecord(entity, items);
    }

    private static ReservationSetRecord ToReservationSetRecord(
        ReservationSetEntity entity,
        IReadOnlyList<ReservationEntity> items) =>
        new(
            entity.ReservationSetId!,
            entity.OrganizationId,
            entity.Status,
            entity.Version,
            entity.OperationId,
            entity.CommitmentId,
            entity.WorkItemId,
            ParseNullableTimestamp(entity.HoldExpiresAt),
            ParseTimestamp(entity.CreatedAt),
            ParseTimestamp(entity.UpdatedAt),
            ParseNullableTimestamp(entity.CancelledAt),
            ParseNullableTimestamp(entity.FulfilledAt),
            ParseNullableTimestamp(entity.NoShowAt),
            items.Select(ToReservationRecord).ToArray());

    private static void InsertReservationSetRow(OperationsDbContext context, ReservationSetRecord record)
    {
        context.ReservationSets.Add(new ReservationSetEntity
        {
            ReservationSetId = record.ReservationSetId,
            OrganizationId = record.OrganizationId,
            Status = record.Status,
            Version = record.Version,
            OperationId = record.OperationId,
            CommitmentId = record.CommitmentId,
            WorkItemId = record.WorkItemId,
            HoldExpiresAt = TimestampNullable(record.HoldExpiresAt),
            CreatedAt = Timestamp(record.CreatedAt),
            UpdatedAt = Timestamp(record.UpdatedAt),
            CancelledAt = TimestampNullable(record.CancelledAt),
            FulfilledAt = TimestampNullable(record.FulfilledAt),
            NoShowAt = TimestampNullable(record.NoShowAt),
        });
    }

    private static void InsertReservationRow(OperationsDbContext context, ReservationRecord record)
    {
        context.Reservations.Add(new ReservationEntity
        {
            ReservationId = record.ReservationId,
            OrganizationId = record.OrganizationId,
            ReservationSetId = record.ReservationSetId,
            ResourceId = record.ResourceId,
            ResourceTypeId = record.ResourceTypeId,
            OperationId = record.OperationId,
            CommitmentId = record.CommitmentId,
            WorkItemId = record.WorkItemId,
            Quantity = record.Quantity,
            StartAt = Timestamp(record.StartAt),
            EndAt = Timestamp(record.EndAt),
            BlockedStartAt = Timestamp(record.BlockedStartAt),
            BlockedEndAt = Timestamp(record.BlockedEndAt),
            Status = record.Status,
            Version = record.Version,
            HoldExpiresAt = TimestampNullable(record.HoldExpiresAt),
            SetupBufferSeconds = record.SetupBufferSeconds,
            TeardownBufferSeconds = record.TeardownBufferSeconds,
            MinGapSeconds = record.MinGapSeconds,
            CreatedAt = Timestamp(record.CreatedAt),
            UpdatedAt = Timestamp(record.UpdatedAt),
        });
    }

    private static void RemoveReservationSetRows(
        OperationsDbContext context,
        string organizationId,
        string reservationSetId)
    {
        var items = context.Reservations
            .Where(item => item.OrganizationId == organizationId
                && item.ReservationSetId == reservationSetId)
            .ToList();
        if (items.Count > 0)
        {
            context.Reservations.RemoveRange(items);
        }

        var set = context.ReservationSets.SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.ReservationSetId == reservationSetId);
        if (set is not null)
        {
            context.ReservationSets.Remove(set);
        }
    }

    private static void ValidateReservationInterval(DateTimeOffset start, DateTimeOffset end)
    {
        if (end <= start)
        {
            throw new OperationsValidationException("endAt must be later than startAt.");
        }

        if ((end - start).TotalDays > MaxReservationDurationDays)
        {
            throw new OperationsValidationException(
                $"A reservation must not exceed {MaxReservationDurationDays} days.");
        }
    }

    private static void RequireHoldMinutes(int holdMinutes)
    {
        if (holdMinutes < 1 || holdMinutes > MaxReservationHoldMinutes)
        {
            throw new OperationsValidationException(
                $"holdMinutes must be between 1 and {MaxReservationHoldMinutes}.");
        }
    }

    private static string RequireReservationStatus(string? value)
    {
        var text = value?.Trim();
        if (!OperationsReservationStatuses.IsValid(text))
        {
            throw new OperationsValidationException(
                "status must be held, confirmed, cancelled, fulfilled, no_show or expired.");
        }

        return text!;
    }

    private sealed record PreparedReservation(
        ResourceRecord Resource,
        int Quantity,
        DateTimeOffset StartAt,
        DateTimeOffset EndAt,
        DateTimeOffset BlockedStartAt,
        DateTimeOffset BlockedEndAt);
}
