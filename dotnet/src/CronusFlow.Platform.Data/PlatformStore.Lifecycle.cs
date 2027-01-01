using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Platform.Data;

public sealed partial class PlatformStore
{
    public async Task<TenantLifecycleResult> TransitionAccountAsync(
        string accountId,
        AccountTransitionPlan plan,
        PlatformActor actor,
        string? reason,
        string eventId,
        string auditId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        var account = await context.CustomerAccounts
            .SingleOrDefaultAsync(item => item.AccountId == accountId, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Customer account was not found.");
        var fromStatus = account.Status;
        if (plan.AllowedFrom.TryGetValue(fromStatus, out var targetStatus))
        {
            account.Status = targetStatus;
            account.UpdatedAt = now;
            account.RowVersion += 1;
            if (plan.SetActivatedAt && account.ActivatedAt is null)
            {
                account.ActivatedAt = now;
            }

            if (plan.SetTerminatedAt)
            {
                account.TerminatedAt = now;
            }

            var lifecycleEvent = new TenantLifecycleEventEntity
            {
                EventId = eventId,
                AccountId = accountId,
                OrganizationId = null,
                EventType = plan.EventType,
                FromStatus = fromStatus,
                ToStatus = targetStatus,
                ActorType = actor.ActorType,
                ActorId = actor.ActorId,
                Reason = reason,
                OccurredAt = now,
                MetadataJson = $"{{\"action\":\"{plan.Action}\"}}",
            };
            context.LifecycleEvents.Add(lifecycleEvent);
            AddAudit(context, new PlatformAuditEventRecord(
                auditId,
                now,
                actor.ActorType,
                actor.ActorId,
                plan.EventType,
                accountId,
                null,
                "customer_account",
                accountId,
                PlatformAuditOutcomes.Succeeded,
                reason,
                $"{{\"action\":\"{plan.Action}\",\"from\":\"{fromStatus}\",\"to\":\"{targetStatus}\"}}"));
            await SaveAsync(context, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new TenantLifecycleResult(
                accountId,
                null,
                plan.Action,
                fromStatus,
                targetStatus,
                Changed: true,
                ToRecord(lifecycleEvent));
        }

        if (plan.AllowedFrom.Values.Contains(fromStatus, StringComparer.Ordinal))
        {
            return new TenantLifecycleResult(
                accountId,
                null,
                plan.Action,
                fromStatus,
                fromStatus,
                Changed: false,
                Event: null);
        }

        throw new PlatformInvalidTransitionException(
            $"Account status '{fromStatus}' cannot use lifecycle action '{plan.Action}'.",
            fromStatus,
            plan.AllowedFrom.Values.FirstOrDefault() ?? "unknown");
    }

    public async Task<TenantLifecycleResult> TransitionOrganizationAsync(
        string accountId,
        string organizationId,
        AccountTransitionPlan plan,
        PlatformActor actor,
        string? reason,
        string eventId,
        string auditId,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        await using var transaction = await context.Database.BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        var link = await context.AccountOrganizations
            .SingleOrDefaultAsync(item =>
                item.AccountId == accountId
                && item.OrganizationId == organizationId
                && item.Status != AccountOrganizationStatuses.Removed,
                cancellationToken).ConfigureAwait(false)
            ?? throw new PlatformNotFoundException("Organization link was not found for this account.");
        var fromStatus = link.Status;
        if (plan.AllowedFrom.TryGetValue(fromStatus, out var targetStatus))
        {
            link.Status = targetStatus;
            link.UpdatedAt = now;
            link.RowVersion += 1;
            var lifecycleEvent = new TenantLifecycleEventEntity
            {
                EventId = eventId,
                AccountId = accountId,
                OrganizationId = organizationId,
                EventType = plan.EventType,
                FromStatus = fromStatus,
                ToStatus = targetStatus,
                ActorType = actor.ActorType,
                ActorId = actor.ActorId,
                Reason = reason,
                OccurredAt = now,
                MetadataJson = $"{{\"action\":\"{plan.Action}\",\"linkId\":\"{link.AccountOrganizationId}\"}}",
            };
            context.LifecycleEvents.Add(lifecycleEvent);
            AddAudit(context, new PlatformAuditEventRecord(
                auditId,
                now,
                actor.ActorType,
                actor.ActorId,
                plan.EventType,
                accountId,
                organizationId,
                "account_organization",
                link.AccountOrganizationId,
                PlatformAuditOutcomes.Succeeded,
                reason,
                $"{{\"action\":\"{plan.Action}\",\"from\":\"{fromStatus}\",\"to\":\"{targetStatus}\"}}"));
            await SaveAsync(context, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return new TenantLifecycleResult(
                accountId,
                organizationId,
                plan.Action,
                fromStatus,
                targetStatus,
                Changed: true,
                ToRecord(lifecycleEvent));
        }

        if (plan.AllowedFrom.Values.Contains(fromStatus, StringComparer.Ordinal))
        {
            return new TenantLifecycleResult(
                accountId,
                organizationId,
                plan.Action,
                fromStatus,
                fromStatus,
                Changed: false,
                Event: null);
        }

        throw new PlatformInvalidTransitionException(
            $"Organization link status '{fromStatus}' cannot use lifecycle action '{plan.Action}'.",
            fromStatus,
            plan.AllowedFrom.Values.FirstOrDefault() ?? "unknown");
    }

    public async Task<IReadOnlyList<TenantLifecycleEventRecord>> ListAccountEventsAsync(
        string accountId,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var rows = await context.LifecycleEvents.AsNoTracking()
            .Where(item => item.AccountId == accountId && item.OrganizationId == null)
            .OrderBy(item => item.OccurredAt).ThenBy(item => item.EventId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(ToRecord).ToArray();
    }

    public async Task<IReadOnlyList<TenantLifecycleEventRecord>> ListOrganizationEventsAsync(
        string organizationId,
        CancellationToken cancellationToken)
    {
        using var context = CreateContext();
        var rows = await context.LifecycleEvents.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId)
            .OrderBy(item => item.OccurredAt).ThenBy(item => item.EventId)
            .ToListAsync(cancellationToken).ConfigureAwait(false);
        return rows.Select(ToRecord).ToArray();
    }
}
