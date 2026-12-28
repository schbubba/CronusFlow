using Microsoft.Data.Sqlite;

namespace StoryForge.Email;

public sealed partial class EmailStore
{
    public bool TryGetIdempotency(
        string organizationId,
        string route,
        string idempotencyKey,
        out EmailIdempotencyRecord record,
        DateTimeOffset? now = null)
    {
        organizationId = RequireOrganization(organizationId);
        route = RequireRoute(route);
        idempotencyKey = RequireIdempotencyKey(idempotencyKey);
        var cutoff = (now ?? DateTimeOffset.UtcNow).ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT organization_id, route, idempotency_key, request_fingerprint,
                       response_status, response_content_type, response_location,
                       response_body, resource_id, created_at, expires_at
                FROM email_idempotency
                WHERE organization_id = $organization
                  AND route = $route
                  AND idempotency_key = $key;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$route", route);
            Add(command, "$key", idempotencyKey);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                record = null!;
                return false;
            }

            var expiresAt = ParseTimestamp(reader.GetString(10));
            record = new EmailIdempotencyRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetInt32(4),
                reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                ParseTimestamp(reader.GetString(9)));
            reader.Close();
            if (expiresAt <= cutoff)
            {
                using var delete = connection.CreateCommand();
                delete.CommandText = """
                    DELETE FROM email_idempotency
                    WHERE organization_id = $organization
                      AND route = $route
                      AND idempotency_key = $key;
                    """;
                Add(delete, "$organization", organizationId);
                Add(delete, "$route", route);
                Add(delete, "$key", idempotencyKey);
                delete.ExecuteNonQuery();
                record = null!;
                return false;
            }

            return true;
        }
    }

    public void SaveIdempotency(EmailIdempotencyRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var organizationId = RequireOrganization(record.OrganizationId);
        var route = RequireRoute(record.Route);
        var key = RequireIdempotencyKey(record.IdempotencyKey);
        var fingerprint = record.RequestFingerprint;
        if (string.IsNullOrEmpty(fingerprint) || fingerprint.Length != 64
            || fingerprint.Any(character => !char.IsAsciiHexDigit(character)))
        {
            throw new EmailValidationException("requestFingerprint must be 64 hexadecimal characters.");
        }

        fingerprint = fingerprint.ToLowerInvariant();
        var createdAt = record.CreatedAt.ToUniversalTime();
        var expiresAt = createdAt.AddHours(EmailLimits.IdempotencyRetentionHours);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO email_idempotency (
                    organization_id, route, idempotency_key, request_fingerprint,
                    response_status, response_content_type, response_location,
                    response_body, resource_id, created_at, expires_at)
                VALUES (
                    $organization, $route, $key, $fingerprint,
                    $status, $contentType, $location,
                    $body, $resource, $createdAt, $expiresAt);
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$route", route);
            Add(command, "$key", key);
            Add(command, "$fingerprint", fingerprint);
            Add(command, "$status", record.ResponseStatus);
            Add(command, "$contentType", record.ResponseContentType);
            Add(command, "$location", record.ResponseLocation);
            Add(command, "$body", record.ResponseBody);
            Add(command, "$resource", record.ResourceId);
            Add(command, "$createdAt", Timestamp(createdAt));
            Add(command, "$expiresAt", Timestamp(expiresAt));
            try
            {
                command.ExecuteNonQuery();
            }
            catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
            {
                throw new EmailConflictException(
                    "An idempotency record with this key already exists.");
            }
        }
    }

    /// <summary>Prunes idempotency records for one organization older than cutoff.</summary>
    public int PurgeIdempotencyBefore(string organizationId, DateTimeOffset cutoff)
    {
        organizationId = RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                DELETE FROM email_idempotency
                WHERE organization_id = $organization AND created_at < $cutoff;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$cutoff", Timestamp(cutoff));
            return command.ExecuteNonQuery();
        }
    }

    /// <summary>Prunes idempotency records for every organization older than cutoff.</summary>
    public int PurgeAllIdempotencyBefore(DateTimeOffset cutoff)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM email_idempotency WHERE created_at < $cutoff;";
            Add(command, "$cutoff", Timestamp(cutoff));
            return command.ExecuteNonQuery();
        }
    }
}
