using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Webhooks;

/// <summary>
/// The only writer of webhooks.db. Every subscription, inbound endpoint and
/// idempotency row carries an organization scope. The module never opens
/// another module database and stores only vault:// secret references.
/// </summary>
public sealed partial class WebhookStore
{
    private sealed record Migration(int Version, string Name, string Sql);

    private const string SubscriptionColumns =
        "organization_id, subscription_id, name, project_id, target_url, "
        + "event_types_json, schema_version, secret_reference, status, version, "
        + "secret_updated_at, created_at, updated_at, deleted_at";

    private const string EndpointColumns =
        "organization_id, endpoint_id, name, project_id, workflow_id, "
        + "workflow_version, service_identity_id, input_mapping_json, "
        + "secret_reference, status, max_body_bytes, rate_limit_per_minute, "
        + "replay_window_seconds, version, secret_updated_at, created_at, "
        + "updated_at, deleted_at";

    private static readonly string[] OrganizationTables =
    [
        "webhook_idempotency_keys",
        "webhook_delivery_exceptions",
        "webhook_deliveries",
        "webhook_events",
        "webhook_event_cursors",
        "webhook_inbound_triggers",
        "webhook_inbound_receipts",
        "webhook_inbound_endpoints",
        "webhook_subscriptions",
    ];

    private readonly string _connectionString;
    private readonly object _gate = new();

    public WebhookStore(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        DatabasePath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            Pooling = false,
        }.ToString();
        Initialize();
    }

    public string DatabasePath { get; }

    public int SchemaVersion => Migrations[^1].Version;

    /// <summary>
    /// Runs ordered, additive SQLite migrations. Each version is recorded once,
    /// so repeated startup is idempotent and leaves existing data intact.
    /// </summary>
    public void Initialize()
    {
        lock (_gate)
        {
            using var connection = Open();
            using (var pragma = connection.CreateCommand())
            {
                pragma.CommandText = "PRAGMA journal_mode = WAL;";
                pragma.ExecuteNonQuery();
            }

            using var transaction = connection.BeginTransaction(deferred: false);
            using (var create = connection.CreateCommand())
            {
                create.Transaction = transaction;
                create.CommandText = """
                    CREATE TABLE IF NOT EXISTS schema_migrations (
                        version INTEGER PRIMARY KEY,
                        name TEXT NOT NULL,
                        applied_at TEXT NOT NULL
                    );
                    """;
                create.ExecuteNonQuery();
            }

            var applied = AppliedVersions(connection, transaction);
            foreach (var migration in Migrations)
            {
                if (applied.Contains(migration.Version))
                {
                    continue;
                }

                using (var migrate = connection.CreateCommand())
                {
                    migrate.Transaction = transaction;
                    migrate.CommandText = migration.Sql;
                    migrate.ExecuteNonQuery();
                }

                using var record = connection.CreateCommand();
                record.Transaction = transaction;
                record.CommandText = """
                    INSERT INTO schema_migrations (version, name, applied_at)
                    VALUES ($version, $name, $applied);
                    """;
                Add(record, "$version", migration.Version);
                Add(record, "$name", migration.Name);
                Add(record, "$applied", Timestamp(DateTimeOffset.UtcNow));
                record.ExecuteNonQuery();
            }

            transaction.Commit();
            RestrictFile(DatabasePath);
        }
    }

    public IReadOnlyList<WebhookMigrationRecord> AppliedMigrations()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT version, name, applied_at
                FROM schema_migrations
                ORDER BY version;
                """;
            using var reader = command.ExecuteReader();
            var rows = new List<WebhookMigrationRecord>();
            while (reader.Read())
            {
                rows.Add(new WebhookMigrationRecord(
                    reader.GetInt32(0),
                    reader.GetString(1),
                    ParseTimestamp(reader.GetString(2))));
            }

            return rows;
        }
    }

    public WebhookSubscriptionRecord CreateSubscription(WebhookSubscriptionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var organizationId = RequireOrganization(record.OrganizationId);
        var subscriptionId = WebhookValidation.RequireSafeId(
            record.SubscriptionId, "subscriptionId");
        var name = WebhookValidation.NormalizeName(record.Name);
        var projectId = OptionalProjectId(record.ProjectId);
        var targetUrl = NormalizeTargetUrl(record.TargetUrl);
        var eventTypes = WebhookValidation.NormalizeEventTypes(record.EventTypes);
        var schemaVersion = WebhookValidation.ValidateSchemaVersion(record.SchemaVersion);
        if (!WebhookSecretReferences.IsValidForSubscription(
                record.SecretReference,
                organizationId,
                subscriptionId))
        {
            throw new WebhookValidationException(
                "secretReference must be a canonical vault://webhooks/subscriptions reference for this subscription.");
        }

        var status = NormalizeManageableStatus(record.Status);
        var version = record.Version < 1 ? 1 : record.Version;
        var createdAt = record.CreatedAt.ToUniversalTime();
        var updatedAt = record.UpdatedAt.ToUniversalTime();
        var secretUpdatedAt = WebhookValidation.ValidateSecretUpdatedAt(record.SecretUpdatedAt);
        if (record.DeletedAt is not null)
        {
            throw new WebhookValidationException("A new subscription cannot be deleted.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO webhook_subscriptions (
                    organization_id, subscription_id, name, project_id, target_url,
                    event_types_json, schema_version, secret_reference, status,
                    version, secret_updated_at, created_at, updated_at, deleted_at)
                VALUES (
                    $organization, $subscription, $name, $project, $target,
                    $events, $schema, $secret, $status,
                    $version, $secretUpdatedAt, $createdAt, $updatedAt, NULL);
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$subscription", subscriptionId);
            Add(command, "$name", name);
            Add(command, "$project", projectId);
            Add(command, "$target", targetUrl);
            Add(command, "$events", JsonSerializer.Serialize(eventTypes));
            Add(command, "$schema", schemaVersion);
            Add(command, "$secret", record.SecretReference);
            Add(command, "$status", status);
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
                    $"A webhook subscription named '{name}' already exists.");
            }
        }

        return record with
        {
            OrganizationId = organizationId,
            SubscriptionId = subscriptionId,
            Name = name,
            ProjectId = projectId,
            TargetUrl = targetUrl,
            EventTypes = eventTypes,
            SchemaVersion = schemaVersion,
            Status = status,
            Version = version,
            SecretUpdatedAt = secretUpdatedAt,
            CreatedAt = createdAt,
            UpdatedAt = updatedAt,
            DeletedAt = null,
        };
    }

    public WebhookSubscriptionRecord? GetSubscription(
        string organizationId,
        string subscriptionId,
        bool includeDeleted = false)
    {
        organizationId = RequireOrganization(organizationId);
        subscriptionId = RequireId(subscriptionId, "subscriptionId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadSubscription(
                connection, transaction: null, organizationId, subscriptionId, includeDeleted);
        }
    }

    public IReadOnlyList<WebhookSubscriptionRecord> ListSubscriptions(string organizationId)
    {
        organizationId = RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {SubscriptionColumns}
                FROM webhook_subscriptions
                WHERE organization_id = $organization AND status <> 'deleted'
                ORDER BY created_at, subscription_id;
                """;
            Add(command, "$organization", organizationId);
            using var reader = command.ExecuteReader();
            var rows = new List<WebhookSubscriptionRecord>();
            while (reader.Read())
            {
                rows.Add(MapSubscription(reader));
            }

            return rows;
        }
    }

    public WebhookSubscriptionRecord? UpdateSubscription(
        string organizationId,
        string subscriptionId,
        WebhookSubscriptionUpdate update,
        int expectedVersion,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(update);
        organizationId = RequireOrganization(organizationId);
        subscriptionId = RequireId(subscriptionId, "subscriptionId");
        if (expectedVersion < 1)
        {
            throw new WebhookValidationException("expectedVersion must be positive.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadSubscription(
                connection, transaction, organizationId, subscriptionId, includeDeleted: false);
            if (current is null)
            {
                return null;
            }

            if (current.Version != expectedVersion)
            {
                throw new WebhookVersionConflictException(
                    "The webhook subscription changed since it was read.");
            }

            var name = update.Name is null
                ? current.Name
                : WebhookValidation.NormalizeName(update.Name);
            var targetUrl = update.TargetUrl is null
                ? current.TargetUrl
                : NormalizeTargetUrl(update.TargetUrl);
            var eventTypes = update.EventTypes is null
                ? current.EventTypes
                : WebhookValidation.NormalizeEventTypes(update.EventTypes);
            var schemaVersion = update.SchemaVersion is null
                ? current.SchemaVersion
                : WebhookValidation.ValidateSchemaVersion(update.SchemaVersion);
            var status = update.Status is null
                ? current.Status
                : NormalizeManageableStatus(update.Status);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE webhook_subscriptions
                SET name = $name,
                    target_url = $target,
                    event_types_json = $events,
                    schema_version = $schema,
                    status = $status,
                    version = version + 1,
                    updated_at = $updatedAt
                WHERE organization_id = $organization
                  AND subscription_id = $subscription
                  AND version = $expected
                  AND status <> 'deleted';
                """;
            Add(command, "$name", name);
            Add(command, "$target", targetUrl);
            Add(command, "$events", JsonSerializer.Serialize(eventTypes));
            Add(command, "$schema", schemaVersion);
            Add(command, "$status", status);
            Add(command, "$updatedAt", Timestamp(now));
            Add(command, "$organization", organizationId);
            Add(command, "$subscription", subscriptionId);
            Add(command, "$expected", expectedVersion);
            try
            {
                var affected = command.ExecuteNonQuery();
                if (affected != 1)
                {
                    throw new WebhookVersionConflictException(
                        "The webhook subscription changed since it was read.");
                }
            }
            catch (SqliteException exception) when (IsUniqueViolation(exception))
            {
                throw new WebhookConflictException(
                    $"A webhook subscription named '{name}' already exists.");
            }

            var updated = ReadSubscription(
                connection, transaction, organizationId, subscriptionId, includeDeleted: false)!;
            transaction.Commit();
            return updated;
        }
    }

    public WebhookSubscriptionRecord? DeleteSubscription(
        string organizationId,
        string subscriptionId,
        int expectedVersion,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        subscriptionId = RequireId(subscriptionId, "subscriptionId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadSubscription(
                connection, transaction, organizationId, subscriptionId, includeDeleted: false);
            if (current is null)
            {
                return null;
            }

            if (current.Version != expectedVersion)
            {
                throw new WebhookVersionConflictException(
                    "The webhook subscription changed since it was read.");
            }

            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE webhook_subscriptions
                SET status = 'deleted',
                    version = version + 1,
                    updated_at = $updatedAt,
                    deleted_at = $updatedAt
                WHERE organization_id = $organization
                  AND subscription_id = $subscription
                  AND version = $expected
                  AND status <> 'deleted';
                """;
            Add(command, "$updatedAt", Timestamp(now));
            Add(command, "$organization", organizationId);
            Add(command, "$subscription", subscriptionId);
            Add(command, "$expected", expectedVersion);
            if (command.ExecuteNonQuery() != 1)
            {
                throw new WebhookVersionConflictException(
                    "The webhook subscription changed since it was read.");
            }

            var deleted = ReadSubscription(
                connection, transaction, organizationId, subscriptionId, includeDeleted: true)!;
            transaction.Commit();
            return deleted;
        }
    }

    public WebhookSubscriptionRecord? SetSubscriptionSecretState(
        string organizationId,
        string subscriptionId,
        DateTimeOffset? secretUpdatedAt,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        subscriptionId = RequireId(subscriptionId, "subscriptionId");
        secretUpdatedAt = WebhookValidation.ValidateSecretUpdatedAt(secretUpdatedAt);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadSubscription(
                connection, transaction, organizationId, subscriptionId, includeDeleted: false);
            if (current is null)
            {
                return null;
            }

            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE webhook_subscriptions
                SET secret_updated_at = $secretUpdatedAt,
                    version = version + 1,
                    updated_at = $updatedAt
                WHERE organization_id = $organization
                  AND subscription_id = $subscription
                  AND status <> 'deleted';
                """;
            Add(
                command,
                "$secretUpdatedAt",
                secretUpdatedAt is null ? null : Timestamp(secretUpdatedAt.Value));
            Add(command, "$updatedAt", Timestamp(now));
            Add(command, "$organization", organizationId);
            Add(command, "$subscription", subscriptionId);
            command.ExecuteNonQuery();
            var updated = ReadSubscription(
                connection, transaction, organizationId, subscriptionId, includeDeleted: false)!;
            transaction.Commit();
            return updated;
        }
    }

    public void RestoreSubscription(WebhookSubscriptionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO webhook_subscriptions (
                    organization_id, subscription_id, name, project_id, target_url,
                    event_types_json, schema_version, secret_reference, status,
                    version, secret_updated_at, created_at, updated_at, deleted_at)
                VALUES (
                    $organization, $subscription, $name, $project, $target,
                    $events, $schema, $secret, $status,
                    $version, $secretUpdatedAt, $createdAt, $updatedAt, $deletedAt)
                ON CONFLICT(organization_id, subscription_id) DO UPDATE SET
                    name = excluded.name,
                    project_id = excluded.project_id,
                    target_url = excluded.target_url,
                    event_types_json = excluded.event_types_json,
                    schema_version = excluded.schema_version,
                    secret_reference = excluded.secret_reference,
                    status = excluded.status,
                    version = excluded.version,
                    secret_updated_at = excluded.secret_updated_at,
                    created_at = excluded.created_at,
                    updated_at = excluded.updated_at,
                    deleted_at = excluded.deleted_at;
                """;
            AddSubscriptionParameters(command, record);
            command.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    public void DeleteSubscriptionForRollback(string organizationId, string subscriptionId)
    {
        organizationId = RequireOrganization(organizationId);
        subscriptionId = RequireId(subscriptionId, "subscriptionId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                DELETE FROM webhook_subscriptions
                WHERE organization_id = $organization AND subscription_id = $subscription;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$subscription", subscriptionId);
            command.ExecuteNonQuery();
        }
    }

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

    public bool TryGetIdempotency(
        string organizationId,
        string idempotencyKey,
        out WebhookIdempotencyRecord record)
    {
        organizationId = RequireOrganization(organizationId);
        idempotencyKey = RequireIdempotencyKey(idempotencyKey);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT organization_id, idempotency_key, request_fingerprint,
                       response_status, response_content_type, response_location,
                       response_body, resource_id, created_at
                FROM webhook_idempotency_keys
                WHERE organization_id = $organization AND idempotency_key = $key;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$key", idempotencyKey);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                record = null!;
                return false;
            }

            record = new WebhookIdempotencyRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetInt32(3),
                reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                ParseTimestamp(reader.GetString(8)));
            return true;
        }
    }

    public void SaveIdempotency(WebhookIdempotencyRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var organizationId = RequireOrganization(record.OrganizationId);
        var key = RequireIdempotencyKey(record.IdempotencyKey);
        ArgumentException.ThrowIfNullOrWhiteSpace(record.RequestFingerprint);
        ArgumentOutOfRangeException.ThrowIfLessThan(record.ResponseStatus, 100);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(record.ResponseStatus, 599);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO webhook_idempotency_keys (
                    organization_id, idempotency_key, request_fingerprint,
                    response_status, response_content_type, response_location,
                    response_body, resource_id, created_at)
                VALUES (
                    $organization, $key, $fingerprint,
                    $status, $contentType, $location,
                    $body, $resource, $created)
                ON CONFLICT(organization_id, idempotency_key) DO UPDATE SET
                    request_fingerprint = excluded.request_fingerprint,
                    response_status = excluded.response_status,
                    response_content_type = excluded.response_content_type,
                    response_location = excluded.response_location,
                    response_body = excluded.response_body,
                    resource_id = excluded.resource_id,
                    created_at = excluded.created_at;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$key", key);
            Add(command, "$fingerprint", record.RequestFingerprint);
            Add(command, "$status", record.ResponseStatus);
            Add(command, "$contentType", record.ResponseContentType);
            Add(command, "$location", record.ResponseLocation);
            Add(command, "$body", record.ResponseBody);
            Add(command, "$resource", record.ResourceId);
            Add(command, "$created", Timestamp(record.CreatedAt));
            command.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    public int PurgeIdempotencyBefore(string organizationId, DateTimeOffset cutoff)
    {
        organizationId = RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                DELETE FROM webhook_idempotency_keys
                WHERE organization_id = $organization AND created_at < $cutoff;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$cutoff", Timestamp(cutoff));
            return command.ExecuteNonQuery();
        }
    }

    /// <summary>Prunes old idempotency records for every organization.</summary>
    public int PurgeAllIdempotencyBefore(DateTimeOffset cutoff)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                DELETE FROM webhook_idempotency_keys
                WHERE created_at < $cutoff;
                """;
            Add(command, "$cutoff", Timestamp(cutoff));
            return command.ExecuteNonQuery();
        }
    }

    /// <summary>
    /// Removes every webhook row owned by one organization. Used when an
    /// organization is removed after its vault entries are removed. Rows carry
    /// vault:// references only; deleting them removes those references from
    /// webhooks.db.
    /// </summary>
    public int PurgeOrganization(string organizationId)
    {
        organizationId = RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var removed = 0;
            foreach (var table in OrganizationTables)
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText =
                    $"DELETE FROM {table} WHERE organization_id = $organization;";
                Add(command, "$organization", organizationId);
                removed += command.ExecuteNonQuery();
            }

            transaction.Commit();
            return removed;
        }
    }

    /// <summary>Removes every webhook row for all organizations (owner reset).</summary>
    public int PurgeAllData()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var removed = 0;
            foreach (var table in OrganizationTables)
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = $"DELETE FROM {table};";
                removed += command.ExecuteNonQuery();
            }

            transaction.Commit();
            return removed;
        }
    }

    private static WebhookSubscriptionRecord? ReadSubscription(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string subscriptionId,
        bool includeDeleted)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {SubscriptionColumns}
            FROM webhook_subscriptions
            WHERE organization_id = $organization AND subscription_id = $subscription
            ORDER BY CASE WHEN status = 'deleted' THEN 1 ELSE 0 END;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$subscription", subscriptionId);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        var record = MapSubscription(reader);
        if (record.Status == WebhookSubscriptionStatuses.Deleted && !includeDeleted)
        {
            return null;
        }

        return record;
    }

    private static WebhookInboundEndpointRecord? ReadEndpoint(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string endpointId,
        bool includeDeleted)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {EndpointColumns}
            FROM webhook_inbound_endpoints
            WHERE organization_id = $organization AND endpoint_id = $endpoint;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$endpoint", endpointId);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        var record = MapEndpoint(reader);
        if (record.Status == WebhookInboundEndpointStatuses.Deleted && !includeDeleted)
        {
            return null;
        }

        return record;
    }

    private static WebhookSubscriptionRecord MapSubscription(SqliteDataReader reader)
    {
        var eventTypes = JsonSerializer.Deserialize<string[]>(reader.GetString(5)) ?? [];
        return new WebhookSubscriptionRecord(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.GetString(4),
            eventTypes,
            reader.GetInt32(6),
            reader.GetString(7),
            reader.GetString(8),
            reader.GetInt32(9),
            reader.IsDBNull(10) ? null : ParseTimestamp(reader.GetString(10)),
            ParseTimestamp(reader.GetString(11)),
            ParseTimestamp(reader.GetString(12)),
            reader.IsDBNull(13) ? null : ParseTimestamp(reader.GetString(13)));
    }

    private static WebhookInboundEndpointRecord MapEndpoint(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            reader.GetString(7),
            reader.GetString(8),
            reader.GetString(9),
            reader.GetInt32(10),
            reader.GetInt32(11),
            reader.GetInt32(12),
            reader.GetInt32(13),
            reader.IsDBNull(14) ? null : ParseTimestamp(reader.GetString(14)),
            ParseTimestamp(reader.GetString(15)),
            ParseTimestamp(reader.GetString(16)),
            reader.IsDBNull(17) ? null : ParseTimestamp(reader.GetString(17)));

    private static void AddSubscriptionParameters(
        SqliteCommand command,
        WebhookSubscriptionRecord record)
    {
        Add(command, "$organization", record.OrganizationId);
        Add(command, "$subscription", record.SubscriptionId);
        Add(command, "$name", record.Name);
        Add(command, "$project", record.ProjectId);
        Add(command, "$target", record.TargetUrl);
        Add(command, "$events", JsonSerializer.Serialize(record.EventTypes));
        Add(command, "$schema", record.SchemaVersion);
        Add(command, "$secret", record.SecretReference);
        Add(command, "$status", record.Status);
        Add(command, "$version", record.Version);
        Add(
            command,
            "$secretUpdatedAt",
            record.SecretUpdatedAt is null ? null : Timestamp(record.SecretUpdatedAt.Value));
        Add(command, "$createdAt", Timestamp(record.CreatedAt));
        Add(command, "$updatedAt", Timestamp(record.UpdatedAt));
        Add(
            command,
            "$deletedAt",
            record.DeletedAt is null ? null : Timestamp(record.DeletedAt.Value));
    }

    private static void AddEndpointParameters(
        SqliteCommand command,
        WebhookInboundEndpointRecord record)
    {
        Add(command, "$organization", record.OrganizationId);
        Add(command, "$endpoint", record.EndpointId);
        Add(command, "$name", record.Name);
        Add(command, "$project", record.ProjectId);
        Add(command, "$workflow", record.WorkflowId);
        Add(command, "$workflowVersion", record.WorkflowVersion);
        Add(command, "$service", record.ServiceIdentityId);
        Add(command, "$mapping", record.InputMappingJson);
        Add(command, "$secret", record.SecretReference);
        Add(command, "$status", record.Status);
        Add(command, "$maxBody", record.MaxBodyBytes);
        Add(command, "$rate", record.RateLimitPerMinute);
        Add(command, "$replay", record.ReplayWindowSeconds);
        Add(command, "$version", record.Version);
        Add(
            command,
            "$secretUpdatedAt",
            record.SecretUpdatedAt is null ? null : Timestamp(record.SecretUpdatedAt.Value));
        Add(command, "$createdAt", Timestamp(record.CreatedAt));
        Add(command, "$updatedAt", Timestamp(record.UpdatedAt));
        Add(
            command,
            "$deletedAt",
            record.DeletedAt is null ? null : Timestamp(record.DeletedAt.Value));
    }

    private static string? OptionalProjectId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        return WebhookValidation.RequireSafeId(value, "projectId");
    }

    private static string NormalizeTargetUrl(string? value)
    {
        WebhookValidation.ValidateTargetUrl(value);
        return value!.Trim();
    }

    private static string ValidateStoredMapping(string? mappingJson)
    {
        if (string.IsNullOrWhiteSpace(mappingJson))
        {
            throw new WebhookValidationException("inputMapping is required.");
        }

        var bytes = Encoding.UTF8.GetByteCount(mappingJson);
        if (bytes > WebhookLimits.MaxMappingBytes)
        {
            throw new WebhookValidationException(
                $"inputMapping must be at most {WebhookLimits.MaxMappingBytes} UTF-8 bytes.");
        }

        try
        {
            using var document = JsonDocument.Parse(mappingJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object
                || document.RootElement.EnumerateObject().Count() != 1
                || !document.RootElement.TryGetProperty("inputs", out var inputs)
                || inputs.ValueKind != JsonValueKind.Object)
            {
                throw new WebhookValidationException(
                    "inputMapping must contain only the 'inputs' object.");
            }
        }
        catch (JsonException)
        {
            throw new WebhookValidationException("inputMapping must be valid JSON.");
        }

        return mappingJson;
    }

    private static string NormalizeManageableStatus(string? value)
    {
        var status = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (status is not (WebhookSubscriptionStatuses.Active
            or WebhookSubscriptionStatuses.Disabled))
        {
            throw new WebhookValidationException("status must be active or disabled.");
        }

        return status;
    }

    private static HashSet<int> AppliedVersions(
        SqliteConnection connection,
        SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT version FROM schema_migrations;";
        using var reader = command.ExecuteReader();
        var versions = new HashSet<int>();
        while (reader.Read())
        {
            versions.Add(reader.GetInt32(0));
        }

        return versions;
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout = 5000;";
        pragma.ExecuteNonQuery();
        return connection;
    }

    private static string RequireOrganization(string? value) =>
        WebhookValidation.RequireSafeId(value, "organizationId");

    private static string RequireId(string? value, string parameter)
    {
        if (!WebhookSecretReferences.IsSafeId(value))
        {
            throw new WebhookValidationException(
                $"{parameter} must be a bounded safe identifier.");
        }

        return value!;
    }

    private static string RequireIdempotencyKey(string? value)
    {
        var key = RequireId(value, "idempotencyKey");
        if (key.Length > WebhookLimits.MaxIdempotencyKeyLength)
        {
            throw new WebhookValidationException(
                $"idempotencyKey must be at most {WebhookLimits.MaxIdempotencyKeyLength} characters.");
        }

        return key;
    }

    private static void Add(SqliteCommand command, string name, object? value) =>
        command.Parameters.AddWithValue(name, value ?? DBNull.Value);

    private static string Timestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseTimestamp(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);

    private static bool IsUniqueViolation(SqliteException exception) =>
        exception.SqliteErrorCode == 19;

    private static void RestrictFile(string path)
    {
        if (!OperatingSystem.IsWindows() && File.Exists(path))
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }
}
