using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Operations.Data;

internal sealed partial class IntegrationsRepository
{
    public async Task<IntegrationActionEnqueueResult> EnqueueIntegrationActionAsync(
        string organizationId,
        IntegrationActionEnqueueInput input,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            ArgumentNullException.ThrowIfNull(input);
            var connectionId = input.ConnectionId?.Trim() ?? string.Empty;
            RequireIdentifier(connectionId, "connectionId");
            var operation = input.Operation?.Trim().ToLowerInvariant() ?? string.Empty;
            if (!IntegrationActionOperations.IsValid(operation))
            {
                throw new OperationsValidationException(
                    "operation must be notification.deliver or webhook.post.");
            }

            var idempotencyKey = IntegrationValidation.RequireIdempotencyKey(input.IdempotencyKey);
            var ruleId = IntegrationValidation.OptionalSafeToken(input.RuleId, "ruleId", 128);
            var payloadJson = NormalizeActionPayload(input.Payload);
            var actionId = OperationsIds.NewIntegrationAction();
            await using var context = OpenOrganization(organizationId);
            await using var transaction = await context.Database
                .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var integrationConnection = await ReadConnectionByIdAsync(
                    context, organizationId, connectionId, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new OperationsNotFoundException("integration_connection", connectionId);
            if (integrationConnection.Status != IntegrationConnectionStatuses.Active)
            {
                throw new OperationsConflictException(
                    "The connection is disabled.", "integration.connection.disabled");
            }

            var allowed = ruleId is not null
                ? await HasActiveGrantAsync(
                        context, organizationId, connectionId,
                        IntegrationGranteeTypes.Rule, ruleId, operation, cancellationToken)
                    .ConfigureAwait(false)
                : await HasAnyActiveGrantForOperationAsync(
                        context, organizationId, connectionId, operation, cancellationToken)
                    .ConfigureAwait(false);
            if (!allowed)
            {
                throw new OperationsConflictException(
                    "No active grant allows this operation on this connection.",
                    "integration.grant.required");
            }

            var existing = await ReadActionByKeyAsync(
                    context, organizationId, connectionId, idempotencyKey, cancellationToken)
                .ConfigureAwait(false);
            if (existing is not null)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new IntegrationActionEnqueueResult(existing, false);
            }

            var entity = new IntegrationActionOutboxEntity
            {
                OrganizationId = organizationId,
                ActionId = actionId,
                ConnectionId = connectionId,
                Operation = operation,
                RuleId = ruleId,
                SourceEventId = null,
                SourceType = "admin",
                SourceId = ruleId ?? connectionId,
                TargetJson = "{}",
                RequestJson = payloadJson,
                IdempotencyKey = idempotencyKey,
                Status = IntegrationActionStatuses.Pending,
                Attempts = 0,
                TimeoutSeconds = 15,
                LeaseOwner = null,
                LeaseExpiresAt = null,
                NextAttemptAt = Timestamp(now),
                LastErrorCode = null,
                LastError = null,
                ExternalId = null,
                ExternalFreshnessAt = null,
                ResponseJson = null,
                ExceptionWorkItemId = null,
                CreatedAt = Timestamp(now),
                UpdatedAt = Timestamp(now),
                CompletedAt = null,
            };
            context.IntegrationActionOutboxes.Add(entity);
            try
            {
                await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return new IntegrationActionEnqueueResult(ToRecord(entity), true);
            }
            catch (DbUpdateException exception) when (IsUniqueViolation(exception))
            {
                await transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
                await using var retryContext = OpenOrganization(organizationId);
                var duplicate = await ReadActionByKeyAsync(
                        retryContext, organizationId, connectionId, idempotencyKey, cancellationToken)
                    .ConfigureAwait(false)
                    ?? throw new OperationsConflictException(
                        "Integration action could not be queued.",
                        "integration.action.conflict");
                return new IntegrationActionEnqueueResult(duplicate, false);
            }
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<IntegrationActionRecord>> ListActionsAsync(
        string organizationId,
        string? status = null,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            var bounded = Math.Clamp(limit, 1, 200);
            await using var context = OpenOrganization(organizationId);
            var query = context.IntegrationActionOutboxes
                .AsNoTracking()
                .Where(item => item.OrganizationId == organizationId);
            if (status is not null)
            {
                query = query.Where(item => item.Status == status);
            }

            var items = await query
                .OrderByDescending(item => item.CreatedAt)
                .ThenByDescending(item => item.ActionId)
                .Take(bounded)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            return items.Select(ToRecord).ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IntegrationActionRecord?> GetActionAsync(
        string organizationId,
        string actionId,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            RequireIdentifier(actionId, "actionId");
            await using var context = OpenOrganization(organizationId);
            return await ReadActionByIdAsync(context, organizationId, actionId, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<IntegrationActionRecord>> ClaimDueIntegrationActionsAsync(
        string leaseOwner,
        DateTimeOffset leaseExpiresAt,
        DateTimeOffset now,
        int limit = 20,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireIdentifier(leaseOwner, "leaseOwner");
            var bounded = Math.Clamp(limit, 1, 100);
            var nowText = Timestamp(now);
            var expiresText = Timestamp(leaseExpiresAt);
            await using var context = OpenTrusted();
            await using var transaction = await context.Database
                .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var candidates = await context.IntegrationActionOutboxes
                .Where(item => item.Status == IntegrationActionStatuses.Pending
                    || item.Status == IntegrationActionStatuses.Dispatching)
                .OrderBy(item => item.CreatedAt)
                .ThenBy(item => item.ActionId)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            candidates = candidates
                .Where(item =>
                    (item.Status == IntegrationActionStatuses.Pending
                        && (item.NextAttemptAt == null
                            || string.Compare(item.NextAttemptAt, nowText, StringComparison.Ordinal) <= 0))
                    || (item.Status == IntegrationActionStatuses.Dispatching
                        && (item.LeaseExpiresAt == null
                            || string.Compare(item.LeaseExpiresAt, nowText, StringComparison.Ordinal) <= 0)))
                .Take(bounded)
                .ToList();
            foreach (var candidate in candidates)
            {
                candidate.Status = IntegrationActionStatuses.Dispatching;
                candidate.LeaseOwner = leaseOwner;
                candidate.LeaseExpiresAt = expiresText;
                candidate.Attempts += 1;
                candidate.UpdatedAt = nowText;
            }

            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return candidates.Select(ToRecord).ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IntegrationActionRecord?> SucceedIntegrationActionAsync(
        string organizationId,
        string actionId,
        string leaseOwner,
        string? externalId,
        DateTimeOffset? freshnessAt,
        string responseJson,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            RequireIdentifier(actionId, "actionId");
            RequireIdentifier(leaseOwner, "leaseOwner");
            await using var context = OpenOrganization(organizationId);
            await using var transaction = await context.Database
                .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var entity = await context.IntegrationActionOutboxes
                .SingleOrDefaultAsync(
                    item => item.OrganizationId == organizationId && item.ActionId == actionId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (entity is null
                || entity.Status != IntegrationActionStatuses.Dispatching
                || !string.Equals(entity.LeaseOwner, leaseOwner, StringComparison.Ordinal))
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return null;
            }

            entity.Status = IntegrationActionStatuses.Succeeded;
            entity.ExternalId = externalId;
            entity.ExternalFreshnessAt = freshnessAt is null ? null : Timestamp(freshnessAt.Value);
            entity.ResponseJson = responseJson;
            entity.LeaseOwner = null;
            entity.LeaseExpiresAt = null;
            entity.NextAttemptAt = null;
            entity.LastErrorCode = null;
            entity.LastError = null;
            entity.UpdatedAt = Timestamp(now);
            entity.CompletedAt = Timestamp(now);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return ToRecord(entity);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<(IntegrationActionRecord Action, bool Final)?> FailIntegrationActionAsync(
        string organizationId,
        string actionId,
        string leaseOwner,
        string reasonCode,
        string detail,
        int maxAttempts,
        TimeSpan retryDelay,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            RequireIdentifier(actionId, "actionId");
            RequireIdentifier(leaseOwner, "leaseOwner");
            await using var context = OpenOrganization(organizationId);
            await using var transaction = await context.Database
                .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var entity = await context.IntegrationActionOutboxes
                .SingleOrDefaultAsync(
                    item => item.OrganizationId == organizationId && item.ActionId == actionId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (entity is null
                || entity.Status != IntegrationActionStatuses.Dispatching
                || !string.Equals(entity.LeaseOwner, leaseOwner, StringComparison.Ordinal))
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return null;
            }

            var final = entity.Attempts >= maxAttempts;
            entity.Status = final
                ? IntegrationActionStatuses.Failed
                : IntegrationActionStatuses.Pending;
            entity.LastErrorCode = reasonCode;
            entity.LastError = detail;
            entity.LeaseOwner = null;
            entity.LeaseExpiresAt = null;
            entity.NextAttemptAt = final ? null : Timestamp(now + retryDelay);
            entity.UpdatedAt = Timestamp(now);
            entity.CompletedAt = final ? Timestamp(now) : null;
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return (ToRecord(entity), final);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IntegrationActionUnknownResult?> MarkIntegrationActionUnknownAsync(
        string organizationId,
        string actionId,
        string leaseOwner,
        string reasonCode,
        string detail,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            RequireIdentifier(actionId, "actionId");
            RequireIdentifier(leaseOwner, "leaseOwner");
            var nowText = Timestamp(now);
            var truncated = detail.Length > 1000 ? detail[..1000] : detail;
            await using var context = OpenOrganization(organizationId);
            await using var transaction = await context.Database
                .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var current = await context.IntegrationActionOutboxes
                .SingleOrDefaultAsync(
                    item => item.OrganizationId == organizationId && item.ActionId == actionId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (current is null
                || current.Status != IntegrationActionStatuses.Dispatching
                || !string.Equals(current.LeaseOwner, leaseOwner, StringComparison.Ordinal))
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return null;
            }

            var workItemId = OperationsIds.NewWorkItem();
            context.WorkItems.Add(new WorkItemEntity
            {
                WorkItemId = workItemId,
                OrganizationId = organizationId,
                OperationId = null,
                QueueId = null,
                Kind = "integration_exception",
                Title = "Integration action needs review",
                Description = truncated,
                Status = "open",
                Priority = "high",
                AssigneeType = null,
                AssigneeId = null,
                DueAt = null,
                CompletionCriteriaJson = "[]",
                BlockedReasonCode = null,
                CancellationReasonCode = null,
                Version = 1,
                CreatedAt = nowText,
                UpdatedAt = nowText,
                CompletedAt = null,
                CancelledAt = null,
            });
            current.Status = IntegrationActionStatuses.Unknown;
            current.LastErrorCode = reasonCode;
            current.LastError = detail;
            current.LeaseOwner = null;
            current.LeaseExpiresAt = null;
            current.NextAttemptAt = null;
            current.ExceptionWorkItemId = workItemId;
            current.UpdatedAt = nowText;
            current.CompletedAt = nowText;
            var exceptionId = OperationsIds.NewIntegrationException();
            var exception = new IntegrationActionExceptionEntity
            {
                OrganizationId = organizationId,
                ExceptionId = exceptionId,
                ActionId = actionId,
                ConnectionId = current.ConnectionId,
                WorkItemId = workItemId,
                Status = "open",
                ReasonCode = reasonCode,
                Detail = truncated,
                ResolutionNote = null,
                CreatedAt = nowText,
                UpdatedAt = nowText,
                ResolvedAt = null,
            };
            context.IntegrationActionExceptions.Add(exception);
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new IntegrationActionUnknownResult(ToRecord(current), ToRecord(exception));
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IReadOnlyList<IntegrationActionExceptionRecord>> ListExceptionsAsync(
        string organizationId,
        string? status = null,
        int limit = 100,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            var bounded = Math.Clamp(limit, 1, 200);
            await using var context = OpenOrganization(organizationId);
            var query = context.IntegrationActionExceptions
                .AsNoTracking()
                .Where(item => item.OrganizationId == organizationId);
            if (status is not null)
            {
                query = query.Where(item => item.Status == status);
            }

            var items = await query
                .OrderByDescending(item => item.CreatedAt)
                .ThenByDescending(item => item.ExceptionId)
                .Take(bounded)
                .ToListAsync(cancellationToken)
                .ConfigureAwait(false);
            return items.Select(ToRecord).ToArray();
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IntegrationActionRecord?> RetryFailedIntegrationActionAsync(
        string organizationId,
        string actionId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            RequireIdentifier(actionId, "actionId");
            await using var context = OpenOrganization(organizationId);
            await using var transaction = await context.Database
                .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var entity = await context.IntegrationActionOutboxes
                .SingleOrDefaultAsync(
                    item => item.OrganizationId == organizationId && item.ActionId == actionId,
                    cancellationToken)
                .ConfigureAwait(false)
                ?? throw new OperationsNotFoundException("integration_action", actionId);
            if (entity.Status == IntegrationActionStatuses.Unknown)
            {
                throw new OperationsConflictException(
                    "An unknown outcome is never retried automatically. Resolve the exception work item.",
                    "integration.action.unknown");
            }

            if (entity.Status != IntegrationActionStatuses.Failed)
            {
                throw new OperationsConflictException(
                    "Only failed actions can be retried.",
                    "integration.action.not-failed");
            }

            var nowText = Timestamp(now);
            entity.Status = IntegrationActionStatuses.Pending;
            entity.Attempts = 0;
            entity.NextAttemptAt = nowText;
            entity.LeaseOwner = null;
            entity.LeaseExpiresAt = null;
            entity.LastErrorCode = null;
            entity.LastError = null;
            entity.UpdatedAt = nowText;
            entity.CompletedAt = null;
            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return ToRecord(entity);
        }
        finally
        {
            _gate.Release();
        }
    }

    public async Task<IntegrationActionExceptionRecord> ResolveIntegrationExceptionAsync(
        string organizationId,
        string exceptionId,
        string? resolutionNote,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            RequireOrganization(organizationId);
            RequireIdentifier(exceptionId, "exceptionId");
            var note = string.IsNullOrWhiteSpace(resolutionNote)
                ? null
                : resolutionNote.Trim();
            if (note is { Length: > 500 } || note?.Any(char.IsControl) == true)
            {
                throw new OperationsValidationException(
                    "resolutionNote must be at most 500 printable characters.");
            }

            await using var context = OpenOrganization(organizationId);
            await using var transaction = await context.Database
                .BeginTransactionAsync(cancellationToken).ConfigureAwait(false);
            var current = await context.IntegrationActionExceptions
                .SingleOrDefaultAsync(
                    item => item.OrganizationId == organizationId && item.ExceptionId == exceptionId,
                    cancellationToken)
                .ConfigureAwait(false)
                ?? throw new OperationsNotFoundException("integration_exception", exceptionId);
            if (current.Status == "resolved")
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
                return ToRecord(current);
            }

            var nowText = Timestamp(now);
            current.Status = "resolved";
            current.ResolutionNote = note;
            current.UpdatedAt = nowText;
            current.ResolvedAt = nowText;
            var workItem = await context.WorkItems
                .SingleOrDefaultAsync(
                    item => item.OrganizationId == organizationId
                        && item.WorkItemId == current.WorkItemId
                        && item.Status == "open",
                    cancellationToken)
                .ConfigureAwait(false);
            if (workItem is not null)
            {
                workItem.Status = "done";
                workItem.Version += 1;
                workItem.UpdatedAt = nowText;
                workItem.CompletedAt = nowText;
            }

            await context.SaveChangesAsync(cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return ToRecord(current);
        }
        finally
        {
            _gate.Release();
        }
    }

}
