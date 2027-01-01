using Microsoft.Data.SqlClient;

namespace StoryForge.RawStore.SqlServer;

/// <summary>
/// Host-owned SQL Server endpoint. Passwords stay inside the provider and are
/// never written to diagnostics, contracts or logs.
/// </summary>
public sealed class RawStoreSqlServerEndpoint
{
    private readonly string _password;

    public RawStoreSqlServerEndpoint(
        string host,
        int port,
        string database,
        string username,
        string password,
        bool encrypt = true,
        bool trustServerCertificate = false,
        bool pooling = false)
    {
        if (string.IsNullOrWhiteSpace(host)
            || host.Length > 255
            || host.Any(char.IsControl)
            || host.Contains(';', StringComparison.Ordinal)
            || host.Contains('\0'))
        {
            throw new ArgumentException(
                "A bounded host-owned SQL Server host is required.",
                nameof(host));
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
            throw new ArgumentException(
                "A bounded host-owned SQL Server database is required.",
                nameof(database));
        }

        if (string.IsNullOrWhiteSpace(username)
            || username.Length > 128
            || username.Any(char.IsControl)
            || username.Contains(';', StringComparison.Ordinal)
            || username.Contains('\0'))
        {
            throw new ArgumentException(
                "A bounded host-owned SQL Server username is required.",
                nameof(username));
        }

        if (string.IsNullOrEmpty(password)
            || password.Any(char.IsControl)
            || password.Contains('\0'))
        {
            throw new ArgumentException(
                "A host-owned SQL Server password is required.",
                nameof(password));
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
        Pooling = pooling;
    }

    public string Host { get; }

    public int Port { get; }

    public string Database { get; }

    public string Username { get; }

    public bool Encrypt { get; }

    public bool TrustServerCertificate { get; }

    public bool Pooling { get; }

    public override string ToString() => $"{Host}:{Port}/{Database}";

    internal string CreateConnectionString(string? databaseOverride = null)
    {
        var builder = new SqlConnectionStringBuilder
        {
            DataSource = Port == 1433 ? Host : $"{Host},{Port}",
            InitialCatalog = databaseOverride ?? Database,
            UserID = Username,
            Password = _password,
            ApplicationName = "storyforge-raw-store",
            Pooling = Pooling,
            ConnectTimeout = 5,
            CommandTimeout = 60,
            Encrypt = Encrypt,
            TrustServerCertificate = TrustServerCertificate,
        };
        return builder.ConnectionString;
    }
}

/// <summary>
/// Separate platform-identity and tenant-data SQL Server databases. The two
/// databases must be distinct, and neither can be the SQL Server system master
/// database.
/// </summary>
public sealed class RawStoreSqlServerOptions
{
    public RawStoreSqlServerOptions(
        RawStoreSqlServerEndpoint platform,
        RawStoreSqlServerEndpoint tenant)
    {
        ArgumentNullException.ThrowIfNull(platform);
        ArgumentNullException.ThrowIfNull(tenant);
        if (string.Equals(platform.Database, "master", StringComparison.OrdinalIgnoreCase)
            || string.Equals(tenant.Database, "master", StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException("The raw store cannot use the master database.");
        }

        if (string.Equals(
                platform.Database,
                tenant.Database,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "Platform identity and tenant data must use separate databases.");
        }

        Platform = platform;
        Tenant = tenant;
    }

    public RawStoreSqlServerEndpoint Platform { get; }

    public RawStoreSqlServerEndpoint Tenant { get; }

    public override string ToString() =>
        $"platform={Platform};tenant={Tenant}";
}

/// <summary>Fail-closed schema or permission error with a stable code.</summary>
public sealed class RawStoreSchemaException : Exception
{
    public RawStoreSchemaException(string message, string code, Exception? inner = null)
        : base(message, inner)
    {
        Code = code;
    }

    public string Code { get; }
}

public sealed record RawStoreSchemaValidation(bool Valid, string Reason);

public sealed record RawStoreSchemaInitializationResult(string Kind, string PlatformDatabase, string TenantDatabase);
