using Microsoft.Data.Sqlite;

namespace StoryForge.Email;

/// <summary>Explicit compensating writes used when mandatory audit fails.</summary>
public sealed partial class EmailStore
{
    public void RestoreConnection(EmailConnectionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var delete = connection.CreateCommand())
            {
                delete.Transaction = transaction;
                delete.CommandText = """
                    DELETE FROM email_connections
                    WHERE organization_id = $organization AND connection_id = $connection;
                    """;
                Add(delete, "$organization", record.OrganizationId);
                Add(delete, "$connection", record.ConnectionId);
                delete.ExecuteNonQuery();
            }

            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"""
                INSERT INTO email_connections ({ConnectionColumns})
                VALUES (
                    $organization, $connection, $name, $provider, $status, $config,
                    $secretRef, $scopes, $capabilities, $account, $version,
                    $verifiedAt, $lastVerified, $lastError, $createdAt, $updatedAt, $revokedAt);
                """;
            Add(command, "$organization", record.OrganizationId);
            Add(command, "$connection", record.ConnectionId);
            Add(command, "$name", record.Name);
            Add(command, "$provider", record.ProviderKind);
            Add(command, "$status", record.Status);
            Add(command, "$config", record.ConfigJson);
            Add(command, "$secretRef", record.SecretReference);
            Add(command, "$scopes", record.GrantedScopesJson);
            Add(command, "$capabilities", record.CapabilitiesJson);
            Add(command, "$account", record.AccountLabel);
            Add(command, "$version", record.Version);
            Add(command, "$verifiedAt", record.VerifiedAt is null ? null : Timestamp(record.VerifiedAt.Value));
            Add(command, "$lastVerified", record.LastVerifiedAt is null ? null : Timestamp(record.LastVerifiedAt.Value));
            Add(command, "$lastError", record.LastErrorCode);
            Add(command, "$createdAt", Timestamp(record.CreatedAt));
            Add(command, "$updatedAt", Timestamp(record.UpdatedAt));
            Add(command, "$revokedAt", record.RevokedAt is null ? null : Timestamp(record.RevokedAt.Value));
            command.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    public void DeleteConnectionForRollback(string organizationId, string connectionId)
    {
        organizationId = RequireOrganization(organizationId);
        connectionId = RequireId(connectionId, "connectionId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var grants = connection.CreateCommand())
            {
                grants.Transaction = transaction;
                grants.CommandText = """
                    DELETE FROM email_connection_grants
                    WHERE organization_id = $organization AND connection_id = $connection;
                    """;
                Add(grants, "$organization", organizationId);
                Add(grants, "$connection", connectionId);
                grants.ExecuteNonQuery();
            }

            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                DELETE FROM email_connections
                WHERE organization_id = $organization AND connection_id = $connection;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$connection", connectionId);
            command.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    public void RestoreGrant(EmailConnectionGrantRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var delete = connection.CreateCommand())
            {
                delete.Transaction = transaction;
                delete.CommandText = """
                    DELETE FROM email_connection_grants
                    WHERE organization_id = $organization
                      AND ((connection_id = $connection AND project_id = $project)
                           OR grant_id = $grant);
                    """;
                Add(delete, "$organization", record.OrganizationId);
                Add(delete, "$connection", record.ConnectionId);
                Add(delete, "$project", record.ProjectId);
                Add(delete, "$grant", record.GrantId);
                delete.ExecuteNonQuery();
            }

            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"""
                INSERT INTO email_connection_grants ({GrantColumns})
                VALUES (
                    $organization, $grantId, $connection, $project, $operations,
                    $status, $version, $createdAt, $updatedAt, $revokedAt);
                """;
            Add(command, "$organization", record.OrganizationId);
            Add(command, "$grantId", record.GrantId);
            Add(command, "$connection", record.ConnectionId);
            Add(command, "$project", record.ProjectId);
            Add(command, "$operations", System.Text.Json.JsonSerializer.Serialize(record.Operations));
            Add(command, "$status", record.Status);
            Add(command, "$version", record.Version);
            Add(command, "$createdAt", Timestamp(record.CreatedAt));
            Add(command, "$updatedAt", Timestamp(record.UpdatedAt));
            Add(command, "$revokedAt", record.RevokedAt is null ? null : Timestamp(record.RevokedAt.Value));
            command.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    public void DeleteGrantForRollback(
        string organizationId,
        string connectionId,
        string projectId,
        string? grantId = null)
    {
        organizationId = RequireOrganization(organizationId);
        connectionId = RequireId(connectionId, "connectionId");
        projectId = RequireId(projectId, "projectId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = grantId is null
                ? """
                  DELETE FROM email_connection_grants
                  WHERE organization_id = $organization
                    AND connection_id = $connection AND project_id = $project;
                  """
                : """
                  DELETE FROM email_connection_grants
                  WHERE organization_id = $organization AND grant_id = $grant;
                  """;
            Add(command, "$organization", organizationId);
            Add(command, "$connection", connectionId);
            Add(command, "$project", projectId);
            if (grantId is not null)
            {
                Add(command, "$grant", grantId);
            }

            command.ExecuteNonQuery();
        }
    }
}
