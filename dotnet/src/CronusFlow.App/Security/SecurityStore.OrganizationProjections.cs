using System.Globalization;
using Microsoft.Data.Sqlite;
using CronusFlow.Organization;

namespace CronusFlow.App.Security;

internal sealed partial class SecurityStore
{
    /// <summary>
    /// Reads the organization projection from app.db without changing the
    /// security schema or any rows. Used by the reconciliation command.
    /// </summary>
    public static IReadOnlyList<OrganizationSecurityProjection> ReadOrganizationProjections(
        string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        var fullPath = Path.GetFullPath(databasePath);
        if (!File.Exists(fullPath))
        {
            throw new FileNotFoundException(
                "The security database was not found.",
                fullPath);
        }

        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = fullPath,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
        connection.Open();
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var info = connection.CreateCommand())
        {
            info.CommandText = "PRAGMA table_info(organizations);";
            using var reader = info.ExecuteReader();
            while (reader.Read())
            {
                columns.Add(reader.GetString(1));
            }
        }

        if (columns.Count == 0)
        {
            throw new InvalidDataException(
                "The security database has no organizations table.");
        }

        foreach (var required in new[] { "organization_id", "name", "status", "created_at", "updated_at" })
        {
            if (!columns.Contains(required))
            {
                throw new InvalidDataException(
                    $"The security organizations table is missing '{required}'.");
            }
        }

        var description = columns.Contains("description") ? "description" : "NULL";
        using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT organization_id, name, {description}, status, created_at, updated_at "
            + "FROM organizations ORDER BY organization_id;";
        using var rows = command.ExecuteReader();
        var result = new List<OrganizationSecurityProjection>();
        while (rows.Read())
        {
            result.Add(new OrganizationSecurityProjection(
                rows.GetString(0),
                rows.GetString(1),
                rows.IsDBNull(2) ? null : rows.GetString(2),
                rows.GetString(3),
                ParseTimestamp(rows.GetString(4)),
                ParseTimestamp(rows.GetString(5))));
        }

        return result;
    }

    private static DateTimeOffset ParseTimestamp(string value)
    {
        try
        {
            return DateTimeOffset.Parse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.RoundtripKind);
        }
        catch (FormatException exception)
        {
            throw new InvalidDataException(
                "The security organizations table contains an invalid timestamp.",
                exception);
        }
    }
}
