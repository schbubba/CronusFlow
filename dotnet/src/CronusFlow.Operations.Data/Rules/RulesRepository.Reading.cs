using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Operations.Data;

internal sealed partial class RulesRepository
{
    private static RuleVersionEntity NewRuleVersion(
        string organizationId,
        string ruleId,
        int version,
        string name,
        string? description,
        RuleDraft normalized,
        string? reportingAuthorityUserId,
        DateTimeOffset now) =>
        new()
        {
            OrganizationId = organizationId,
            RuleId = ruleId,
            Version = version,
            Name = name,
            Description = description,
            TriggerJson = JsonSerializer.Serialize(normalized.Trigger, OperationsJson.Options),
            ConditionsJson = JsonSerializer.Serialize(normalized.Conditions ?? [], OperationsJson.Options),
            ActionsJson = JsonSerializer.Serialize(normalized.Actions ?? [], OperationsJson.Options),
            AutomationIdentityId = normalized.AutomationIdentityId!,
            CatalogueVersion = normalized.CatalogueVersion!,
            ReportingAuthorityUserId = reportingAuthorityUserId,
            CreatedAt = Timestamp(now),
        };

    private static TriggerEntity NewTrigger(
        string triggerId,
        string organizationId,
        string ruleId,
        int ruleVersion,
        string kind,
        bool enabled,
        DateTimeOffset now) =>
        new()
        {
            TriggerId = triggerId,
            OrganizationId = organizationId,
            RuleId = ruleId,
            RuleVersion = ruleVersion,
            Kind = kind,
            Enabled = enabled ? 1 : 0,
            Status = enabled ? TriggerStatuses.Scheduled : TriggerStatuses.Disabled,
            CatchUpPolicy = TriggerCatchUpPolicies.Latest,
            CatchUpLimit = RuleTimeSchedules.DefaultCatchUpLimit,
            RetryMaxAttempts = RuleTimeSchedules.DefaultRetryMaxAttempts,
            RetryBaseSeconds = RuleTimeSchedules.DefaultRetryBaseSeconds,
            CreatedAt = Timestamp(now),
            UpdatedAt = Timestamp(now),
        };

    private RuleRecord? ReadRule(
        OperationsDbContext context,
        string organizationId,
        string ruleId,
        int? version)
    {
        var rule = context.Rules.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.RuleId == ruleId);
        if (rule is null)
        {
            return null;
        }

        var selectedVersion = version ?? rule.CurrentVersion;
        var versionRow = context.RuleVersions.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.RuleId == ruleId
            && item.Version == selectedVersion);
        if (versionRow is null)
        {
            return null;
        }

        var trigger = context.Triggers.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.RuleId == ruleId
            && item.RuleVersion == selectedVersion);
        if (trigger is null)
        {
            return null;
        }

        var definition = ParseTrigger(versionRow.TriggerJson);
        return new RuleRecord(
            rule.RuleId!,
            organizationId,
            rule.OwnerUserId,
            versionRow.Name,
            versionRow.Description,
            rule.Status,
            rule.CurrentVersion,
            versionRow.Version,
            ToTrigger(trigger, definition),
            ParseConditions(versionRow.ConditionsJson),
            ParseActions(versionRow.ActionsJson),
            versionRow.AutomationIdentityId,
            versionRow.CatalogueVersion,
            ParseTimestamp(versionRow.CreatedAt),
            ParseTimestamp(rule.CreatedAt),
            ParseTimestamp(rule.UpdatedAt),
            versionRow.ReportingAuthorityUserId);
    }

    private RuleTriggerRecord? ReadTriggerById(
        OperationsDbContext context,
        string organizationId,
        string triggerId)
    {
        var trigger = context.Triggers.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.TriggerId == triggerId);
        if (trigger is null)
        {
            return null;
        }

        var version = context.RuleVersions.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.RuleId == trigger.RuleId
            && item.Version == trigger.RuleVersion);
        return version is null ? null : ToTrigger(trigger, ParseTrigger(version.TriggerJson));
    }

    private static RuleTriggerRecord ToTrigger(TriggerEntity trigger, RuleTriggerDefinition definition) =>
        new(
            trigger.TriggerId!,
            trigger.OrganizationId,
            trigger.RuleId,
            trigger.RuleVersion,
            trigger.Kind,
            trigger.Enabled != 0,
            definition,
            ParseTimestamp(trigger.CreatedAt),
            ParseTimestamp(trigger.UpdatedAt),
            trigger.Status,
            ParseTimestampOrNull(trigger.NextDueAt),
            ParseTimestampOrNull(trigger.LastFiredAt),
            trigger.CatchUpPolicy,
            trigger.CatchUpLimit,
            trigger.RetryMaxAttempts,
            trigger.RetryBaseSeconds,
            trigger.AttemptCount,
            trigger.FailureCode,
            trigger.LastOutcome,
            trigger.ClaimedBy,
            ParseTimestampOrNull(trigger.ClaimedAt),
            ParseTimestampOrNull(trigger.ClaimedScheduledFor),
            trigger.LeaseToken,
            ParseTimestampOrNull(trigger.LeaseExpiresAt),
            ParseTimestampOrNull(trigger.ScheduledReferenceAt),
            trigger.LastSkippedCount,
            ParseTimestampOrNull(trigger.LastSkippedFirstFor),
            ParseTimestampOrNull(trigger.LastSkippedLastFor),
            trigger.CatchUpRemaining);

    private static RuleTriggerDefinition ParseTrigger(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<RuleTriggerDefinition>(json, RuleJson.Options)
                ?? throw new OperationsValidationException("Stored rule trigger definition is invalid.");
        }
        catch (JsonException exception)
        {
            throw new OperationsValidationException(
                "Stored rule trigger definition is invalid: " + exception.Message);
        }
    }

    private static IReadOnlyList<RuleConditionDefinition> ParseConditions(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<RuleConditionDefinition>>(json, RuleJson.Options) ?? [];
        }
        catch (JsonException exception)
        {
            throw new OperationsValidationException("Stored rule conditions are invalid: " + exception.Message);
        }
    }

    private static IReadOnlyList<RuleActionDefinition> ParseActions(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<RuleActionDefinition>>(json, RuleJson.Options) ?? [];
        }
        catch (JsonException exception)
        {
            throw new OperationsValidationException("Stored rule actions are invalid: " + exception.Message);
        }
    }

    private static Func<string, RuleRecordFieldMetadata?> LoadRecordFieldLookup(
        OperationsDbContext context,
        string organizationId)
    {
        var schemas = context.RecordTypeVersions.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId
                && (item.State == "published" || item.State == "disabled"))
            .Select(item => item.SchemaJson)
            .ToList();
        var fields = new Dictionary<string, RuleRecordFieldMetadata>(StringComparer.Ordinal);
        foreach (var schemaJson in schemas)
        {
            RecordTypeDefinitionSchema? schema;
            try
            {
                schema = JsonSerializer.Deserialize<RecordTypeDefinitionSchema>(
                    schemaJson, OperationsJson.Options);
            }
            catch (JsonException)
            {
                continue;
            }

            if (schema is null)
            {
                continue;
            }

            foreach (var field in schema.Fields)
            {
                var sensitive = string.Equals(field.Sensitivity, "personal", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(field.Sensitivity, "financial", StringComparison.OrdinalIgnoreCase);
                if (!fields.TryGetValue(field.Name, out var existing))
                {
                    fields[field.Name] = new RuleRecordFieldMetadata(
                        field.Name,
                        sensitive ? (field.Sensitivity ?? "personal") : null,
                        field.Type,
                        field.EnumValues);
                }
                else if (sensitive
                    && !string.Equals(existing.Sensitivity, "personal", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(existing.Sensitivity, "financial", StringComparison.OrdinalIgnoreCase))
                {
                    fields[field.Name] = new RuleRecordFieldMetadata(
                        field.Name, field.Sensitivity ?? "personal", field.Type, field.EnumValues);
                }
            }
        }

        return fieldName => fields.TryGetValue(fieldName, out var metadata) ? metadata : null;
    }

    private Dictionary<string, JsonElement> BuildRuleSampleState(string organizationId, RuleSampleEvent sample)
    {
        var state = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        using var context = CreateContext(organizationId);
        void Put(string path, object? value)
        {
            if (value is not null)
            {
                state[path] = JsonSerializer.SerializeToElement(value, OperationsJson.Options);
            }
        }

        void PutOperation(string? operationId)
        {
            if (string.IsNullOrWhiteSpace(operationId))
            {
                return;
            }

            var operation = context.Operations.AsNoTracking().SingleOrDefault(item =>
                item.OrganizationId == organizationId && item.OperationId == operationId);
            if (operation is null)
            {
                return;
            }

            Put("operation.id", operation.OperationId);
            Put("operation.operationTypeKey", operation.OperationTypeKey);
            Put("operation.typeVersion", operation.OperationTypeVersion);
            Put("operation.state", operation.State);
            Put("operation.priority", operation.Priority);
            Put("operation.coordinatorUserId", operation.CoordinatorUserId);
        }

        void PutWorkItem(string? workItemId)
        {
            if (string.IsNullOrWhiteSpace(workItemId))
            {
                return;
            }

            var item = context.WorkItems.AsNoTracking().SingleOrDefault(row =>
                row.OrganizationId == organizationId && row.WorkItemId == workItemId);
            if (item is null)
            {
                return;
            }

            Put("work_item.id", item.WorkItemId);
            Put("work_item.kind", item.Kind);
            Put("work_item.status", item.Status);
            Put("work_item.priority", item.Priority);
            Put("work_item.operationId", item.OperationId);
            Put("work_item.queueId", item.QueueId);
            Put("work_item.assigneeType", item.AssigneeType);
            Put("work_item.assigneeId", item.AssigneeId);
            Put("work_item.dueAt", item.DueAt);
            Put("work_item.version", item.Version);
            PutOperation(item.OperationId);
        }

        void PutCommitment(string? operationId, string? commitmentId)
        {
            if (string.IsNullOrWhiteSpace(commitmentId))
            {
                return;
            }

            var item = context.Commitments.AsNoTracking().SingleOrDefault(row =>
                row.OrganizationId == organizationId && row.CommitmentId == commitmentId
                && (operationId == null || row.OperationId == operationId));
            if (item is null)
            {
                return;
            }

            Put("commitment.id", item.CommitmentId);
            Put("commitment.kind", item.Kind);
            Put("commitment.state", item.State);
            Put("commitment.operationId", item.OperationId);
            Put("commitment.dueAt", item.DueAt);
            Put("commitment.serviceWindowStart", item.ServiceWindowStart);
            Put("commitment.serviceWindowEnd", item.ServiceWindowEnd);
            Put("commitment.timeZone", item.TimeZone);
            Put("commitment.responsiblePartyId", item.ResponsiblePartyId);
            PutOperation(item.OperationId);
        }

        void PutDecision(string? workItemId, string? decisionId)
        {
            if (string.IsNullOrWhiteSpace(decisionId))
            {
                return;
            }

            var item = context.WorkItemDecisions.AsNoTracking().SingleOrDefault(row =>
                row.OrganizationId == organizationId && row.DecisionId == decisionId
                && (workItemId == null || row.WorkItemId == workItemId));
            if (item is null)
            {
                return;
            }

            Put("decision.id", item.DecisionId);
            Put("decision.workItemId", item.WorkItemId);
            Put("decision.status", item.Status);
            Put("decision.outcome", item.Outcome);
            PutWorkItem(item.WorkItemId);
        }

        void PutRecord(string? operationId, string? recordId)
        {
            if (string.IsNullOrWhiteSpace(recordId))
            {
                return;
            }

            var item = context.Records.AsNoTracking().SingleOrDefault(row =>
                row.OrganizationId == organizationId && row.RecordId == recordId
                && (operationId == null || row.OperationId == operationId));
            if (item is null)
            {
                return;
            }

            Put("record.id", item.RecordId);
            Put("record.recordTypeKey", item.RecordTypeKey);
            Put("record.typeVersion", item.RecordTypeVersion);
            Put("record.state", item.State);
            Put("record.ownerUserId", item.OwnerUserId);
            PutOperation(item.OperationId);
            try
            {
                using var document = JsonDocument.Parse(item.FieldsJson);
                if (document.RootElement.ValueKind == JsonValueKind.Object)
                {
                    foreach (var property in document.RootElement.EnumerateObject())
                    {
                        if (property.Value.ValueKind is not (JsonValueKind.Null or JsonValueKind.Undefined))
                        {
                            state[$"record.fields.{property.Name}"] = property.Value.Clone();
                        }
                    }
                }
            }
            catch (JsonException)
            {
            }
        }

        string? PayloadString(string key)
        {
            if (sample.Payload is not { } payload
                || payload.ValueKind != JsonValueKind.Object
                || !payload.TryGetProperty(key, out var value)
                || value.ValueKind != JsonValueKind.String)
            {
                return null;
            }

            return value.GetString();
        }

        var payloadOperationId = PayloadString("operationId");
        switch (sample.SubjectType)
        {
            case "operation": PutOperation(sample.SubjectId); break;
            case "work_item": PutWorkItem(sample.SubjectId); break;
            case "commitment": PutCommitment(payloadOperationId, sample.SubjectId); break;
            case "record": PutRecord(payloadOperationId, sample.SubjectId); break;
            case "decision": PutDecision(PayloadString("workItemId"), sample.SubjectId); break;
        }

        PutOperation(payloadOperationId);
        PutWorkItem(PayloadString("workItemId"));
        PutDecision(PayloadString("workItemId"), PayloadString("decisionId"));
        PutCommitment(payloadOperationId, PayloadString("commitmentId"));
        PutRecord(payloadOperationId, PayloadString("recordId"));
        return state;
    }

    public bool RuleTargetExists(string organizationId, string targetType, string targetId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(targetId, "targetId");
        using var context = CreateContext(organizationId);
        return targetType switch
        {
            "operation" => context.Operations.Any(item =>
                item.OrganizationId == organizationId && item.OperationId == targetId),
            "work_item" => context.WorkItems.Any(item =>
                item.OrganizationId == organizationId && item.WorkItemId == targetId),
            "record" => context.Records.Any(item =>
                item.OrganizationId == organizationId && item.RecordId == targetId),
            "commitment" => context.Commitments.Any(item =>
                item.OrganizationId == organizationId && item.CommitmentId == targetId),
            "team" => context.Teams.Any(item =>
                item.OrganizationId == organizationId && item.TeamId == targetId),
            "queue" => context.Queues.Any(item =>
                item.OrganizationId == organizationId && item.QueueId == targetId),
            "party" => context.Parties.Any(item =>
                item.OrganizationId == organizationId && item.PartyId == targetId),
            _ => throw new OperationsValidationException(
                $"Target type '{targetType}' is not a rule target."),
        };
    }

    public void RollbackRuleCreation(string organizationId, string ruleId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(ruleId, "ruleId");
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            using var tx = context.Database.BeginTransaction();
            SaveMaintenance(context, true);
            var triggerIds = context.Triggers
                .Where(item => item.OrganizationId == organizationId && item.RuleId == ruleId)
                .Select(item => item.TriggerId)
                .ToList();
            context.TriggerFires.RemoveRange(context.TriggerFires.Where(item =>
                item.OrganizationId == organizationId && triggerIds.Contains(item.TriggerId)));
            context.Triggers.RemoveRange(context.Triggers.Where(item =>
                item.OrganizationId == organizationId && item.RuleId == ruleId));
            context.RuleVersions.RemoveRange(context.RuleVersions.Where(item =>
                item.OrganizationId == organizationId && item.RuleId == ruleId));
            context.Rules.RemoveRange(context.Rules.Where(item =>
                item.OrganizationId == organizationId && item.RuleId == ruleId));
            context.SaveChanges();
            SaveMaintenance(context, false);
            tx.Commit();
        }
    }

    public void RollbackRuleVersion(
        string organizationId,
        string ruleId,
        int version,
        int priorCurrentVersion,
        string priorName,
        string? priorDescription,
        DateTimeOffset priorUpdatedAt)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(ruleId, "ruleId");
        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            using var tx = context.Database.BeginTransaction();
            SaveMaintenance(context, true);
            var triggerIds = context.Triggers.Where(item =>
                item.OrganizationId == organizationId && item.RuleId == ruleId
                && item.RuleVersion == version).Select(item => item.TriggerId).ToList();
            context.TriggerFires.RemoveRange(context.TriggerFires.Where(item =>
                item.OrganizationId == organizationId && triggerIds.Contains(item.TriggerId)));
            context.Triggers.RemoveRange(context.Triggers.Where(item =>
                item.OrganizationId == organizationId && item.RuleId == ruleId
                && item.RuleVersion == version));
            context.RuleVersions.RemoveRange(context.RuleVersions.Where(item =>
                item.OrganizationId == organizationId && item.RuleId == ruleId
                && item.Version == version));
            var rule = context.Rules.SingleOrDefault(item =>
                item.OrganizationId == organizationId && item.RuleId == ruleId);
            if (rule is not null)
            {
                rule.Name = priorName;
                rule.Description = priorDescription;
                rule.CurrentVersion = priorCurrentVersion;
                rule.UpdatedAt = Timestamp(priorUpdatedAt);
                var trigger = context.Triggers.SingleOrDefault(item =>
                    item.OrganizationId == organizationId && item.RuleId == ruleId
                    && item.RuleVersion == priorCurrentVersion);
                if (trigger is not null)
                {
                    var enabled = string.Equals(rule.Status, RuleStates.Enabled, StringComparison.Ordinal);
                    trigger.Enabled = enabled ? 1 : 0;
                    trigger.Status = enabled ? TriggerStatuses.Scheduled : TriggerStatuses.Disabled;
                    trigger.UpdatedAt = Timestamp(priorUpdatedAt);
                }
            }

            context.SaveChanges();
            SaveMaintenance(context, false);
            tx.Commit();
        }
    }

    public void RollbackRuleStatus(
        string organizationId,
        string ruleId,
        string priorStatus,
        DateTimeOffset priorUpdatedAt)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(ruleId, "ruleId");
        if (!RuleStates.IsValid(priorStatus))
        {
            throw new OperationsValidationException("priorStatus is not valid.");
        }

        lock (_gate)
        {
            using var context = CreateContext(organizationId);
            using var tx = context.Database.BeginTransaction();
            var rule = context.Rules.SingleOrDefault(item =>
                item.OrganizationId == organizationId && item.RuleId == ruleId);
            if (rule is null)
            {
                return;
            }

            var trigger = context.Triggers.SingleOrDefault(item =>
                item.OrganizationId == organizationId && item.RuleId == ruleId
                && item.RuleVersion == rule.CurrentVersion);
            if (trigger is not null)
            {
                trigger.Enabled = string.Equals(priorStatus, RuleStates.Enabled, StringComparison.Ordinal)
                    ? 1 : 0;
                trigger.UpdatedAt = Timestamp(priorUpdatedAt);
            }

            rule.Status = priorStatus;
            rule.UpdatedAt = Timestamp(priorUpdatedAt);
            context.SaveChanges();
            tx.Commit();
        }
    }

    private static void SaveMaintenance(OperationsDbContext context, bool enabled)
    {
        var existing = context.BusinessEventMaintenances.SingleOrDefault();
        if (enabled)
        {
            if (existing is null)
            {
                context.BusinessEventMaintenances.Add(new BusinessEventMaintenanceEntity { Singleton = 1 });
            }
        }
        else if (existing is not null)
        {
            context.BusinessEventMaintenances.Remove(existing);
        }

        context.SaveChanges();
    }
}
