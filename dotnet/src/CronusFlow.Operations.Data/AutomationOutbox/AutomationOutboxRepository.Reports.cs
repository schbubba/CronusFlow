using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Operations.Data;

internal sealed partial class AutomationOutboxRepository
{
    private const int MaxReportScheduleOccurrencesPerSchedule = 500;
    private const int MaxReportScheduleTriggersScanned = 1000;

    public IReadOnlyList<ReportOutboxRecord> ListReportOutbox(
        string organizationId,
        int limit = 50)
    {
        RequireOrganization(organizationId);
        var bounded = Math.Clamp(limit, 1, 200);
        using var context = CreateOrgContext(organizationId);
        return context.OperationsReportOutboxes
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId)
            .OrderByDescending(item => item.CreatedAt)
            .ThenByDescending(item => item.OutboxId)
            .Take(bounded)
            .ToList()
            .Select(ToReportOutboxRecord)
            .ToArray();
    }

    public IReadOnlyList<ReportOutboxRecord> ListFailedReportOutboxRequests(
        string organizationId,
        int limit = 50)
    {
        RequireOrganization(organizationId);
        var bounded = Math.Clamp(limit, 1, 200);
        using var context = CreateOrgContext(organizationId);
        return context.OperationsReportOutboxes
            .AsNoTracking()
            .Where(item =>
                item.OrganizationId == organizationId
                && item.Status == OperationsOutboxStatuses.Failed)
            .OrderByDescending(item => item.UpdatedAt)
            .ThenByDescending(item => item.OutboxId)
            .Take(bounded)
            .ToList()
            .Select(ToReportOutboxRecord)
            .ToArray();
    }

    public IReadOnlyList<ReportOutboxRecord> ListReportOutboxForRuleRun(
        string organizationId,
        string ruleRunId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(ruleRunId, "ruleRunId");
        using var context = CreateOrgContext(organizationId);
        return context.OperationsReportOutboxes
            .AsNoTracking()
            .Where(item =>
                item.OrganizationId == organizationId && item.RuleRunId == ruleRunId)
            .OrderBy(item => item.ActionIndex)
            .ThenBy(item => item.OutboxId)
            .ToList()
            .Select(ToReportOutboxRecord)
            .ToArray();
    }

    public IReadOnlyList<ReportOutboxRecord> ClaimDueReportOutboxRequests(
        string leaseOwner,
        DateTimeOffset leaseExpiresAt,
        DateTimeOffset now,
        int limit = 20)
    {
        RequireIdentifier(leaseOwner, "leaseOwner");
        var bounded = Math.Clamp(limit, 1, 100);
        var nowText = Timestamp(now);
        using var context = CreateTrustedContext();
        using var transaction = context.Database.BeginTransaction();
        var candidates = context.OperationsReportOutboxes
            .Where(item =>
                (item.Status == OperationsOutboxStatuses.Pending
                    && string.Compare(item.NextAttemptAt, nowText) <= 0)
                || (item.Status == OperationsOutboxStatuses.Dispatching
                    && (item.LeaseExpiresAt == null || string.Compare(item.LeaseExpiresAt, nowText) <= 0)))
            .OrderBy(item => item.CreatedAt)
            .ThenBy(item => item.OutboxId)
            .Take(bounded)
            .ToList();
        var claimed = new List<ReportOutboxRecord>();
        foreach (var candidate in candidates)
        {
            candidate.Status = OperationsOutboxStatuses.Dispatching;
            candidate.Attempts++;
            candidate.LeaseOwner = leaseOwner;
            candidate.LeaseExpiresAt = Timestamp(leaseExpiresAt);
            candidate.UpdatedAt = nowText;
            claimed.Add(ToReportOutboxRecord(candidate));
        }

        context.SaveChanges();
        transaction.Commit();
        return claimed;
    }

    public ReportOutboxRecord? CompleteReportOutboxDispatch(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string generationId,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(outboxId, "outboxId");
        RequireIdentifier(leaseOwner, "leaseOwner");
        RequireIdentifier(generationId, "generationId");
        using var context = CreateOrgContext(organizationId);
        var row = context.OperationsReportOutboxes.SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.OutboxId == outboxId);
        if (row is null
            || row.Status != OperationsOutboxStatuses.Dispatching
            || !string.Equals(row.LeaseOwner, leaseOwner, StringComparison.Ordinal))
        {
            return null;
        }

        row.Status = OperationsOutboxStatuses.Dispatched;
        row.GenerationId = generationId;
        row.ParametersJson = null;
        row.LeaseOwner = null;
        row.LeaseExpiresAt = null;
        row.LastErrorCode = null;
        row.DispatchedAt = Timestamp(now);
        row.UpdatedAt = Timestamp(now);
        context.SaveChanges();
        return ToReportOutboxRecord(row);
    }

    public ReportOutboxFailure? FailReportOutboxDispatch(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string errorCode,
        bool retryable,
        int maxAttempts,
        DateTimeOffset nextAttemptAt,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(outboxId, "outboxId");
        RequireIdentifier(leaseOwner, "leaseOwner");
        if (string.IsNullOrWhiteSpace(errorCode)
            || errorCode.Length > 100
            || errorCode.Any(character =>
                !(char.IsAsciiLetterOrDigit(character)
                  || character is '.' or '_' or '-' or ':')))
        {
            throw new OperationsValidationException("The report outbox error code is invalid.");
        }

        using var context = CreateOrgContext(organizationId);
        var row = context.OperationsReportOutboxes.SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.OutboxId == outboxId);
        if (row is null
            || row.Status != OperationsOutboxStatuses.Dispatching
            || !string.Equals(row.LeaseOwner, leaseOwner, StringComparison.Ordinal))
        {
            return null;
        }

        var final = !retryable || row.Attempts >= Math.Max(1, maxAttempts);
        if (final)
        {
            row.Status = OperationsOutboxStatuses.Failed;
            row.ParametersJson = null;
            row.NextAttemptAt = Timestamp(now);
        }
        else
        {
            row.Status = OperationsOutboxStatuses.Pending;
            row.NextAttemptAt = Timestamp(nextAttemptAt);
        }

        row.LastErrorCode = errorCode;
        row.LeaseOwner = null;
        row.LeaseExpiresAt = null;
        row.UpdatedAt = Timestamp(now);
        context.SaveChanges();
        return new ReportOutboxFailure(ToReportOutboxRecord(row), final);
    }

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

    public ReportScheduleOccurrenceResult ListReportScheduleOccurrences(
        ReportScheduleOccurrenceQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        RequireOrganization(query.OrganizationId);
        if (!query.HasReportingRead || !query.HasOperationsRulesRead)
        {
            return new ReportScheduleOccurrenceResult([], Truncated: false, Forbidden: true);
        }

        var from = query.From.ToUniversalTime();
        var to = query.To.ToUniversalTime();
        if (to <= from || to - from > TimeSpan.FromDays(93))
        {
            throw new OperationsValidationException(
                "The report schedule window must be positive and at most 93 days.");
        }

        var asOf = (query.AsOf ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var limit = Math.Clamp(query.Limit <= 0 ? 200 : query.Limit, 1, 2000);
        var projectFilter = string.IsNullOrWhiteSpace(query.ProjectId)
            ? null : query.ProjectId.Trim();
        var candidates = new List<ReportScheduleOccurrence>();
        var truncated = false;
        using var context = CreateOrgContext(query.OrganizationId);
        var triggerRows = context.Triggers.AsNoTracking()
            .Where(item =>
                item.OrganizationId == query.OrganizationId
                && item.Kind == "time"
                && item.Enabled == 1
                && (item.Status == "scheduled" || item.Status == "due" || item.Status == "running"))
            .OrderBy(item => item.TriggerId)
            .Take(MaxReportScheduleTriggersScanned + 1)
            .ToList();
        if (triggerRows.Count > MaxReportScheduleTriggersScanned)
        {
            truncated = true;
            triggerRows.RemoveAt(triggerRows.Count - 1);
        }

        var rows = new List<ScheduleTriggerRow>();
        foreach (var trigger in triggerRows)
        {
            var rule = context.Rules.AsNoTracking().SingleOrDefault(item =>
                item.OrganizationId == query.OrganizationId && item.RuleId == trigger.RuleId);
            if (rule is null || rule.Status != RuleStates.Enabled)
            {
                continue;
            }

            var version = context.RuleVersions.AsNoTracking().SingleOrDefault(item =>
                item.OrganizationId == query.OrganizationId
                && item.RuleId == trigger.RuleId
                && item.Version == trigger.RuleVersion);
            if (version is null || !version.ActionsJson.Contains("report.generate", StringComparison.Ordinal))
            {
                continue;
            }

            rows.Add(new ScheduleTriggerRow(
                trigger.TriggerId!,
                trigger.RuleId,
                trigger.RuleVersion,
                trigger.Status,
                ParseNullableTimestamp(trigger.NextDueAt),
                ParseNullableTimestamp(trigger.ClaimedScheduledFor),
                version.TriggerJson,
                version.ActionsJson));
        }

        foreach (var row in rows)
        {
            var definition = JsonSerializer.Deserialize<RuleTriggerDefinition>(
                row.TriggerJson, OperationsJson.Options);
            if (definition is null || !IsReportScheduleDefinition(definition))
            {
                continue;
            }

            var action = ParseReportAction(row.ActionsJson, definition);
            if (action is null)
            {
                continue;
            }

            if (action.ProjectId is not null)
            {
                if (projectFilter is not null
                    && !string.Equals(projectFilter, action.ProjectId, StringComparison.Ordinal))
                {
                    continue;
                }

                if (query.IsProjectVisible is null || !query.IsProjectVisible(action.ProjectId))
                {
                    continue;
                }
            }
            else if (projectFilter is not null)
            {
                continue;
            }

            candidates.AddRange(ProjectScheduleOccurrences(
                row, definition, action, query.OrganizationId,
                from, to, asOf, query.CanEditInOwner, ref truncated));
        }

        var ordered = candidates
            .GroupBy(item => (item.TriggerId, item.OccurrenceKey))
            .Select(group => group.First())
            .OrderBy(item => item.ScheduledFor)
            .ThenBy(item => item.TriggerId, StringComparer.Ordinal)
            .ToArray();
        if (ordered.Length > limit)
        {
            truncated = true;
            ordered = ordered[..limit];
        }

        return new ReportScheduleOccurrenceResult(ordered, truncated, Forbidden: false);
    }

    private static ReportOutboxRecord ToReportOutboxRecord(OperationsReportOutboxEntity entity) =>
        new(
            entity.OrganizationId,
            entity.OutboxId,
            entity.RuleRunId,
            entity.RuleId,
            entity.RuleVersion,
            entity.ActionIndex,
            entity.RequestKey,
            entity.ProjectId,
            entity.ReportKey,
            entity.DefinitionVersion,
            entity.TemplateKey,
            entity.TemplateVersion,
            entity.Format,
            entity.ParametersJson,
            entity.TimeZone,
            entity.Locale,
            ParseTimestamp(entity.TriggeredAt),
            entity.AuthorityUserId,
            entity.Status,
            entity.Attempts,
            entity.LeaseOwner,
            ParseNullableTimestamp(entity.LeaseExpiresAt),
            ParseTimestamp(entity.NextAttemptAt),
            entity.LastErrorCode,
            entity.GenerationId,
            ParseTimestamp(entity.CreatedAt),
            ParseTimestamp(entity.UpdatedAt),
            ParseNullableTimestamp(entity.DispatchedAt));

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

    private static bool IsReportScheduleDefinition(RuleTriggerDefinition definition)
    {
        if (RuleTimeSchedules.IsRelative(definition))
        {
            return false;
        }

        return definition.FixedAt is not null
            || definition.IntervalSeconds is not null
            || definition.DaysOfWeek is not null;
    }

    private static List<ReportScheduleOccurrence> ProjectScheduleOccurrences(
        ScheduleTriggerRow row,
        RuleTriggerDefinition definition,
        ScheduleReportAction action,
        string organizationId,
        DateTimeOffset from,
        DateTimeOffset to,
        DateTimeOffset asOf,
        bool canEditInOwner,
        ref bool truncated)
    {
        var slots = new List<(DateTimeOffset Slot, string Status)>();
        if (row.Status is TriggerStatuses.Due or TriggerStatuses.Running)
        {
            var current = row.ClaimedScheduledFor ?? row.NextDueAt;
            if (current is not null)
            {
                slots.Add((
                    current.Value.ToUniversalTime(),
                    row.Status == TriggerStatuses.Running ? "running" : "due"));
            }

            if (row.NextDueAt is not null)
            {
                var next = row.NextDueAt.Value.ToUniversalTime();
                if (current is null || next != current.Value.ToUniversalTime())
                {
                    slots.Add((next, next <= asOf ? "due" : "scheduled"));
                }
            }
        }
        else if (row.NextDueAt is not null)
        {
            var next = row.NextDueAt.Value.ToUniversalTime();
            slots.Add((next, next <= asOf ? "due" : "scheduled"));
        }

        if (slots.Count == 0)
        {
            return [];
        }

        var seen = new HashSet<DateTimeOffset>();
        var occurrences = new List<ReportScheduleOccurrence>();
        var isTruncated = truncated;
        void AddSlot(DateTimeOffset slot, string status)
        {
            var utc = slot.ToUniversalTime();
            if (utc < from || utc >= to || !seen.Add(utc))
            {
                return;
            }

            if (occurrences.Count >= MaxReportScheduleOccurrencesPerSchedule)
            {
                isTruncated = true;
                return;
            }

            var occurrenceKey = RuleTimeSchedules.Canonical(utc);
            occurrences.Add(new ReportScheduleOccurrence(
                occurrenceKey,
                row.RuleId,
                row.TriggerId,
                action.ReportKey,
                action.DefinitionVersion,
                action.TemplateKey,
                action.TemplateVersion,
                action.Format,
                action.ProjectId is null ? "organization" : "project",
                action.ProjectId,
                utc,
                action.TimeZone,
                status,
                $"/operations/rules?trigger={Uri.EscapeDataString(row.TriggerId)}",
                row.RuleVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
                canEditInOwner,
                $"{action.ReportKey} v{action.DefinitionVersion}"));
        }

        foreach (var slot in slots)
        {
            AddSlot(slot.Slot, slot.Status);
        }

        if (RuleTimeSchedules.IsRecurring(definition))
        {
            var later = slots.Select(item => item.Slot).DefaultIfEmpty().Max();
            var next = RuleTimeSchedules.NextRecurringSlot(definition, later);
            if (next is not null && next.Value < from)
            {
                next = AdvanceToWindow(definition, next.Value, from);
            }

            while (next is not null && next.Value < to)
            {
                if (occurrences.Count >= MaxReportScheduleOccurrencesPerSchedule)
                {
                    isTruncated = true;
                    break;
                }

                AddSlot(next.Value, next.Value <= asOf ? "due" : "scheduled");
                if (occurrences.Count >= MaxReportScheduleOccurrencesPerSchedule)
                {
                    break;
                }

                next = RuleTimeSchedules.NextRecurringSlot(definition, next.Value);
            }
        }

        truncated = isTruncated;
        return occurrences;
    }

    private static DateTimeOffset AdvanceToWindow(
        RuleTriggerDefinition definition,
        DateTimeOffset slot,
        DateTimeOffset from)
    {
        if (definition.IntervalSeconds is not null && definition.IntervalSeconds.Value > 0)
        {
            var interval = definition.IntervalSeconds.Value;
            var delta = (from - slot).TotalSeconds;
            var steps = (long)Math.Ceiling(delta / interval);
            if (steps > 0)
            {
                return slot.AddSeconds(steps * interval);
            }
        }

        var guard = 0;
        var current = slot;
        while (current < from && guard++ < 1000)
        {
            var next = RuleTimeSchedules.NextRecurringSlot(definition, current);
            if (next is null)
            {
                break;
            }

            current = next.Value;
        }

        return current;
    }

    private static string? ActionString(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object
        && obj.TryGetProperty(key, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? ActionInt(JsonElement obj, string key)
    {
        if (obj.ValueKind != JsonValueKind.Object || !obj.TryGetProperty(key, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
        {
            return number;
        }

        if (value.ValueKind == JsonValueKind.String
            && int.TryParse(
                value.GetString(),
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out var parsed))
        {
            return parsed;
        }

        return null;
    }

    private static ScheduleReportAction? ParseReportAction(
        string actionsJson,
        RuleTriggerDefinition definition)
    {
        try
        {
            using var document = JsonDocument.Parse(actionsJson);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var actions = document.RootElement.EnumerateArray().ToArray();
            if (actions.Length != 1
                || !string.Equals(
                    ActionString(actions[0], "kind"),
                    RuleCatalogue.ReportGenerateAction,
                    StringComparison.Ordinal))
            {
                return null;
            }

            var action = actions[0];
            var fields = action.TryGetProperty("fields", out var fieldsElement)
                ? fieldsElement : default;
            var target = action.TryGetProperty("target", out var targetElement)
                ? targetElement : default;
            var reportKey = ActionString(fields, "reportKey");
            var definitionVersion = ActionInt(fields, "definitionVersion");
            var templateKey = ActionString(fields, "templateKey");
            var templateVersion = ActionInt(fields, "templateVersion");
            var format = ActionString(fields, "format");
            if (string.IsNullOrWhiteSpace(reportKey)
                || definitionVersion is null or <= 0
                || string.IsNullOrWhiteSpace(templateKey)
                || templateVersion is null or <= 0
                || format is not ("xlsx" or "docx" or "pdf"))
            {
                return null;
            }

            var projectId = ActionString(target, "projectId");
            if (projectId is not null && string.IsNullOrWhiteSpace(projectId))
            {
                projectId = null;
            }

            return new ScheduleReportAction(
                reportKey,
                definitionVersion.Value,
                templateKey,
                templateVersion.Value,
                format,
                projectId,
                ActionString(fields, "timeZone") ?? definition.TimeZone ?? "UTC");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record ScheduleTriggerRow(
        string TriggerId,
        string RuleId,
        int RuleVersion,
        string Status,
        DateTimeOffset? NextDueAt,
        DateTimeOffset? ClaimedScheduledFor,
        string TriggerJson,
        string ActionsJson);

    private sealed record ScheduleReportAction(
        string ReportKey,
        int DefinitionVersion,
        string TemplateKey,
        int TemplateVersion,
        string Format,
        string? ProjectId,
        string TimeZone);
}
