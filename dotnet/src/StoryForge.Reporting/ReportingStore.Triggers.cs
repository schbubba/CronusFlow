using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.Reporting.Audit;

namespace StoryForge.Reporting;

public sealed partial class ReportingStore
{
    private const string TriggerSelect =
        """
        SELECT organization_id, trigger_record_id, trigger_key, trigger_kind, source_type,
               source_id, source_version, source_action_index, generation_id, project_id,
               scope_kind, report_key, definition_version, template_key, template_version,
               format, authority_user_id, authority_organization_id, triggered_at,
               request_fingerprint, created_at
        FROM report_generation_triggers
        """;

    /// <summary>
    /// Atomically creates a trigger provenance row, its generation job and
    /// request record, and the optional accepted audit outbox row.
    /// </summary>
    public ReportTriggerCreateResult CreateTriggeredGeneration(
        ReportTriggerRequest trigger,
        ReportGenerationRequestInput requestInput,
        ReportGenerationJobRequest job,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(trigger);
        ArgumentNullException.ThrowIfNull(requestInput);
        ArgumentNullException.ThrowIfNull(job);
        ValidateRequestInput(requestInput);
        ValidateTriggeredRequest(trigger, requestInput, job);

        var timestamp = Timestamp(now)!;
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var existingTrigger = FindTriggerByKey(
                connection,
                transaction,
                trigger.OrganizationId,
                trigger.TriggerKey);
            if (existingTrigger is not null)
            {
                if (!string.Equals(
                        existingTrigger.RequestFingerprint,
                        job.RequestFingerprint,
                        StringComparison.Ordinal))
                {
                    throw new ReportingConflictException(
                        "The trigger key was already used with a different request.",
                        "report.idempotency.conflict");
                }

                var existingJob = ReadJob(
                    connection,
                    transaction,
                    existingTrigger.OrganizationId,
                    existingTrigger.GenerationId)
                    ?? throw new ReportingCorruptionException(
                        "The trigger references a missing generation job.",
                        "report.generation.corrupt");
                transaction.Commit();
                return new ReportTriggerCreateResult(existingJob, existingTrigger, Created: false);
            }

            var existingGeneration = FindGenerationByIdempotency(
                connection,
                transaction,
                trigger.OrganizationId,
                trigger.TriggerKey);
            if (existingGeneration is not null)
            {
                throw new ReportingConflictException(
                    "The trigger key conflicts with an existing generation.",
                    "report.idempotency.conflict");
            }

            var definition = ReadDefinition(
                connection,
                transaction,
                trigger.OrganizationId,
                job.ReportKey,
                job.DefinitionVersion)
                ?? throw new ReportingNotFoundException(
                    "Report definition version was not found.",
                    "report.version.not_found");
            var template = ReadTemplate(
                connection,
                transaction,
                trigger.OrganizationId,
                job.TemplateKey,
                job.TemplateVersion)
                ?? throw new ReportingNotFoundException(
                    "Report template version was not found.",
                    "report.version.not_found");
            if (definition.Definition.Scope is null
                || !ReportScopeKinds.IsValid(definition.Definition.Scope.Kind))
            {
                throw new ReportingCorruptionException(
                    "The report definition has an invalid scope.",
                    "report.definition.corrupt");
            }

            if (!string.Equals(
                    definition.Definition.Status,
                    ReportDefinitionStatuses.Published,
                    StringComparison.Ordinal)
                || !string.Equals(
                    template.Template.Status,
                    ReportDefinitionStatuses.Published,
                    StringComparison.Ordinal))
            {
                throw new ReportingValidationException(
                    "Report definition and template versions must be published.",
                    "report.version.not_published");
            }

            var projectScoped = string.Equals(
                definition.Definition.Scope.Kind,
                ReportScopeKinds.Project,
                StringComparison.Ordinal);
            if (projectScoped != !string.IsNullOrEmpty(job.ProjectId))
            {
                throw new ReportingValidationException(
                    projectScoped
                        ? "A project-scoped report generation requires a project id."
                        : "An organization-scoped report generation must not have a project id.",
                    "report.scope.invalid");
            }

            var scopeKind = projectScoped
                ? ReportScopeKinds.Project
                : ReportScopeKinds.Organization;
            var generationId = $"rg_{Guid.NewGuid():N}";
            var triggerRecordId = $"rtr_{Guid.NewGuid():N}";

            using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText =
                    """
                    INSERT INTO report_generation_jobs (
                        organization_id, generation_id, project_id, report_key,
                        definition_version, template_key, template_version, format,
                        idempotency_key, request_fingerprint, review_policy, state,
                        attempts, max_attempts, cancellation_requested, created_at, updated_at)
                    VALUES (
                        $organization, $generation, $project, $report,
                        $definition, $template, $templateVersion, $format,
                        $idempotency, $fingerprint, $review, 'queued',
                        0, $maxAttempts, 0, $now, $now);
                    """;
                Add(insert, "$organization", job.OrganizationId);
                Add(insert, "$generation", generationId);
                Add(insert, "$project", job.ProjectId);
                Add(insert, "$report", job.ReportKey);
                Add(insert, "$definition", job.DefinitionVersion);
                Add(insert, "$template", job.TemplateKey);
                Add(insert, "$templateVersion", job.TemplateVersion);
                Add(insert, "$format", job.Format);
                Add(insert, "$idempotency", job.IdempotencyKey);
                Add(insert, "$fingerprint", job.RequestFingerprint);
                Add(insert, "$review", definition.Definition.ReviewPolicy);
                Add(insert, "$maxAttempts", job.MaxAttempts);
                Add(insert, "$now", timestamp);
                insert.ExecuteNonQuery();
            }

            InsertGenerationRequest(
                connection,
                transaction,
                trigger.OrganizationId,
                generationId,
                requestInput,
                timestamp);

            using (var insertTrigger = connection.CreateCommand())
            {
                insertTrigger.Transaction = transaction;
                insertTrigger.CommandText =
                    """
                    INSERT INTO report_generation_triggers (
                        organization_id, trigger_record_id, trigger_key, trigger_kind,
                        source_type, source_id, source_version, source_action_index,
                        generation_id, project_id, scope_kind, report_key,
                        definition_version, template_key, template_version, format,
                        authority_user_id, authority_organization_id, triggered_at,
                        request_fingerprint, created_at)
                    VALUES (
                        $organization, $triggerRecord, $triggerKey, $triggerKind,
                        $sourceType, $sourceId, $sourceVersion, $sourceActionIndex,
                        $generation, $project, $scopeKind, $reportKey,
                        $definitionVersion, $templateKey, $templateVersion, $format,
                        $authorityUser, $authorityOrganization, $triggeredAt,
                        $fingerprint, $now);
                    """;
                Add(insertTrigger, "$organization", trigger.OrganizationId);
                Add(insertTrigger, "$triggerRecord", triggerRecordId);
                Add(insertTrigger, "$triggerKey", trigger.TriggerKey);
                Add(insertTrigger, "$triggerKind", trigger.TriggerKind);
                Add(insertTrigger, "$sourceType", trigger.SourceType);
                Add(insertTrigger, "$sourceId", trigger.SourceId);
                Add(insertTrigger, "$sourceVersion", trigger.SourceVersion);
                Add(insertTrigger, "$sourceActionIndex", trigger.SourceActionIndex);
                Add(insertTrigger, "$generation", generationId);
                Add(insertTrigger, "$project", job.ProjectId);
                Add(insertTrigger, "$scopeKind", scopeKind);
                Add(insertTrigger, "$reportKey", job.ReportKey);
                Add(insertTrigger, "$definitionVersion", job.DefinitionVersion);
                Add(insertTrigger, "$templateKey", job.TemplateKey);
                Add(insertTrigger, "$templateVersion", job.TemplateVersion);
                Add(insertTrigger, "$format", job.Format);
                Add(insertTrigger, "$authorityUser", trigger.AuthorityUserId);
                Add(insertTrigger, "$authorityOrganization", trigger.AuthorityOrganizationId);
                Add(insertTrigger, "$triggeredAt", Timestamp(trigger.TriggeredAt));
                Add(insertTrigger, "$fingerprint", job.RequestFingerprint);
                Add(insertTrigger, "$now", timestamp);
                insertTrigger.ExecuteNonQuery();
            }

            var acceptedMetadata = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["generationId"] = generationId,
                ["reportKey"] = job.ReportKey,
                ["reportVersion"] = job.DefinitionVersion,
                ["templateKey"] = job.TemplateKey,
                ["templateVersion"] = job.TemplateVersion,
                ["format"] = job.Format,
                ["scopeKind"] = scopeKind,
                ["idempotencyKey"] = trigger.TriggerKey,
                ["triggerId"] = triggerRecordId,
                ["triggerKey"] = trigger.TriggerKey,
                ["triggerKind"] = trigger.TriggerKind,
                ["sourceType"] = trigger.SourceType,
                ["sourceId"] = trigger.SourceId,
                ["authorityUserId"] = trigger.AuthorityUserId,
            };
            if (job.ProjectId is not null)
            {
                acceptedMetadata["projectId"] = job.ProjectId;
            }

            if (trigger.SourceVersion is not null)
            {
                acceptedMetadata["sourceVersion"] = trigger.SourceVersion;
            }

            InsertGenerationAuditWithin(
                connection,
                transaction,
                trigger.OrganizationId,
                generationId,
                new ReportGenerationAuditRequest(
                    ReportingAuditEvents.GenerationRequested,
                    "trigger",
                    ReportingAuditContract.SuccessOutcome,
                    acceptedMetadata),
                now);

            var createdJob = ReadJob(connection, transaction, trigger.OrganizationId, generationId)!;
            var createdTrigger = ReadTrigger(
                connection,
                transaction,
                trigger.OrganizationId,
                triggerRecordId)!;
            transaction.Commit();
            return new ReportTriggerCreateResult(createdJob, createdTrigger, Created: true);
        }
    }

    public ReportTriggerRecord? GetTrigger(string organizationId, string triggerRecordId)
    {
        RequireOrganization(organizationId);
        RequireOptionalId(triggerRecordId, nameof(triggerRecordId));
        lock (_gate)
        {
            using var connection = Open();
            return ReadTrigger(connection, null, organizationId, triggerRecordId);
        }
    }

    public ReportTriggerRecord? GetTriggerByKey(string organizationId, string triggerKey)
    {
        RequireOrganization(organizationId);
        RequireIdempotencyKey(triggerKey);
        lock (_gate)
        {
            using var connection = Open();
            return FindTriggerByKey(connection, null, organizationId, triggerKey);
        }
    }

    public IReadOnlyList<ReportTriggerRecord> ListTriggers(
        string organizationId,
        string? projectId = null,
        string? reportKey = null,
        string? triggerKind = null,
        int limit = 50)
    {
        RequireOrganization(organizationId);
        RequireOptionalId(projectId, nameof(projectId));
        if (reportKey is not null)
        {
            ReportingIdentifiers.Validate(reportKey, nameof(reportKey));
        }

        if (triggerKind is not null && !ReportTriggerKinds.IsValid(triggerKind))
        {
            throw new ReportingValidationException(
                "triggerKind is not valid.",
                "report.job.invalid");
        }

        RequireListLimit(limit);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                $"""
                {TriggerSelect}
                WHERE organization_id = $organization
                  AND ($project IS NULL OR project_id = $project)
                  AND ($report IS NULL OR report_key = $report)
                  AND ($kind IS NULL OR trigger_kind = $kind)
                ORDER BY created_at DESC, trigger_record_id DESC
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$project", projectId);
            Add(command, "$report", reportKey);
            Add(command, "$kind", triggerKind);
            Add(command, "$limit", limit);
            using var reader = command.ExecuteReader();
            var rows = new List<ReportTriggerRecord>();
            while (reader.Read())
            {
                rows.Add(ReadTriggerColumns(reader));
            }

            return rows;
        }
    }

    public IReadOnlyList<ReportTriggerRecord> ListTriggersForProject(
        string organizationId,
        string projectId,
        int limit = 50) =>
        ListTriggers(organizationId, projectId, limit: limit);

    public IReadOnlyList<ReportTriggerRecord> ListTriggersForGeneration(
        string organizationId,
        string generationId)
    {
        RequireOrganization(organizationId);
        RequireOptionalId(generationId, nameof(generationId));
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                $"""
                {TriggerSelect}
                WHERE organization_id = $organization AND generation_id = $generation
                ORDER BY created_at DESC, trigger_record_id DESC;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$generation", generationId);
            using var reader = command.ExecuteReader();
            var rows = new List<ReportTriggerRecord>();
            while (reader.Read())
            {
                rows.Add(ReadTriggerColumns(reader));
            }

            return rows;
        }
    }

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
