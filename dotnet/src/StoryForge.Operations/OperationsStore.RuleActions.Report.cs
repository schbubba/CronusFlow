using System.Text.Json;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    private void ApplyRuleActionReport(
        RuleActionContext context,
        RuleActionState state)
    {
        if (!string.Equals(
                context.Action.Kind,
                RuleCatalogue.ReportGenerateAction,
                StringComparison.Ordinal))
        {
            return;
        }

        var connection = context.Connection;
        var transaction = context.Transaction;
        var org = context.OrganizationId;
        var ruleRunId = context.RuleRunId;
        var fields = context.Fields;
        var target = context.Target;

        var projectId = PlannedString(target, "projectId");
        var reportKey = RequiredReportField(fields, "reportKey");
        var definitionVersion = RequiredReportInteger(fields, "definitionVersion");
        var templateKey = RequiredReportField(fields, "templateKey");
        var templateVersion = RequiredReportInteger(fields, "templateVersion");
        var format = RequiredReportField(fields, "format");
        if (format is not ("xlsx" or "docx" or "pdf"))
        {
            throw new OperationsValidationException("report.format.invalid");
        }

        var timeZone = PlannedString(fields, "timeZone");
        var locale = PlannedString(fields, "locale");
        var parameters = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (context.Action.Inputs.ValueKind == JsonValueKind.Object)
        {
            foreach (var property in context.Action.Inputs.EnumerateObject())
            {
                parameters[property.Name] = property.Value.ValueKind switch
                {
                    JsonValueKind.String => property.Value.GetString(),
                    JsonValueKind.Number => property.Value.GetRawText(),
                    JsonValueKind.True => "true",
                    JsonValueKind.False => "false",
                    _ => throw new OperationsValidationException(
                        "actions[].inputs must contain scalar literals for report.generate."),
                };
            }
        }

        var parametersJson = JsonSerializer.Serialize(parameters, OperationsJson.Options);
        var ruleVersion = ReadRuleVersionForRun(
            connection, transaction, org, ruleRunId, context.RuleId);
        string? authorityUserId;
        using (var authority = connection.CreateCommand())
        {
            authority.Transaction = transaction;
            authority.CommandText = """
                SELECT reporting_authority_user_id
                FROM rule_versions
                WHERE organization_id = $organization
                  AND rule_id = $rule
                  AND version = $version;
                """;
            Add(authority, "$organization", org);
            Add(authority, "$rule", context.RuleId);
            Add(authority, "$version", ruleVersion);
            authorityUserId = authority.ExecuteScalar() as string;
        }

        if (string.IsNullOrWhiteSpace(authorityUserId)
            || authorityUserId.StartsWith("svc_", StringComparison.Ordinal)
            || authorityUserId.StartsWith("agent_", StringComparison.Ordinal))
        {
            throw new OperationsValidationException(
                "The report rule has no active human reporting authority.",
                "report.generation.forbidden");
        }

        var triggeredAt = ResolveReportTriggeredAt(
            connection, transaction, org, ruleRunId, context.Now);
        var requestKey = $"rule:{ruleRunId}:{context.Action.Index}";
        var existing = ReadReportOutboxByRequestKey(
            connection, transaction, org, requestKey);
        string outboxId;
        if (existing is not null)
        {
            outboxId = existing.OutboxId;
        }
        else
        {
            outboxId = OperationsIds.NewReportOutbox();
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO operations_report_outbox (
                    organization_id, outbox_id, rule_run_id, rule_id,
                    rule_version, action_index, request_key, project_id,
                    report_key, definition_version, template_key,
                    template_version, format, parameters_json, time_zone,
                    locale, triggered_at, authority_user_id, status,
                    attempts, lease_owner, lease_expires_at, next_attempt_at,
                    last_error_code, generation_id, created_at, updated_at,
                    dispatched_at)
                VALUES (
                    $organization, $outbox, $run, $rule,
                    $version, $index, $key, $project,
                    $report, $definitionVersion, $template,
                    $templateVersion, $format, $parameters, $zone,
                    $locale, $triggered, $authority, 'pending',
                    0, NULL, NULL, $now,
                    NULL, NULL, $now, $now,
                    NULL);
                """;
            Add(insert, "$organization", org);
            Add(insert, "$outbox", outboxId);
            Add(insert, "$run", ruleRunId);
            Add(insert, "$rule", context.RuleId);
            Add(insert, "$version", ruleVersion);
            Add(insert, "$index", context.Action.Index);
            Add(insert, "$key", requestKey);
            Add(insert, "$project", projectId);
            Add(insert, "$report", reportKey);
            Add(insert, "$definitionVersion", definitionVersion);
            Add(insert, "$template", templateKey);
            Add(insert, "$templateVersion", templateVersion);
            Add(insert, "$format", format);
            Add(insert, "$parameters", parametersJson);
            Add(insert, "$zone", timeZone);
            Add(insert, "$locale", locale);
            Add(insert, "$triggered", Timestamp(triggeredAt));
            Add(insert, "$authority", authorityUserId);
            Add(insert, "$now", Timestamp(context.Now));
            insert.ExecuteNonQuery();
        }

        state.ProjectId = projectId;
        state.OutboxId = outboxId;
        state.TargetType = "report_outbox";
        state.TargetId = outboxId;
    }

    private static int ReadRuleVersionForRun(
        Microsoft.Data.Sqlite.SqliteConnection connection,
        Microsoft.Data.Sqlite.SqliteTransaction transaction,
        string organizationId,
        string ruleRunId,
        string ruleId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT rule_version
            FROM rule_runs
            WHERE organization_id = $organization
              AND rule_run_id = $run
              AND rule_id = $rule;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$run", ruleRunId);
        Add(command, "$rule", ruleId);
        var value = command.ExecuteScalar();
        return value is long version
            ? (int)version
            : value is int intVersion
                ? intVersion
                : throw new OperationsValidationException("rule.missing");
    }

    private static DateTimeOffset ResolveReportTriggeredAt(
        Microsoft.Data.Sqlite.SqliteConnection connection,
        Microsoft.Data.Sqlite.SqliteTransaction transaction,
        string organizationId,
        string ruleRunId,
        DateTimeOffset fallback)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT rr.trigger_id, rr.event_id, t.claimed_scheduled_for,
                   t.next_due_at, e.occurred_at
            FROM rule_runs AS rr
            LEFT JOIN triggers AS t
              ON t.organization_id = rr.organization_id
             AND t.trigger_id = rr.trigger_id
            LEFT JOIN business_events AS e
              ON e.organization_id = rr.organization_id
             AND e.event_id = rr.event_id
            WHERE rr.organization_id = $organization
              AND rr.rule_run_id = $run;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$run", ruleRunId);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return fallback;
        }

        if (!reader.IsDBNull(0))
        {
            if (!reader.IsDBNull(2))
            {
                return ParseTimestamp(reader.GetString(2));
            }

            if (!reader.IsDBNull(3))
            {
                return ParseTimestamp(reader.GetString(3));
            }
        }

        if (!reader.IsDBNull(1) && !reader.IsDBNull(4))
        {
            return ParseTimestamp(reader.GetString(4));
        }

        return fallback;
    }

    private static string RequiredReportField(JsonElement fields, string key)
    {
        if (fields.ValueKind == JsonValueKind.Object
            && fields.TryGetProperty(key, out var value)
            && value.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(value.GetString()))
        {
            return value.GetString()!.Trim();
        }

        throw new OperationsValidationException("action.invalid-fields");
    }

    private static int RequiredReportInteger(JsonElement fields, string key)
    {
        if (fields.ValueKind == JsonValueKind.Object
            && fields.TryGetProperty(key, out var value))
        {
            if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number)
                && number > 0)
            {
                return number;
            }

            if (value.ValueKind == JsonValueKind.String
                && int.TryParse(
                    value.GetString(),
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out var parsed)
                && parsed > 0)
            {
                return parsed;
            }
        }

        throw new OperationsValidationException("action.invalid-fields");
    }
}
