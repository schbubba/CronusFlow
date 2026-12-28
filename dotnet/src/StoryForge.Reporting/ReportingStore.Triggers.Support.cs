using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.Reporting.Audit;

namespace StoryForge.Reporting;

public sealed partial class ReportingStore
{
    /// <summary>
    /// Stores a durable rejected-trigger audit event in the dedicated outbox
    /// that has no generation id.
    /// </summary>
    public string RecordRejectedTriggerAudit(
        ReportTriggerRejectionAudit rejection,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(rejection);
        RequireOrganization(rejection.OrganizationId);
        RequireIdempotencyKey(rejection.TriggerKey);
        if (!ReportTriggerKinds.IsValid(rejection.TriggerKind)
            || !ReportTriggerSourceTypes.IsValid(rejection.SourceType)
            || !ReportScopeKinds.IsValid(rejection.ScopeKind))
        {
            throw new ReportingValidationException(
                "The trigger rejection metadata is not valid.",
                "report.job.invalid");
        }

        ReportingIdentifiers.ValidateSourceId(rejection.SourceId, nameof(rejection.SourceId));
        ReportingIdentifiers.ValidateSafeToken(
            rejection.ErrorCode,
            nameof(rejection.ErrorCode),
            maxLength: 100);
        var metadata = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["triggerKind"] = rejection.TriggerKind,
            ["triggerKey"] = rejection.TriggerKey,
            ["sourceType"] = rejection.SourceType,
            ["sourceId"] = rejection.SourceId,
            ["scopeKind"] = rejection.ScopeKind,
            ["errorCode"] = rejection.ErrorCode,
            ["outcome"] = ReportingAuditContract.FailureOutcome,
        };
        if (rejection.ProjectId is not null)
        {
            RequireOptionalId(rejection.ProjectId, nameof(rejection.ProjectId));
            metadata["projectId"] = rejection.ProjectId;
        }

        if (rejection.ReportKey is not null)
        {
            ReportingIdentifiers.Validate(rejection.ReportKey, nameof(rejection.ReportKey));
            metadata["reportKey"] = rejection.ReportKey;
        }

        if (rejection.SourceVersion is not null)
        {
            metadata["sourceVersion"] = ReportingIdentifiers.ValidateSafeToken(
                rejection.SourceVersion,
                nameof(rejection.SourceVersion),
                "report.version.invalid",
                maxLength: 64);
        }

        if (rejection.AuthorityUserId is not null)
        {
            metadata["authorityUserId"] = ReportingIdentifiers.ValidateSafeToken(
                rejection.AuthorityUserId,
                nameof(rejection.AuthorityUserId));
        }

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var eventId = InsertOperationAuditWithin(
                connection,
                transaction,
                rejection.OrganizationId,
                "report_trigger",
                rejection.TriggerKey,
                ReportingAuditEvents.TriggerRejected,
                "reject",
                ReportingAuditContract.FailureOutcome,
                metadata,
                now,
                seed: null);
            transaction.Commit();
            return eventId;
        }
    }

    public IReadOnlyList<ReportOperationAuditOutboxRecord> ListPendingOperationAudits(
        int limit = 100)
    {
        RequireListLimit(limit);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                SELECT organization_id, event_id, target_type, target_id, event_type,
                       action, outcome, metadata_json, occurred_at, created_at
                FROM report_trigger_rejected_audit_outbox
                ORDER BY created_at, organization_id, event_id
                LIMIT $limit;
                """;
            Add(command, "$limit", limit);
            using var reader = command.ExecuteReader();
            var rows = new List<ReportOperationAuditOutboxRecord>();
            while (reader.Read())
            {
                rows.Add(new ReportOperationAuditOutboxRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetString(5),
                    reader.GetString(6),
                    reader.GetString(7),
                    ParseTimestamp(reader.GetString(8)),
                    ParseTimestamp(reader.GetString(9))));
            }

            return rows;
        }
    }

    public bool DeleteOperationAudit(string organizationId, string eventId)
    {
        RequireOrganization(organizationId);
        RequireSafeText(eventId, 64, nameof(eventId));
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using var delete = connection.CreateCommand();
            delete.Transaction = transaction;
            delete.CommandText =
                """
                DELETE FROM report_trigger_rejected_audit_outbox
                WHERE organization_id = $organization AND event_id = $event;
                """;
            Add(delete, "$organization", organizationId);
            Add(delete, "$event", eventId);
            var changed = delete.ExecuteNonQuery() == 1;
            transaction.Commit();
            return changed;
        }
    }

    public DateTimeOffset? GetLastCleanupAt()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "SELECT last_cleanup_at FROM reporting_cleanup_state WHERE id = 1;";
            var value = command.ExecuteScalar();
            return value is string text ? ParseTimestamp(text) : null;
        }
    }

    /// <summary>Host-operator reset hook: removes every Reporting-owned row.</summary>
    public int PurgeAllData()
    {
        var tables = new[]
        {
            "report_generation_triggers",
            "report_trigger_rejected_audit_outbox",
            "report_generation_audit_outbox",
            "report_snapshots",
            "report_source_references",
            "report_generation_requests",
            "report_generation_jobs",
            "report_project_template_overrides",
            "report_branding",
            "report_template_versions",
            "report_templates",
            "report_definition_versions",
            "report_definitions",
            "reporting_cleanup_state",
        };
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var unseal = connection.CreateCommand())
            {
                unseal.Transaction = transaction;
                unseal.CommandText =
                    """
                    UPDATE report_template_versions SET published_at = NULL;
                    UPDATE report_definition_versions SET published_at = NULL;
                    """;
                unseal.ExecuteNonQuery();
            }

            var deleted = 0;
            foreach (var table in tables)
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = $"DELETE FROM {table};";
                deleted += command.ExecuteNonQuery();
            }

            transaction.Commit();
            return deleted;
        }
    }

    internal static string InsertOperationAuditWithin(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string targetType,
        string targetId,
        string eventType,
        string action,
        string outcome,
        IReadOnlyDictionary<string, object?> metadata,
        DateTimeOffset now,
        string? seed)
    {
        var normalized = ReportingAuditContract.Validate(new ReportingAuditEvent(
            eventType,
            organizationId,
            action,
            targetType,
            targetId,
            metadata));
        var timestamp = Timestamp(now)!;
        var eventId = OperationAuditEventId(organizationId, eventType, targetId, seed);
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText =
            """
            INSERT INTO report_trigger_rejected_audit_outbox (
                organization_id, event_id, target_type, target_id, event_type,
                action, outcome, metadata_json, occurred_at, created_at)
            VALUES (
                $organization, $event, $targetType, $targetId, $eventType,
                $action, $outcome, $metadata, $occurred, $created);
            """;
        Add(insert, "$organization", organizationId);
        Add(insert, "$event", eventId);
        Add(insert, "$targetType", targetType);
        Add(insert, "$targetId", targetId);
        Add(insert, "$eventType", eventType);
        Add(insert, "$action", action);
        Add(insert, "$outcome", outcome);
        Add(insert, "$metadata", normalized.GetRawText());
        Add(insert, "$occurred", timestamp);
        Add(insert, "$created", timestamp);
        insert.ExecuteNonQuery();
        return eventId;
    }

    private static string OperationAuditEventId(
        string organizationId,
        string eventType,
        string targetId,
        string? seed)
    {
        var material = $"reporting-operation:{organizationId}:{eventType}:{targetId}:"
            + (seed ?? Guid.NewGuid().ToString("N"));
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(material));
        return "aud_" + Convert.ToHexString(digest).ToLowerInvariant()[..32];
    }

    private static void ValidateTriggeredRequest(
        ReportTriggerRequest trigger,
        ReportGenerationRequestInput requestInput,
        ReportGenerationJobRequest job)
    {
        RequireOrganization(trigger.OrganizationId);
        RequireOrganization(job.OrganizationId);
        RequireOptionalId(trigger.ProjectId, nameof(trigger.ProjectId));
        RequireOptionalId(job.ProjectId, nameof(job.ProjectId));
        ReportingIdentifiers.Validate(job.ReportKey, nameof(job.ReportKey));
        ReportingIdentifiers.ValidateVersion(job.DefinitionVersion, nameof(job.DefinitionVersion));
        ReportingIdentifiers.Validate(job.TemplateKey, nameof(job.TemplateKey));
        ReportingIdentifiers.ValidateVersion(job.TemplateVersion, nameof(job.TemplateVersion));
        if (!ReportFormats.IsValid(job.Format))
        {
            throw new ReportingValidationException(
                "format must be xlsx, docx or pdf.",
                "report.format.invalid");
        }

        RequireIdempotencyKey(trigger.TriggerKey);
        RequireIdempotencyKey(job.IdempotencyKey);
        var fingerprint = RequireFingerprint(job.RequestFingerprint);
        if (job.MaxAttempts < 1 || job.MaxAttempts > ReportingJobPolicies.MaxAttempts)
        {
            throw new ReportingValidationException(
                $"maxAttempts must be between 1 and {ReportingJobPolicies.MaxAttempts}.",
                "report.job.invalid");
        }

        if (!string.Equals(trigger.OrganizationId, job.OrganizationId, StringComparison.Ordinal)
            || !string.Equals(trigger.OrganizationId, requestInput.InitiatorOrganizationId, StringComparison.Ordinal)
            || !string.Equals(trigger.TriggerKey, job.IdempotencyKey, StringComparison.Ordinal)
            || !string.Equals(trigger.ProjectId, job.ProjectId, StringComparison.Ordinal))
        {
            throw new ReportingValidationException(
                "The trigger, request and job scope must match.",
                "report.job.invalid");
        }

        if (!ReportTriggerKinds.IsValid(trigger.TriggerKind)
            || !ReportTriggerSourceTypes.IsValid(trigger.SourceType))
        {
            throw new ReportingValidationException(
                "triggerKind or sourceType is not valid.",
                "report.job.invalid");
        }

        var expectedSourceType = string.Equals(
            trigger.TriggerKind,
            ReportTriggerKinds.OperationsRule,
            StringComparison.Ordinal)
            ? ReportTriggerSourceTypes.OperationsRule
            : ReportTriggerSourceTypes.WorkflowRun;
        if (!string.Equals(trigger.SourceType, expectedSourceType, StringComparison.Ordinal))
        {
            throw new ReportingValidationException(
                "triggerKind and sourceType do not match.",
                "report.job.invalid");
        }

        if (string.Equals(
                trigger.TriggerKind,
                ReportTriggerKinds.OperationsRule,
                StringComparison.Ordinal)
            && trigger.SourceActionIndex is null or < 0)
        {
            throw new ReportingValidationException(
                "Operations rule triggers require sourceActionIndex.",
                "report.job.invalid");
        }

        if (string.Equals(
                trigger.TriggerKind,
                ReportTriggerKinds.WorkflowStep,
                StringComparison.Ordinal)
            && trigger.SourceActionIndex is not null)
        {
            throw new ReportingValidationException(
                "Workflow step triggers must not have sourceActionIndex.",
                "report.job.invalid");
        }

        ReportingIdentifiers.ValidateSourceId(trigger.SourceId, nameof(trigger.SourceId));
        if (trigger.SourceVersion is not null)
        {
            ReportingIdentifiers.ValidateSafeToken(
                trigger.SourceVersion,
                nameof(trigger.SourceVersion),
                "report.version.invalid",
                maxLength: 64);
        }

        ReportingIdentifiers.ValidateSafeToken(
            trigger.AuthorityUserId,
            nameof(trigger.AuthorityUserId));
        ReportingIdentifiers.ValidateSafeToken(
            trigger.AuthorityOrganizationId,
            nameof(trigger.AuthorityOrganizationId));
        if (trigger.TriggeredAt == default)
        {
            throw new ReportingValidationException(
                "triggeredAt is not valid.",
                "report.job.invalid");
        }

        if (!string.Equals(requestInput.InitiatorType, "user", StringComparison.Ordinal)
            || !string.Equals(requestInput.InitiatorId, trigger.AuthorityUserId, StringComparison.Ordinal)
            || !string.Equals(requestInput.InitiatorOrganizationId, trigger.AuthorityOrganizationId, StringComparison.Ordinal)
            || !string.Equals(requestInput.RequestKind, ReportGenerationRequestKinds.Generate, StringComparison.Ordinal)
            || requestInput.PreviousGenerationId is not null)
        {
            throw new ReportingValidationException(
                "Triggered reports require a human reporting authority and a generate request.",
                ReportingErrorCodes.GenerationForbidden);
        }

        _ = fingerprint;
    }

    private static ReportTriggerRecord? FindTriggerByKey(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string triggerKey)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            $"""
            {TriggerSelect}
            WHERE organization_id = $organization AND trigger_key = $key;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$key", triggerKey);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadTriggerColumns(reader) : null;
    }

    private static ReportTriggerRecord? ReadTrigger(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string triggerRecordId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            $"""
            {TriggerSelect}
            WHERE organization_id = $organization AND trigger_record_id = $record;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$record", triggerRecordId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadTriggerColumns(reader) : null;
    }

    private static ReportTriggerRecord ReadTriggerColumns(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetInt32(7),
            reader.GetString(8),
            reader.IsDBNull(9) ? null : reader.GetString(9),
            reader.GetString(10),
            reader.GetString(11),
            reader.GetInt32(12),
            reader.GetString(13),
            reader.GetInt32(14),
            reader.GetString(15),
            reader.GetString(16),
            reader.GetString(17),
            ParseTimestamp(reader.GetString(18)),
            reader.GetString(19),
            ParseTimestamp(reader.GetString(20)));
}
