namespace CronusFlow.Operations;

/// <summary>EF-free asynchronous read/write contract for Operations core work data.</summary>
public interface ICoreWorkOperationsRepository
{
    Task<IReadOnlyList<TeamRecord>> ListTeamsAsync(
        string organizationId, string? status = null, int limit = 100, int offset = 0, CancellationToken cancellationToken = default);
    Task<TeamRecord?> GetTeamAsync(string organizationId, string teamId, CancellationToken cancellationToken = default);
    Task<TeamChangeResult> CreateTeamAsync(
        string organizationId, string? name, string? description, IReadOnlyList<string>? memberUserIds,
        OperationsActor actor, DateTimeOffset now, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<QueueRecord>> ListQueuesAsync(
        string organizationId, string? status = null, int limit = 100, int offset = 0, CancellationToken cancellationToken = default);
    Task<QueueRecord?> GetQueueAsync(string organizationId, string queueId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<WorkItemRecord>> ListWorkItemsAsync(
        string organizationId, WorkItemFilter? filter = null, CancellationToken cancellationToken = default);
    Task<WorkItemRecord?> GetWorkItemAsync(string organizationId, string workItemId, CancellationToken cancellationToken = default);
    Task<WorkItemCompletionReadinessRecord?> GetWorkItemCompletionReadinessAsync(
        string organizationId, string workItemId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<WorkItemDecisionRecord>> ListWorkItemDecisionsAsync(
        string organizationId, string workItemId, string? status = null, CancellationToken cancellationToken = default);
    Task<WorkItemDecisionRecord?> GetWorkItemDecisionAsync(
        string organizationId, string workItemId, string decisionId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<WorkItemDecisionInboxRecord>> ListOrganizationDecisionsAsync(
        string organizationId, string? status = null, DateTimeOffset? dueBefore = null,
        int limit = 100, int offset = 0, CancellationToken cancellationToken = default);
    Task<CommitmentRecord?> GetCommitmentAsync(
        string organizationId, string operationId, string commitmentId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CommitmentRecord>> ListCommitmentsAsync(
        string organizationId, string operationId, string? state = null, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<CommitmentRiskPolicyRecord>> ListCommitmentRiskPoliciesAsync(
        string organizationId, CancellationToken cancellationToken = default);
    Task<OperationsRiskPolicyViewRecord> GetRiskPolicyViewAsync(
        string organizationId, CancellationToken cancellationToken = default);
    Task<AtRiskViewRecord> GetAtRiskViewAsync(
        string organizationId, DateTimeOffset asOf, CancellationToken cancellationToken = default);
}

public interface ICoreWorkTransactionRunner
{
    Task<T> ExecuteAsync<T>(
        Func<CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken = default);
}
