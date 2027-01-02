using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Operations.Data;

internal sealed partial class RulesRepository
{
    private static RuleRunActionRecord ToAction(RuleRunActionEntity row) =>
        new(
            row.RuleRunActionId!,
            row.RuleRunId,
            row.ActionIndex,
            row.ActionKind,
            row.Status,
            row.TargetType,
            row.TargetId,
            row.ResultCode,
            row.ResultJson,
            ParseTimestamp(row.CreatedAt),
            ParseTimestamp(row.UpdatedAt));

    private static RuleRunRecord ToRuleRun(RuleRunEntity row, IReadOnlyList<RuleRunActionRecord> actions) =>
        new(
            row.RuleRunId!,
            row.OrganizationId,
            row.RuleId,
            row.RuleVersion,
            row.TriggerId,
            row.EventId,
            row.EventSequence,
            row.TriggerOrEventKey,
            ParseTimestamp(row.StateReadAt),
            row.Status,
            row.Outcome,
            row.ActionResultsJson,
            row.AttemptCount,
            row.FailureCode,
            row.AutomationIdentityId,
            row.ClaimOwner,
            row.LeaseToken,
            ParseTimestampOrNull(row.LeaseExpiresAt),
            row.ExceptionWorkItemId,
            ParseTimestamp(row.CreatedAt),
            ParseTimestamp(row.UpdatedAt),
            actions);

    private static IReadOnlyList<RuleRunActionRecord> ReadRuleRunActions(
        OperationsDbContext context,
        string organizationId,
        string ruleRunId) =>
        context.RuleRunActions.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && item.RuleRunId == ruleRunId)
            .OrderBy(item => item.ActionIndex)
            .ToList()
            .Select(ToAction)
            .ToArray();

    private static RuleRunRecord? ReadRuleRunForOrganization(
        OperationsDbContext context,
        string organizationId,
        string ruleRunId,
        bool includeActions)
    {
        var row = context.RuleRuns.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.RuleRunId == ruleRunId);
        return row is null
            ? null
            : ToRuleRun(row, includeActions
                ? ReadRuleRunActions(context, organizationId, ruleRunId)
                : []);
    }

    private static RuleRunRecord? ReadRuleRunById(
        OperationsDbContext context,
        string ruleRunId,
        bool includeActions)
    {
        var row = context.RuleRuns.AsNoTracking().SingleOrDefault(item => item.RuleRunId == ruleRunId);
        return row is null
            ? null
            : ToRuleRun(row, includeActions
                ? ReadRuleRunActions(context, row.OrganizationId, ruleRunId)
                : []);
    }

    private static RuleRunRecord? ReadRuleRunByKey(
        OperationsDbContext context,
        string organizationId,
        string ruleId,
        int ruleVersion,
        string triggerOrEventKey)
    {
        var row = context.RuleRuns.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.RuleId == ruleId
            && item.RuleVersion == ruleVersion && item.TriggerOrEventKey == triggerOrEventKey);
        return row is null ? null : ToRuleRun(row, []);
    }
}
