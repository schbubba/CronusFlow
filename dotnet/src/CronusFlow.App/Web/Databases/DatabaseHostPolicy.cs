using System.Net;
using System.Text.Json;
using CronusFlow.Core.Compatibility;
using CronusFlow.Databases;

namespace CronusFlow.App.Web.Databases;

internal sealed record DatabaseSqliteTarget(
    string TargetId,
    string OrganizationId,
    string RootPath);

internal sealed record DatabaseNetworkTarget(
    string Engine,
    string Host,
    int Port,
    IReadOnlyList<string> AllowedAddresses,
    bool AllowPrivateNetwork,
    IReadOnlyList<string> AllowedPrivateCidrs);

/// <summary>
/// Host-operator database policy. Organization users select only approved
/// targets; they never add a SQLite root, network target, private range or
/// certificate override.
/// </summary>
internal sealed class DatabaseHostPolicy
{
    public const string EnvironmentVariable = "CRONUSFLOW_DATABASE_POLICY";

    public static readonly DatabaseHostPolicy Empty = new([], []);

    public DatabaseHostPolicy(
        IReadOnlyList<DatabaseSqliteTarget> sqliteTargets,
        IReadOnlyList<DatabaseNetworkTarget> networkTargets)
    {
        ArgumentNullException.ThrowIfNull(sqliteTargets);
        ArgumentNullException.ThrowIfNull(networkTargets);
        SqliteTargets = sqliteTargets;
        NetworkTargets = networkTargets;
    }

    public IReadOnlyList<DatabaseSqliteTarget> SqliteTargets { get; }

    public IReadOnlyList<DatabaseNetworkTarget> NetworkTargets { get; }

    public static DatabaseHostPolicy FromEnvironment(string? dataDirectory = null)
    {
        var raw = BrandEnvironment.Get(EnvironmentVariable);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return Empty;
        }

        try
        {
            using var document = JsonDocument.Parse(raw);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return Empty;
            }

            var sqliteTargets = new List<DatabaseSqliteTarget>();
            if (root.TryGetProperty("sqliteTargets", out var sqliteElement)
                && sqliteElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in sqliteElement.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var targetId = GetString(item, "targetId");
                    var organizationId = GetString(item, "organizationId");
                    var rootPath = GetString(item, "rootPath");
                    if (string.IsNullOrWhiteSpace(targetId)
                        || string.IsNullOrWhiteSpace(organizationId)
                        || string.IsNullOrWhiteSpace(rootPath))
                    {
                        continue;
                    }

                    if (!Path.IsPathRooted(rootPath) && !string.IsNullOrWhiteSpace(dataDirectory))
                    {
                        rootPath = Path.GetFullPath(Path.Combine(dataDirectory, rootPath));
                    }

                    sqliteTargets.Add(new DatabaseSqliteTarget(targetId, organizationId, Path.GetFullPath(rootPath)));
                }
            }

            var networkTargets = new List<DatabaseNetworkTarget>();
            if (root.TryGetProperty("networkTargets", out var networkElement)
                && networkElement.ValueKind == JsonValueKind.Array)
            {
                foreach (var item in networkElement.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object)
                    {
                        continue;
                    }

                    var engine = GetString(item, "engine")?.ToLowerInvariant() ?? string.Empty;
                    var host = GetString(item, "host")?.Trim().ToLowerInvariant() ?? string.Empty;
                    var port = item.TryGetProperty("port", out var portElement)
                        && portElement.TryGetInt32(out var parsedPort)
                        ? parsedPort
                        : 0;
                    var allowPrivate = item.TryGetProperty("allowPrivateNetwork", out var privateElement)
                        && privateElement.ValueKind == JsonValueKind.True;
                    var addresses = GetStringArray(item, "allowedAddresses");
                    var privateCidrs = GetStringArray(item, "allowedPrivateCidrs");
                    if (!DatabaseEngines.IsNetwork(engine)
                        || !DatabaseConnectionConfig.IsValidHost(host, allowIp: true)
                        || host.Contains('*')
                        || port is < 1 or > 65535
                        || addresses.Count == 0
                        || addresses.Any(address => !IPAddress.TryParse(address, out _))
                        || privateCidrs.Any(cidr => !DatabaseAddressClassifier.TryParseCidr(cidr, out _)))
                    {
                        continue;
                    }

                    networkTargets.Add(new DatabaseNetworkTarget(
                        engine,
                        host,
                        port,
                        addresses,
                        allowPrivate,
                        privateCidrs));
                }
            }

            return new DatabaseHostPolicy(sqliteTargets, networkTargets);
        }
        catch (JsonException)
        {
            return Empty;
        }
    }

    private static string? GetString(JsonElement body, string name) =>
        body.TryGetProperty(name, out var element) && element.ValueKind == JsonValueKind.String
            ? element.GetString()
            : null;

    private static List<string> GetStringArray(JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out var element) || element.ValueKind != JsonValueKind.Array)
        {
            return [];
        }

        return element.EnumerateArray()
            .Where(item => item.ValueKind == JsonValueKind.String)
            .Select(item => item.GetString() ?? string.Empty)
            .Where(value => value.Length > 0)
            .ToList();
    }
}
