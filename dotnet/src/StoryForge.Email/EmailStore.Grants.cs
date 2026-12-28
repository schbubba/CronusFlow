using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Email;

public sealed partial class EmailStore
{
    public EmailConnectionGrantRecord SetGrant(
        string organizationId,
        string connectionId,
        string projectId,
        IReadOnlyList<string>? operations,
        int? expectedVersion,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        connectionId = RequireId(connectionId, "connectionId");
        projectId = RequireId(projectId, "projectId");
        var normalizedOperations = EmailValidation.NormalizeGrantOperations(operations);
        now = now.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var owner = ReadConnection(connection, transaction, organizationId, connectionId)
                ?? throw new EmailNotFoundException("The email connection was not found.");
            if (owner.Status == EmailConnectionStatuses.Revoked)
            {
                throw new EmailValidationException("A revoked email connection cannot receive project grants.");
            }

            var existing = ReadGrant(connection, transaction, organizationId, connectionId, projectId, includeRevoked: true);
            if (existing is not null && existing.Status == EmailGrantStatuses.Active)
            {
                if (expectedVersion is null || existing.Version != expectedVersion.Value)
                {
                    if (expectedVersion is not null)
                    {
                        throw new EmailVersionConflictException();
                    }

                    throw new EmailVersionConflictException();
                }

                using var update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE email_connection_grants
                    SET operations_json = $operations,
                        version = version + 1,
                        updated_at = $updatedAt
                    WHERE organization_id = $organization
                      AND grant_id = $grantId
                      AND version = $expected;
                    """;
                Add(update, "$operations", JsonSerializer.Serialize(normalizedOperations));
                Add(update, "$updatedAt", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$grantId", existing.GrantId);
                Add(update, "$expected", existing.Version);
                if (update.ExecuteNonQuery() != 1)
                {
                    throw new EmailVersionConflictException();
                }

                var updated = ReadGrantById(connection, transaction, organizationId, existing.GrantId)!;
                transaction.Commit();
                return updated;
            }

            if (existing is not null && expectedVersion is not null
                && existing.Version != expectedVersion.Value)
            {
                throw new EmailVersionConflictException();
            }

            var grantId = EmailIds.NewGrantId();
            var version = existing is null ? 1 : existing.Version + 1;
            using var insert = connection.CreateCommand();
            insert.Transaction = transaction;
            if (existing is null)
            {
                insert.CommandText = """
                    INSERT INTO email_connection_grants (
                        organization_id, grant_id, connection_id, project_id,
                        operations_json, status, version, created_at, updated_at, revoked_at)
                    VALUES (
                        $organization, $grantId, $connection, $project,
                        $operations, 'active', $version, $createdAt, $updatedAt, NULL);
                    """;
                Add(insert, "$createdAt", Timestamp(now));
            }
            else
            {
                insert.CommandText = """
                    UPDATE email_connection_grants
                    SET grant_id = $grantId,
                        operations_json = $operations,
                        status = 'active',
                        version = version + 1,
                        updated_at = $updatedAt,
                        revoked_at = NULL
                    WHERE organization_id = $organization
                      AND grant_id = $oldGrantId;
                    """;
                Add(insert, "$oldGrantId", existing.GrantId);
                Add(insert, "$operations", JsonSerializer.Serialize(normalizedOperations));
                Add(insert, "$updatedAt", Timestamp(now));
                Add(insert, "$grantId", grantId);
                Add(insert, "$organization", organizationId);
                Add(insert, "$connection", connectionId);
                Add(insert, "$project", projectId);
                Add(insert, "$version", version);
                if (insert.ExecuteNonQuery() != 1)
                {
                    throw new EmailVersionConflictException();
                }

                var replaced = ReadGrantById(connection, transaction, organizationId, grantId)!;
                transaction.Commit();
                return replaced;
            }

            Add(insert, "$organization", organizationId);
            Add(insert, "$grantId", grantId);
            Add(insert, "$connection", connectionId);
            Add(insert, "$project", projectId);
            Add(insert, "$operations", JsonSerializer.Serialize(normalizedOperations));
            Add(insert, "$version", version);
            Add(insert, "$updatedAt", Timestamp(now));
            try
            {
                insert.ExecuteNonQuery();
            }
            catch (SqliteException exception) when (IsUniqueViolation(exception))
            {
                throw new EmailConflictException("An active grant already exists for this project.");
            }

            var created = ReadGrantById(connection, transaction, organizationId, grantId)!;
            transaction.Commit();
            return created;
        }
    }

    public EmailConnectionGrantRecord? GetGrant(
        string organizationId,
        string connectionId,
        string projectId,
        bool includeRevoked = false)
    {
        organizationId = RequireOrganization(organizationId);
        connectionId = RequireId(connectionId, "connectionId");
        projectId = RequireId(projectId, "projectId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadGrant(connection, null, organizationId, connectionId, projectId, includeRevoked);
        }
    }

    public IReadOnlyList<EmailConnectionGrantRecord> ListGrants(
        string organizationId,
        string connectionId,
        bool includeRevoked = false)
    {
        organizationId = RequireOrganization(organizationId);
        connectionId = RequireId(connectionId, "connectionId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {GrantColumns}
                FROM email_connection_grants
                WHERE organization_id = $organization
                  AND connection_id = $connection
                  {(includeRevoked ? "" : "AND status = 'active'")}
                ORDER BY updated_at DESC, grant_id;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$connection", connectionId);
            using var reader = command.ExecuteReader();
            var rows = new List<EmailConnectionGrantRecord>();
            while (reader.Read())
            {
                rows.Add(MapGrant(reader));
            }

            return rows;
        }
    }

    public EmailConnectionGrantRecord RevokeGrant(
        string organizationId,
        string connectionId,
        string projectId,
        int expectedVersion,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        connectionId = RequireId(connectionId, "connectionId");
        projectId = RequireId(projectId, "projectId");
        now = now.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var grant = ReadGrant(connection, transaction, organizationId, connectionId, projectId, includeRevoked: true)
                ?? throw new EmailNotFoundException("The email project grant was not found.");
            if (grant.Version != expectedVersion)
            {
                throw new EmailVersionConflictException();
            }

            if (grant.Status == EmailGrantStatuses.Active)
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = """
                    UPDATE email_connection_grants
                    SET status = 'revoked',
                        version = version + 1,
                        updated_at = $updatedAt,
                        revoked_at = $revokedAt
                    WHERE organization_id = $organization
                      AND grant_id = $grantId
                      AND version = $expected;
                    """;
                Add(command, "$updatedAt", Timestamp(now));
                Add(command, "$revokedAt", Timestamp(now));
                Add(command, "$organization", organizationId);
                Add(command, "$grantId", grant.GrantId);
                Add(command, "$expected", expectedVersion);
                if (command.ExecuteNonQuery() != 1)
                {
                    throw new EmailVersionConflictException();
                }
            }

            var updated = ReadGrantById(connection, transaction, organizationId, grant.GrantId)!;
            transaction.Commit();
            return updated;
        }
    }
}
