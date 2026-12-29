using Microsoft.EntityFrameworkCore;

namespace StoryForge.Operations.Data;

internal sealed partial class ResourcesRepository
{
    private static ResourceTypeRecord ToResourceTypeRecord(ResourceTypeEntity entity) =>
        new(
            entity.ResourceTypeId!,
            entity.OrganizationId,
            entity.TypeKey,
            entity.Name,
            entity.Description,
            entity.CapacityShape,
            entity.MaxCapacity,
            entity.DefaultCapacity,
            entity.AllowSameOperationOverlap != 0,
            entity.DefaultSetupBufferSeconds,
            entity.DefaultTeardownBufferSeconds,
            entity.DefaultMinGapSeconds,
            entity.Version,
            ParseTimestamp(entity.CreatedAt),
            ParseTimestamp(entity.UpdatedAt));

    private static ResourceRecord ToResourceRecord(
        ResourceEntity entity,
        ResourceTypeEntity type) =>
        new(
            entity.ResourceId!,
            entity.OrganizationId,
            entity.ResourceTypeId,
            type.TypeKey,
            entity.Name,
            entity.Description,
            entity.Status,
            type.CapacityShape,
            entity.TimeZone,
            entity.CalendarId,
            entity.ReferenceType,
            entity.ReferenceId,
            entity.Capacity,
            entity.Location,
            ReadJsonList<OperationsCalendarWeeklyWindow>(entity.WeeklyWindowsJson),
            ReadJsonList<ResourceExceptionRecord>(entity.ExceptionsJson),
            entity.SetupBufferSeconds,
            entity.TeardownBufferSeconds,
            entity.MinGapSeconds,
            entity.AllowSameOperationOverlap != 0,
            entity.Version,
            ParseTimestamp(entity.CreatedAt),
            ParseTimestamp(entity.UpdatedAt));

    private static ReservationRecord ToReservationRecord(ReservationEntity entity) =>
        new(
            entity.ReservationId!,
            entity.OrganizationId,
            entity.ReservationSetId,
            entity.ResourceId,
            entity.ResourceTypeId,
            entity.OperationId,
            entity.CommitmentId,
            entity.WorkItemId,
            entity.Quantity,
            ParseTimestamp(entity.StartAt),
            ParseTimestamp(entity.EndAt),
            ParseTimestamp(entity.BlockedStartAt),
            ParseTimestamp(entity.BlockedEndAt),
            entity.Status,
            entity.Version,
            ParseNullableTimestamp(entity.HoldExpiresAt),
            entity.SetupBufferSeconds,
            entity.TeardownBufferSeconds,
            entity.MinGapSeconds,
            ParseTimestamp(entity.CreatedAt),
            ParseTimestamp(entity.UpdatedAt));

    private static WorkItemRecord ToWorkItemRecord(WorkItemEntity entity) =>
        new(
            entity.WorkItemId!,
            entity.OrganizationId,
            entity.OperationId,
            entity.QueueId,
            entity.Kind,
            entity.Title,
            entity.Description,
            entity.Status,
            entity.Priority,
            entity.AssigneeType,
            entity.AssigneeId,
            ParseNullableTimestamp(entity.DueAt),
            ReadJsonList<string>(entity.CompletionCriteriaJson),
            entity.BlockedReasonCode,
            entity.CancellationReasonCode,
            entity.Version,
            ParseTimestamp(entity.CreatedAt),
            ParseTimestamp(entity.UpdatedAt),
            ParseNullableTimestamp(entity.CompletedAt),
            ParseNullableTimestamp(entity.CancelledAt));

    private static WorkItemDecisionRecord ToDecisionRecord(WorkItemDecisionEntity entity) =>
        new(
            entity.DecisionId!,
            entity.OrganizationId,
            entity.WorkItemId,
            entity.OperationId,
            entity.Prompt,
            ParseNullableTimestamp(entity.DueAt),
            entity.Status,
            entity.Outcome,
            entity.Note,
            entity.DeciderUserId,
            entity.CreatedByUserId,
            ParseTimestamp(entity.CreatedAt),
            ParseTimestamp(entity.UpdatedAt),
            ParseNullableTimestamp(entity.DecidedAt));

    private static CommitmentRecord ToCommitmentRecord(CommitmentEntity entity)
    {
        var dueAt = ParseNullableTimestamp(entity.DueAt);
        var kind = entity.DeadlineKind;
        return new CommitmentRecord(
            entity.CommitmentId!,
            entity.OrganizationId,
            entity.OperationId,
            entity.Kind,
            entity.Title,
            dueAt,
            ParseNullableTimestamp(entity.ServiceWindowStart),
            ParseNullableTimestamp(entity.ServiceWindowEnd),
            entity.TimeZone,
            entity.ResponsiblePartyId,
            entity.State,
            ParseTimestamp(entity.CreatedAt),
            ParseTimestamp(entity.UpdatedAt),
            ParseNullableTimestamp(entity.FulfilledAt),
            ParseNullableTimestamp(entity.CancelledAt),
            entity.CancellationReasonCode,
            entity.CalendarId,
            kind,
            entity.DeadlineAmount,
            ParseNullableTimestamp(entity.DeadlineAnchorAt),
            kind == CommitmentDeadlineKinds.Fixed ? dueAt : null,
            null);
    }

    private static CommitmentRecord EnrichCommitment(
        OperationsDbContext context,
        IReadOnlyDictionary<string, OperationsCalendarRecord> calendars,
        CommitmentRecord record)
    {
        OperationsCalendarRecord? calendar = null;
        if (record.CalendarId is not null)
        {
            calendars.TryGetValue(record.CalendarId, out calendar);
        }

        var breached = context.CommitmentBreaches.AsNoTracking()
            .SingleOrDefault(item => item.OrganizationId == record.OrganizationId
                && item.CommitmentId == record.CommitmentId);
        return record with
        {
            EffectiveDueAt = EffectiveCommitmentDue(record, calendar),
            BreachedAt = breached is null ? null : ParseTimestamp(breached.BreachedAt),
        };
    }

    private static DateTimeOffset? EffectiveCommitmentDue(
        CommitmentRecord commitment,
        OperationsCalendarRecord? calendar)
    {
        if (commitment.DeadlineKind is CommitmentDeadlineKinds.BusinessDays
                or CommitmentDeadlineKinds.BusinessHours
            && calendar is not null
            && commitment.DeadlineAmount is > 0
            && commitment.DeadlineAnchorAt is not null)
        {
            try
            {
                return commitment.DeadlineKind == CommitmentDeadlineKinds.BusinessDays
                    ? OperationsCalendarResolver.AddBusinessDays(
                        calendar,
                        commitment.DeadlineAnchorAt.Value,
                        commitment.DeadlineAmount.Value)
                    : OperationsCalendarResolver.AddBusinessHours(
                        calendar,
                        commitment.DeadlineAnchorAt.Value,
                        commitment.DeadlineAmount.Value);
            }
            catch (OperationsValidationException)
            {
                return commitment.DueAt;
            }
        }

        return commitment.DueAt;
    }

    private static (DateTimeOffset? ReferenceAt, DateTimeOffset? BreachAt)
        CommitmentRiskInstants(
            CommitmentRecord commitment,
            OperationsCalendarRecord? calendar)
    {
        if (commitment.ServiceWindowStart is not null
            && commitment.ServiceWindowEnd is not null)
        {
            return (commitment.ServiceWindowStart, commitment.ServiceWindowEnd);
        }

        var due = EffectiveCommitmentDue(commitment, calendar);
        return (due, due);
    }
}
