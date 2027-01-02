using Microsoft.Data.Sqlite;

namespace CronusFlow.App.Web.Connections;

internal sealed partial class ConnectionStore
{
    private static void EnsureDefaultAllowed(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string projectId,
        string connectionId,
        string serviceKind)
    {
        string? actualKind = null;
        string? status = null;
        using (var find = connection.CreateCommand())
        {
            find.Transaction = transaction;
            find.CommandText = """
                SELECT service_kind, status FROM service_connections
                WHERE connection_id = $id
                """;
            Add(find, "$id", connectionId);
            using var reader = find.ExecuteReader();
            if (reader.Read())
            {
                actualKind = reader.GetString(0);
                status = reader.GetString(1);
            }
        }

        if (actualKind is null)
        {
            throw new ConnectionException(
                404,
                $"Connection '{connectionId}' was not found.");
        }

        if (!string.Equals(actualKind, serviceKind, StringComparison.Ordinal))
        {
            throw new ConnectionException(
                400,
                $"Connection '{connectionId}' has service kind '{actualKind}', not '{serviceKind}'.");
        }

        if (!string.Equals(status, "active", StringComparison.Ordinal))
        {
            throw new ConnectionException(
                400,
                $"Connection '{connectionId}' is disabled.");
        }

        using var grant = connection.CreateCommand();
        grant.Transaction = transaction;
        grant.CommandText = """
            SELECT COUNT(*) FROM project_connection_grants
            WHERE project_id = $project AND connection_id = $connection
                AND service_kind = $kind AND revoked_at IS NULL
            """;
        Add(grant, "$project", projectId);
        Add(grant, "$connection", connectionId);
        Add(grant, "$kind", serviceKind);
        if (Convert.ToInt64(grant.ExecuteScalar()) == 0)
        {
            throw new ConnectionException(
                400,
                $"Project '{projectId}' has no active grant for connection '{connectionId}'.");
        }
    }

    private static void ClearConnectionDefaults(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string connectionId)
    {
        using var clear = connection.CreateCommand();
        clear.Transaction = transaction;
        clear.CommandText = """
            DELETE FROM project_connection_defaults WHERE connection_id = $id
            """;
        Add(clear, "$id", connectionId);
        clear.ExecuteNonQuery();
    }

    private static void RevokeConnectionGrants(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string connectionId,
        DateTimeOffset now)
    {
        using var revoke = connection.CreateCommand();
        revoke.Transaction = transaction;
        revoke.CommandText = """
            UPDATE project_connection_grants SET revoked_at = $now
            WHERE connection_id = $id AND revoked_at IS NULL
            """;
        Add(revoke, "$now", now);
        Add(revoke, "$id", connectionId);
        revoke.ExecuteNonQuery();
        ClearConnectionDefaults(connection, transaction, connectionId);
    }

    private static void AddConnection(SqliteCommand command, ConnectionRecord record)
    {
        Add(command, "$id", record.ConnectionId);
        Add(command, "$owner", record.OwnerUserId);
        Add(command, "$kind", record.ServiceKind);
        Add(command, "$label", record.Label);
        Add(command, "$account", record.AccountLabel);
        Add(command, "$auth", record.AuthScheme);
        Add(command, "$config", record.PublicConfigJson);
        Add(command, "$secret_ref", record.SecretRef);
        Add(command, "$status", record.Status);
        Add(command, "$created", record.CreatedAt);
        Add(command, "$updated", record.UpdatedAt);
        Add(command, "$verified", record.VerifiedAt);
        Add(command, "$verification", record.VerificationJson);
    }

    private static readonly Dictionary<string, string[]> RequiredColumns = new(StringComparer.Ordinal)
    {
        ["service_connections"] =
        [
            "connection_id", "owner_user_id", "service_kind", "label", "account_label",
            "auth_scheme", "public_config_json", "secret_ref", "status", "created_at",
            "updated_at", "verified_at", "verification_json",
        ],
        ["project_connection_grants"] =
        [
            "grant_id", "project_id", "connection_id", "service_kind", "operations_json",
            "granted_by_user_id", "created_at", "revoked_at",
        ],
        ["project_connection_defaults"] =
        [
            "project_id", "service_kind", "connection_id",
        ],
    };

    private static void ValidateExistingSchema(SqliteConnection connection)
    {
        foreach (var (table, required) in RequiredColumns)
        {
            var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var info = connection.CreateCommand())
            {
                info.CommandText = $"PRAGMA table_info({table})";
                using var reader = info.ExecuteReader();
                while (reader.Read())
                {
                    existing.Add(reader.GetString(1));
                }
            }

            if (existing.Count == 0)
            {
                continue;
            }

            var missing = required.Where(column => !existing.Contains(column)).ToArray();
            if (missing.Length > 0)
            {
                throw new InvalidOperationException(
                    $"The database schema for table '{table}' is incompatible; missing columns: {string.Join(", ", missing)}. Recreate the pre-production database.");
            }
        }
    }
}
