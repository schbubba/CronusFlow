using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Webhooks;

public sealed partial class WebhookStore
{
    public WebhookInboundEndpointRecord CreateInboundEndpoint(
        WebhookInboundEndpointRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var organizationId = RequireOrganization(record.OrganizationId);
        var endpointId = WebhookValidation.RequireSafeId(record.EndpointId, "endpointId");
        var name = WebhookValidation.NormalizeName(record.Name);
        var projectId = WebhookValidation.RequireSafeId(record.ProjectId, "projectId");
        var workflowId = WebhookValidation.RequireSafeId(record.WorkflowId, "workflowId");
        var workflowVersion = WebhookValidation.ValidateWorkflowVersion(
            record.WorkflowVersion);
        var serviceIdentityId = WebhookValidation.RequireSafeId(
            record.ServiceIdentityId, "serviceIdentityId");
        var mappingJson = ValidateStoredMapping(record.InputMappingJson);
        if (!WebhookSecretReferences.IsValidForInboundEndpoint(
                record.SecretReference,
                organizationId,
                endpointId))
        {
            throw new WebhookValidationException(
                "secretReference must be a canonical vault://webhooks/inbound reference for this endpoint.");
        }

        var status = NormalizeManageableStatus(record.Status);
        var maxBodyBytes = WebhookValidation.ValidateBodyBytes(record.MaxBodyBytes);
        var rateLimit = WebhookValidation.ValidateRateLimit(record.RateLimitPerMinute);
        var replayWindow = WebhookValidation.ValidateReplayWindow(record.ReplayWindowSeconds);
        var version = record.Version < 1 ? 1 : record.Version;
        var createdAt = record.CreatedAt.ToUniversalTime();
        var updatedAt = record.UpdatedAt.ToUniversalTime();
        var secretUpdatedAt = WebhookValidation.ValidateSecretUpdatedAt(record.SecretUpdatedAt);
        if (record.DeletedAt is not null)
        {
            throw new WebhookValidationException("A new inbound endpoint cannot be deleted.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO webhook_inbound_endpoints (
                    organization_id, endpoint_id, name, project_id, workflow_id,
                    workflow_version, service_identity_id, input_mapping_json,
                    secret_reference, status, max_body_bytes, rate_limit_per_minute,
                    replay_window_seconds, version, secret_updated_at, created_at,
                    updated_at, deleted_at)
                VALUES (
                    $organization, $endpoint, $name, $project, $workflow,
                    $workflowVersion, $service, $mapping,
                    $secret, $status, $maxBody, $rate,
                    $replay, $version, $secretUpdatedAt, $createdAt,
                    $updatedAt, NULL);
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$endpoint", endpointId);
            Add(command, "$name", name);
            Add(command, "$project", projectId);
            Add(command, "$workflow", workflowId);
            Add(command, "$workflowVersion", workflowVersion);
            Add(command, "$service", serviceIdentityId);
            Add(command, "$mapping", mappingJson);
            Add(command, "$secret", record.SecretReference);
            Add(command, "$status", status);
            Add(command, "$maxBody", maxBodyBytes);
            Add(command, "$rate", rateLimit);
            Add(command, "$replay", replayWindow);
            Add(command, "$version", version);
            Add(command, "$secretUpdatedAt", secretUpdatedAt is null ? null : Timestamp(secretUpdatedAt.Value));
            Add(command, "$createdAt", Timestamp(createdAt));
            Add(command, "$updatedAt", Timestamp(updatedAt));
            try
            {
                command.ExecuteNonQuery();
            }
            catch (SqliteException exception) when (IsUniqueViolation(exception))
            {
                throw new WebhookConflictException(
                    $"An inbound endpoint named '{name}' already exists.");
            }
        }

        return record with
        {
            OrganizationId = organizationId,
            EndpointId = endpointId,
            Name = name,
            ProjectId = projectId,
            WorkflowId = workflowId,
            WorkflowVersion = workflowVersion,
            ServiceIdentityId = serviceIdentityId,
            InputMappingJson = mappingJson,
            Status = status,
            MaxBodyBytes = maxBodyBytes,
            RateLimitPerMinute = rateLimit,
            ReplayWindowSeconds = replayWindow,
            Version = version,
            SecretUpdatedAt = secretUpdatedAt,
            CreatedAt = createdAt,
            UpdatedAt = updatedAt,
            DeletedAt = null,
        };
    }

    public WebhookInboundEndpointRecord? GetInboundEndpoint(
        string organizationId,
        string endpointId,
        bool includeDeleted = false)
    {
        organizationId = RequireOrganization(organizationId);
        endpointId = RequireId(endpointId, "endpointId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadEndpoint(
                connection, transaction: null, organizationId, endpointId, includeDeleted);
        }
    }

    public IReadOnlyList<WebhookInboundEndpointRecord> ListInboundEndpoints(
        string organizationId)
    {
        organizationId = RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {EndpointColumns}
                FROM webhook_inbound_endpoints
                WHERE organization_id = $organization AND status <> 'deleted'
                ORDER BY created_at, endpoint_id;
                """;
            Add(command, "$organization", organizationId);
            using var reader = command.ExecuteReader();
            var rows = new List<WebhookInboundEndpointRecord>();
            while (reader.Read())
            {
                rows.Add(MapEndpoint(reader));
            }

            return rows;
        }
    }

    public WebhookInboundEndpointRecord? UpdateInboundEndpoint(
        string organizationId,
        string endpointId,
        WebhookInboundEndpointUpdate update,
        int expectedVersion,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(update);
        organizationId = RequireOrganization(organizationId);
        endpointId = RequireId(endpointId, "endpointId");
        if (expectedVersion < 1)
        {
            throw new WebhookValidationException("expectedVersion must be positive.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadEndpoint(
                connection, transaction, organizationId, endpointId, includeDeleted: false);
            if (current is null)
            {
                return null;
            }

            if (current.Version != expectedVersion)
            {
                throw new WebhookVersionConflictException(
                    "The inbound endpoint changed since it was read.");
            }

            var name = update.Name is null
                ? current.Name
                : WebhookValidation.NormalizeName(update.Name);
            var projectId = update.ProjectId is null
                ? current.ProjectId
                : WebhookValidation.RequireSafeId(update.ProjectId, "projectId");
            var workflowId = update.WorkflowId is null
                ? current.WorkflowId
                : WebhookValidation.RequireSafeId(update.WorkflowId, "workflowId");
            var workflowVersion = update.WorkflowVersion is null
                ? current.WorkflowVersion
                : WebhookValidation.ValidateWorkflowVersion(update.WorkflowVersion);

            var serviceIdentityId = update.ServiceIdentityId is null
                ? current.ServiceIdentityId
                : WebhookValidation.RequireSafeId(
                    update.ServiceIdentityId, "serviceIdentityId");
            var mappingJson = update.InputMappingJson is null
                ? current.InputMappingJson
                : ValidateStoredMapping(update.InputMappingJson);
            var status = update.Status is null
                ? current.Status
                : NormalizeManageableStatus(update.Status);
            var maxBodyBytes = update.MaxBodyBytes is null
                ? current.MaxBodyBytes
                : WebhookValidation.ValidateBodyBytes(update.MaxBodyBytes);
            var rateLimit = update.RateLimitPerMinute is null
                ? current.RateLimitPerMinute
                : WebhookValidation.ValidateRateLimit(update.RateLimitPerMinute);
            var replayWindow = update.ReplayWindowSeconds is null
                ? current.ReplayWindowSeconds
                : WebhookValidation.ValidateReplayWindow(update.ReplayWindowSeconds);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE webhook_inbound_endpoints
                SET name = $name,
                    project_id = $project,
                    workflow_id = $workflow,
                    workflow_version = $workflowVersion,
                    service_identity_id = $service,
                    input_mapping_json = $mapping,
                    status = $status,
                    max_body_bytes = $maxBody,
                    rate_limit_per_minute = $rate,
                    replay_window_seconds = $replay,
                    version = version + 1,
                    updated_at = $updatedAt
                WHERE organization_id = $organization
                  AND endpoint_id = $endpoint
                  AND version = $expected
                  AND status <> 'deleted';
                """;
            Add(command, "$name", name);
            Add(command, "$project", projectId);
            Add(command, "$workflow", workflowId);
            Add(command, "$workflowVersion", workflowVersion);
            Add(command, "$service", serviceIdentityId);
            Add(command, "$mapping", mappingJson);
            Add(command, "$status", status);
            Add(command, "$maxBody", maxBodyBytes);
            Add(command, "$rate", rateLimit);
            Add(command, "$replay", replayWindow);
            Add(command, "$updatedAt", Timestamp(now));
            Add(command, "$organization", organizationId);
            Add(command, "$endpoint", endpointId);
            Add(command, "$expected", expectedVersion);
            try
            {
                var affected = command.ExecuteNonQuery();
                if (affected != 1)
                {
                    throw new WebhookVersionConflictException(
                        "The inbound endpoint changed since it was read.");
                }
            }
            catch (SqliteException exception) when (IsUniqueViolation(exception))
            {
                throw new WebhookConflictException(
                    $"An inbound endpoint named '{name}' already exists.");
            }

            var updated = ReadEndpoint(
                connection, transaction, organizationId, endpointId, includeDeleted: false)!;
            transaction.Commit();
            return updated;
        }
    }

    public WebhookInboundEndpointRecord? DeleteInboundEndpoint(
        string organizationId,
        string endpointId,
        int expectedVersion,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        endpointId = RequireId(endpointId, "endpointId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadEndpoint(
                connection, transaction, organizationId, endpointId, includeDeleted: false);
            if (current is null)
            {
                return null;
            }

            if (current.Version != expectedVersion)
            {
                throw new WebhookVersionConflictException(
                    "The inbound endpoint changed since it was read.");
            }

            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE webhook_inbound_endpoints
                SET status = 'deleted',
                    version = version + 1,
                    updated_at = $updatedAt,
                    deleted_at = $updatedAt
                WHERE organization_id = $organization
                  AND endpoint_id = $endpoint
                  AND version = $expected
                  AND status <> 'deleted';
                """;
            Add(command, "$updatedAt", Timestamp(now));
            Add(command, "$organization", organizationId);
            Add(command, "$endpoint", endpointId);
            Add(command, "$expected", expectedVersion);
            if (command.ExecuteNonQuery() != 1)
            {
                throw new WebhookVersionConflictException(
                    "The inbound endpoint changed since it was read.");
            }

            var deleted = ReadEndpoint(
                connection, transaction, organizationId, endpointId, includeDeleted: true)!;
            transaction.Commit();
            return deleted;
        }
    }

    public WebhookInboundEndpointRecord? SetInboundEndpointSecretState(
        string organizationId,
        string endpointId,
        DateTimeOffset? secretUpdatedAt,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        endpointId = RequireId(endpointId, "endpointId");
        secretUpdatedAt = WebhookValidation.ValidateSecretUpdatedAt(secretUpdatedAt);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadEndpoint(
                connection, transaction, organizationId, endpointId, includeDeleted: false);
            if (current is null)
            {
                return null;
            }

            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE webhook_inbound_endpoints
                SET secret_updated_at = $secretUpdatedAt,
                    version = version + 1,
                    updated_at = $updatedAt
                WHERE organization_id = $organization
                  AND endpoint_id = $endpoint
                  AND status <> 'deleted';
                """;
            Add(
                command,
                "$secretUpdatedAt",
                secretUpdatedAt is null ? null : Timestamp(secretUpdatedAt.Value));
            Add(command, "$updatedAt", Timestamp(now));
            Add(command, "$organization", organizationId);
            Add(command, "$endpoint", endpointId);
            command.ExecuteNonQuery();
            var updated = ReadEndpoint(
                connection, transaction, organizationId, endpointId, includeDeleted: false)!;
            transaction.Commit();
            return updated;
        }
    }

    public void RestoreInboundEndpoint(WebhookInboundEndpointRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO webhook_inbound_endpoints (
                    organization_id, endpoint_id, name, project_id, workflow_id,
                    workflow_version, service_identity_id, input_mapping_json,
                    secret_reference, status, max_body_bytes, rate_limit_per_minute,
                    replay_window_seconds, version, secret_updated_at, created_at,
                    updated_at, deleted_at)
                VALUES (
                    $organization, $endpoint, $name, $project, $workflow,
                    $workflowVersion, $service, $mapping,
                    $secret, $status, $maxBody, $rate,
                    $replay, $version, $secretUpdatedAt, $createdAt,
                    $updatedAt, $deletedAt)
                ON CONFLICT(organization_id, endpoint_id) DO UPDATE SET
                    name = excluded.name,
                    project_id = excluded.project_id,
                    workflow_id = excluded.workflow_id,
                    workflow_version = excluded.workflow_version,
                    service_identity_id = excluded.service_identity_id,
                    input_mapping_json = excluded.input_mapping_json,
                    secret_reference = excluded.secret_reference,
                    status = excluded.status,
                    max_body_bytes = excluded.max_body_bytes,
                    rate_limit_per_minute = excluded.rate_limit_per_minute,
                    replay_window_seconds = excluded.replay_window_seconds,
                    version = excluded.version,
                    secret_updated_at = excluded.secret_updated_at,
                    created_at = excluded.created_at,
                    updated_at = excluded.updated_at,
                    deleted_at = excluded.deleted_at;
                """;
            AddEndpointParameters(command, record);
            command.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    public void DeleteInboundEndpointForRollback(string organizationId, string endpointId)
    {
        organizationId = RequireOrganization(organizationId);
        endpointId = RequireId(endpointId, "endpointId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                DELETE FROM webhook_inbound_endpoints
                WHERE organization_id = $organization AND endpoint_id = $endpoint;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$endpoint", endpointId);
            command.ExecuteNonQuery();
        }
    }
}
