using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Operations.Data;

internal sealed partial class CoreWorkRepository : ICoreWorkOperationsRepository
{
    public async Task<IReadOnlyList<TeamRecord>> ListTeamsAsync(
        string organizationId,
        string? status = null,
        int limit = 100,
        int offset = 0,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        cancellationToken.ThrowIfCancellationRequested();
        var cleanStatus = NormalizeOptionalDirectoryStatus(status);
        RequirePage(limit, offset);
        await using var context = Open(organizationId);
        var query = context.Teams.AsNoTracking().Where(item => item.OrganizationId == organizationId);
        if (cleanStatus is not null)
        {
            query = query.Where(item => item.Status == cleanStatus);
        }

        var rows = await query.OrderBy(item => item.Name.ToLower()).ThenBy(item => item.TeamId)
            .Skip(offset).Take(limit).ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(row => ReadTeam(context, row)).ToArray();
    }

    public async Task<TeamRecord?> GetTeamAsync(
        string organizationId,
        string teamId,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(teamId, "teamId");
        cancellationToken.ThrowIfCancellationRequested();
        await using var context = Open(organizationId);
        var row = await context.Teams.AsNoTracking().SingleOrDefaultAsync(
            item => item.OrganizationId == organizationId && item.TeamId == teamId, cancellationToken)
            .ConfigureAwait(false);
        return row is null ? null : ReadTeam(context, row);
    }

    public async Task<TeamChangeResult> CreateTeamAsync(
        string organizationId,
        string? name,
        string? description,
        IReadOnlyList<string>? memberUserIds,
        OperationsActor actor,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        cancellationToken.ThrowIfCancellationRequested();
        var cleanName = RequireDirectoryName(name, "team");
        var cleanDescription = OptionalText(description, 2000, "description");
        var members = NormalizeMemberIds(memberUserIds);
        var teamId = OperationsIds.NewTeam();
        await using var context = Open(organizationId);
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        context.Teams.Add(new TeamEntity
        {
            TeamId = teamId,
            OrganizationId = organizationId,
            Name = cleanName,
            Description = cleanDescription,
            Status = DirectoryStates.Active,
            CreatedAt = Timestamp(now),
            UpdatedAt = Timestamp(now),
        });
        InsertDirectoryMembers(context, organizationId, teamId, true, members, now);
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException exception)
        {
            throw TranslateUpdateException(exception);
        }

        var current = ReadTeamRecord(context, organizationId, teamId);
        var timelineId = InsertTimeline(
            context,
            organizationId,
            null,
            "team",
            teamId,
            "team.created",
            actor,
            "team.created",
            new Dictionary<string, object?>
            {
                ["status"] = current.Status,
                ["memberCount"] = current.MemberUserIds.Count,
            },
            now);
        try
        {
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (DbUpdateException exception)
        {
            throw TranslateUpdateException(exception);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        return new TeamChangeResult(current, current, [], timelineId, true);
    }

    public async Task<IReadOnlyList<QueueRecord>> ListQueuesAsync(
        string organizationId,
        string? status = null,
        int limit = 100,
        int offset = 0,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        cancellationToken.ThrowIfCancellationRequested();
        var cleanStatus = NormalizeOptionalDirectoryStatus(status);
        RequirePage(limit, offset);
        await using var context = Open(organizationId);
        var query = context.Queues.AsNoTracking().Where(item => item.OrganizationId == organizationId);
        if (cleanStatus is not null)
        {
            query = query.Where(item => item.Status == cleanStatus);
        }

        var rows = await query.OrderBy(item => item.Name.ToLower()).ThenBy(item => item.QueueId)
            .Skip(offset).Take(limit).ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(row => ReadQueue(context, row)).ToArray();
    }

    public async Task<QueueRecord?> GetQueueAsync(
        string organizationId,
        string queueId,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(queueId, "queueId");
        cancellationToken.ThrowIfCancellationRequested();
        await using var context = Open(organizationId);
        var row = await context.Queues.AsNoTracking().SingleOrDefaultAsync(
            item => item.OrganizationId == organizationId && item.QueueId == queueId, cancellationToken)
            .ConfigureAwait(false);
        return row is null ? null : ReadQueue(context, row);
    }

    public async Task<IReadOnlyList<WorkItemRecord>> ListWorkItemsAsync(
        string organizationId,
        WorkItemFilter? filter = null,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        cancellationToken.ThrowIfCancellationRequested();
        filter ??= new WorkItemFilter();
        RequirePage(filter.Limit, filter.Offset);
        var status = NormalizeOptionalWorkItemStatus(filter.Status);
        var assigneeType = string.IsNullOrWhiteSpace(filter.AssigneeType)
            ? null
            : filter.AssigneeType.Trim().ToLowerInvariant();
        if (assigneeType is not null && !WorkItemAssigneeTypes.IsValid(assigneeType))
        {
            throw new OperationsValidationException("assigneeType must be person, team or queue.");
        }

        var queueId = OptionalIdentifier(filter.QueueId, "queueId");
        var operationId = OptionalIdentifier(filter.OperationId, "operationId");
        var assigneeId = OptionalIdentifier(filter.AssigneeId, "assigneeId");
        if (assigneeId is not null && assigneeType is null)
        {
            throw new OperationsValidationException("assigneeType is required when assigneeId is supplied.");
        }

        await using var context = Open(organizationId);
        IQueryable<WorkItemEntity> query = context.WorkItems.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId);
        if (queueId is not null) query = query.Where(item => item.QueueId == queueId);
        if (operationId is not null) query = query.Where(item => item.OperationId == operationId);
        if (status is not null) query = query.Where(item => item.Status == status);
        if (assigneeType is not null) query = query.Where(item => item.AssigneeType == assigneeType);
        if (assigneeId is not null) query = query.Where(item => item.AssigneeId == assigneeId);
        if (filter.DueBefore is not null)
        {
            var dueBefore = Timestamp(filter.DueBefore.Value);
            query = query.Where(item => item.DueAt != null && string.Compare(item.DueAt, dueBefore) < 0);
        }

        if (filter.DueAfter is not null)
        {
            var dueAfter = Timestamp(filter.DueAfter.Value);
            query = query.Where(item => item.DueAt != null && string.Compare(item.DueAt, dueAfter) >= 0);
        }

        var rows = await query.OrderByDescending(item => item.UpdatedAt).ThenBy(item => item.WorkItemId)
            .Skip(filter.Offset).Take(filter.Limit).ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(ReadWorkItem).ToArray();
    }

    public async Task<WorkItemRecord?> GetWorkItemAsync(
        string organizationId,
        string workItemId,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        cancellationToken.ThrowIfCancellationRequested();
        await using var context = Open(organizationId);
        var row = await context.WorkItems.AsNoTracking().SingleOrDefaultAsync(
            item => item.OrganizationId == organizationId && item.WorkItemId == workItemId, cancellationToken)
            .ConfigureAwait(false);
        return row is null ? null : ReadWorkItem(row);
    }

    public async Task<WorkItemCompletionReadinessRecord?> GetWorkItemCompletionReadinessAsync(
        string organizationId,
        string workItemId,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        cancellationToken.ThrowIfCancellationRequested();
        await using var context = Open(organizationId);
        var current = await context.WorkItems.AsNoTracking().SingleOrDefaultAsync(
            item => item.OrganizationId == organizationId && item.WorkItemId == workItemId, cancellationToken)
            .ConfigureAwait(false);
        if (current is null)
        {
            return null;
        }

        var record = ReadWorkItem(current);
        var blockers = new List<string>();
        if (WorkItemStates.IsTerminal(record.Status))
        {
            if (!string.Equals(record.Status, WorkItemStates.Done, StringComparison.Ordinal))
            {
                blockers.Add("A cancelled work item cannot be completed.");
            }
        }
        else
        {
            if (HasIncompleteDependencies(context, organizationId, workItemId))
            {
                blockers.Add("Work item dependencies are not complete.");
            }

            blockers.AddRange(CriteriaBlockers(context, organizationId, workItemId, record.OperationId, record.CompletionCriteria));
        }

        return new WorkItemCompletionReadinessRecord(blockers.Count == 0, blockers);
    }

    public async Task<IReadOnlyList<WorkItemDecisionRecord>> ListWorkItemDecisionsAsync(
        string organizationId,
        string workItemId,
        string? status = null,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        cancellationToken.ThrowIfCancellationRequested();
        var cleanStatus = NormalizeOptionalDecisionStatus(status);
        await using var context = Open(organizationId);
        var query = context.WorkItemDecisions.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && item.WorkItemId == workItemId);
        if (cleanStatus is not null)
        {
            query = query.Where(item => item.Status == cleanStatus);
        }

        var rows = await query.OrderBy(item => item.CreatedAt).ThenBy(item => item.DecisionId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(ReadDecision).ToArray();
    }

    public async Task<WorkItemDecisionRecord?> GetWorkItemDecisionAsync(
        string organizationId,
        string workItemId,
        string decisionId,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        RequireIdentifier(decisionId, "decisionId");
        cancellationToken.ThrowIfCancellationRequested();
        await using var context = Open(organizationId);
        var row = await context.WorkItemDecisions.AsNoTracking().SingleOrDefaultAsync(
            item => item.OrganizationId == organizationId
                && item.WorkItemId == workItemId
                && item.DecisionId == decisionId,
            cancellationToken).ConfigureAwait(false);
        return row is null ? null : ReadDecision(row);
    }

    public async Task<IReadOnlyList<WorkItemDecisionInboxRecord>> ListOrganizationDecisionsAsync(
        string organizationId,
        string? status = null,
        DateTimeOffset? dueBefore = null,
        int limit = 100,
        int offset = 0,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        cancellationToken.ThrowIfCancellationRequested();
        RequirePage(limit, offset);
        var cleanStatus = NormalizeOptionalDecisionStatus(status);
        var boundedLimit = Math.Clamp(limit, 1, 200);
        var boundedOffset = Math.Max(offset, 0);
        await using var context = Open(organizationId);
        var decisions = await context.WorkItemDecisions.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId).ToListAsync(cancellationToken).ConfigureAwait(false);
        var workItems = (await context.WorkItems.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId).ToListAsync(cancellationToken).ConfigureAwait(false))
            .ToDictionary(item => item.WorkItemId!, StringComparer.Ordinal);
        var due = Timestamp(dueBefore);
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

    public async Task<CommitmentRecord?> GetCommitmentAsync(
        string organizationId,
        string operationId,
        string commitmentId,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        RequireIdentifier(commitmentId, "commitmentId");
        cancellationToken.ThrowIfCancellationRequested();
        await using var context = Open(organizationId);
        var row = await context.Commitments.AsNoTracking().SingleOrDefaultAsync(
            item => item.OrganizationId == organizationId
                && item.OperationId == operationId
                && item.CommitmentId == commitmentId,
            cancellationToken).ConfigureAwait(false);
        return row is null ? null : EnrichCommitment(context, ReadCommitment(row));
    }

    public async Task<IReadOnlyList<CommitmentRecord>> ListCommitmentsAsync(
        string organizationId,
        string operationId,
        string? state = null,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        cancellationToken.ThrowIfCancellationRequested();
        if (state is not null)
        {
            RequireState(state, "state");
        }

        await using var context = Open(organizationId);
        var query = context.Commitments.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && item.OperationId == operationId);
        if (state is not null)
        {
            query = query.Where(item => item.State == state);
        }

        var rows = await query.OrderBy(item => item.CreatedAt).ThenBy(item => item.CommitmentId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(item => EnrichCommitment(context, ReadCommitment(item))).ToArray();
    }

    public async Task<IReadOnlyList<CommitmentRiskPolicyRecord>> ListCommitmentRiskPoliciesAsync(
        string organizationId,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        cancellationToken.ThrowIfCancellationRequested();
        await using var context = Open(organizationId);
        var rows = await context.CommitmentRiskPolicies.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(row => ReadRiskPolicy(row, row.OperationTypeKey))
            .OrderBy(item => item.OperationTypeKey ?? string.Empty).ToArray();
    }

    public async Task<OperationsRiskPolicyViewRecord> GetRiskPolicyViewAsync(
        string organizationId,
        CancellationToken cancellationToken = default)
    {
        RequireOrganization(organizationId);
        cancellationToken.ThrowIfCancellationRequested();
        await using var context = Open(organizationId);
        var policies = new Dictionary<string, CommitmentRiskPolicyRecord>(StringComparer.Ordinal);
        foreach (var row in await context.CommitmentRiskPolicies.AsNoTracking()
                     .Where(item => item.OrganizationId == organizationId)
                     .ToListAsync(cancellationToken).ConfigureAwait(false))
        {
            policies[row.OperationTypeKey] = ReadRiskPolicy(row, row.OperationTypeKey);
        }

        var defaultPolicy = policies.TryGetValue("*", out var value)
            ? value
            : new CommitmentRiskPolicyRecord(organizationId, null, 0, false, DateTimeOffset.UnixEpoch);
        var overrides = policies.Values
            .Where(item => item.OperationTypeKey is not null)
            .OrderBy(item => item.OperationTypeKey, StringComparer.Ordinal).ToArray();
        return new OperationsRiskPolicyViewRecord(defaultPolicy, overrides);
    }

    public async Task<AtRiskViewRecord> GetAtRiskViewAsync(
        string organizationId,
        DateTimeOffset asOf,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return await Task.Run(() => GetAtRiskView(organizationId, asOf), cancellationToken)
            .ConfigureAwait(false);
    }
}

internal sealed class CoreWorkTransactionRunner : ICoreWorkTransactionRunner
{
    private readonly string _databasePath;

    public CoreWorkTransactionRunner(string databasePath)
    {
        _databasePath = Path.GetFullPath(databasePath);
    }

    public async Task<T> ExecuteAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        await using var context = OperationsModuleDatabase.CreateDbContext(_databasePath);
        context.UseScope(OperationsModuleDatabase.CreateHostTrustedScopeSource().CreateScope("background-worker"));
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var result = await operation(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return result;
        }
        catch
        {
            await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
    }
}
