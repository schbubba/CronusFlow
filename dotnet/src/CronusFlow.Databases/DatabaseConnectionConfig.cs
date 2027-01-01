using System.Net;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace CronusFlow.Databases;

/// <summary>Closed, engine-specific non-secret connection configuration.</summary>
public sealed record DatabaseConnectionConfig(
    string Engine,
    string? TargetId,
    string? File,
    IReadOnlyList<string> AllowedTables,
    string? Host,
    int? Port,
    string? Database,
    string? Username,
    string? TlsServerName,
    IReadOnlyList<string> AllowedSchemas,
    IReadOnlyList<string> AllowedRelations)
{
    [JsonIgnore]
    public bool IsSqlite => string.Equals(Engine, DatabaseEngines.Sqlite, StringComparison.Ordinal);

    [JsonIgnore]
    public bool IsNetwork => DatabaseEngines.IsNetwork(Engine);

    [JsonIgnore]
    public string CanonicalJson => IsSqlite
        ? JsonSerializer.Serialize(
            new
            {
                engine = DatabaseEngines.Sqlite,
                targetId = TargetId,
                file = File,
                allowedTables = AllowedTables,
            },
            DatabaseJson.Options)
        : JsonSerializer.Serialize(
            new
            {
                engine = Engine,
                host = Host,
                port = Port,
                database = Database,
                username = Username,
                tlsServerName = TlsServerName,
                allowedSchemas = AllowedSchemas,
                allowedRelations = AllowedRelations,
            },
            DatabaseJson.Options);

    public static DatabaseConnectionConfig Parse(string json)
    {
        JsonElement element;
        try
        {
            using var document = JsonDocument.Parse(json);
            element = document.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new DatabaseValidationException("config must be a JSON object.");
        }

        return FromJson(element, null);
    }

    public static DatabaseConnectionConfig FromJson(JsonElement config, string? engineOverride)
    {
        if (config.ValueKind != JsonValueKind.Object)
        {
            throw new DatabaseValidationException("config must be a JSON object.");
        }

        string? engine = null;
        if (config.TryGetProperty("engine", out var engineElement))
        {
            if (engineElement.ValueKind != JsonValueKind.String)
            {
                throw new DatabaseValidationException("engine must be a string.");
            }

            engine = engineElement.GetString()?.Trim().ToLowerInvariant();
        }

        engine ??= engineOverride?.Trim().ToLowerInvariant();
        if (!DatabaseEngines.IsValid(engine))
        {
            throw new DatabaseValidationException(
                "engine must be sqlite, postgresql or sqlserver.",
                DatabaseErrorCodes.UnsupportedEngine);
        }

        if (engineOverride is not null
            && !string.Equals(engine, engineOverride, StringComparison.Ordinal))
        {
            throw new DatabaseValidationException("engine is immutable after creation.");
        }

        if (engine == DatabaseEngines.Sqlite)
        {
            RejectUnknown(config, "engine", "targetId", "file", "allowedTables");
            return new DatabaseConnectionConfig(
                engine,
                RequiredSafeId(config, "targetId"),
                RequiredRelativeFilePath(config),
                RequiredMainTables(config),
                null,
                null,
                null,
                null,
                null,
                [],
                []);
        }

        RejectUnknown(
            config,
            "engine",
            "host",
            "port",
            "database",
            "username",
            "tlsServerName",
            "allowedSchemas",
            "allowedRelations");
        RejectForbiddenTlsFields(config);
        var host = RequiredHost(config, "host");
        var defaultPort = engine == DatabaseEngines.PostgreSql ? 5432 : 1433;
        var port = OptionalInt(config, "port") ?? defaultPort;
        if (port is < 1 or > 65535)
        {
            throw new DatabaseValidationException("port must be between 1 and 65535.");
        }

        var database = RequiredToken(config, "database", 128);
        var username = RequiredToken(config, "username", 128);
        var tlsServerName = OptionalHost(config, "tlsServerName");
        var schemas = RequiredNames(config, "allowedSchemas", 50, allowQualified: false);
        var relations = RequiredNames(config, "allowedRelations", DatabaseLimits.MaxAllowedTableCount, allowQualified: true);
        foreach (var relation in relations)
        {
            var schema = relation.Split('.', 2)[0];
            if (!schemas.Contains(schema, StringComparer.OrdinalIgnoreCase))
            {
                throw new DatabaseValidationException(
                    "Each allowed relation must belong to an allowed schema.");
            }
        }

        return new DatabaseConnectionConfig(
            engine!,
            null,
            null,
            [],
            host,
            port,
            database,
            username,
            tlsServerName,
            schemas,
            relations);
    }

    public static void ValidateSqliteFileSyntax(string? file)
    {
        if (string.IsNullOrWhiteSpace(file)
            || file.Length > 512
            || file.Contains('\0')
            || file.Contains('\\')
            || file.Contains(':')
            || file.StartsWith('/')
            || Path.IsPathRooted(file)
            || file.Split('/').Any(segment => segment is "" or "." or "..")
            || file.Any(character => char.IsControl(character)))
        {
            throw new DatabaseValidationException(
                "file must be a relative path under an operator-approved SQLite target.",
                DatabaseErrorCodes.PathBlocked);
        }

        var extension = Path.GetExtension(file).ToLowerInvariant();
        if (extension is not (".db" or ".sqlite" or ".sqlite3"))
        {
            throw new DatabaseValidationException(
                "SQLite file extension must be .db, .sqlite or .sqlite3.",
                DatabaseErrorCodes.PathBlocked);
        }

        var segments = file.Split('/');
        foreach (var segment in segments)
        {
            if (IsReservedWindowsName(segment))
            {
                throw new DatabaseValidationException(
                    "SQLite file path contains a reserved device name.",
                    DatabaseErrorCodes.PathBlocked);
            }
        }

        var baseName = segments[^1];
        if (InternalDatabaseNames.Contains(baseName))
        {
            throw new DatabaseValidationException(
                "CronusFlow internal databases are not valid SQLite sources.",
                DatabaseErrorCodes.PathBlocked);
        }
    }

    public static IReadOnlySet<string> InternalDatabaseNames { get; } = new HashSet<string>(
        [
            "app.db",
            "runs.db",
            "reporting.db",
            "operations.db",
            "calendar.db",
            "webhooks.db",
            "audit.db",
            "inference.db",
            "rate-limits.db",
            "databases.db",
        ],
        StringComparer.OrdinalIgnoreCase);

    private static void RejectForbiddenTlsFields(JsonElement config)
    {
        foreach (var forbidden in new[]
                 {
                     "sslmode",
                     "sslMode",
                     "trustServerCertificate",
                     "encrypt",
                     "allowPrivateNetwork",
                     "connectionString",
                     "options",
                     "redirect",
                 })
        {
            if (config.TryGetProperty(forbidden, out _))
            {
                throw new DatabaseValidationException(
                    $"Request field '{forbidden}' is not allowed.");
            }
        }
    }

    private static void RejectUnknown(JsonElement config, params string[] allowed)
    {
        foreach (var property in config.EnumerateObject())
        {
            if (!allowed.Contains(property.Name, StringComparer.Ordinal))
            {
                throw new DatabaseValidationException(
                    $"Request field '{property.Name}' is not allowed.");
            }
        }
    }

    private static string RequiredSafeId(JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out var element)
            || element.ValueKind != JsonValueKind.String)
        {
            throw new DatabaseValidationException($"{name} must be a string.");
        }

        var value = element.GetString() ?? string.Empty;
        if (!DatabaseIds.IsSafeId(value))
        {
            throw new DatabaseValidationException($"{name} must be a bounded safe identifier.");
        }

        return value;
    }

    private static string RequiredRelativeFilePath(JsonElement body)
    {
        if (!body.TryGetProperty("file", out var element)
            || element.ValueKind != JsonValueKind.String)
        {
            throw new DatabaseValidationException("file must be a string.");
        }

        var file = element.GetString() ?? string.Empty;
        ValidateSqliteFileSyntax(file);
        return file;
    }

    private static IReadOnlyList<string> RequiredMainTables(JsonElement body)
    {
        var tables = RequiredStringArray(body, "allowedTables", DatabaseLimits.MaxAllowedTableCount);
        var normalized = new List<string>();
        foreach (var value in tables)
        {
            var table = value.Trim().ToLowerInvariant();
            if (!Regex.IsMatch(table, "^main\\.[a-z_][a-z0-9_]{0,63}$"))
            {
                throw new DatabaseValidationException(
                    "allowedTables entries must use explicit main.<table-or-view> names without wildcards.");
            }

            if (!normalized.Contains(table, StringComparer.Ordinal))
            {
                normalized.Add(table);
            }
        }

        if (normalized.Count == 0)
        {
            throw new DatabaseValidationException("allowedTables must contain at least one relation.");
        }

        return normalized;
    }

    private static string RequiredHost(JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out var element)
            || element.ValueKind != JsonValueKind.String)
        {
            throw new DatabaseValidationException($"{name} must be a string.");
        }

        var host = (element.GetString() ?? string.Empty).Trim();
        if (!IsValidHost(host, allowIp: true))
        {
            throw new DatabaseValidationException(
                $"{name} must be an explicit hostname or IP address without wildcard, scheme or userinfo.");
        }

        return host.ToLowerInvariant();
    }

    private static string? OptionalHost(JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out var element)
            || element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (element.ValueKind != JsonValueKind.String)
        {
            throw new DatabaseValidationException($"{name} must be a string.");
        }

        var host = (element.GetString() ?? string.Empty).Trim();
        if (!IsValidHost(host, allowIp: false))
        {
            throw new DatabaseValidationException(
                $"{name} must be a hostname without wildcard, scheme or userinfo.");
        }

        return host.ToLowerInvariant();
    }

    public static bool IsValidHost(string? host, bool allowIp)
    {
        if (string.IsNullOrWhiteSpace(host) || host.Length > 253)
        {
            return false;
        }

        var value = host.Trim().TrimEnd('.');
        if (value.Length == 0
            || value.Contains('*')
            || value.Contains('/')
            || value.Contains('@')
            || value.Contains(':')
            || value.Contains(' ')
            || value.StartsWith('-')
            || value.EndsWith('-'))
        {
            return false;
        }

        if (IPAddress.TryParse(value.Trim('[', ']'), out _))
        {
            return allowIp;
        }

        var labels = value.Split('.');
        return labels.All(label =>
            label.Length is >= 1 and <= 63
            && Regex.IsMatch(label, "^[a-zA-Z0-9]([a-zA-Z0-9-]*[a-zA-Z0-9])?$"));
    }

    private static string RequiredToken(JsonElement body, string name, int maxLength)
    {
        if (!body.TryGetProperty(name, out var element)
            || element.ValueKind != JsonValueKind.String)
        {
            throw new DatabaseValidationException($"{name} must be a string.");
        }

        var value = element.GetString() ?? string.Empty;
        if (value.Length is 0 || value.Length > maxLength
            || value.Any(character => char.IsControl(character) || character is '/' or '\\' or '?' or '#'))
        {
            throw new DatabaseValidationException(
                $"{name} must be a bounded value without control characters, path separators, query or fragment.");
        }

        return value;
    }

    private static IReadOnlyList<string> RequiredNames(
        JsonElement body,
        string name,
        int maxCount,
        bool allowQualified)
    {
        var values = RequiredStringArray(body, name, maxCount);
        var normalized = new List<string>();
        var pattern = allowQualified
            ? "^[a-zA-Z_][a-zA-Z0-9_]{0,63}(\\.[a-zA-Z_][a-zA-Z0-9_]{0,63})?$"
            : "^[a-zA-Z_][a-zA-Z0-9_]{0,63}$";
        foreach (var raw in values)
        {
            var value = raw.Trim();
            if (!Regex.IsMatch(value, pattern))
            {
                throw new DatabaseValidationException(
                    $"{name} entries must be explicit identifier names without wildcards.");
            }

            if (!normalized.Contains(value, StringComparer.OrdinalIgnoreCase))
            {
                normalized.Add(value);
            }
        }

        if (normalized.Count == 0)
        {
            throw new DatabaseValidationException($"{name} must contain at least one entry.");
        }

        return normalized;
    }

    private static List<string> RequiredStringArray(JsonElement body, string name, int maxCount)
    {
        if (!body.TryGetProperty(name, out var element)
            || element.ValueKind != JsonValueKind.Array)
        {
            throw new DatabaseValidationException($"{name} must be an array of strings.");
        }

        var result = new List<string>();
        foreach (var item in element.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                throw new DatabaseValidationException($"{name} must contain only strings.");
            }

            result.Add(item.GetString() ?? string.Empty);
            if (result.Count > maxCount)
            {
                throw new DatabaseValidationException($"{name} has too many entries.");
            }
        }

        return result;
    }

    private static int? OptionalInt(JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out var element)
            || element.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (element.ValueKind != JsonValueKind.Number || !element.TryGetInt32(out var value))
        {
            throw new DatabaseValidationException($"{name} must be an integer.");
        }

        return value;
    }

    private static bool IsReservedWindowsName(string segment)
    {
        var stem = segment.Split('.')[0].Trim().ToUpperInvariant();
        if (stem is "CON" or "PRN" or "AUX" or "NUL")
        {
            return true;
        }

        return stem.Length == 4
            && (stem.StartsWith("COM", StringComparison.Ordinal)
                || stem.StartsWith("LPT", StringComparison.Ordinal))
            && stem[3] is >= '1' and <= '9';
    }
}

internal static class DatabaseJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };
}
