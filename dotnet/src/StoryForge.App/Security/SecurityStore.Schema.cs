using Microsoft.Data.Sqlite;
using StoryForge.Core.Users;

namespace StoryForge.App.Security;

internal sealed partial class SecurityStore
{
    private static readonly Dictionary<string, string[]> CoreRequiredColumns = new(StringComparer.Ordinal)
    {
        ["users"] = ["user_id", "display_name", "status", "created_at", "disabled_at"],
        ["user_preferences"] = ["user_id", "preferences_json", "updated_at"],
        ["owners"] = ["id", "name", "salt", "hash", "created_at", "user_id"],
        ["sessions"] =
        [
            "id_hash", "actor", "scopes", "csrf_hash", "kind", "created_at", "expires_at",
            "revoked_at", "user_id", "organization_id",
        ],
        ["api_tokens"] =
        [
            "token_id", "name", "prefix", "hash", "scopes", "created_at", "expires_at",
            "last_used_at", "revoked_at", "user_id", "organization_id",
        ],
        ["pairing_codes"] =
        [
            "code_hash", "scopes", "device_name", "created_at", "expires_at", "used_at",
            "user_id", "organization_id",
        ],
    };

    private static void ValidateExistingCoreSchema(SqliteConnection connection)
    {
        foreach (var (table, required) in CoreRequiredColumns)
        {
            if (Columns(connection, table).Count > 0)
            {
                RequireColumns(connection, table, required);
            }
        }
    }

    private static void ValidateSchema(SqliteConnection connection)
    {
        RequireColumns(connection, "owners", "user_id");
        foreach (var table in new[] { "sessions", "api_tokens", "pairing_codes" })
        {
            RequireColumns(connection, table, "user_id", "organization_id");
        }

        RequireColumns(connection, "api_tokens", "expires_at", "last_used_at");
    }

    private static void RequireColumns(SqliteConnection connection, string table, params string[] names)
    {
        var existing = Columns(connection, table);
        if (existing.Count == 0)
        {
            throw new InvalidOperationException(
                $"The security database schema is missing table '{table}'; recreate the pre-production database.");
        }

        var missing = names.Where(name => !existing.Contains(name)).ToArray();
        if (missing.Length > 0)
        {
            throw new InvalidOperationException(
                $"The security database schema for table '{table}' is incompatible; missing columns: {string.Join(", ", missing)}. Recreate the pre-production database.");
        }
    }

    private static HashSet<string> Columns(SqliteConnection connection, string table)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info({table})";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            columns.Add(reader.GetString(1));
        }

        return columns;
    }

    /// <summary>Creates the real local user row and links old credentials to it.</summary>
    private static void EnsureLocalOwner(SqliteConnection connection)
    {
        using (var insert = connection.CreateCommand())
        {
            insert.CommandText = """
                INSERT OR IGNORE INTO users (user_id, display_name, status, created_at)
                VALUES ($id, $name, 'active', $created)
                """;
            insert.Parameters.AddWithValue("$id", UserIds.LocalOwner);
            insert.Parameters.AddWithValue("$name", DefaultDisplayName);
            insert.Parameters.AddWithValue("$created", Now());
            insert.ExecuteNonQuery();
        }

        using (var name = connection.CreateCommand())
        {
            name.CommandText = """
                UPDATE users
                SET display_name = (SELECT name FROM owners WHERE id = 1)
                WHERE user_id = $id
                  AND display_name = $default
                  AND EXISTS (SELECT 1 FROM owners WHERE id = 1)
                """;
            name.Parameters.AddWithValue("$id", UserIds.LocalOwner);
            name.Parameters.AddWithValue("$default", DefaultDisplayName);
            name.ExecuteNonQuery();
        }
    }

    private static void BackfillCredentialUsers(SqliteConnection connection)
    {
        foreach (var table in new[] { "owners", "sessions", "api_tokens", "pairing_codes" })
        {
            using var update = connection.CreateCommand();
            update.CommandText = $"""
                UPDATE {table} SET user_id = $id
                WHERE user_id IS NULL OR trim(user_id) = ''
                """;
            update.Parameters.AddWithValue("$id", UserIds.LocalOwner);
            update.ExecuteNonQuery();
        }
    }
}
