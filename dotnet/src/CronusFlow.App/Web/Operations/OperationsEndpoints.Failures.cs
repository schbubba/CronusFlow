using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using CronusFlow.App.Security;
using CronusFlow.Operations;

namespace CronusFlow.App.Web.Operations;

internal sealed record ReportOutboxDto(
    string OrganizationId,
    string OutboxId,
    string RuleRunId,
    string RuleId,
    int RuleVersion,
    int ActionIndex,
    string RequestKey,
    string? ProjectId,
    string ReportKey,
    int DefinitionVersion,
    string TemplateKey,
    int TemplateVersion,
    string Format,
    string? TimeZone,
    DateTimeOffset TriggeredAt,
    string Status,
    int Attempts,
    DateTimeOffset NextAttemptAt,
    string? LastErrorCode,
    string? GenerationId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DispatchedAt);

internal sealed record OperationsFailuresViewDto(
    IReadOnlyList<RuleRunRecord> FailedRuleRuns,
    IReadOnlyList<RuleTriggerRecord> FailedTriggers,
    IReadOnlyList<OutboxRunRequestDto> FailedOutboxRequests,
    IReadOnlyList<ReportOutboxDto> ReportOutbox,
    DateTimeOffset AsOf);

internal static partial class OperationsEndpoints
{
    private static void MapRuleFailures(
        RouteGroupBuilder group,
        IOperationsStore store,
        RbacService rbac)
    {
        group.MapGet("/failures", (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRulesRead,
                    out var scope, out var error, humanOnly: true))
            {
                return error!;
            }

            return ExecuteRule(context, () =>
            {
                var failedRuns = store.ListRuleRuns(
                    scope.OrganizationId,
                    status: RuleRunStatuses.Failed,
                    limit: 100);
                var failedTriggers = store.ListTriggers(scope.OrganizationId)
                    .Where(trigger => string.Equals(
                        trigger.Status, TriggerStatuses.Failed, StringComparison.Ordinal))
                    .ToArray();
                var failedOutbox = store.ListFailedOutboxRequests(
                        scope.OrganizationId, 100)
                    .Select(request => MapOutbox(request, reused: false))
                    .ToArray();
                var reportOutbox = store.ListReportOutbox(scope.OrganizationId, 100)
                    .Select(MapReportOutbox)
                    .ToArray();
                return OperationsEndpointSupport.Json(new OperationsFailuresViewDto(
                    failedRuns,
                    failedTriggers,
                    failedOutbox,
                    reportOutbox,
                    DateTimeOffset.UtcNow));
            });
        });
    }

    private static ReportOutboxDto MapReportOutbox(ReportOutboxRecord record) =>
        new(
            record.OrganizationId,
            record.OutboxId,
            record.RuleRunId,
            record.RuleId,
            record.RuleVersion,
            record.ActionIndex,
            record.RequestKey,
            record.ProjectId,
            record.ReportKey,
            record.DefinitionVersion,
            record.TemplateKey,
            record.TemplateVersion,
            record.Format,
            record.TimeZone,
            record.TriggeredAt,
            record.Status,
            record.Attempts,
            record.NextAttemptAt,
            record.LastErrorCode,
            record.GenerationId,
            record.CreatedAt,
            record.UpdatedAt,
            record.DispatchedAt);
}
