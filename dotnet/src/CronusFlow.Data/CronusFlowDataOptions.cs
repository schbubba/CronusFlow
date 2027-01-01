using Microsoft.Data.Sqlite;

namespace CronusFlow.Data;

public enum CronusFlowDataProvider
{
    Sqlite = 1,
    PostgreSql = 2,
    SqlServer = 3,
}

/// <summary>Host-owned data directory and provider selection. No user connection strings.</summary>
public sealed record CronusFlowDataOptions
{
    public CronusFlowDataOptions(CronusFlowDataProvider provider, string dataDirectory)
    {
        if (provider != CronusFlowDataProvider.Sqlite)
        {
            throw new NotSupportedException(
                "This options type carries only the default SQLite file path. Use the optional PostgreSQL provider options for PostgreSQL.");
        }

        if (string.IsNullOrWhiteSpace(dataDirectory)
            || dataDirectory.Any(char.IsControl)
            || dataDirectory.Contains('\0'))
        {
            throw new ArgumentException("A non-empty host-owned data directory is required.", nameof(dataDirectory));
        }

        Provider = provider;
        DataDirectory = Path.GetFullPath(dataDirectory);
    }

    public CronusFlowDataProvider Provider { get; }

    public string DataDirectory { get; }
}

/// <summary>Builds SQLite connections only from a host-owned file path.</summary>
public sealed class CronusFlowSqliteConnectionFactory
{
    public string CreateConnectionString(string databasePath)
    {
        ValidateDatabasePath(databasePath);
        return BuildBuilder(databasePath).ToString();
    }

    public SqliteConnection Create(string databasePath)
    {
        ValidateDatabasePath(databasePath);
        var connection = new SqliteConnection(BuildBuilder(databasePath).ToString());
        return connection;
    }

    public SqliteConnection Open(string databasePath)
    {
        var connection = Create(databasePath);
        try
        {
            connection.Open();
            ApplyPragmas(connection);
            CronusFlowFilePermissions.RestrictOwnerOnly(databasePath);
            return connection;
        }
        catch
        {
            connection.Dispose();
            throw;
        }
    }

    public static void ApplyPragmas(SqliteConnection connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        using var command = connection.CreateCommand();
        command.CommandText =
            "PRAGMA journal_mode=WAL; PRAGMA busy_timeout=5000; PRAGMA foreign_keys=ON;";
        command.ExecuteNonQuery();
    }

    private static SqliteConnectionStringBuilder BuildBuilder(string databasePath) =>
        new()
        {
            DataSource = Path.GetFullPath(databasePath),
            Mode = SqliteOpenMode.ReadWriteCreate,
            Pooling = false,
            ForeignKeys = true,
            DefaultTimeout = 5,
        };

    internal static void ValidateDatabasePath(string? databasePath)
    {
        if (string.IsNullOrWhiteSpace(databasePath)
            || databasePath.Any(char.IsControl)
            || databasePath.Contains('\0')
            || databasePath.Equals(":memory:", StringComparison.OrdinalIgnoreCase)
            || databasePath.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
            || databasePath.Contains(';'))
        {
            throw new ArgumentException("A host-owned SQLite file path is required.", nameof(databasePath));
        }
    }
}

public sealed class CronusFlowSqlitePragmaInterceptor : Microsoft.EntityFrameworkCore.Diagnostics.DbConnectionInterceptor
{
    public override void ConnectionOpened(
        System.Data.Common.DbConnection connection,
        Microsoft.EntityFrameworkCore.Diagnostics.ConnectionEndEventData eventData)
    {
        if (connection is SqliteConnection sqlite)
        {
            CronusFlowSqliteConnectionFactory.ApplyPragmas(sqlite);
        }
    }

    public override Task ConnectionOpenedAsync(
        System.Data.Common.DbConnection connection,
        Microsoft.EntityFrameworkCore.Diagnostics.ConnectionEndEventData eventData,
        CancellationToken cancellationToken = default)
    {
        if (connection is SqliteConnection sqlite)
        {
            CronusFlowSqliteConnectionFactory.ApplyPragmas(sqlite);
        }

        return Task.CompletedTask;
    }
}

internal static class CronusFlowFilePermissions
{
    internal static void RestrictOwnerOnly(string? path)
    {
        if (string.IsNullOrEmpty(path) || !File.Exists(path))
        {
            return;
        }

        try
        {
            if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
        }
        catch
        {
            // The host also restricts its data directory; best effort here.
        }
    }
}
