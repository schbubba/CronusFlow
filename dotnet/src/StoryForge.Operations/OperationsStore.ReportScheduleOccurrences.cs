using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore : IOperationsReportScheduleReader
{
    private const int MaxReportScheduleOccurrencesPerSchedule = 500;
    private const int MaxReportScheduleTriggersScanned = 1000;

    public ReportScheduleOccurrenceResult ListReportScheduleOccurrences(
        ReportScheduleOccurrenceQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        RequireOrganization(query.OrganizationId);
        if (!query.HasReportingRead || !query.HasOperationsRulesRead)
        {
            return new ReportScheduleOccurrenceResult([], Truncated: false, Forbidden: true);
        }

        var from = query.From.ToUniversalTime();
        var to = query.To.ToUniversalTime();
        if (to <= from || to - from > TimeSpan.FromDays(93))
        {
            throw new OperationsValidationException(
                "The report schedule window must be positive and at most 93 days.");
        }

        var asOf = (query.AsOf ?? DateTimeOffset.UtcNow).ToUniversalTime();
        var limit = Math.Clamp(query.Limit <= 0 ? 200 : query.Limit, 1, 2000);
        var projectFilter = string.IsNullOrWhiteSpace(query.ProjectId)
            ? null
            : query.ProjectId.Trim();
        var candidates = new List<ReportScheduleOccurrence>();
        var truncated = false;
        lock (_gate)
        {
            using var connection = Open();
            var rows = new List<ScheduleTriggerRow>();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT t.trigger_id, t.rule_id, t.rule_version, t.status,
                           t.next_due_at, t.claimed_scheduled_for,
                           v.trigger_json, v.actions_json, v.reporting_authority_user_id
                    FROM triggers AS t
                    JOIN rules AS r
                      ON r.organization_id = t.organization_id
                     AND r.rule_id = t.rule_id
                    JOIN rule_versions AS v
                      ON v.organization_id = t.organization_id
                     AND v.rule_id = t.rule_id
                     AND v.version = t.rule_version
                    WHERE t.organization_id = $organization
                      AND t.kind = 'time'
                      AND t.enabled = 1
                      AND t.status IN ('scheduled', 'due', 'running')
                      AND r.status = 'enabled'
                      AND v.actions_json LIKE '%report.generate%'
                    ORDER BY t.trigger_id
                    LIMIT $scanLimit;
                    """;
                Add(command, "$organization", query.OrganizationId);
                Add(command, "$scanLimit", MaxReportScheduleTriggersScanned + 1);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    rows.Add(new ScheduleTriggerRow(
                        reader.GetString(0),
                        reader.GetString(1),
                        reader.GetInt32(2),
                        reader.GetString(3),
                        reader.IsDBNull(4) ? null : ParseTimestamp(reader.GetString(4)),
                        reader.IsDBNull(5) ? null : ParseTimestamp(reader.GetString(5)),
                        reader.GetString(6),
                        reader.GetString(7)));
                }
            }

            if (rows.Count > MaxReportScheduleTriggersScanned)
            {
                truncated = true;
                rows.RemoveAt(rows.Count - 1);
            }

            foreach (var row in rows)
            {
                var definition = ParseTrigger(row.TriggerJson);
                if (!IsReportScheduleDefinition(definition))
                {
                    continue;
                }

                var action = ParseReportAction(row.ActionsJson, definition);
                if (action is null)
                {
                    continue;
                }

                if (action.ProjectId is not null)
                {
                    if (projectFilter is not null
                        && !string.Equals(projectFilter, action.ProjectId, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (query.IsProjectVisible is null
                        || !query.IsProjectVisible(action.ProjectId))
                    {
                        continue;
                    }
                }
                else if (projectFilter is not null)
                {
                    continue;
                }

                var projected = ProjectScheduleOccurrences(
                    row,
                    definition,
                    action,
                    query.OrganizationId,
                    from,
                    to,
                    asOf,
                    query.CanEditInOwner,
                    ref truncated);
                candidates.AddRange(projected);
            }
        }

        var ordered = candidates
            .GroupBy(
                item => (item.TriggerId, item.OccurrenceKey),
                EqualityComparer<(string, string)>.Default)
            .Select(group => group.First())
            .OrderBy(item => item.ScheduledFor)
            .ThenBy(item => item.TriggerId, StringComparer.Ordinal)
            .ToArray();
        if (ordered.Length > limit)
        {
            truncated = true;
            ordered = ordered[..limit];
        }

        return new ReportScheduleOccurrenceResult(ordered, truncated, Forbidden: false);
    }

    private static bool IsReportScheduleDefinition(RuleTriggerDefinition definition)
    {
        if (RuleTimeSchedules.IsRelative(definition))
        {
            return false;
        }

        return definition.FixedAt is not null
            || definition.IntervalSeconds is not null
            || definition.DaysOfWeek is not null;
    }

    private static List<ReportScheduleOccurrence> ProjectScheduleOccurrences(
        ScheduleTriggerRow row,
        RuleTriggerDefinition definition,
        ScheduleReportAction action,
        string organizationId,
        DateTimeOffset from,
        DateTimeOffset to,
        DateTimeOffset asOf,
        bool canEditInOwner,
        ref bool truncated)
    {
        var slots = new List<(DateTimeOffset Slot, string Status)>();
        if (row.Status is TriggerStatuses.Due or TriggerStatuses.Running)
        {
            var current = row.ClaimedScheduledFor ?? row.NextDueAt;
            if (current is not null)
            {
                slots.Add((
                    current.Value.ToUniversalTime(),
                    row.Status == TriggerStatuses.Running ? "running" : "due"));
            }

            if (row.NextDueAt is not null)
            {
                var next = row.NextDueAt.Value.ToUniversalTime();
                if (current is null || next != current.Value.ToUniversalTime())
                {
                    slots.Add((next, next <= asOf ? "due" : "scheduled"));
                }
            }
        }
        else if (row.NextDueAt is not null)
        {
            var next = row.NextDueAt.Value.ToUniversalTime();
            slots.Add((next, next <= asOf ? "due" : "scheduled"));
        }

        if (slots.Count == 0)
        {
            return [];
        }

        var seen = new HashSet<DateTimeOffset>();
        var occurrences = new List<ReportScheduleOccurrence>();
        var isTruncated = truncated;
        void AddSlot(DateTimeOffset slot, string status)
        {
            var utc = slot.ToUniversalTime();
            if (utc < from || utc >= to || !seen.Add(utc))
            {
                return;
            }

            if (occurrences.Count >= MaxReportScheduleOccurrencesPerSchedule)
            {
                isTruncated = true;
                return;
            }

            var occurrenceKey = RuleTimeSchedules.Canonical(utc);
            occurrences.Add(new ReportScheduleOccurrence(
                occurrenceKey,
                row.RuleId,
                row.TriggerId,
                action.ReportKey,
                action.DefinitionVersion,
                action.TemplateKey,
                action.TemplateVersion,
                action.Format,
                action.ProjectId is null ? "organization" : "project",
                action.ProjectId,
                utc,
                action.TimeZone,
                status,
                $"/operations/rules?trigger={Uri.EscapeDataString(row.TriggerId)}",
                row.RuleVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
                canEditInOwner,
                $"{action.ReportKey} v{action.DefinitionVersion}"));
        }

        foreach (var slot in slots)
        {
            AddSlot(slot.Slot, slot.Status);
        }

        if (RuleTimeSchedules.IsRecurring(definition))
        {
            var later = slots
                .Select(item => item.Slot)
                .DefaultIfEmpty()
                .Max();
            var next = RuleTimeSchedules.NextRecurringSlot(definition, later);
            if (next is not null && next.Value < from)
            {
                next = AdvanceToWindow(definition, next.Value, from);
            }

            while (next is not null && next.Value < to)
            {
                if (occurrences.Count >= MaxReportScheduleOccurrencesPerSchedule)
                {
                    isTruncated = true;
                    break;
                }

                AddSlot(next.Value, next.Value <= asOf ? "due" : "scheduled");
                if (occurrences.Count >= MaxReportScheduleOccurrencesPerSchedule)
                {
                    break;
                }

                next = RuleTimeSchedules.NextRecurringSlot(definition, next.Value);
            }
        }

        truncated = isTruncated;
        return occurrences;
    }

    private static DateTimeOffset AdvanceToWindow(
        RuleTriggerDefinition definition,
        DateTimeOffset slot,
        DateTimeOffset from)
    {
        if (definition.IntervalSeconds is not null && definition.IntervalSeconds.Value > 0)
        {
            var interval = definition.IntervalSeconds.Value;
            var delta = (from - slot).TotalSeconds;
            var steps = (long)Math.Ceiling(delta / interval);
            if (steps > 0)
            {
                return slot.AddSeconds(steps * interval);
            }
        }

        var guard = 0;
        var current = slot;
        while (current < from && guard++ < 1000)
        {
            var next = RuleTimeSchedules.NextRecurringSlot(definition, current);
            if (next is null)
            {
                break;
            }

            current = next.Value;
        }

        return current;
    }

    private static string? ActionString(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object
        && obj.TryGetProperty(key, out var value)
        && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static int? ActionInt(JsonElement obj, string key)
    {
        if (obj.ValueKind != JsonValueKind.Object
            || !obj.TryGetProperty(key, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
        {
            return number;
        }

        if (value.ValueKind == JsonValueKind.String
            && int.TryParse(
                value.GetString(),
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out var parsed))
        {
            return parsed;
        }

        return null;
    }

    private static ScheduleReportAction? ParseReportAction(
        string actionsJson,
        RuleTriggerDefinition definition)
    {
        try
        {
            using var document = JsonDocument.Parse(actionsJson);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            var actions = document.RootElement.EnumerateArray().ToArray();
            if (actions.Length != 1
                || !string.Equals(
                    ActionString(actions[0], "kind"),
                    RuleCatalogue.ReportGenerateAction,
                    StringComparison.Ordinal))
            {
                return null;
            }

            var action = actions[0];
            var fields = action.TryGetProperty("fields", out var fieldsElement)
                ? fieldsElement
                : default;
            var target = action.TryGetProperty("target", out var targetElement)
                ? targetElement
                : default;
            var reportKey = ActionString(fields, "reportKey");
            var definitionVersion = ActionInt(fields, "definitionVersion");
            var templateKey = ActionString(fields, "templateKey");
            var templateVersion = ActionInt(fields, "templateVersion");
            var format = ActionString(fields, "format");
            if (string.IsNullOrWhiteSpace(reportKey)
                || definitionVersion is null or <= 0
                || string.IsNullOrWhiteSpace(templateKey)
                || templateVersion is null or <= 0
                || format is not ("xlsx" or "docx" or "pdf"))
            {
                return null;
            }

            var projectId = ActionString(target, "projectId");
            if (projectId is not null && string.IsNullOrWhiteSpace(projectId))
            {
                projectId = null;
            }

            return new ScheduleReportAction(
                reportKey,
                definitionVersion.Value,
                templateKey,
                templateVersion.Value,
                format,
                projectId,
                ActionString(fields, "timeZone") ?? definition.TimeZone ?? "UTC");
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record ScheduleTriggerRow(
        string TriggerId,
        string RuleId,
        int RuleVersion,
        string Status,
        DateTimeOffset? NextDueAt,
        DateTimeOffset? ClaimedScheduledFor,
        string TriggerJson,
        string ActionsJson);

    private sealed record ScheduleReportAction(
        string ReportKey,
        int DefinitionVersion,
        string TemplateKey,
        int TemplateVersion,
        string Format,
        string? ProjectId,
        string TimeZone);
}
