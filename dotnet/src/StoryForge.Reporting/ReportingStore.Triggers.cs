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
}
