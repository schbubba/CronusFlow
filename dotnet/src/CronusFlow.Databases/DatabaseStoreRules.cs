using System.Globalization;
using System.Text.Json;

namespace CronusFlow.Databases;

/// <summary>
/// Domain validation and mapping rules shared by the EF Core persistence
/// implementation. These helpers never open a database.
/// </summary>
internal static class DatabaseStoreRules
{
    internal static DatabaseQueryVersionRecord BuildVersionRecord(
        string organizationId,
        string queryId,
        int version,
        string status,
        DatabaseConnectionRecord connection,
        string? projectId,
        DatabaseQueryVersionDraft draft,
        DateTimeOffset createdAt,
        string? createdBy,
        DateTimeOffset? publishedAt)
    {
        if (draft.DefaultRowLimit is < DatabaseLimits.MinRowLimit or > DatabaseLimits.MaxDefaultRowLimit
            || draft.MaxRowLimit is < DatabaseLimits.MinRowLimit or > DatabaseLimits.MaxRowLimit
            || draft.MaxRowLimit < draft.DefaultRowLimit
            || draft.TimeoutSeconds is < DatabaseLimits.MinTimeoutSeconds or > DatabaseLimits.MaxTimeoutSeconds)
        {
            throw new DatabaseValidationException("Query row or timeout limits are outside the allowed range.");
        }

        var connectionConfig = DatabaseConnectionConfig.Parse(connection.ConfigJson);
        var parameters = ParseJsonElement(draft.ParametersJson, "parameters");
        var columns = ParseJsonElement(draft.ColumnsJson, "columns");
        var uses = ParseJsonElement(draft.AllowedUsesJson, "allowedUses");
        var result = DatabaseQueryPolicy.Validate(
            draft.SqlText,
            connectionConfig,
            parameters,
            columns,
            uses,
            draft.DefaultRowLimit,
            draft.MaxRowLimit,
            draft.TimeoutSeconds);
        var canonicalParameters = JsonSerializer.Serialize(result.Descriptor.Parameters, DatabaseJson.Options);
        var canonicalColumns = JsonSerializer.Serialize(result.Descriptor.Columns, DatabaseJson.Options);
        var canonicalUses = JsonSerializer.Serialize(result.Descriptor.AllowedUses, DatabaseJson.Options);
        if (EncodingByteCount(canonicalParameters) > DatabaseLimits.MaxParametersJsonBytes
            || EncodingByteCount(canonicalColumns) > DatabaseLimits.MaxColumnsJsonBytes
            || EncodingByteCount(canonicalUses) > 256)
        {
            throw new DatabaseValidationException("Query descriptor metadata is too large.");
        }

        return new DatabaseQueryVersionRecord(
            organizationId,
            queryId,
            version,
            status,
            connection.ConnectionId,
            projectId,
            result.Descriptor.DescriptorHash,
            draft.SqlText,
            canonicalParameters,
            canonicalColumns,
            canonicalUses,
            draft.DefaultRowLimit,
            draft.MaxRowLimit,
            draft.TimeoutSeconds,
            createdBy ?? draft.CreatedBy,
            createdAt.ToUniversalTime(),
            publishedAt,
            null);
    }

    internal static void ValidateStoredVersion(
        DatabaseQueryVersionRecord record,
        DatabaseConnectionRecord connection)
    {
        var config = DatabaseConnectionConfig.Parse(connection.ConfigJson);
        var parameters = ParseJsonElement(record.ParametersJson, "parameters");
        var columns = ParseJsonElement(record.ColumnsJson, "columns");
        var uses = ParseJsonElement(record.AllowedUsesJson, "allowedUses");
        var descriptor = DatabaseQueryPolicy.BuildDescriptor(
            parameters,
            columns,
            uses,
            record.DefaultRowLimit,
            record.MaxRowLimit,
            record.TimeoutSeconds);
        DatabaseQueryPolicy.ValidateSql(record.SqlText, config, descriptor.Parameters);
        if (!string.Equals(descriptor.DescriptorHash, record.DescriptorHash, StringComparison.Ordinal))
        {
            throw new DatabaseValidationException(
                "The stored descriptor hash does not match the query descriptor.",
                DatabaseErrorCodes.QueryInvalid);
        }
    }

    internal static string NormalizeConnectionConfig(string engine, string configJson)
    {
        try
        {
            using var document = JsonDocument.Parse(configJson);
            var config = DatabaseConnectionConfig.FromJson(document.RootElement, engine);
            return config.CanonicalJson;
        }
        catch (JsonException)
        {
            throw new DatabaseValidationException("config must be a JSON object.");
        }
    }

    internal static string? NormalizeSecretReference(
        string engine,
        string? secretReference,
        string organizationId,
        string connectionId)
    {
        if (engine == DatabaseEngines.Sqlite)
        {
            if (!string.IsNullOrEmpty(secretReference))
            {
                throw new DatabaseValidationException("SQLite connections do not use a vault secret.");
            }

            return null;
        }

        var expected = DatabaseSecretReferences.For(organizationId, connectionId);
        if (!string.Equals(secretReference, expected, StringComparison.Ordinal))
        {
            throw new DatabaseValidationException(
                "secretReference must be the canonical vault://databases reference for this connection.");
        }

        return expected;
    }

    internal static bool TargetChanged(DatabaseConnectionConfig current, DatabaseConnectionConfig updated)
    {
        if (current.IsSqlite)
        {
            return !string.Equals(current.TargetId, updated.TargetId, StringComparison.Ordinal)
                || !string.Equals(current.File, updated.File, StringComparison.Ordinal);
        }

        return !string.Equals(current.Host, updated.Host, StringComparison.Ordinal)
            || current.Port != updated.Port
            || !string.Equals(current.Database, updated.Database, StringComparison.Ordinal)
            || !string.Equals(current.Username, updated.Username, StringComparison.Ordinal)
            || !string.Equals(current.TlsServerName, updated.TlsServerName, StringComparison.Ordinal);
    }

    internal static JsonElement ParseJsonElement(string json, string field)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.Clone();
        }
        catch (JsonException)
        {
            throw new DatabaseValidationException($"{field} must be valid JSON.");
        }
    }

    internal static int EncodingByteCount(string value) =>
        System.Text.Encoding.UTF8.GetByteCount(value);

    internal static string RequireOrganization(string? organizationId)
    {
        if (!DatabaseIds.IsSafeOrganizationId(organizationId))
        {
            throw new DatabaseValidationException("organizationId must be a bounded safe identifier.");
        }

        return organizationId!;
    }

    internal static string RequireSafeId(string? value, string parameter)
    {
        if (!DatabaseIds.IsSafeId(value))
        {
            throw new DatabaseValidationException($"{parameter} must be a bounded safe identifier.");
        }

        return value!;
    }

    internal static string RequireName(string? value)
    {
        var name = (value ?? string.Empty).Trim();
        if (name.Length is 0 or > DatabaseLimits.MaxNameLength || name.Any(char.IsControl))
        {
            throw new DatabaseValidationException("name must be 1 to 120 printable characters.");
        }

        return name;
    }

    internal static string? NormalizeProjectId(string? projectId)
    {
        if (projectId is null)
        {
            return null;
        }

        return RequireSafeId(projectId, "projectId");
    }

    internal static string NormalizeEngine(string? value)
    {
        var engine = (value ?? string.Empty).Trim().ToLowerInvariant();
        if (!DatabaseEngines.IsValid(engine))
        {
            throw new DatabaseValidationException(
                "engine must be sqlite, postgresql or sqlserver.",
                DatabaseErrorCodes.UnsupportedEngine);
        }

        return engine;
    }

    internal static string NormalizeConnectionStatus(string? value)
    {
        var status = (value ?? DatabaseConnectionStatuses.Active).Trim().ToLowerInvariant();
        if (!DatabaseConnectionStatuses.IsManageable(status))
        {
            throw new DatabaseValidationException("status must be active or disabled.");
        }

        return status;
    }

    internal static string RequireIdempotencyKey(string? key)
    {
        if (string.IsNullOrWhiteSpace(key)
            || key.Length > DatabaseLimits.MaxIdempotencyKeyLength
            || key.Any(char.IsControl))
        {
            throw new DatabaseValidationException("Idempotency-Key is invalid.");
        }

        return key;
    }

    internal static string Timestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    internal static DateTimeOffset ParseTimestamp(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
