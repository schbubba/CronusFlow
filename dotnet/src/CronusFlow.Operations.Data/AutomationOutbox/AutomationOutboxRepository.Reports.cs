using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Operations.Data;

internal sealed partial class AutomationOutboxRepository
{
    public IReadOnlyList<SavedViewRecord> ListSavedViews(
        string organizationId,
        string ownerUserId,
        string? viewType = null)
    {
        RequireOrganization(organizationId);
        var cleanOwner = OptionalIdentifier(ownerUserId, "ownerUserId");
        var cleanType = string.IsNullOrWhiteSpace(viewType)
            ? null : viewType.Trim().ToLowerInvariant();
        if (cleanType is not null && !SavedViewTypes.IsValid(cleanType))
        {
            throw new OperationsValidationException("viewType is not valid.");
        }

        using var context = CreateOrgContext(organizationId);
        var query = context.OperationsSavedViews
            .AsNoTracking()
            .Where(item =>
                item.OrganizationId == organizationId
                && ((cleanOwner != null && item.OwnerUserId == cleanOwner) || item.Shared == 1));
        if (cleanType is not null)
        {
            query = query.Where(item => item.ViewType == cleanType);
        }

        return query
            .OrderByDescending(item => item.UpdatedAt)
            .ThenBy(item => item.ViewId)
            .Take(100)
            .ToList()
            .Select(ToSavedViewRecord)
            .ToArray();
    }

    public SavedViewRecord? GetSavedView(string organizationId, string viewId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(viewId, "viewId");
        using var context = CreateOrgContext(organizationId);
        var row = context.OperationsSavedViews.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.ViewId == viewId);
        return row is null ? null : ToSavedViewRecord(row);
    }

    public SavedViewRecord CreateSavedView(
        string organizationId,
        string ownerUserId,
        SavedViewWriteInput input,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        var owner = OptionalIdentifier(ownerUserId, "ownerUserId")!;
        var name = RequireSavedViewName(input.Name);
        var viewType = RequireSavedViewType(input.ViewType);
        var filters = NormalizeJsonObject(input.Filters, "filters");
        var display = NormalizeJsonObject(input.Display, "display");
        var shared = input.Shared ?? false;
        var viewId = OperationsIds.NewSavedView();
        using var context = CreateOrgContext(organizationId);
        var row = new OperationsSavedViewEntity
        {
            OrganizationId = organizationId,
            ViewId = viewId,
            OwnerUserId = owner,
            Name = name,
            ViewType = viewType,
            FiltersJson = filters,
            DisplayJson = display,
            Shared = shared ? 1 : 0,
            Version = 1,
            CreatedAt = Timestamp(now),
            UpdatedAt = Timestamp(now),
        };
        context.OperationsSavedViews.Add(row);
        context.SaveChanges();
        return ToSavedViewRecord(row);
    }

    public SavedViewRecord? UpdateSavedView(
        string organizationId,
        string viewId,
        string ownerUserId,
        SavedViewWriteInput input,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(viewId, "viewId");
        var owner = OptionalIdentifier(ownerUserId, "ownerUserId")!;
        using var context = CreateOrgContext(organizationId);
        var current = context.OperationsSavedViews.SingleOrDefault(item =>
            item.OrganizationId == organizationId
            && item.ViewId == viewId
            && item.OwnerUserId == owner);
        if (current is null)
        {
            return null;
        }

        var name = input.Name is null ? current.Name : RequireSavedViewName(input.Name);
        var viewType = input.ViewType is null ? current.ViewType : RequireSavedViewType(input.ViewType);
        var filters = input.Filters is null
            ? current.FiltersJson
            : NormalizeJsonObject(input.Filters, "filters");
        var display = input.Display is null
            ? current.DisplayJson
            : NormalizeJsonObject(input.Display, "display");
        current.Name = name;
        current.ViewType = viewType;
        current.FiltersJson = filters;
        current.DisplayJson = display;
        current.Shared = (input.Shared ?? current.Shared != 0) ? 1 : 0;
        current.Version++;
        current.UpdatedAt = Timestamp(now);
        context.SaveChanges();
        return ToSavedViewRecord(current);
    }

    public bool DeleteSavedView(string organizationId, string viewId, string ownerUserId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(viewId, "viewId");
        var owner = OptionalIdentifier(ownerUserId, "ownerUserId")!;
        using var context = CreateOrgContext(organizationId);
        var row = context.OperationsSavedViews.SingleOrDefault(item =>
            item.OrganizationId == organizationId
            && item.ViewId == viewId
            && item.OwnerUserId == owner);
        if (row is null)
        {
            return false;
        }

        context.OperationsSavedViews.Remove(row);
        context.SaveChanges();
        return true;
    }

    public OperationsExportData ExportPhase7Rows(
        string organizationId,
        string dataset,
        DateTimeOffset? from,
        DateTimeOffset? to,
        int limit)
    {
        RequireOrganization(organizationId);
        var cleanDataset = dataset.Trim().ToLowerInvariant();
        if (cleanDataset is not ("operations" or "work_items" or "commitments"
            or "reservations" or "resources" or "events"))
        {
            throw new OperationsValidationException(
                "dataset must be operations, work_items, commitments, reservations, resources or events.");
        }

        if (limit is < 1 or > 5000)
        {
            throw new OperationsValidationException("limit must be between 1 and 5000.");
        }

        if (from is not null && to is not null && to <= from)
        {
            throw new OperationsValidationException("to must be after from.");
        }

        var fromText = from is null ? null : Timestamp(from.Value.ToUniversalTime());
        var toText = to is null ? null : Timestamp(to.Value.ToUniversalTime());
        using var context = CreateOrgContext(organizationId);
        var columns = ExportColumns(cleanDataset);
        var rows = new List<Dictionary<string, object?>>();
        var truncated = false;
        void AddRows(IEnumerable<Dictionary<string, object?>> source)
        {
            foreach (var row in source)
            {
                if (rows.Count == limit)
                {
                    truncated = true;
                    break;
                }

                rows.Add(row);
            }
        }

        switch (cleanDataset)
        {
            case "operations":
                AddRows(context.Operations.AsNoTracking()
                    .Where(item =>
                        item.OrganizationId == organizationId
                        && (fromText == null || string.Compare(item.UpdatedAt, fromText) >= 0)
                        && (toText == null || string.Compare(item.UpdatedAt, toText) < 0))
                    .OrderByDescending(item => item.UpdatedAt)
                    .ThenBy(item => item.OperationId)
                    .Take(limit + 1)
                    .AsEnumerable()
                    .Select(item => Row(columns,
                        item.OperationId, item.OperationTypeKey, item.OperationTypeVersion,
                        item.State, item.Priority, item.OutcomeCode, item.CreatedAt,
                        item.UpdatedAt, item.ClosedAt)));
                break;
            case "work_items":
                AddRows(context.WorkItems.AsNoTracking()
                    .Where(item =>
                        item.OrganizationId == organizationId
                        && (fromText == null || string.Compare(item.UpdatedAt, fromText) >= 0)
                        && (toText == null || string.Compare(item.UpdatedAt, toText) < 0))
                    .OrderByDescending(item => item.UpdatedAt)
                    .ThenBy(item => item.WorkItemId)
                    .Take(limit + 1)
                    .AsEnumerable()
                    .Select(item => Row(columns,
                        item.WorkItemId, item.OperationId, item.QueueId, item.Kind, item.Status,
                        item.Priority, item.AssigneeType, item.DueAt, item.CreatedAt,
                        item.UpdatedAt, item.CompletedAt, item.CancelledAt)));
                break;
            case "commitments":
                AddRows(context.Commitments.AsNoTracking()
                    .Where(item =>
                        item.OrganizationId == organizationId
                        && (fromText == null || string.Compare(item.UpdatedAt, fromText) >= 0)
                        && (toText == null || string.Compare(item.UpdatedAt, toText) < 0))
                    .OrderByDescending(item => item.UpdatedAt)
                    .ThenBy(item => item.CommitmentId)
                    .Take(limit + 1)
                    .AsEnumerable()
                    .Select(item => Row(columns,
                        item.CommitmentId, item.OperationId, item.Kind, item.State, item.DueAt,
                        item.ServiceWindowStart, item.ServiceWindowEnd, item.TimeZone,
                        item.CreatedAt, item.UpdatedAt)));
                break;
            case "reservations":
                AddRows(context.Reservations.AsNoTracking()
                    .Where(item =>
                        item.OrganizationId == organizationId
                        && (fromText == null || string.Compare(item.UpdatedAt, fromText) >= 0)
                        && (toText == null || string.Compare(item.UpdatedAt, toText) < 0))
                    .OrderByDescending(item => item.UpdatedAt)
                    .ThenBy(item => item.ReservationId)
                    .Take(limit + 1)
                    .AsEnumerable()
                    .Select(item => Row(columns,
                        item.ReservationSetId, item.ReservationId, item.ResourceId,
                        item.ResourceTypeId, item.OperationId, item.CommitmentId,
                        (long)item.Quantity, item.StartAt, item.EndAt, item.Status,
                        item.CreatedAt, item.UpdatedAt)));
                break;
            case "resources":
                AddRows(context.Resources.AsNoTracking()
                    .Where(item =>
                        item.OrganizationId == organizationId
                        && (fromText == null || string.Compare(item.UpdatedAt, fromText) >= 0)
                        && (toText == null || string.Compare(item.UpdatedAt, toText) < 0))
                    .OrderBy(item => item.Name)
                    .ThenBy(item => item.ResourceId)
                    .Take(limit + 1)
                    .AsEnumerable()
                    .Select(item => Row(columns,
                        item.ResourceId, item.ResourceTypeId, item.Status, item.TimeZone,
                        (long)item.Capacity, item.CreatedAt, item.UpdatedAt)));
                break;
            default:
                AddRows(context.BusinessEvents.AsNoTracking()
                    .Where(item =>
                        item.OrganizationId == organizationId
                        && (fromText == null || string.Compare(item.OccurredAt, fromText) >= 0)
                        && (toText == null || string.Compare(item.OccurredAt, toText) < 0))
                    .OrderByDescending(item => item.Sequence)
                    .Take(limit + 1)
                    .AsEnumerable()
                    .Select(item => Row(columns,
                        item.Sequence, item.EventId, item.EventType, item.SubjectType,
                        item.SubjectId, item.Source, item.CorrelationId,
                        SafeEventPayload(item.PayloadJson), item.OccurredAt)));
                break;
        }

        return new OperationsExportData(columns, rows, truncated);
    }

    public OperationsPhase7Metrics GetPhase7Metrics(
        string organizationId,
        DateTimeOffset asOf,
        DateTimeOffset dayStart,
        DateTimeOffset dayEnd)
    {
        RequireOrganization(organizationId);
        var instant = asOf.ToUniversalTime();
        using var context = CreateOrgContext(organizationId);
        var workItems = context.WorkItems.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId)
            .ToList();
        var items = new List<(DateTimeOffset CreatedAt, DateTimeOffset? DueAt, bool Overdue)>();
        foreach (var item in workItems)
        {
            if (item.Status is "done" or "cancelled")
            {
                continue;
            }

            var createdAt = ParseTimestamp(item.CreatedAt);
            var dueAt = item.DueAt is null ? (DateTimeOffset?)null : ParseTimestamp(item.DueAt);
            if (createdAt > instant)
            {
                createdAt = instant;
            }

            items.Add((createdAt, dueAt, dueAt is not null && dueAt.Value < instant));
        }

        var waitingDecisions = context.WorkItemDecisions.AsNoTracking().Count(item =>
            item.OrganizationId == organizationId && item.Status == "open");
        var failedRuleRuns = context.RuleRuns.AsNoTracking().Count(item =>
            item.OrganizationId == organizationId && item.Status == "failed");
        var failedIntegrationActions = context.IntegrationActionOutboxes.AsNoTracking().Count(item =>
            item.OrganizationId == organizationId
            && (item.Status == "failed" || item.Status == "unknown"));
        var unclaimedQueueWork = workItems.Count(item =>
            item.QueueId is not null && item.Status == "open" && item.AssigneeId is null);
        var runLinks = context.OperationLinks.AsNoTracking()
            .Where(item =>
                item.OrganizationId == organizationId && item.TargetType == "run")
            .Select(item => item.TargetId)
            .Distinct()
            .ToList();
        var failedRuns = context.OperationRunStates.AsNoTracking()
            .Where(item =>
                item.OrganizationId == organizationId && item.Status == "failed")
            .Select(item => item.RunId)
            .ToList();
        var failedLinkedRuns = runLinks.Count(runId => failedRuns.Contains(runId));
        var reservations = context.Reservations.AsNoTracking()
            .Where(item =>
                item.OrganizationId == organizationId
                && (item.Status == OperationsReservationStatuses.Held
                    || item.Status == OperationsReservationStatuses.Confirmed))
            .ToList();
        var conflictIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var left in reservations)
        {
            foreach (var right in reservations)
            {
                if (left.ReservationId == right.ReservationId
                    || left.ResourceId != right.ResourceId)
                {
                    continue;
                }

                if (string.Compare(left.BlockedStartAt, right.BlockedEndAt) < 0
                    && string.Compare(left.BlockedEndAt, right.BlockedStartAt) > 0)
                {
                    conflictIds.Add(left.ReservationId!);
                }
            }
        }

        var activeCommitments = context.Commitments.AsNoTracking()
            .Where(item =>
                item.OrganizationId == organizationId
                && item.State != CommitmentStates.Fulfilled
                && item.State != CommitmentStates.Cancelled)
            .ToList();
        var atRiskCount = 0;
        var breachedCount = 0;
        foreach (var commitment in activeCommitments)
        {
            if (commitment.DueAt is null)
            {
                continue;
            }

            var dueAt = ParseTimestamp(commitment.DueAt);
            if (dueAt < instant)
            {
                breachedCount++;
            }
            else if (dueAt <= instant.AddDays(1))
            {
                atRiskCount++;
            }
        }

        var dueToday = items.Count(item =>
            item.DueAt is not null
            && item.DueAt >= dayStart.ToUniversalTime()
            && item.DueAt < dayEnd.ToUniversalTime());
        var counts = new OperationsPhase7Counts(
            dueToday,
            items.Count(item => item.Overdue),
            items.Count,
            atRiskCount,
            breachedCount,
            waitingDecisions,
            failedRuleRuns,
            failedIntegrationActions,
            conflictIds.Count,
            unclaimedQueueWork,
            failedLinkedRuns);
        var aging = BuildAging(items, instant);
        var queues = context.Queues.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && item.Status == "active")
            .OrderBy(item => item.Name)
            .ThenBy(item => item.QueueId)
            .ToList();
        var openDecisions = context.WorkItemDecisions.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && item.Status == "open")
            .Select(item => item.WorkItemId)
            .ToList();
        var decisionWorkItems = workItems
            .Where(item => openDecisions.Contains(item.WorkItemId!))
            .ToList();
        var byQueue = queues.Select(queue => new OperationsQueueSummaryRecord(
            queue.QueueId!,
            queue.Name,
            workItems.Count(item => item.QueueId == queue.QueueId && item.Status is not ("done" or "cancelled")),
            workItems.Count(item =>
                item.QueueId == queue.QueueId
                && item.DueAt is not null
                && ParseTimestamp(item.DueAt) < instant
                && item.Status is not ("done" or "cancelled")),
            decisionWorkItems.Count(item => item.QueueId == queue.QueueId)))
            .ToArray();
        return new OperationsPhase7Metrics(counts, aging, byQueue);
    }

    public IReadOnlyList<RelatedOperationRecord> ListRelatedOperations(
        string organizationId,
        string targetType,
        string targetId)
    {
        RequireOrganization(organizationId);
        var cleanType = targetType.Trim().ToLowerInvariant();
        if (cleanType is not ("run" or "artifact" or "project"))
        {
            throw new OperationsValidationException(
                "targetType must be run, artifact or project.");
        }

        var cleanId = targetId.Trim();
        if (!OperationsDefinitionValidator.IsSafeToken(cleanId, 160))
        {
            throw new OperationsValidationException("targetId is not valid.");
        }

        using var context = CreateOrgContext(organizationId);
        var links = context.OperationLinks.AsNoTracking()
            .Where(item =>
                item.OrganizationId == organizationId
                && item.OperationId != null
                && item.TargetType == cleanType
                && item.TargetId == cleanId)
            .ToList();
        var operationIds = links.Select(item => item.OperationId!).Distinct().ToList();
        var operations = context.Operations.AsNoTracking()
            .Where(item =>
                item.OrganizationId == organizationId && operationIds.Contains(item.OperationId!))
            .ToList()
            .ToDictionary(item => item.OperationId!, StringComparer.Ordinal);
        return links
            .Where(link => operations.ContainsKey(link.OperationId!))
            .Select(link =>
            {
                var operation = operations[link.OperationId!];
                return new RelatedOperationRecord(
                    operation.OperationId!,
                    operation.Title,
                    operation.State,
                    link.Relation,
                    link.LinkId);
            })
            .OrderBy(item => item.Title, StringComparer.OrdinalIgnoreCase)
            .ThenBy(item => item.LinkId)
            .Take(50)
            .ToArray();
    }

    private static SavedViewRecord ToSavedViewRecord(OperationsSavedViewEntity entity) =>
        new(
            entity.ViewId,
            entity.OrganizationId,
            entity.OwnerUserId,
            entity.Name,
            entity.ViewType,
            ParseJson(entity.FiltersJson),
            ParseJson(entity.DisplayJson),
            entity.Shared == 1,
            entity.Version,
            ParseTimestamp(entity.CreatedAt),
            ParseTimestamp(entity.UpdatedAt));

    private static Dictionary<string, object?> Row(
        IReadOnlyList<string> columns,
        params object?[] values)
    {
        var row = new Dictionary<string, object?>(StringComparer.Ordinal);
        for (var index = 0; index < columns.Count; index++)
        {
            row[columns[index]] = index < values.Length ? values[index] : null;
        }

        return row;
    }

    private static IReadOnlyList<string> ExportColumns(string dataset) => dataset switch
    {
        "operations" =>
        [
            "operation_id", "operation_type_key", "operation_type_version",
            "state", "priority", "outcome_code", "created_at", "updated_at", "closed_at",
        ],
        "work_items" =>
        [
            "work_item_id", "operation_id", "queue_id", "kind", "status",
            "priority", "assignee_type", "due_at", "created_at", "updated_at",
            "completed_at", "cancelled_at",
        ],
        "commitments" =>
        [
            "commitment_id", "operation_id", "kind", "state", "due_at",
            "service_window_start", "service_window_end", "time_zone", "created_at", "updated_at",
        ],
        "reservations" =>
        [
            "reservation_set_id", "reservation_id", "resource_id", "resource_type_id",
            "operation_id", "commitment_id", "quantity", "start_at", "end_at", "status",
            "created_at", "updated_at",
        ],
        "resources" =>
        [
            "resource_id", "resource_type_id", "status", "time_zone",
            "capacity", "created_at", "updated_at",
        ],
        _ =>
        [
            "sequence", "event_id", "event_type", "subject_type", "subject_id",
            "source", "correlation_id", "payload", "occurred_at",
        ],
    };

    private static string? SafeEventPayload(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return payload;
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            var sanitized = ScrubPersonal(ToObject(document.RootElement));
            var json = JsonSerializer.Serialize(sanitized, OperationsJson.Options);
            return json.Length <= 2048 ? json : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static object? ScrubPersonal(object? value)
    {
        if (value is Dictionary<string, object?> dictionary)
        {
            var clean = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var pair in dictionary)
            {
                if (IsPersonalKey(pair.Key))
                {
                    continue;
                }

                clean[pair.Key] = ScrubPersonal(pair.Value);
            }

            return clean;
        }

        if (value is List<object?> list)
        {
            return list.Select(ScrubPersonal).ToList();
        }

        return value;
    }

    private static object? ToObject(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject()
            .GroupBy(property => property.Name, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => ToObject(group.Last().Value),
                StringComparer.Ordinal),
        JsonValueKind.Array => element.EnumerateArray().Select(ToObject).ToList(),
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => element.TryGetInt64(out var integer) ? integer : element.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null,
    };

    private static bool IsPersonalKey(string key)
    {
        var normalized = key.Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .ToLowerInvariant();
        return normalized.Contains("email", StringComparison.Ordinal)
            || normalized.Contains("phone", StringComparison.Ordinal)
            || normalized.Contains("mobile", StringComparison.Ordinal)
            || normalized.Contains("address", StringComparison.Ordinal)
            || normalized.Contains("ssn", StringComparison.Ordinal)
            || normalized.Contains("dateofbirth", StringComparison.Ordinal)
            || normalized.Contains("nationalid", StringComparison.Ordinal)
            || normalized.Contains("personal", StringComparison.Ordinal)
            || normalized.Contains("contactname", StringComparison.Ordinal)
            || normalized.Contains("coordinator", StringComparison.Ordinal)
            || normalized.Contains("assignee", StringComparison.Ordinal);
    }

    private static IReadOnlyList<OperationsAgingRowRecord> BuildAging(
        IReadOnlyList<(DateTimeOffset CreatedAt, DateTimeOffset? DueAt, bool Overdue)> items,
        DateTimeOffset asOf)
    {
        var buckets = new (string Name, double MinHours, double MaxHours)[]
        {
            ("0-24h", 0, 24),
            ("1-3d", 24, 72),
            ("3-7d", 72, 168),
            ("over_7d", 168, double.MaxValue),
        };
        return buckets.Select(bucket =>
        {
            var matching = items.Where(item =>
            {
                var hours = (asOf - item.CreatedAt).TotalHours;
                return hours >= bucket.MinHours && hours < bucket.MaxHours;
            }).ToArray();
            return new OperationsAgingRowRecord(
                bucket.Name, matching.Length, matching.Count(item => item.Overdue));
        }).ToArray();
    }

}
