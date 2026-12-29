using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace StoryForge.Operations.Data;

internal sealed partial class CoreWorkRepository
{
    public CommitmentChangeResult? CreateCommitment(
        string organizationId,
        string operationId,
        string? kind,
        string? title,
        DateTimeOffset? dueAt,
        DateTimeOffset? serviceWindowStart,
        DateTimeOffset? serviceWindowEnd,
        string? timeZone,
        string? responsiblePartyId,
        OperationsActor actor,
        DateTimeOffset now,
        string? calendarId = null,
        string? deadlineKind = null,
        int? deadlineAmount = null)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        var cleanKind = kind?.Trim() ?? string.Empty;
        if (!OperationsDefinitionValidator.IsSafeToken(cleanKind, 64))
        {
            throw new OperationsValidationException("kind is required and must be a safe identifier.");
        }

        var cleanTitle = OptionalText(title, 200, "title");
        var cleanParty = OptionalIdentifier(responsiblePartyId, "responsiblePartyId");
        var cleanCalendarId = OptionalIdentifier(calendarId, "calendarId");
        var requestedDeadlineKind = deadlineKind is null
            ? CommitmentDeadlineKinds.Fixed
            : NormalizeDeadlineKind(deadlineKind);
        if (requestedDeadlineKind is CommitmentDeadlineKinds.Fixed && deadlineAmount is not null)
        {
            throw new OperationsValidationException(
                "deadlineAmount requires deadlineKind business_days or business_hours.");
        }

        var businessDeadline = requestedDeadlineKind is not CommitmentDeadlineKinds.Fixed;
        if (businessDeadline)
        {
            if (dueAt is not null || serviceWindowStart is not null || serviceWindowEnd is not null)
            {
                throw new OperationsValidationException(
                    "Provide dueAt, a service window, or a business deadline, not more than one.");
            }

            if (cleanCalendarId is null)
            {
                throw new OperationsValidationException(
                    "calendarId is required when deadlineKind is business_days or business_hours.");
            }

            RequireDeadlineAmount(deadlineAmount, requestedDeadlineKind);
        }
        else if (deadlineKind is not null
                 && !string.Equals(deadlineKind.Trim(), CommitmentDeadlineKinds.Fixed, StringComparison.OrdinalIgnoreCase))
        {
            throw new OperationsValidationException(
                "deadlineKind must be fixed, business_days or business_hours.");
        }

        var (fixedDue, fixedStart, fixedEnd) = businessDeadline
            ? (null, null, null)
            : NormalizeCommitmentDue(dueAt, serviceWindowStart, serviceWindowEnd);
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            if (!context.Operations.AsNoTracking().Any(item =>
                    item.OrganizationId == organizationId && item.OperationId == operationId))
            {
                return null;
            }

            if (cleanParty is not null
                && !context.Parties.AsNoTracking().Any(item =>
                    item.OrganizationId == organizationId && item.PartyId == cleanParty))
            {
                throw new OperationsValidationException("responsiblePartyId was not found in the organization.");
            }

            var calendar = cleanCalendarId is null
                ? null
                : LoadCalendarRow(context, organizationId, cleanCalendarId!)
                    ?? throw new OperationsValidationException("calendarId was not found in the organization.");
            string cleanZone;
            if (calendar is not null)
            {
                cleanZone = string.IsNullOrWhiteSpace(timeZone) ? calendar.TimeZone : RequireIanaTimeZone(timeZone);
                if (!string.Equals(cleanZone, calendar.TimeZone, StringComparison.Ordinal))
                {
                    throw new OperationsValidationException(
                        "timeZone must match the governing calendar timeZone when calendarId is supplied.");
                }
            }
            else
            {
                cleanZone = RequireIanaTimeZone(timeZone);
            }

            DateTimeOffset? cleanDue = fixedDue;
            var cleanStart = fixedStart;
            var cleanEnd = fixedEnd;
            var cleanDeadlineAmount = businessDeadline ? deadlineAmount : null;
            DateTimeOffset? cleanAnchor = null;
            if (businessDeadline)
            {
                cleanAnchor = now.ToUniversalTime();
                cleanDue = ComputeBusinessDeadline(
                    calendar!, cleanAnchor.Value, requestedDeadlineKind, cleanDeadlineAmount!.Value);
            }
            else if (calendar is not null && cleanStart is not null && cleanEnd is not null
                     && !OperationsCalendarResolver.IsWindowWithinOpenHours(calendar, cleanStart.Value, cleanEnd.Value))
            {
                throw new OperationsValidationException(
                    "serviceWindowStart and serviceWindowEnd must fall inside one open window of the governing calendar.");
            }

            var commitmentId = OperationsIds.NewCommitment();
            var entity = new CommitmentEntity
            {
                CommitmentId = commitmentId,
                OrganizationId = organizationId,
                OperationId = operationId,
                Kind = cleanKind,
                Title = cleanTitle,
                DueAt = Timestamp(cleanDue),
                ServiceWindowStart = Timestamp(cleanStart),
                ServiceWindowEnd = Timestamp(cleanEnd),
                TimeZone = cleanZone,
                ResponsiblePartyId = cleanParty,
                State = CommitmentStates.Promised,
                CreatedAt = Timestamp(now),
                UpdatedAt = Timestamp(now),
                CalendarId = cleanCalendarId,
                DeadlineKind = requestedDeadlineKind,
                DeadlineAmount = cleanDeadlineAmount,
                DeadlineAnchorAt = Timestamp(cleanAnchor),
            };
            context.Commitments.Add(entity);
            var timelineId = InsertTimeline(
                context,
                organizationId,
                operationId,
                "commitment",
                commitmentId,
                "commitment.created",
                actor,
                "commitment.created",
                new Dictionary<string, object?>
                {
                    ["kind"] = cleanKind,
                    ["state"] = CommitmentStates.Promised,
                },
                now);
            var record = EnrichCommitment(context, ReadCommitment(entity));
            SaveChanges(context);
            transaction.Commit();
            return new CommitmentChangeResult(record, record, timelineId, true);
        }
    }

    public CommitmentRecord? GetCommitment(string organizationId, string operationId, string commitmentId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        RequireIdentifier(commitmentId, "commitmentId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            var row = context.Commitments.AsNoTracking().SingleOrDefault(item =>
                item.OrganizationId == organizationId
                && item.OperationId == operationId
                && item.CommitmentId == commitmentId);
            return row is null ? null : EnrichCommitment(context, ReadCommitment(row));
        }
    }

    public IReadOnlyList<CommitmentRecord> ListCommitments(
        string organizationId,
        string operationId,
        string? state = null)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        if (state is not null)
        {
            RequireState(state, "state");
        }

        lock (_gate)
        {
            using var context = Open(organizationId);
            var query = context.Commitments.AsNoTracking().Where(item =>
                item.OrganizationId == organizationId && item.OperationId == operationId);
            if (state is not null)
            {
                query = query.Where(item => item.State == state);
            }

            return query.OrderBy(item => item.CreatedAt).ThenBy(item => item.CommitmentId)
                .ToList().Select(item => EnrichCommitment(context, ReadCommitment(item))).ToArray();
        }
    }

    public CommitmentChangeResult? ChangeCommitmentDue(
        string organizationId,
        string operationId,
        string commitmentId,
        CommitmentDueInput input,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        RequireIdentifier(commitmentId, "commitmentId");
        ArgumentNullException.ThrowIfNull(input);
        var inputDueProvided = input.DueAt is not null
            || input.ServiceWindowStart is not null
            || input.ServiceWindowEnd is not null;
        var requestedKind = input.DeadlineKind is null ? null : NormalizeDeadlineKind(input.DeadlineKind);
        var inputDeadlineProvided = input.DeadlineKind is not null || input.DeadlineAmount is not null;
        if (inputDueProvided && inputDeadlineProvided)
        {
            throw new OperationsValidationException(
                "Provide dueAt, a service window, or business deadline fields, not more than one group.");
        }

        if (requestedKind is CommitmentDeadlineKinds.Fixed && input.DeadlineAmount is not null)
        {
            throw new OperationsValidationException(
                "deadlineAmount requires deadlineKind business_days or business_hours.");
        }

        if (requestedKind is CommitmentDeadlineKinds.BusinessDays or CommitmentDeadlineKinds.BusinessHours)
        {
            RequireDeadlineAmount(input.DeadlineAmount, requestedKind);
        }

        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var entity = context.Commitments.SingleOrDefault(item =>
                item.OrganizationId == organizationId
                && item.OperationId == operationId
                && item.CommitmentId == commitmentId);
            if (entity is null)
            {
                return null;
            }

            var current = ReadCommitment(entity);
            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            if (CommitmentStates.IsTerminal(current.State))
            {
                throw new OperationsConflictException(
                    "A fulfilled or cancelled commitment cannot change its due terms.");
            }

            var cleanCalendarId = input.CalendarId is null
                ? current.CalendarId
                : OptionalIdentifier(input.CalendarId, "calendarId");
            var calendar = cleanCalendarId is null
                ? null
                : LoadCalendarRow(context, organizationId, cleanCalendarId!)
                    ?? throw new OperationsValidationException("calendarId was not found in the organization.");
            var zone = input.TimeZone is not null
                ? RequireIanaTimeZone(input.TimeZone)
                : input.CalendarId is not null && calendar is not null
                    ? calendar.TimeZone
                    : current.TimeZone;
            if (calendar is not null && !string.Equals(zone, calendar.TimeZone, StringComparison.Ordinal))
            {
                throw new OperationsValidationException(
                    "timeZone must match the governing calendar timeZone when calendarId is supplied.");
            }

            var cleanDue = current.DueAt;
            var cleanStart = current.ServiceWindowStart;
            var cleanEnd = current.ServiceWindowEnd;
            var cleanKind = current.DeadlineKind;
            var cleanAmount = current.DeadlineAmount;
            var cleanAnchor = current.DeadlineAnchorAt;
            if (inputDueProvided)
            {
                (cleanDue, cleanStart, cleanEnd) = NormalizeCommitmentDue(
                    input.DueAt, input.ServiceWindowStart, input.ServiceWindowEnd);
                cleanKind = CommitmentDeadlineKinds.Fixed;
                cleanAmount = null;
                cleanAnchor = null;
                if (calendar is not null && cleanStart is not null && cleanEnd is not null
                    && !OperationsCalendarResolver.IsWindowWithinOpenHours(calendar, cleanStart.Value, cleanEnd.Value))
                {
                    throw new OperationsValidationException(
                        "serviceWindowStart and serviceWindowEnd must fall inside one open window of the governing calendar.");
                }
            }
            else if (inputDeadlineProvided || input.CalendarId is not null)
            {
                cleanKind = requestedKind ?? current.DeadlineKind;
                if (cleanKind == CommitmentDeadlineKinds.Fixed)
                {
                    if (current.DeadlineKind is CommitmentDeadlineKinds.BusinessDays or CommitmentDeadlineKinds.BusinessHours
                        && input.DeadlineKind is null)
                    {
                        throw new OperationsValidationException(
                            "Provide dueAt or a service window when changing a business deadline to fixed.");
                    }

                    cleanAmount = null;
                    cleanAnchor = null;
                }
                else
                {
                    if (calendar is null)
                    {
                        throw new OperationsValidationException(
                            "calendarId is required when deadlineKind is business_days or business_hours.");
                    }

                    cleanAmount = input.DeadlineAmount ?? current.DeadlineAmount;
                    RequireDeadlineAmount(cleanAmount, cleanKind);
                    cleanAnchor = input.CalendarId is not null && input.DeadlineKind is null && input.DeadlineAmount is null
                        ? current.DeadlineAnchorAt ?? now.ToUniversalTime()
                        : now.ToUniversalTime();
                    cleanStart = null;
                    cleanEnd = null;
                    cleanDue = ComputeBusinessDeadline(calendar, cleanAnchor.Value, cleanKind, cleanAmount!.Value);
                }
            }
            else if (calendar is not null && cleanStart is not null && cleanEnd is not null
                     && !OperationsCalendarResolver.IsWindowWithinOpenHours(calendar, cleanStart.Value, cleanEnd.Value))
            {
                throw new OperationsValidationException(
                    "serviceWindowStart and serviceWindowEnd must fall inside one open window of the governing calendar.");
            }

            var changedFields = new List<string>();
            if (!DatesEqual(current.DueAt, cleanDue)) changedFields.Add("dueAt");
            if (!DatesEqual(current.ServiceWindowStart, cleanStart)) changedFields.Add("serviceWindowStart");
            if (!DatesEqual(current.ServiceWindowEnd, cleanEnd)) changedFields.Add("serviceWindowEnd");
            if (!string.Equals(current.TimeZone, zone, StringComparison.Ordinal)) changedFields.Add("timeZone");
            if (!string.Equals(current.CalendarId, cleanCalendarId, StringComparison.Ordinal)) changedFields.Add("calendarId");
            if (!string.Equals(current.DeadlineKind, cleanKind, StringComparison.Ordinal)) changedFields.Add("deadlineKind");
            if (current.DeadlineAmount != cleanAmount) changedFields.Add("deadlineAmount");
            if (changedFields.Count == 0)
            {
                var unchanged = EnrichCommitment(context, current);
                transaction.Commit();
                return new CommitmentChangeResult(unchanged, unchanged, string.Empty, false);
            }

            entity.DueAt = Timestamp(cleanDue);
            entity.ServiceWindowStart = Timestamp(cleanStart);
            entity.ServiceWindowEnd = Timestamp(cleanEnd);
            entity.TimeZone = zone;
            entity.CalendarId = cleanCalendarId;
            entity.DeadlineKind = cleanKind;
            entity.DeadlineAmount = cleanAmount;
            entity.DeadlineAnchorAt = Timestamp(cleanAnchor);
            entity.UpdatedAt = Timestamp(now);
            var updated = current with
            {
                DueAt = cleanDue,
                ServiceWindowStart = cleanStart,
                ServiceWindowEnd = cleanEnd,
                TimeZone = zone,
                CalendarId = cleanCalendarId,
                DeadlineKind = cleanKind,
                DeadlineAmount = cleanAmount,
                DeadlineAnchorAt = cleanAnchor,
                UpdatedAt = now,
            };
            updated = EnrichCommitment(context, updated);
            var timelineId = InsertTimeline(
                context,
                organizationId,
                operationId,
                "commitment",
                commitmentId,
                "commitment.due_changed",
                actor,
                "commitment.due_changed",
                new Dictionary<string, object?> { ["changedFields"] = changedFields },
                now);
            SaveChanges(context);
            transaction.Commit();
            return new CommitmentChangeResult(current, updated, timelineId, true);
        }
    }

    public CommitmentChangeResult? FulfillCommitment(
        string organizationId,
        string operationId,
        string commitmentId,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        RequireIdentifier(commitmentId, "commitmentId");
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var entity = context.Commitments.SingleOrDefault(item =>
                item.OrganizationId == organizationId
                && item.OperationId == operationId
                && item.CommitmentId == commitmentId);
            if (entity is null)
            {
                return null;
            }

            var current = ReadCommitment(entity);
            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            if (CommitmentStates.IsTerminal(current.State))
            {
                throw new OperationsConflictException("The commitment is already fulfilled or cancelled.");
            }

            entity.State = CommitmentStates.Fulfilled;
            entity.FulfilledAt = Timestamp(now);
            entity.UpdatedAt = Timestamp(now);
            var updated = EnrichCommitment(context, current with
            {
                State = CommitmentStates.Fulfilled,
                FulfilledAt = now,
                UpdatedAt = now,
            });
            var timelineId = InsertTimeline(
                context,
                organizationId,
                operationId,
                "commitment",
                commitmentId,
                "commitment.fulfilled",
                actor,
                "commitment.fulfilled",
                new Dictionary<string, object?>
                {
                    ["priorState"] = current.State,
                    ["state"] = CommitmentStates.Fulfilled,
                },
                now);
            SaveChanges(context);
            transaction.Commit();
            return new CommitmentChangeResult(current, updated, timelineId, true);
        }
    }

    public CommitmentChangeResult? CancelCommitment(
        string organizationId,
        string operationId,
        string commitmentId,
        string? reasonCode,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        RequireIdentifier(commitmentId, "commitmentId");
        var reason = OperationsDefinitionValidator.OptionalSafeToken(reasonCode, "reasonCode");
        lock (_gate)
        {
            using var context = Open(organizationId);
            using var transaction = context.Database.BeginTransaction();
            var entity = context.Commitments.SingleOrDefault(item =>
                item.OrganizationId == organizationId
                && item.OperationId == operationId
                && item.CommitmentId == commitmentId);
            if (entity is null)
            {
                return null;
            }

            var current = ReadCommitment(entity);
            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            if (CommitmentStates.IsTerminal(current.State))
            {
                throw new OperationsConflictException("The commitment is already fulfilled or cancelled.");
            }

            entity.State = CommitmentStates.Cancelled;
            entity.CancelledAt = Timestamp(now);
            entity.CancellationReasonCode = reason;
            entity.UpdatedAt = Timestamp(now);
            var metadata = new Dictionary<string, object?>
            {
                ["priorState"] = current.State,
                ["state"] = CommitmentStates.Cancelled,
            };
            if (reason is not null)
            {
                metadata["reasonCode"] = reason;
            }

            var timelineId = InsertTimeline(
                context,
                organizationId,
                operationId,
                "commitment",
                commitmentId,
                "commitment.cancelled",
                actor,
                "commitment.cancelled",
                metadata,
                now);
            var updated = EnrichCommitment(context, current with
            {
                State = CommitmentStates.Cancelled,
                CancelledAt = now,
                CancellationReasonCode = reason,
                UpdatedAt = now,
            });
            SaveChanges(context);
            transaction.Commit();
            return new CommitmentChangeResult(current, updated, timelineId, true);
        }
    }

    private static CommitmentRecord ReadCommitment(CommitmentEntity row)
    {
        var dueAt = ParseNullableTimestamp(row.DueAt);
        var kind = row.DeadlineKind;
        return new CommitmentRecord(
            row.CommitmentId!,
            row.OrganizationId,
            row.OperationId,
            row.Kind,
            row.Title,
            dueAt,
            ParseNullableTimestamp(row.ServiceWindowStart),
            ParseNullableTimestamp(row.ServiceWindowEnd),
            row.TimeZone,
            row.ResponsiblePartyId,
            row.State,
            ParseTimestamp(row.CreatedAt),
            ParseTimestamp(row.UpdatedAt),
            ParseNullableTimestamp(row.FulfilledAt),
            ParseNullableTimestamp(row.CancelledAt),
            row.CancellationReasonCode,
            row.CalendarId,
            kind,
            row.DeadlineAmount,
            ParseNullableTimestamp(row.DeadlineAnchorAt),
            kind == CommitmentDeadlineKinds.Fixed ? dueAt : null,
            null);
    }

    private static CommitmentRecord EnrichCommitment(OperationsDbContext context, CommitmentRecord record)
    {
        OperationsCalendarRecord? calendar = null;
        if (record.CalendarId is not null)
        {
            calendar = LoadCalendarRow(context, record.OrganizationId, record.CalendarId);
        }

        var breach = context.CommitmentBreaches.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == record.OrganizationId && item.CommitmentId == record.CommitmentId);
        return record with
        {
            EffectiveDueAt = EffectiveCommitmentDue(record, calendar),
            BreachedAt = breach is null ? null : ParseTimestamp(breach.BreachedAt),
        };
    }

    internal static DateTimeOffset? EffectiveCommitmentDue(
        CommitmentRecord commitment,
        OperationsCalendarRecord? calendar)
    {
        if (commitment.DeadlineKind is CommitmentDeadlineKinds.BusinessDays or CommitmentDeadlineKinds.BusinessHours
            && calendar is not null
            && commitment.DeadlineAmount is > 0
            && commitment.DeadlineAnchorAt is not null)
        {
            try
            {
                return commitment.DeadlineKind == CommitmentDeadlineKinds.BusinessDays
                    ? OperationsCalendarResolver.AddBusinessDays(
                        calendar, commitment.DeadlineAnchorAt.Value, commitment.DeadlineAmount.Value)
                    : OperationsCalendarResolver.AddBusinessHours(
                        calendar, commitment.DeadlineAnchorAt.Value, commitment.DeadlineAmount.Value);
            }
            catch (OperationsValidationException)
            {
                return commitment.DueAt;
            }
        }

        return commitment.DueAt;
    }

    internal static (DateTimeOffset? ReferenceAt, DateTimeOffset? BreachAt) CommitmentRiskInstants(
        CommitmentRecord commitment,
        OperationsCalendarRecord? calendar)
    {
        if (commitment.ServiceWindowStart is not null && commitment.ServiceWindowEnd is not null)
        {
            return (commitment.ServiceWindowStart, commitment.ServiceWindowEnd);
        }

        var due = EffectiveCommitmentDue(commitment, calendar);
        return (due, due);
    }

    private static bool DatesEqual(DateTimeOffset? left, DateTimeOffset? right) =>
        left is null ? right is null : right is not null && left.Value == right.Value;

    private static (DateTimeOffset? Due, DateTimeOffset? Start, DateTimeOffset? End) NormalizeCommitmentDue(
        DateTimeOffset? dueAt,
        DateTimeOffset? serviceWindowStart,
        DateTimeOffset? serviceWindowEnd)
    {
        var hasDue = dueAt is not null;
        var hasStart = serviceWindowStart is not null;
        var hasEnd = serviceWindowEnd is not null;
        if (hasDue && (hasStart || hasEnd))
        {
            throw new OperationsValidationException("Provide dueAt or a service window, not both.");
        }

        if (!hasDue && (!hasStart || !hasEnd))
        {
            throw new OperationsValidationException("Provide dueAt or both serviceWindowStart and serviceWindowEnd.");
        }

        if (hasStart && hasEnd && serviceWindowEnd!.Value <= serviceWindowStart!.Value)
        {
            throw new OperationsValidationException("serviceWindowEnd must be later than serviceWindowStart.");
        }

        return (dueAt?.ToUniversalTime(), serviceWindowStart?.ToUniversalTime(), serviceWindowEnd?.ToUniversalTime());
    }

    private static string RequireIanaTimeZone(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return OperationsTimeZones.Default;
        }

        return OperationsTimeZones.RequireIana(value);
    }

    private static string NormalizeDeadlineKind(string value)
    {
        var kind = value.Trim().ToLowerInvariant();
        if (!CommitmentDeadlineKinds.IsValid(kind))
        {
            throw new OperationsValidationException("deadlineKind must be fixed, business_days or business_hours.");
        }

        return kind;
    }

    private static void RequireDeadlineAmount(int? amount, string kind)
    {
        if (amount is null)
        {
            throw new OperationsValidationException(
                "deadlineAmount is required when deadlineKind is business_days or business_hours.");
        }

        if (kind == CommitmentDeadlineKinds.BusinessDays)
        {
            if (amount < 1 || amount > OperationsCalendarResolver.HorizonDays)
            {
                throw new OperationsValidationException(
                    $"deadlineAmount for business_days must be between 1 and {OperationsCalendarResolver.HorizonDays}.");
            }

            return;
        }

        if (amount < 1 || amount > OperationsCalendarResolver.HorizonDays * 24)
        {
            throw new OperationsValidationException(
                $"deadlineAmount for business_hours must be between 1 and {OperationsCalendarResolver.HorizonDays * 24}.");
        }
    }

    private static DateTimeOffset ComputeBusinessDeadline(
        OperationsCalendarRecord calendar,
        DateTimeOffset anchor,
        string kind,
        int amount) =>
        kind == CommitmentDeadlineKinds.BusinessDays
            ? OperationsCalendarResolver.AddBusinessDays(calendar, anchor, amount)
            : OperationsCalendarResolver.AddBusinessHours(calendar, anchor, amount);

    private static OperationsCalendarRecord ReadCalendar(CalendarEntity row) =>
        new(
            row.CalendarId!,
            row.OrganizationId,
            row.Name,
            row.Description,
            row.TimeZone,
            JsonSerializer.Deserialize<OperationsCalendarWeeklyWindow[]>(row.WeeklyWindowsJson, OperationsJson.Options) ?? [],
            JsonSerializer.Deserialize<OperationsCalendarDateOverride[]>(row.DateOverridesJson, OperationsJson.Options) ?? [],
            JsonSerializer.Deserialize<OperationsCalendarDatedException[]>(row.DatedExceptionsJson, OperationsJson.Options) ?? [],
            JsonSerializer.Deserialize<OperationsCalendarClosure[]>(row.ClosuresJson, OperationsJson.Options) ?? [],
            row.Version,
            ParseTimestamp(row.CreatedAt),
            ParseTimestamp(row.UpdatedAt));

    private static OperationsCalendarRecord? LoadCalendarRow(
        OperationsDbContext context,
        string organizationId,
        string calendarId)
    {
        var row = context.Calendars.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.CalendarId == calendarId);
        return row is null ? null : ReadCalendar(row);
    }

    private static Dictionary<string, OperationsCalendarRecord> LoadAllCalendars(
        OperationsDbContext context,
        string organizationId)
    {
        var result = new Dictionary<string, OperationsCalendarRecord>(StringComparer.Ordinal);
        foreach (var row in context.Calendars.AsNoTracking().Where(item => item.OrganizationId == organizationId).ToList())
        {
            var record = ReadCalendar(row);
            result[record.CalendarId] = record;
        }

        return result;
    }

    private static OrganizationTimeZoneRecord? ReadOrganizationTimeZone(
        OperationsDbContext context,
        string organizationId)
    {
        var row = context.OrganizationTimeZones.AsNoTracking()
            .SingleOrDefault(item => item.OrganizationId == organizationId);
        return row is null
            ? null
            : new OrganizationTimeZoneRecord(
                row.OrganizationId,
                row.TimeZone,
                ParseNullableTimestamp(row.UpdatedAt),
                row.UpdatedByUserId);
    }

    private static void RequireState(string? value, string name)
    {
        if (!OperationsDefinitionValidator.IsSafeToken(value, 64))
        {
            throw new OperationsValidationException($"{name} must be a safe state identifier.");
        }
    }
}
