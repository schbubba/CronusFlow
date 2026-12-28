using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Webhooks;

public sealed partial class WebhookStore
{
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
}
