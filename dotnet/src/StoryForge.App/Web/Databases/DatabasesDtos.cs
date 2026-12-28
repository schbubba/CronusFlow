using System.Text.Json;
using StoryForge.Databases;

namespace StoryForge.App.Web.Databases;

internal sealed record DatabaseConnectionConfigDto(
    string? TargetId,
    string? File,
    IReadOnlyList<string> AllowedTables,
    string? Host,
    int? Port,
    string? Database,
    string? Username,
    string? TlsServerName,
    IReadOnlyList<string> AllowedSchemas,
    IReadOnlyList<string> AllowedRelations);

internal sealed record DatabaseConnectionDto(
    string OrganizationId,
    string ConnectionId,
    string Name,
    string Engine,
    string Status,
    DatabaseConnectionConfigDto Config,
    bool SecretReferenceSet,
    int Version,
    string Etag,
    DateTimeOffset? VerifiedAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

internal sealed record DatabaseConnectionListDto(
    IReadOnlyList<DatabaseConnectionDto> Items,
    int Count);

internal sealed record DatabaseSecretStatusDto(
    string OrganizationId,
    string ConnectionId,
    bool SecretSet,
    bool Removed,
    bool RestartRequired,
    string? Warning);

internal sealed record DatabaseQueryVersionDto(
    string OrganizationId,
    string QueryId,
    int Version,
    string Status,
    string ConnectionId,
    string? ProjectId,
    string DescriptorHash,
    string SqlText,
    JsonElement Parameters,
    JsonElement Columns,
    JsonElement AllowedUses,
    int DefaultRowLimit,
    int MaxRowLimit,
    int TimeoutSeconds,
    string? CreatedBy,
    DateTimeOffset CreatedAt,
    DateTimeOffset? PublishedAt,
    DateTimeOffset? ArchivedAt,
    string Etag);

internal sealed record DatabaseSavedQueryDto(
    string OrganizationId,
    string QueryId,
    string Name,
    string ConnectionId,
    string Status,
    int? PublishedVersion,
    string? ProjectId,
    int RowVersion,
    string Etag,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

internal sealed record DatabaseSavedQueryDetailDto(
    string OrganizationId,
    string QueryId,
    string Name,
    string ConnectionId,
    string Status,
    int? PublishedVersion,
    string? ProjectId,
    int RowVersion,
    string Etag,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<DatabaseQueryVersionDto> Versions);

internal sealed record DatabaseSavedQueryListDto(
    IReadOnlyList<DatabaseSavedQueryDto> Items,
    int Count);

internal sealed record DatabaseConnectionVerificationDto(
    string ConnectionId,
    string Outcome,
    string? ErrorCode,
    int DurationMs);

internal sealed record DatabaseSchemaColumnDto(
    string Name,
    string Type,
    bool Nullable);

internal sealed record DatabaseSchemaRelationDto(
    string Name,
    IReadOnlyList<DatabaseSchemaColumnDto> Columns);

internal sealed record DatabaseSchemaDiscoveryDto(
    IReadOnlyList<DatabaseSchemaRelationDto> Relations,
    bool Truncated);

internal sealed record DatabaseQueryTestResponseDto(
    IReadOnlyList<IReadOnlyDictionary<string, object?>> Rows,
    bool Truncated,
    int RowCount);

internal static class DatabasesDtoMapper
{
    public static DatabaseConnectionDto ToDto(DatabaseConnectionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        var config = DatabaseConnectionConfig.Parse(record.ConfigJson);
        return new DatabaseConnectionDto(
            record.OrganizationId,
            record.ConnectionId,
            record.Name,
            record.Engine,
            record.Status,
            new DatabaseConnectionConfigDto(
                config.TargetId,
                config.File,
                config.AllowedTables,
                config.Host,
                config.Port,
                config.Database,
                config.Username,
                config.TlsServerName,
                config.AllowedSchemas,
                config.AllowedRelations),
            record.SecretReference is not null,
            record.Version,
            DatabasesEndpointSupport.Etag(record.ConnectionId, record.Version),
            record.VerifiedAt,
            record.CreatedAt,
            record.UpdatedAt);
    }

    public static DatabaseSavedQueryDto ToDto(DatabaseSavedQueryRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);
        return new DatabaseSavedQueryDto(
            record.OrganizationId,
            record.QueryId,
            record.Name,
            record.ConnectionId,
            record.Status,
            record.PublishedVersion,
            record.ProjectId,
            record.RowVersion,
            DatabasesEndpointSupport.Etag(record.QueryId, record.RowVersion),
            record.CreatedAt,
            record.UpdatedAt);
    }

    public static DatabaseSavedQueryDetailDto ToDetail(
        DatabaseSavedQueryRecord record,
        IReadOnlyList<DatabaseQueryVersionRecord> versions)
    {
        ArgumentNullException.ThrowIfNull(record);
        ArgumentNullException.ThrowIfNull(versions);
        return new DatabaseSavedQueryDetailDto(
            record.OrganizationId,
            record.QueryId,
            record.Name,
            record.ConnectionId,
            record.Status,
            record.PublishedVersion,
            record.ProjectId,
            record.RowVersion,
            DatabasesEndpointSupport.Etag(record.QueryId, record.RowVersion),
            record.CreatedAt,
            record.UpdatedAt,
            versions.Select(version => ToDto(version, record.RowVersion)).ToArray());
    }

    public static DatabaseQueryVersionDto ToDto(
        DatabaseQueryVersionRecord record,
        int queryRowVersion)
    {
        ArgumentNullException.ThrowIfNull(record);
        return new DatabaseQueryVersionDto(
            record.OrganizationId,
            record.QueryId,
            record.Version,
            record.Status,
            record.ConnectionId,
            record.ProjectId,
            record.DescriptorHash,
            record.SqlText,
            ParseJson(record.ParametersJson),
            ParseJson(record.ColumnsJson),
            ParseJson(record.AllowedUsesJson),
            record.DefaultRowLimit,
            record.MaxRowLimit,
            record.TimeoutSeconds,
            record.CreatedBy,
            record.CreatedAt,
            record.PublishedAt,
            record.ArchivedAt,
            DatabasesEndpointSupport.Etag(record.QueryId, queryRowVersion));
    }

    public static JsonElement ParseJson(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
    }
}
