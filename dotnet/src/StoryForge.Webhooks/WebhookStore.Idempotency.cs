using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Webhooks;

public sealed partial class WebhookStore
{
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
}
