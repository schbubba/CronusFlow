using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Operations.Data;

internal sealed partial class AutomationOutboxRepository
{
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

}
