using System.Globalization;
using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Operations.Data;

internal sealed partial class CoreDefinitionsRepository
{
    public IReadOnlyList<OperationTimelineEntryRecord> ListOrganizationTimeline(
        string organizationId,
        int limit = 100) =>
        ListOrganizationTimelinePage(organizationId, limit).Items;

    public OperationTimelinePageRecord ListOrganizationTimelinePage(
        string organizationId,
        int limit = 50,
        long? beforeSequence = null,
        string? operationId = null)
    {
        RequireOrganization(organizationId);
        var cleanOperation = OptionalIdentifier(operationId, "operationId");
        var boundedLimit = Math.Clamp(limit, 1, 200);
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            var query = context.OperationTimelines.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId
                    && (beforeSequence == null || item.Sequence < beforeSequence)
                    && (cleanOperation == null || item.OperationId == cleanOperation));
            return PageTimeline(
                query.OrderByDescending(item => item.Sequence).Take(boundedLimit + 1).ToList(),
                boundedLimit);
        }
    }

    public IReadOnlyList<OperationTimelineEntryRecord> ListWorkItemTimeline(
        string organizationId,
        string workItemId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            return context.OperationTimelines.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId
                    && item.EntityType == "work_item"
                    && item.EntityId == workItemId)
                .OrderBy(item => item.Sequence)
                .ToList()
                .Select(ReadTimelineEntry)
                .ToArray();
        }
    }

    public IReadOnlyList<OperationTimelineEntryRecord> ListTimeline(
        string organizationId,
        string operationId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            return context.OperationTimelines.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId && item.OperationId == operationId)
                .OrderBy(item => item.Sequence)
                .ToList()
                .Select(ReadTimelineEntry)
                .ToArray();
        }
    }

    public OperationTimelinePageRecord ListTimelinePage(
        string organizationId,
        string operationId,
        int limit = 100,
        long? afterSequence = null)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        var boundedLimit = Math.Clamp(limit, 1, 200);
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            var items = context.OperationTimelines.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId
                    && item.OperationId == operationId
                    && (afterSequence == null || item.Sequence > afterSequence))
                .OrderBy(item => item.Sequence)
                .Take(boundedLimit + 1)
                .ToList();
            return PageTimeline(items, boundedLimit);
        }
    }

    private static OperationTimelinePageRecord PageTimeline(
        List<OperationTimelineEntity> entities,
        int limit)
    {
        var entries = entities.Select(ReadTimelineEntry).ToList();
        if (entries.Count <= limit)
        {
            return new OperationTimelinePageRecord(entries, null);
        }

        var items = entries.GetRange(0, limit);
        var cursor = items[^1].Sequence.ToString(CultureInfo.InvariantCulture);
        return new OperationTimelinePageRecord(items, cursor);
    }

    private static OperationTimelineEntryRecord ReadTimelineEntry(OperationTimelineEntity entity) =>
        new(
            entity.Sequence ?? 0,
            entity.TimelineId,
            entity.OrganizationId,
            entity.OperationId,
            entity.EntityType,
            entity.EntityId,
            entity.EventType,
            entity.ActorType,
            entity.ActorId,
            entity.SummaryCode,
            entity.MetadataJson,
            ParseTimestamp(entity.OccurredAt));
}
