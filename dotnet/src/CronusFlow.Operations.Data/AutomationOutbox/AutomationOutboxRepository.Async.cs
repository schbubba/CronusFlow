using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Operations.Data;

internal sealed partial class AutomationOutboxRepository : IAutomationOutboxRepository
{
    public Task<RuleRunActionBatchResult?> ApplyRuleRunActionsAsync(
        string organizationId,
        string ruleRunId,
        string leaseToken,
        string automationIdentityId,
        string ruleId,
        int ruleVersion,
        IReadOnlyList<RuleRunActionRequest> actions,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(ApplyRuleRunActions(
            organizationId, ruleRunId, leaseToken, automationIdentityId,
            ruleId, ruleVersion, actions, now));
    }

    public Task<OutboxRunRequestCreateResult?> CreateWorkItemRunRequestAsync(
        string organizationId,
        string workItemId,
        OutboxRunRequestInput input,
        OperationsActor actor,
        DateTimeOffset now,
        bool deferDispatch,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(CreateWorkItemRunRequest(
            organizationId, workItemId, input, actor, now, deferDispatch));
    }

    public Task<IReadOnlyList<OutboxRunRequestRecord>> ClaimDueOutboxRequestsAsync(
        string leaseOwner,
        DateTimeOffset leaseExpiresAt,
        DateTimeOffset now,
        int limit,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(ClaimDueOutboxRequests(leaseOwner, leaseExpiresAt, now, limit));
    }

    public Task<OutboxDispatchCompletion?> CompleteOutboxDispatchAsync(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string runId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(CompleteOutboxDispatch(
            organizationId, outboxId, leaseOwner, runId, now));
    }

    public Task<OutboxDispatchFailure?> FailOutboxDispatchAsync(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string lastError,
        bool retryable,
        int maxAttempts,
        DateTimeOffset? nextAttemptAt,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(FailOutboxDispatch(
            organizationId, outboxId, leaseOwner, lastError,
            retryable, maxAttempts, nextAttemptAt, now));
    }

    public Task<RunObservationResult> RecordRunObservedAsync(
        string organizationId,
        string runId,
        long runSequence,
        string? projectId,
        string eventType,
        string? status,
        string? waitingStepId,
        DateTimeOffset occurredAt,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(RecordRunObserved(
            organizationId, runId, runSequence, projectId, eventType,
            status, waitingStepId, occurredAt, now));
    }

    public Task<bool> SyncObservedRunStateAsync(
        string organizationId,
        string runId,
        string? projectId,
        string? status,
        string? waitingStepId,
        long lastSequence,
        DateTimeOffset observedAt,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(SyncObservedRunState(
            organizationId, runId, projectId, status, waitingStepId, lastSequence, observedAt));
    }

    public Task<ObservedRunStateRecord?> GetObservedRunStateAsync(
        string organizationId,
        string runId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(GetObservedRunState(organizationId, runId));
    }

    public async Task<IReadOnlyList<ReportOutboxRecord>> ListReportOutboxAsync(
        string organizationId,
        int limit,
        CancellationToken cancellationToken)
    {
        RequireOrganization(organizationId);
        var bounded = Math.Clamp(limit, 1, 200);
        using var context = CreateOrgContext(organizationId);
        var rows = await context.OperationsReportOutboxes
            .AsNoTracking()
            .Where(item => item.OrganizationId == organizationId)
            .OrderByDescending(item => item.CreatedAt)
            .ThenByDescending(item => item.OutboxId)
            .Take(bounded)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows.Select(ToReportOutboxRecord).ToArray();
    }

    public Task<ReportOutboxRecord?> CompleteReportOutboxDispatchAsync(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string generationId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(CompleteReportOutboxDispatch(
            organizationId, outboxId, leaseOwner, generationId, now));
    }

    public Task<ReportOutboxFailure?> FailReportOutboxDispatchAsync(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string errorCode,
        bool retryable,
        int maxAttempts,
        DateTimeOffset nextAttemptAt,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(FailReportOutboxDispatch(
            organizationId, outboxId, leaseOwner, errorCode,
            retryable, maxAttempts, nextAttemptAt, now));
    }

    public async Task<IReadOnlyList<SavedViewRecord>> ListSavedViewsAsync(
        string organizationId,
        string ownerUserId,
        string? viewType,
        CancellationToken cancellationToken)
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

        var rows = await query
            .OrderByDescending(item => item.UpdatedAt)
            .ThenBy(item => item.ViewId)
            .Take(100)
            .ToListAsync(cancellationToken)
            .ConfigureAwait(false);
        return rows.Select(ToSavedViewRecord).ToArray();
    }

    public Task<SavedViewRecord> CreateSavedViewAsync(
        string organizationId,
        string ownerUserId,
        SavedViewWriteInput input,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(CreateSavedView(organizationId, ownerUserId, input, now));
    }

    public Task<SavedViewRecord?> UpdateSavedViewAsync(
        string organizationId,
        string viewId,
        string ownerUserId,
        SavedViewWriteInput input,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(UpdateSavedView(
            organizationId, viewId, ownerUserId, input, now));
    }

    public Task<bool> DeleteSavedViewAsync(
        string organizationId,
        string viewId,
        string ownerUserId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(DeleteSavedView(organizationId, viewId, ownerUserId));
    }

    public Task<OperationsExportData> ExportPhase7RowsAsync(
        string organizationId,
        string dataset,
        DateTimeOffset? from,
        DateTimeOffset? to,
        int limit,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(ExportPhase7Rows(organizationId, dataset, from, to, limit));
    }

    public Task<OperationsPhase7Metrics> GetPhase7MetricsAsync(
        string organizationId,
        DateTimeOffset asOf,
        DateTimeOffset dayStart,
        DateTimeOffset dayEnd,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(GetPhase7Metrics(organizationId, asOf, dayStart, dayEnd));
    }

    public Task<IReadOnlyList<RelatedOperationRecord>> ListRelatedOperationsAsync(
        string organizationId,
        string targetType,
        string targetId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(ListRelatedOperations(organizationId, targetType, targetId));
    }

    public Task<ReportScheduleOccurrenceResult> ListReportScheduleOccurrencesAsync(
        ReportScheduleOccurrenceQuery query,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(ListReportScheduleOccurrences(query));
    }
}
