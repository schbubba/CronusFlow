using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using CronusFlow.Core.Artifacts;

namespace CronusFlow.Conductor.Workflows.Runs;

/// <summary>
/// Owns the artifact-family identity and validates the current artifact table
/// shape shared by the run, project, manifest and QA stores. It never alters or
/// rebuilds existing tables; incompatible pre-production databases fail safely.
/// </summary>
public static class ArtifactSchema
{
    /// <summary>
    /// The family id of one step output. The workflow id scopes it, and a
    /// non-empty output slot adds a separate family for a binary output.
    /// </summary>
    public static string FamilyId(string workflowId, string stepId, string? slot = null)
    {
        var baseId = $"{workflowId}:{stepId}";
        if (string.IsNullOrEmpty(slot))
        {
            return ArtifactIds.Validate(baseId, nameof(stepId));
        }

        var candidate = $"{baseId}:{slot}";
        if (candidate.Length > ArtifactIds.MaxLength)
        {
            var suffix = Convert.ToHexString(
                    SHA256.HashData(Encoding.UTF8.GetBytes(slot)))
                .ToLowerInvariant()[..16];
            candidate = $"{baseId}:{suffix}";
        }

        return ArtifactIds.Validate(candidate, nameof(slot));
    }

    /// <summary>
    /// Validates the columns of any existing artifact tables before a store
    /// creates indexes or other schema objects. Incompatible shapes fail closed
    /// with a clear error and without changing the database.
    /// </summary>
    internal static void ValidateExistingColumns(SqliteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        if (TableExists(connection, "run_artifacts"))
        {
            RequireColumns(
                connection,
                "run_artifacts",
                "run_id",
                "step_id",
                "attempt",
                "artifact_id",
                "media_type",
                "relative_path",
                "byte_length",
                "source",
                "created_at",
                "project_id",
                "slot");
        }

        if (TableExists(connection, "project_artifacts"))
        {
            RequireColumns(
                connection,
                "project_artifacts",
                "project_id",
                "organization_id",
                "artifact_id",
                "version",
                "artifact_type",
                "status",
                "content_hash",
                "run_id",
                "step_id",
                "attempt",
                "created_at",
                "slot",
                "producer_kind",
                "report_generation_id",
                "media_type",
                "byte_length",
                "relative_path",
                "file_name");
        }
    }

    /// <summary>
    /// Validates any existing artifact tables against the current model shape.
    /// Missing or older shapes fail closed without changing the database.
    /// </summary>
    public static void ValidateSchema(SqliteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ValidateExistingColumns(connection);
        if (TableExists(connection, "project_artifacts"))
        {
            foreach (var index in new[]
                     {
                         "project_artifacts_owner_version",
                         "project_artifacts_project_family",
                         "project_artifacts_organization_family",
                     })
            {
                RequireIndex(connection, index);
            }
        }
    }

    private static void RequireColumns(SqliteConnection connection, string table, params string[] expected)
    {
        var actual = Columns(connection, table);
        var missing = expected.Where(column => !actual.Contains(column)).ToArray();
        if (missing.Length > 0)
        {
            throw new InvalidOperationException(
                $"The artifact table '{table}' has an incompatible schema; missing columns: {string.Join(", ", missing)}. Recreate the pre-production database.");
        }
    }

    private static void RequireIndex(SqliteConnection connection, string index)
    {
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = $name;";
        command.Parameters.AddWithValue("$name", index);
        if (Convert.ToInt32(command.ExecuteScalar()) == 0)
        {
            throw new InvalidOperationException(
                $"The artifact table schema is incompatible; missing index: {index}. Recreate the pre-production database.");
        }
    }

    private static HashSet<string> Columns(SqliteConnection connection, string table)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info({table});";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            columns.Add(reader.GetString(1));
        }

        return columns;
    }

    private static bool TableExists(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name;";
        command.Parameters.AddWithValue("$name", table);
        return Convert.ToInt32(command.ExecuteScalar()) > 0;
    }
}
