using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Operations.Data;

internal sealed partial class CoreWorkRepository
{
    public IReadOnlyList<WorkItemRecord> ListWorkItemsDueBetween(
        string organizationId,
        DateTimeOffset fromInclusive,
        DateTimeOffset toExclusive)
    {
        RequireOrganization(organizationId);
        if (toExclusive <= fromInclusive)
        {
            throw new OperationsValidationException("The due window end must be after the start.");
        }

        lock (_gate)
        {
            using var context = Open(organizationId);
            var from = Timestamp(fromInclusive);
            var to = Timestamp(toExclusive);
            return context.WorkItems.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId
                    && item.Status != WorkItemStates.Done
                    && item.Status != WorkItemStates.Cancelled
                    && item.DueAt != null
                    && string.Compare(item.DueAt, from) >= 0
                    && string.Compare(item.DueAt, to) < 0)
                .OrderBy(item => item.DueAt)
                .ThenBy(item => item.WorkItemId)
                .Take(500)
                .ToList()
                .Select(ReadWorkItem)
                .ToArray();
        }
    }

    public IReadOnlyList<WorkItemRecord> ListOverdueWorkItems(string organizationId, DateTimeOffset asOf)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var context = Open(organizationId);
            var at = Timestamp(asOf);
            return context.WorkItems.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId
                    && item.Status != WorkItemStates.Done
                    && item.Status != WorkItemStates.Cancelled
                    && item.DueAt != null
                    && string.Compare(item.DueAt, at) < 0)
                .OrderBy(item => item.DueAt)
                .ThenBy(item => item.WorkItemId)
                .Take(500)
                .ToList()
                .Select(ReadWorkItem)
                .ToArray();
        }
    }

    public IReadOnlyList<CommitmentRecord> ListCommitmentsDueBetween(
        string organizationId,
        DateTimeOffset fromInclusive,
        DateTimeOffset toExclusive)
    {
        RequireOrganization(organizationId);
        if (toExclusive <= fromInclusive)
        {
            throw new OperationsValidationException("The due window end must be after the start.");
        }

        lock (_gate)
        {
            using var context = Open(organizationId);
            return ReadActiveCommitments(context, organizationId)
                .Select(item => EnrichCommitment(context, item))
                .Where(item =>
                    (item.ServiceWindowStart ?? item.EffectiveDueAt) is { } reference
                    && reference >= fromInclusive
                    && reference < toExclusive)
                .OrderBy(item => item.ServiceWindowStart ?? item.EffectiveDueAt)
                .ThenBy(item => item.CommitmentId, StringComparer.Ordinal)
                .Take(500)
                .ToArray();
        }
    }

    public IReadOnlyList<CommitmentRecord> ListOverdueCommitments(string organizationId, DateTimeOffset asOf)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var context = Open(organizationId);
            return ReadActiveCommitments(context, organizationId)
                .Select(item => EnrichCommitment(context, item))
                .Where(item =>
                    (item.ServiceWindowEnd ?? item.EffectiveDueAt) is { } reference
                    && reference < asOf)
                .OrderBy(item => item.ServiceWindowEnd ?? item.EffectiveDueAt)
                .ThenBy(item => item.CommitmentId, StringComparer.Ordinal)
                .Take(500)
                .ToArray();
        }
    }

    public IReadOnlyList<WorkItemDecisionInboxRecord> ListOrganizationDecisions(
        string organizationId,
        string? status = null,
        DateTimeOffset? dueBefore = null,
        int limit = 100,
        int offset = 0)
    {
        RequireOrganization(organizationId);
        RequirePage(limit, offset);
        var cleanStatus = NormalizeOptionalDecisionStatus(status);
        var boundedLimit = Math.Clamp(limit, 1, 200);
        var boundedOffset = Math.Max(offset, 0);
        lock (_gate)
        {
            using var context = Open(organizationId);
            var due = Timestamp(dueBefore);
            var decisions = context.WorkItemDecisions.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId)
                .ToList();
            var workItems = context.WorkItems.AsNoTracking()
                .Where(item => item.OrganizationId == organizationId)
                .ToDictionary(item => item.WorkItemId!, StringComparer.Ordinal);
            return decisions
                .Where(item => cleanStatus is null || item.Status == cleanStatus)
                .Where(item => due is null || (item.DueAt is not null && string.Compare(item.DueAt, due) < 0))
                .Where(item => workItems.ContainsKey(item.WorkItemId))
                .OrderBy(item => item.Status == DecisionStatuses.Recorded ? 1 : 0)
                .ThenBy(item => item.DueAt is null ? 1 : 0)
                .ThenBy(item => item.DueAt, StringComparer.Ordinal)
                .ThenBy(item => item.CreatedAt, StringComparer.Ordinal)
                .ThenBy(item => item.DecisionId, StringComparer.Ordinal)
                .Skip(boundedOffset)
                .Take(boundedLimit)
                .Select(item => new WorkItemDecisionInboxRecord(
                    ReadDecision(item),
                    workItems[item.WorkItemId].Title,
                    workItems[item.WorkItemId].Status))
                .ToArray();
        }
    }

    private static IReadOnlyList<CommitmentRecord> ReadActiveCommitments(
        OperationsDbContext context,
        string organizationId) =>
        context.Commitments.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && item.State != CommitmentStates.Fulfilled
                && item.State != CommitmentStates.Cancelled)
            .OrderBy(item => item.CommitmentId)
            .ToList()
            .Select(ReadCommitment)
            .ToArray();
}
