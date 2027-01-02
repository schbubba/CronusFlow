using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Operations.Data;

internal sealed partial class ResourcesRepository
{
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

}
