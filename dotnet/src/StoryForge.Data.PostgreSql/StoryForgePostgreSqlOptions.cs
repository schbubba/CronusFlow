using System.Net;
using System.Text.RegularExpressions;
using Npgsql;

namespace StoryForge.Data.PostgreSql;

/// <summary>
/// Host-owned PostgreSQL connection configuration. Passwords and connection
/// strings stay internal to the provider assembly and are never written to
/// diagnostics, module contracts or backups.
/// </summary>
public sealed class StoryForgePostgreSqlOptions
{
    private static readonly Regex SafeIdentifier = new(
        "^[A-Za-z_][A-Za-z0-9_]{0,62}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly string _password;

    public StoryForgePostgreSqlOptions(
        string host,
        int port,
        string database,
        string username,
        string password,
        bool requireTls = false,
        string? searchPath = null)
    {
        if (string.IsNullOrWhiteSpace(host)
            || host.Length > 255
            || host.Any(char.IsControl)
            || host.Contains(';', StringComparison.Ordinal)
            || host.Contains('\0'))
        {
            throw new ArgumentException("A bounded host-owned PostgreSQL host is required.", nameof(host));
        }

        if (port is < 1 or > 65535)
        {
            throw new ArgumentOutOfRangeException(nameof(port), "The PostgreSQL port must be between 1 and 65535.");
        }

        if (string.IsNullOrWhiteSpace(database)
            || database.Length > 128
            || database.Any(char.IsControl)
            || database.Contains(';', StringComparison.Ordinal)
            || database.Contains('\0'))
        {
            throw new ArgumentException("A bounded host-owned PostgreSQL database is required.", nameof(database));
        }

        if (string.IsNullOrWhiteSpace(username)
            || username.Length > 128
            || username.Any(char.IsControl)
            || username.Contains(';', StringComparison.Ordinal)
            || username.Contains('\0'))
        {
            throw new ArgumentException("A bounded host-owned PostgreSQL username is required.", nameof(username));
        }

        if (string.IsNullOrEmpty(password)
            || password.Any(char.IsControl)
            || password.Contains('\0'))
        {
            throw new ArgumentException("A host-owned PostgreSQL password is required.", nameof(password));
        }

        if (searchPath is not null && !SafeIdentifier.IsMatch(searchPath))
        {
            throw new ArgumentException("A bounded PostgreSQL schema name is required.", nameof(searchPath));
        }

        Host = host.Trim();
        Port = port;
        Database = database.Trim();
        Username = username.Trim();
        _password = password;
        RequireTls = requireTls;
        SearchPath = searchPath;
    }

    public string Host { get; }

    public int Port { get; }

    public string Database { get; }

    public string Username { get; }

    public bool RequireTls { get; }

    public string? SearchPath { get; }

    public bool IsLocal =>
        Host is "localhost" or "127.0.0.1" or "::1" or "[::1]"
        || (IPAddress.TryParse(Host.Trim('[', ']'), out var address) && IPAddress.IsLoopback(address));

    public override string ToString() =>
        $"postgresql://{Host}:{Port}/{Database}";

    internal string CreateConnectionString()
    {
        var builder = new NpgsqlConnectionStringBuilder
        {
            Host = Host,
            Port = Port,
            Database = Database,
            Username = Username,
            Password = _password,
            ApplicationName = "storyforge",
            Pooling = false,
            Timeout = 5,
            CommandTimeout = 30,
        };
        if (SearchPath is not null)
        {
            builder.SearchPath = SearchPath;
        }

        builder.SslMode = RequireTls ? SslMode.VerifyFull : SslMode.Disable;

        return builder.ConnectionString;
    }
}
