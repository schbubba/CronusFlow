using Microsoft.Data.SqlClient;

namespace CronusFlow.Organization.Data.SqlServer;

/// <summary>
/// Host-owned SQL Server connection configuration. Passwords and connection
/// strings stay internal to the provider assembly and are never written to
/// diagnostics, module contracts or backups.
/// </summary>
public sealed class OrganizationSqlServerOptions
{
    private readonly string _password;

    public OrganizationSqlServerOptions(
        string host,
        int port,
        string database,
        string username,
        string password,
        bool encrypt = true,
        bool trustServerCertificate = false)
    {
        if (string.IsNullOrWhiteSpace(host)
            || host.Length > 255
            || host.Any(char.IsControl)
            || host.Contains(';', StringComparison.Ordinal)
            || host.Contains('\0'))
        {
            throw new ArgumentException("A bounded host-owned SQL Server host is required.", nameof(host));
        }

        if (port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(
                nameof(port),
                "The SQL Server port must be between 1 and 65535.");
        }

        if (string.IsNullOrWhiteSpace(database)
            || database.Length > 128
            || database.Any(char.IsControl)
            || database.Contains(';', StringComparison.Ordinal)
            || database.Contains('\0'))
        {
            throw new ArgumentException("A bounded host-owned SQL Server database is required.", nameof(database));
        }

        if (string.IsNullOrWhiteSpace(username)
            || username.Length > 128
            || username.Any(char.IsControl)
            || username.Contains(';', StringComparison.Ordinal)
            || username.Contains('\0'))
        {
            throw new ArgumentException("A bounded host-owned SQL Server username is required.", nameof(username));
        }

        if (string.IsNullOrEmpty(password)
            || password.Any(char.IsControl)
            || password.Contains('\0'))
        {
            throw new ArgumentException("A host-owned SQL Server password is required.", nameof(password));
        }

        if (trustServerCertificate && !encrypt)
        {
            throw new ArgumentException(
                "TrustServerCertificate requires encryption to be enabled.",
                nameof(trustServerCertificate));
        }

        Host = host.Trim();
        Port = port;
        Database = database.Trim();
        Username = username.Trim();
        _password = password;
        Encrypt = encrypt;
        TrustServerCertificate = trustServerCertificate;
    }

    public string Host { get; }

    public int Port { get; }

    public string Database { get; }

    public string Username { get; }

    public bool Encrypt { get; }

    public bool TrustServerCertificate { get; }

    public override string ToString() => $"sqlserver://{Host}:{Port}/{Database}";

    internal string CreateConnectionString(string? databaseOverride = null)
    {
        var builder = new SqlConnectionStringBuilder
        {
            DataSource = Port == 1433 ? Host : $"{Host},{Port}",
            InitialCatalog = databaseOverride ?? Database,
            UserID = Username,
            Password = _password,
            ApplicationName = "cronusflow-organization",
            Pooling = false,
            ConnectTimeout = 5,
            CommandTimeout = 30,
            Encrypt = Encrypt,
            TrustServerCertificate = TrustServerCertificate,
        };
        return builder.ConnectionString;
    }
}
