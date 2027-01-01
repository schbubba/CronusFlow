using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Operations.Data;

internal sealed partial class ResourcesRepository
{
    public OrganizationTimeZoneRecord GetOrganizationTimeZone(string organizationId)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var context = OrganizationContext(organizationId);
            return ReadOrganizationTimeZone(context, organizationId)
                ?? new OrganizationTimeZoneRecord(
                    organizationId, OperationsTimeZones.Default, null, null);
        }
    }

    public OrganizationTimeZoneChangeResult SetOrganizationTimeZone(
        string organizationId,
        string? timeZone,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(actor);
        var cleanZone = OperationsTimeZones.RequireIana(timeZone);
        lock (_gate)
        {
            using var context = OrganizationContext(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var entity = context.OrganizationTimeZones
                .SingleOrDefault(item => item.OrganizationId == organizationId);
            var previous = entity is null
                ? new OrganizationTimeZoneRecord(
                    organizationId, OperationsTimeZones.Default, null, null)
                : ToOrganizationTimeZone(entity);
            if (string.Equals(previous.TimeZone, cleanZone, StringComparison.Ordinal))
            {
                return new OrganizationTimeZoneChangeResult(previous, previous, false);
            }

            if (entity is null)
            {
                context.OrganizationTimeZones.Add(new OrganizationTimeZoneEntity
                {
                    OrganizationId = organizationId,
                    TimeZone = cleanZone,
                    UpdatedAt = Timestamp(now),
                    UpdatedByUserId = actor.Id,
                });
            }
            else
            {
                entity.TimeZone = cleanZone;
                entity.UpdatedAt = Timestamp(now);
                entity.UpdatedByUserId = actor.Id;
            }

            SaveChanges(context);
            transaction.Commit();
            var current = new OrganizationTimeZoneRecord(
                organizationId, cleanZone, now.ToUniversalTime(), actor.Id);
            return new OrganizationTimeZoneChangeResult(previous, current, true);
        }
    }

    public void RestoreOrganizationTimeZone(
        string organizationId,
        OrganizationTimeZoneRecord previous)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(previous);
        lock (_gate)
        {
            using var context = TrustedContext();
            using var transaction = context.Database.BeginTransaction();
            var entity = context.OrganizationTimeZones
                .SingleOrDefault(item => item.OrganizationId == organizationId);
            if (previous.UpdatedAt is null)
            {
                if (entity is not null)
                {
                    context.OrganizationTimeZones.Remove(entity);
                }
            }
            else if (entity is null)
            {
                context.OrganizationTimeZones.Add(new OrganizationTimeZoneEntity
                {
                    OrganizationId = organizationId,
                    TimeZone = previous.TimeZone,
                    UpdatedAt = Timestamp(previous.UpdatedAt.Value),
                    UpdatedByUserId = previous.UpdatedByUserId,
                });
            }
            else
            {
                entity.TimeZone = previous.TimeZone;
                entity.UpdatedAt = Timestamp(previous.UpdatedAt.Value);
                entity.UpdatedByUserId = previous.UpdatedByUserId;
            }

            SaveChanges(context);
            transaction.Commit();
        }
    }

    public IReadOnlyList<OperationsCalendarRecord> ListCalendars(string organizationId)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var context = OrganizationContext(organizationId);
            return context.Calendars.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId)
                .ToList()
                .Select(ToCalendarRecord)
                .OrderBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
                .ThenBy(item => item.CalendarId, StringComparer.Ordinal)
                .ToArray();
        }
    }

    public OperationsCalendarRecord? GetCalendar(string organizationId, string calendarId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(calendarId, "calendarId");
        lock (_gate)
        {
            using var context = OrganizationContext(organizationId);
            return LoadCalendar(context, organizationId, calendarId);
        }
    }

    public OperationsCalendarChangeResult CreateCalendar(
        string organizationId,
        OperationsCalendarWriteInput input,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(actor);
        var name = OperationsCalendarValidation.RequireName(input.Name);
        var description = OperationsCalendarValidation.NormalizeDescription(input.Description);
        var timeZone = OperationsTimeZones.RequireIana(input.TimeZone);
        var weekly = OperationsCalendarValidation.NormalizeWeeklyWindows(input.WeeklyWindows);
        var overrides = OperationsCalendarValidation.NormalizeDateOverrides(input.DateOverrides);
        var exceptions = OperationsCalendarValidation.NormalizeDatedExceptions(input.DatedExceptions);
        var closures = OperationsCalendarValidation.NormalizeClosures(input.Closures);
        lock (_gate)
        {
            using var context = OrganizationContext(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var calendarId = OperationsIds.NewCalendar();
            var record = new OperationsCalendarRecord(
                calendarId, organizationId, name, description, timeZone,
                weekly, overrides, exceptions, closures, 1,
                now.ToUniversalTime(), now.ToUniversalTime());
            InsertCalendarRow(context, record);
            InsertTimeline(
                context, organizationId, null, "calendar", calendarId,
                "calendar.changed", actor, "calendar.changed",
                new Dictionary<string, object?>
                {
                    ["calendarId"] = calendarId,
                    ["changeType"] = "created",
                    ["timeZone"] = timeZone,
                }, now, writeBusinessEvent: false);
            SaveChanges(context);
            transaction.Commit();
            return new OperationsCalendarChangeResult(
                null, record, ["name", "timeZone", "weeklyWindows"], true);
        }
    }

    public OperationsCalendarChangeResult? UpdateCalendar(
        string organizationId,
        string calendarId,
        OperationsCalendarWriteInput input,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(calendarId, "calendarId");
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(actor);
        lock (_gate)
        {
            using var context = OrganizationContext(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var entity = context.Calendars
                .SingleOrDefault(item => item.OrganizationId == organizationId && item.CalendarId == calendarId);
            if (entity is null)
            {
                return null;
            }

            var current = ToCalendarRecord(entity);
            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            var name = input.Name is null
                ? current.Name
                : OperationsCalendarValidation.RequireName(input.Name);
            var description = input.DescriptionSpecified
                ? OperationsCalendarValidation.NormalizeDescription(input.Description)
                : current.Description;
            var timeZone = input.TimeZone is null
                ? current.TimeZone
                : OperationsTimeZones.RequireIana(input.TimeZone);
            var weekly = input.WeeklyWindows is null
                ? current.WeeklyWindows
                : OperationsCalendarValidation.NormalizeWeeklyWindows(input.WeeklyWindows);
            var overrides = input.DateOverrides is null
                ? current.DateOverrides
                : OperationsCalendarValidation.NormalizeDateOverrides(input.DateOverrides);
            var exceptions = input.DatedExceptions is null
                ? current.DatedExceptions
                : OperationsCalendarValidation.NormalizeDatedExceptions(input.DatedExceptions);
            var closures = input.Closures is null
                ? current.Closures
                : OperationsCalendarValidation.NormalizeClosures(input.Closures);
            var changedFields = new List<string>();
            if (!string.Equals(current.Name, name, StringComparison.Ordinal)) changedFields.Add("name");
            if (!string.Equals(current.Description, description, StringComparison.Ordinal)) changedFields.Add("description");
            if (!string.Equals(current.TimeZone, timeZone, StringComparison.Ordinal)) changedFields.Add("timeZone");
            if (!JsonEquals(current.WeeklyWindows, weekly)) changedFields.Add("weeklyWindows");
            if (!JsonEquals(current.DateOverrides, overrides)) changedFields.Add("dateOverrides");
            if (!JsonEquals(current.DatedExceptions, exceptions)) changedFields.Add("datedExceptions");
            if (!JsonEquals(current.Closures, closures)) changedFields.Add("closures");
            if (changedFields.Count == 0)
            {
                return new OperationsCalendarChangeResult(current, current, [], false);
            }

            var updated = current with
            {
                Name = name,
                Description = description,
                TimeZone = timeZone,
                WeeklyWindows = weekly,
                DateOverrides = overrides,
                DatedExceptions = exceptions,
                Closures = closures,
                Version = current.Version + 1,
                UpdatedAt = now.ToUniversalTime(),
            };
            entity.Name = updated.Name;
            entity.Description = updated.Description;
            entity.TimeZone = updated.TimeZone;
            entity.WeeklyWindowsJson = JsonSerializer.Serialize(updated.WeeklyWindows, OperationsJson.Options);
            entity.DateOverridesJson = JsonSerializer.Serialize(updated.DateOverrides, OperationsJson.Options);
            entity.DatedExceptionsJson = JsonSerializer.Serialize(updated.DatedExceptions, OperationsJson.Options);
            entity.ClosuresJson = JsonSerializer.Serialize(updated.Closures, OperationsJson.Options);
            entity.Version = updated.Version;
            entity.UpdatedAt = Timestamp(updated.UpdatedAt);
            InsertTimeline(
                context, organizationId, null, "calendar", calendarId,
                "calendar.changed", actor, "calendar.changed",
                new Dictionary<string, object?>
                {
                    ["calendarId"] = calendarId,
                    ["changeType"] = "updated",
                    ["changedFields"] = changedFields,
                }, now, writeBusinessEvent: false);
            SaveChanges(context);
            transaction.Commit();
            return new OperationsCalendarChangeResult(current, updated, changedFields, true);
        }
    }

    public OperationsCalendarChangeResult? DeleteCalendar(
        string organizationId,
        string calendarId,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(calendarId, "calendarId");
        ArgumentNullException.ThrowIfNull(actor);
        lock (_gate)
        {
            using var context = OrganizationContext(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var entity = context.Calendars
                .SingleOrDefault(item => item.OrganizationId == organizationId && item.CalendarId == calendarId);
            if (entity is null)
            {
                return null;
            }

            var current = ToCalendarRecord(entity);
            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            if (context.Resources.Any(item =>
                    item.OrganizationId == organizationId && item.CalendarId == calendarId))
            {
                throw new OperationsConflictException(
                    "The calendar is in use by a resource and cannot be deleted.");
            }

            context.Calendars.Remove(entity);
            InsertTimeline(
                context, organizationId, null, "calendar", calendarId,
                "calendar.changed", actor, "calendar.changed",
                new Dictionary<string, object?>
                {
                    ["calendarId"] = calendarId,
                    ["changeType"] = "deleted",
                    ["timeZone"] = current.TimeZone,
                }, now, writeBusinessEvent: false);
            SaveChanges(context);
            transaction.Commit();
            return new OperationsCalendarChangeResult(current, null, ["deleted"], true);
        }
    }

    public void RestoreCalendar(string organizationId, OperationsCalendarRecord record)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(record);
        lock (_gate)
        {
            using var context = TrustedContext();
            using var transaction = context.Database.BeginTransaction();
            InsertCalendarRow(context, record with { OrganizationId = organizationId });
            SaveChanges(context);
            transaction.Commit();
        }
    }

    public void RemoveCalendarForRollback(string organizationId, string calendarId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(calendarId, "calendarId");
        lock (_gate)
        {
            using var context = TrustedContext();
            var entity = context.Calendars
                .SingleOrDefault(item => item.OrganizationId == organizationId && item.CalendarId == calendarId);
            if (entity is not null)
            {
                context.Calendars.Remove(entity);
                SaveChanges(context);
            }
        }
    }

    public IReadOnlyList<CommitmentRecord> ListCalendarCommitments(
        string organizationId,
        DateTimeOffset fromInclusive,
        DateTimeOffset toExclusive,
        string? operationId = null,
        int limit = 2000)
    {
        RequireOrganization(organizationId);
        var window = RequireCalendarWindow(fromInclusive, toExclusive);
        var bounded = Math.Clamp(limit, 1, 5000);
        var operation = NormalizeOptionalId(operationId, "operationId");
        lock (_gate)
        {
            using var context = OrganizationContext(organizationId);
            var calendarMap = context.Calendars.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId)
                .ToList().Select(ToCalendarRecord)
                .ToDictionary(item => item.CalendarId, StringComparer.Ordinal);
            var rows = context.Commitments.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId
                    && item.State != "fulfilled" && item.State != "cancelled"
                    && (operation == null || item.OperationId == operation))
                .ToList()
                .Select(ToCommitmentRecord);
            var matched = new List<CommitmentRecord>();
            foreach (var item in rows)
            {
                var enriched = EnrichCommitment(context, calendarMap, item);
                if (CommitmentOverlaps(enriched, window.From, window.To))
                {
                    matched.Add(enriched);
                }
            }

            return matched
                .OrderBy(item => item.ServiceWindowStart ?? item.EffectiveDueAt ?? item.DueAt ?? item.DeadlineAnchorAt)
                .ThenBy(item => item.CommitmentId, StringComparer.Ordinal)
                .Take(bounded)
                .ToArray();
        }
    }

    public IReadOnlyList<WorkItemRecord> ListCalendarWorkItems(
        string organizationId,
        DateTimeOffset fromInclusive,
        DateTimeOffset toExclusive,
        string? operationId = null,
        int limit = 2000)
    {
        RequireOrganization(organizationId);
        var window = RequireCalendarWindow(fromInclusive, toExclusive);
        var bounded = Math.Clamp(limit, 1, 5000);
        var operation = NormalizeOptionalId(operationId, "operationId");
        lock (_gate)
        {
            using var context = OrganizationContext(organizationId);
            var from = Timestamp(window.From);
            var to = Timestamp(window.To);
            return context.WorkItems.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId
                    && item.Status != "done" && item.Status != "cancelled"
                    && (operation == null || item.OperationId == operation))
                .ToList()
                .Where(item => item.DueAt is not null
                    && string.CompareOrdinal(item.DueAt, from) >= 0
                    && string.CompareOrdinal(item.DueAt, to) < 0)
                .OrderBy(item => item.DueAt, StringComparer.Ordinal)
                .ThenBy(item => item.WorkItemId, StringComparer.Ordinal)
                .Take(bounded)
                .Select(ToWorkItemRecord)
                .ToArray();
        }
    }

    public IReadOnlyList<WorkItemDecisionInboxRecord> ListCalendarDecisions(
        string organizationId,
        DateTimeOffset fromInclusive,
        DateTimeOffset toExclusive,
        string? operationId = null,
        int limit = 2000)
    {
        RequireOrganization(organizationId);
        var window = RequireCalendarWindow(fromInclusive, toExclusive);
        var bounded = Math.Clamp(limit, 1, 5000);
        var operation = NormalizeOptionalId(operationId, "operationId");
        lock (_gate)
        {
            using var context = OrganizationContext(organizationId);
            var from = Timestamp(window.From);
            var to = Timestamp(window.To);
            var decisions = context.WorkItemDecisions.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId
                    && item.Status == "open"
                    && (operation == null || item.OperationId == operation))
                .ToList()
                .Where(item => item.DueAt is not null
                    && string.CompareOrdinal(item.DueAt, from) >= 0
                    && string.CompareOrdinal(item.DueAt, to) < 0)
                .OrderBy(item => item.DueAt, StringComparer.Ordinal)
                .ThenBy(item => item.DecisionId, StringComparer.Ordinal)
                .Take(bounded)
                .ToList();
            var workItemIds = decisions.Select(item => item.WorkItemId).Distinct().ToArray();
            var workItems = context.WorkItems.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId && workItemIds.Contains(item.WorkItemId!))
                .ToDictionary(item => item.WorkItemId!, StringComparer.Ordinal);
            return decisions.Where(item => workItems.ContainsKey(item.WorkItemId)).Select(item =>
            {
                var work = workItems[item.WorkItemId];
                return new WorkItemDecisionInboxRecord(
                    ToDecisionRecord(item), work.Title, work.Status);
            }).ToArray();
        }
    }

    public IReadOnlyList<CalendarReservationOverlayRecord> ListCalendarReservations(
        string organizationId,
        DateTimeOffset fromInclusive,
        DateTimeOffset toExclusive,
        DateTimeOffset asOf,
        string? operationId = null,
        string? resourceId = null,
        int limit = 2000)
    {
        RequireOrganization(organizationId);
        var window = RequireCalendarWindow(fromInclusive, toExclusive);
        var bounded = Math.Clamp(limit, 1, 5000);
        var operation = NormalizeOptionalId(operationId, "operationId");
        var resource = NormalizeOptionalId(resourceId, "resourceId");
        lock (_gate)
        {
            using var context = OrganizationContext(organizationId);
            var from = Timestamp(window.From);
            var to = Timestamp(window.To);
            var asOfText = Timestamp(asOf.ToUniversalTime());
            var reservations = context.Reservations.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId
                    && (item.Status == "held" || item.Status == "confirmed")
                    && (operation == null || item.OperationId == operation)
                    && (resource == null || item.ResourceId == resource))
                .ToList()
                .Where(item => string.CompareOrdinal(item.StartAt, to) < 0
                    && string.CompareOrdinal(item.EndAt, from) > 0
                    && !(item.Status == "held" && item.HoldExpiresAt is not null
                        && string.CompareOrdinal(item.HoldExpiresAt, asOfText) <= 0))
                .OrderBy(item => item.StartAt, StringComparer.Ordinal)
                .ThenBy(item => item.ReservationId, StringComparer.Ordinal)
                .Take(bounded)
                .ToList();
            var resourceIds = reservations.Select(item => item.ResourceId).Distinct().ToArray();
            var resources = context.Resources.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId && resourceIds.Contains(item.ResourceId!))
                .ToDictionary(item => item.ResourceId!, item => item.Name, StringComparer.Ordinal);
            return reservations.Select(item => new CalendarReservationOverlayRecord(
                ToReservationRecord(item),
                resources.TryGetValue(item.ResourceId, out var name) ? name : null)).ToArray();
        }
    }

    public IReadOnlyList<CalendarTriggerOverlayRecord> ListCalendarTriggers(
        string organizationId,
        DateTimeOffset fromInclusive,
        DateTimeOffset toExclusive,
        int limit = 2000)
    {
        RequireOrganization(organizationId);
        var window = RequireCalendarWindow(fromInclusive, toExclusive);
        var bounded = Math.Clamp(limit, 1, 5000);
        lock (_gate)
        {
            using var context = OrganizationContext(organizationId);
            var from = Timestamp(window.From);
            var to = Timestamp(window.To);
            var triggers = context.Triggers.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId
                    && item.Kind == "time" && item.Enabled == 1
                    && (item.Status == "scheduled" || item.Status == "due"))
                .ToList()
                .Where(item => item.NextDueAt is not null
                    && string.CompareOrdinal(item.NextDueAt, from) >= 0
                    && string.CompareOrdinal(item.NextDueAt, to) < 0)
                .OrderBy(item => item.NextDueAt, StringComparer.Ordinal)
                .ThenBy(item => item.TriggerId, StringComparer.Ordinal)
                .Take(bounded)
                .ToList();
            var rows = new List<CalendarTriggerOverlayRecord>();
            foreach (var trigger in triggers)
            {
                var version = context.RuleVersions.AsNoTracking().SingleOrDefault(item =>
                    item.OrganizationId == organizationId
                    && item.RuleId == trigger.RuleId && item.Version == trigger.RuleVersion);
                var rule = context.Rules.AsNoTracking().SingleOrDefault(item =>
                    item.OrganizationId == organizationId && item.RuleId == trigger.RuleId);
                if (version is null || rule is null)
                {
                    continue;
                }

                using var document = JsonDocument.Parse(version.ActionsJson);
                var hasReport = document.RootElement.ValueKind == JsonValueKind.Array
                    && document.RootElement.EnumerateArray().Any(action =>
                        action.ValueKind == JsonValueKind.Object
                        && action.TryGetProperty("kind", out var kind)
                        && kind.ValueKind == JsonValueKind.String
                        && kind.GetString() == RuleCatalogue.ReportGenerateAction);
                if (hasReport)
                {
                    continue;
                }

                var definition = JsonSerializer.Deserialize<RuleTriggerDefinition>(
                    version.TriggerJson, RuleJson.Options)
                    ?? throw new OperationsValidationException("Stored rule trigger definition is invalid.");
                var record = new RuleTriggerRecord(
                    trigger.TriggerId!, trigger.OrganizationId, trigger.RuleId,
                    trigger.RuleVersion, trigger.Kind, trigger.Enabled != 0,
                    definition, ParseTimestamp(trigger.CreatedAt), ParseTimestamp(trigger.UpdatedAt),
                    trigger.Status, ParseNullableTimestamp(trigger.NextDueAt),
                    ParseNullableTimestamp(trigger.LastFiredAt), trigger.CatchUpPolicy,
                    trigger.CatchUpLimit, trigger.RetryMaxAttempts, trigger.RetryBaseSeconds,
                    trigger.AttemptCount, trigger.FailureCode, trigger.LastOutcome,
                    trigger.ClaimedBy, ParseNullableTimestamp(trigger.ClaimedAt),
                    ParseNullableTimestamp(trigger.ClaimedScheduledFor), trigger.LeaseToken,
                    ParseNullableTimestamp(trigger.LeaseExpiresAt),
                    ParseNullableTimestamp(trigger.ScheduledReferenceAt),
                    trigger.LastSkippedCount, ParseNullableTimestamp(trigger.LastSkippedFirstFor),
                    ParseNullableTimestamp(trigger.LastSkippedLastFor), trigger.CatchUpRemaining);
                rows.Add(new CalendarTriggerOverlayRecord(record, rule.Name));
            }

            return rows;
        }
    }

    private static (DateTimeOffset From, DateTimeOffset To) RequireCalendarWindow(
        DateTimeOffset fromInclusive,
        DateTimeOffset toExclusive)
    {
        var from = fromInclusive.ToUniversalTime();
        var to = toExclusive.ToUniversalTime();
        if (to <= from)
        {
            throw new OperationsValidationException(
                "The calendar window end must be after the start.");
        }

        return (from, to);
    }

    private static bool CommitmentOverlaps(
        CommitmentRecord commitment,
        DateTimeOffset fromInclusive,
        DateTimeOffset toExclusive)
    {
        if (commitment.ServiceWindowStart is not null && commitment.ServiceWindowEnd is not null)
        {
            return commitment.ServiceWindowStart.Value < toExclusive
                && commitment.ServiceWindowEnd.Value > fromInclusive;
        }

        var due = commitment.EffectiveDueAt ?? commitment.DueAt;
        return due is not null && due.Value >= fromInclusive && due.Value < toExclusive;
    }

    private static OrganizationTimeZoneRecord? ReadOrganizationTimeZone(
        OperationsDbContext context,
        string organizationId)
    {
        var entity = context.OrganizationTimeZones.AsNoTracking()
            .SingleOrDefault(item => item.OrganizationId == organizationId);
        return entity is null ? null : ToOrganizationTimeZone(entity);
    }

    private static OrganizationTimeZoneRecord ToOrganizationTimeZone(OrganizationTimeZoneEntity entity) =>
        new(entity.OrganizationId, entity.TimeZone, ParseTimestamp(entity.UpdatedAt), entity.UpdatedByUserId);

    private static OperationsCalendarRecord? LoadCalendar(
        OperationsDbContext context,
        string organizationId,
        string calendarId)
    {
        var entity = context.Calendars.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.CalendarId == calendarId);
        return entity is null ? null : ToCalendarRecord(entity);
    }

    private static OperationsCalendarRecord ToCalendarRecord(CalendarEntity entity) =>
        new(
            entity.CalendarId!,
            entity.OrganizationId,
            entity.Name,
            entity.Description,
            entity.TimeZone,
            ReadJsonList<OperationsCalendarWeeklyWindow>(entity.WeeklyWindowsJson),
            ReadJsonList<OperationsCalendarDateOverride>(entity.DateOverridesJson),
            ReadJsonList<OperationsCalendarDatedException>(entity.DatedExceptionsJson),
            ReadJsonList<OperationsCalendarClosure>(entity.ClosuresJson),
            entity.Version,
            ParseTimestamp(entity.CreatedAt),
            ParseTimestamp(entity.UpdatedAt));

    private static void InsertCalendarRow(OperationsDbContext context, OperationsCalendarRecord record)
    {
        var entity = context.Calendars.SingleOrDefault(item => item.CalendarId == record.CalendarId);
        if (entity is null)
        {
            entity = new CalendarEntity { CalendarId = record.CalendarId };
            context.Calendars.Add(entity);
        }

        entity.OrganizationId = record.OrganizationId;
        entity.Name = record.Name;
        entity.Description = record.Description;
        entity.TimeZone = record.TimeZone;
        entity.WeeklyWindowsJson = JsonSerializer.Serialize(record.WeeklyWindows, OperationsJson.Options);
        entity.DateOverridesJson = JsonSerializer.Serialize(record.DateOverrides, OperationsJson.Options);
        entity.DatedExceptionsJson = JsonSerializer.Serialize(record.DatedExceptions, OperationsJson.Options);
        entity.ClosuresJson = JsonSerializer.Serialize(record.Closures, OperationsJson.Options);
        entity.Version = record.Version;
        entity.CreatedAt = Timestamp(record.CreatedAt);
        entity.UpdatedAt = Timestamp(record.UpdatedAt);
    }
}
