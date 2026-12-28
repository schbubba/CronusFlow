using System.Text.RegularExpressions;

namespace StoryForge.Databases;

public static class DatabaseEngines
{
    public const string Sqlite = "sqlite";
    public const string PostgreSql = "postgresql";
    public const string SqlServer = "sqlserver";

    public static readonly IReadOnlyList<string> All = [Sqlite, PostgreSql, SqlServer];

    public static bool IsValid(string? value) => value is Sqlite or PostgreSql or SqlServer;

    public static bool IsNetwork(string? value) => value is PostgreSql or SqlServer;
}

public static class DatabaseConnectionStatuses
{
    public const string Active = "active";
    public const string Disabled = "disabled";
    public const string Deleted = "deleted";

    public static bool IsValid(string? value) => value is Active or Disabled or Deleted;

    public static bool IsManageable(string? value) => value is Active or Disabled;
}

public static class DatabaseQueryStatuses
{
    public const string Draft = "draft";
    public const string Active = "active";
    public const string Archived = "archived";
    public const string Deleted = "deleted";

    public static bool IsValid(string? value) => value is Draft or Active or Archived or Deleted;
}

public static class DatabaseQueryVersionStatuses
{
    public const string Draft = "draft";
    public const string Published = "published";
    public const string Archived = "archived";

    public static bool IsValid(string? value) => value is Draft or Published or Archived;
}

public static class DatabaseUses
{
    public const string Reporting = "reporting";
    public const string Workflow = "workflow";

    public static readonly IReadOnlyList<string> All = [Reporting, Workflow];
}

public static class DatabaseSensitivities
{
    public const string Public = "public";
    public const string Internal = "internal";
    public const string Confidential = "confidential";
    public const string Restricted = "restricted";

    public static readonly IReadOnlyList<string> All = [Public, Internal, Confidential, Restricted];
}

public static class DatabaseParameterTypes
{
    public const string Text = "text";
    public const string Integer = "integer";
    public const string Number = "number";
    public const string Boolean = "boolean";
    public const string Date = "date";
    public const string Timestamp = "timestamp";

    public static readonly IReadOnlyList<string> All =
        [Text, Integer, Number, Boolean, Date, Timestamp];
}

public static class DatabaseColumnTypes
{
    public const string Text = "text";
    public const string Integer = "integer";
    public const string Number = "number";
    public const string Boolean = "boolean";
    public const string Date = "date";
    public const string DateTime = "date_time";

    public static readonly IReadOnlyList<string> All =
        [Text, Integer, Number, Boolean, Date, DateTime];
}

public static class DatabaseErrorCodes
{
    public const string ValidationFailed = "database.validation_failed";
    public const string NotFound = "database.not_found";
    public const string Disabled = "database.disabled";
    public const string UnsupportedEngine = "database.unsupported_engine";
    public const string AdapterUnavailable = "database.adapter_unavailable";
    public const string PathBlocked = "database.path_blocked";
    public const string DestinationBlocked = "database.destination_blocked";
    public const string TlsRequired = "database.tls_required";
    public const string AuthenticationFailed = "database.authentication_failed";
    public const string ConnectionUnavailable = "database.connection_unavailable";
    public const string SecretMissing = "database.secret_missing";
    public const string VaultUnavailable = "database.vault_unavailable";
    public const string QueryInvalid = "database.query_invalid";
    public const string QueryBlocked = "database.query_blocked";
    public const string QueryUnresolved = "database.query_unresolved";
    public const string ParameterInvalid = "database.parameter_invalid";
    public const string Deadline = "database.timeout";
    public const string Cancelled = "database.cancelled";
    public const string Busy = "database.busy";
    public const string SchemaLimitExceeded = "database.schema_limit_exceeded";
    public const string ResultLimitExceeded = "database.result_limit_exceeded";
    public const string ResultTooLarge = "database.result_too_large";
    public const string AuditUnavailable = "database.audit_unavailable";
    public const string PinningUnavailable = "database.pinning_unavailable";
    public const string PrincipalDenied = "database.principal_denied";
    public const string Conflict = "database.conflict";
    public const string PreconditionFailed = "database.precondition_failed";
    public const string IdempotencyConflict = "database.idempotency_conflict";
    public const string IdempotencyKeyRequired = "database.idempotency_key_required";
    public const string InternalError = "database.internal_error";
}

public static class DatabaseLimits
{
    public const int SchemaVersion = 1;
    public const int MaxIdLength = 128;
    public const int MaxNameLength = 120;
    public const int MaxSqlBytes = 16384;
    public const int MaxParameters = 20;
    public const int MaxParameterTextLength = 500;
    public const int MaxColumns = 50;
    public const int MaxCellTextLength = 20000;
    public const int MinRowLimit = 1;
    public const int MaxDefaultRowLimit = 1000;
    public const int MaxRowLimit = 5000;
    public const int DefaultRowLimit = 100;
    public const int MinTimeoutSeconds = 1;
    public const int MaxTimeoutSeconds = 30;
    public const int DefaultTimeoutSeconds = 10;
    public const int MaxConfigJsonBytes = 8192;
    public const int MaxParametersJsonBytes = 16384;
    public const int MaxColumnsJsonBytes = 16384;
    public const int MaxAllowedTableCount = 100;
    public const int MaxIdempotencyKeyLength = 128;
    public const int IdempotencyRetentionHours = 24;
    public const int MaxResultBytes = 16 * 1024 * 1024;
    public const int MaxPreviewRows = 100;
    public const int MaxPreviewBytes = 256 * 1024;
    public const int MaxRelations = 100;
    public const int MaxColumnsDiscovered = 500;
    public const int MaxSchemaMetadataBytes = 100 * 1024;
    public const int MaxWorkflowRows = 1000;
    public const long MaxWorkflowBytes = 1 * 1024 * 1024;
    public const int MaxSqlitePoolConnections = 2;
    public const int VerifyTimeoutSeconds = 5;
    public const int SchemaTimeoutSeconds = 5;
    public const int ConnectionOpenTimeoutSeconds = 5;
}

public static class DatabaseIds
{
    public static string NewConnectionId() => $"dbc_{Guid.NewGuid():N}";

    public static string NewQueryId() => $"dbq_{Guid.NewGuid():N}";

    private static readonly Regex SafeIdPattern = new(
        "^[A-Za-z0-9][A-Za-z0-9_.:-]{0,127}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex OrganizationPattern = new(
        "^[a-z0-9][a-z0-9_-]{0,63}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static bool IsSafeId(string? value) =>
        !string.IsNullOrEmpty(value)
        && value.Length <= DatabaseLimits.MaxIdLength
        && SafeIdPattern.IsMatch(value);

    public static bool IsSafeOrganizationId(string? value) =>
        !string.IsNullOrEmpty(value)
        && value.Length <= 64
        && OrganizationPattern.IsMatch(value);
}

/// <summary>Canonical, non-secret vault references for database secrets.</summary>
public static class DatabaseSecretReferences
{
    public const string Prefix = "vault://databases/";

    public static string For(string organizationId, string connectionId) =>
        $"{Prefix}{RequireSegment(organizationId, "organizationId")}/{RequireSegment(connectionId, "connectionId")}";

    public static bool TryParse(
        string? reference,
        out string organizationId,
        out string connectionId)
    {
        organizationId = string.Empty;
        connectionId = string.Empty;
        if (string.IsNullOrWhiteSpace(reference)
            || !reference.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var parts = reference[Prefix.Length..].Split('/');
        if (parts.Length != 2
            || !DatabaseIds.IsSafeId(parts[0])
            || !DatabaseIds.IsSafeId(parts[1]))
        {
            return false;
        }

        organizationId = parts[0];
        connectionId = parts[1];
        return true;
    }

    public static bool IsValidFor(string? reference, string organizationId, string connectionId) =>
        TryParse(reference, out var organization, out var connection)
        && string.Equals(organization, organizationId, StringComparison.Ordinal)
        && string.Equals(connection, connectionId, StringComparison.Ordinal);

    private static string RequireSegment(string? value, string parameter)
    {
        if (!DatabaseIds.IsSafeId(value))
        {
            throw new DatabaseValidationException(
                $"{parameter} must be a bounded safe identifier.");
        }

        return value!;
    }
}

public class DatabaseException : Exception
{
    public DatabaseException(int statusCode, string code, string message)
        : base(message)
    {
        StatusCode = statusCode;
        Code = code;
    }

    public int StatusCode { get; }

    public string Code { get; }
}

public sealed class DatabaseValidationException : DatabaseException
{
    public DatabaseValidationException(string message, string code = DatabaseErrorCodes.ValidationFailed)
        : base(400, code, message)
    {
    }
}

public sealed class DatabaseNotFoundException : DatabaseException
{
    public DatabaseNotFoundException(string message, string code = DatabaseErrorCodes.NotFound)
        : base(404, code, message)
    {
    }
}

public sealed class DatabaseConflictException : DatabaseException
{
    public DatabaseConflictException(string message, string code = DatabaseErrorCodes.Conflict)
        : base(409, code, message)
    {
    }
}

public sealed class DatabasePreconditionFailedException : DatabaseException
{
    public DatabasePreconditionFailedException(string message)
        : base(412, DatabaseErrorCodes.PreconditionFailed, message)
    {
    }
}

public sealed record DatabaseConnectionRecord(
    string OrganizationId,
    string ConnectionId,
    string Name,
    string Engine,
    string Status,
    string ConfigJson,
    string? SecretReference,
    int Version,
    DateTimeOffset? VerifiedAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DeletedAt);

public sealed record DatabaseConnectionUpdate(
    string? Name = null,
    string? ConfigJson = null,
    string? Status = null);

public sealed record DatabaseSavedQueryRecord(
    string OrganizationId,
    string QueryId,
    string Name,
    string ConnectionId,
    string Status,
    int? PublishedVersion,
    string? ProjectId,
    int RowVersion,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DeletedAt);

public sealed record DatabaseQueryVersionRecord(
    string OrganizationId,
    string QueryId,
    int Version,
    string Status,
    string ConnectionId,
    string? ProjectId,
    string DescriptorHash,
    string SqlText,
    string ParametersJson,
    string ColumnsJson,
    string AllowedUsesJson,
    int DefaultRowLimit,
    int MaxRowLimit,
    int TimeoutSeconds,
    string? CreatedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset? PublishedAt,
    DateTimeOffset? ArchivedAt);

public sealed record DatabaseQueryVersionDraft(
    string SqlText,
    string ParametersJson,
    string ColumnsJson,
    string AllowedUsesJson,
    int DefaultRowLimit,
    int MaxRowLimit,
    int TimeoutSeconds,
    string? CreatedBy = null);

public sealed record DatabaseIdempotencyRecord(
    string OrganizationId,
    string IdempotencyKey,
    string RequestFingerprint,
    int ResponseStatus,
    string ResponseContentType,
    string? ResponseLocation,
    string? ResponseBody,
    string? ResourceId,
    DateTimeOffset CreatedAt);

public sealed record DatabaseMigrationRecord(
    int Version,
    string Name,
    DateTimeOffset AppliedAt);
