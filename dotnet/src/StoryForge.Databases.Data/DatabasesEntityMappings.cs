namespace StoryForge.Databases.Data;

internal static class DatabasesEntityMappings
{
    internal static DatabaseConnectionRecord ToRecord(this DatabaseConnectionEntity entity) =>
        new(
            entity.OrganizationId,
            entity.ConnectionId,
            entity.Name,
            entity.Engine,
            entity.Status,
            entity.ConfigJson,
            entity.SecretReference,
            entity.Version,
            entity.VerifiedAt,
            entity.CreatedAt,
            entity.UpdatedAt,
            entity.DeletedAt);

    internal static DatabaseConnectionEntity ToEntity(this DatabaseConnectionRecord record) =>
        new()
        {
            OrganizationId = record.OrganizationId,
            ConnectionId = record.ConnectionId,
            Name = record.Name,
            Engine = record.Engine,
            Status = record.Status,
            ConfigJson = record.ConfigJson,
            SecretReference = record.SecretReference,
            Version = record.Version,
            VerifiedAt = record.VerifiedAt?.ToUniversalTime(),
            CreatedAt = record.CreatedAt.ToUniversalTime(),
            UpdatedAt = record.UpdatedAt.ToUniversalTime(),
            DeletedAt = record.DeletedAt?.ToUniversalTime(),
        };

    internal static void CopyMutableFieldsFrom(this DatabaseConnectionEntity entity, DatabaseConnectionRecord record)
    {
        entity.Name = record.Name;
        entity.Status = record.Status;
        entity.ConfigJson = record.ConfigJson;
        entity.SecretReference = record.SecretReference;
        entity.Version = record.Version;
        entity.VerifiedAt = record.VerifiedAt?.ToUniversalTime();
        entity.UpdatedAt = record.UpdatedAt.ToUniversalTime();
        entity.DeletedAt = record.DeletedAt?.ToUniversalTime();
    }

    internal static DatabaseSavedQueryRecord ToRecord(this DatabaseSavedQueryEntity entity) =>
        new(
            entity.OrganizationId,
            entity.QueryId,
            entity.Name,
            entity.ConnectionId,
            entity.Status,
            entity.PublishedVersion,
            entity.ProjectId,
            entity.RowVersion,
            entity.CreatedAt,
            entity.UpdatedAt,
            entity.DeletedAt);

    internal static DatabaseQueryVersionRecord ToRecord(this DatabaseSavedQueryVersionEntity entity) =>
        new(
            entity.OrganizationId,
            entity.QueryId,
            entity.Version,
            entity.Status,
            entity.ConnectionId,
            entity.ProjectId,
            entity.DescriptorHash,
            entity.SqlText,
            entity.ParametersJson,
            entity.ColumnsJson,
            entity.AllowedUsesJson,
            entity.DefaultRowLimit,
            entity.MaxRowLimit,
            entity.TimeoutSeconds,
            entity.CreatedBy,
            entity.CreatedAt,
            entity.PublishedAt,
            entity.ArchivedAt);

    internal static DatabaseSavedQueryVersionEntity ToEntity(this DatabaseQueryVersionRecord record) =>
        new()
        {
            OrganizationId = record.OrganizationId,
            QueryId = record.QueryId,
            Version = record.Version,
            Status = record.Status,
            ConnectionId = record.ConnectionId,
            ProjectId = record.ProjectId,
            DescriptorHash = record.DescriptorHash,
            SqlText = record.SqlText,
            ParametersJson = record.ParametersJson,
            ColumnsJson = record.ColumnsJson,
            AllowedUsesJson = record.AllowedUsesJson,
            DefaultRowLimit = record.DefaultRowLimit,
            MaxRowLimit = record.MaxRowLimit,
            TimeoutSeconds = record.TimeoutSeconds,
            CreatedBy = record.CreatedBy,
            CreatedAt = record.CreatedAt.ToUniversalTime(),
            PublishedAt = record.PublishedAt?.ToUniversalTime(),
            ArchivedAt = record.ArchivedAt?.ToUniversalTime(),
        };

    internal static DatabaseIdempotencyRecord ToRecord(this DatabaseIdempotencyEntity entity) =>
        new(
            entity.OrganizationId,
            entity.IdempotencyKey,
            entity.RequestFingerprint,
            entity.ResponseStatus,
            entity.ResponseContentType,
            entity.ResponseLocation,
            entity.ResponseBody,
            entity.ResourceId,
            entity.CreatedAt);

    internal static DatabaseIdempotencyEntity ToEntity(this DatabaseIdempotencyRecord record) =>
        new()
        {
            OrganizationId = record.OrganizationId,
            IdempotencyKey = record.IdempotencyKey,
            RequestFingerprint = record.RequestFingerprint,
            ResponseStatus = record.ResponseStatus,
            ResponseContentType = record.ResponseContentType,
            ResponseLocation = record.ResponseLocation,
            ResponseBody = record.ResponseBody,
            ResourceId = record.ResourceId,
            CreatedAt = record.CreatedAt.ToUniversalTime(),
        };

    internal static DatabaseMigrationRecord ToRecord(this DatabaseMigrationEntity entity) =>
        new(entity.Version, entity.Name, entity.AppliedAt);
}
