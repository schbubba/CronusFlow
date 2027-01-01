using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Databases.Data;

public sealed partial class DatabasesDbContext
{
    partial void ConfigureSchema(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        var isPostgres = string.Equals(
            Database.ProviderName,
            "Npgsql.EntityFrameworkCore.PostgreSQL",
            StringComparison.Ordinal);

        modelBuilder.Entity<DatabaseConnectionEntity>(entity =>
        {
            entity.ToTable("database_connections", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_database_connections_1", "length(organization_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_database_connections_2", "length(connection_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_database_connections_3", "length(name) BETWEEN 1 AND 120");
                tableBuilder.HasCheckConstraint("ck_database_connections_4", "engine IN ('sqlite', 'postgresql', 'sqlserver')");
                tableBuilder.HasCheckConstraint("ck_database_connections_5", "status IN ('active', 'disabled', 'deleted')");
                tableBuilder.HasCheckConstraint(
                    "ck_database_connections_6",
                    isPostgres
                        ? "char_length(config_json) > 0 AND octet_length(config_json) <= 8192"
                        : "length(config_json) > 0 AND length(CAST(config_json AS BLOB)) <= 8192");
                tableBuilder.HasCheckConstraint("ck_database_connections_7", "version > 0");
                tableBuilder.HasCheckConstraint("ck_database_connections_8", "(status = 'deleted' AND deleted_at IS NOT NULL) OR (status <> 'deleted' AND deleted_at IS NULL)");
                tableBuilder.HasCheckConstraint("ck_database_connections_9", "(engine = 'sqlite' AND secret_reference IS NULL) OR (engine <> 'sqlite' AND secret_reference LIKE 'vault://databases/%')");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.Status, e.CreatedAt, e.ConnectionId }).HasDatabaseName("database_connections_org_status");
        });

        modelBuilder.Entity<DatabaseIdempotencyEntity>(entity =>
        {
            entity.ToTable("database_idempotency_keys", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_database_idempotency_keys_1", "length(idempotency_key) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_database_idempotency_keys_2", "length(request_fingerprint) = 64");
                tableBuilder.HasCheckConstraint("ck_database_idempotency_keys_3", "response_status BETWEEN 100 AND 599");
            });
            entity.HasIndex(e => e.CreatedAt).HasDatabaseName("database_idempotency_keys_created");
        });

        modelBuilder.Entity<DatabaseSavedQueryEntity>(entity =>
        {
            entity.ToTable("database_saved_queries", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_database_saved_queries_1", "length(query_id) BETWEEN 1 AND 128");
                tableBuilder.HasCheckConstraint("ck_database_saved_queries_2", "length(name) BETWEEN 1 AND 120");
                tableBuilder.HasCheckConstraint("ck_database_saved_queries_3", "status IN ('draft', 'active', 'archived', 'deleted')");
                tableBuilder.HasCheckConstraint("ck_database_saved_queries_4", "published_version IS NULL OR published_version > 0");
                tableBuilder.HasCheckConstraint("ck_database_saved_queries_5", "row_version > 0");
                tableBuilder.HasCheckConstraint("ck_database_saved_queries_6", "(status = 'deleted' AND deleted_at IS NOT NULL) OR (status <> 'deleted' AND deleted_at IS NULL)");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.ConnectionId }).HasDatabaseName("database_saved_queries_connection");
            entity.HasIndex(e => new { e.OrganizationId, e.Status, e.UpdatedAt, e.QueryId }).HasDatabaseName("database_saved_queries_org_status");
        });

        modelBuilder.Entity<DatabaseSavedQueryVersionEntity>(entity =>
        {
            entity.ToTable("database_saved_query_versions", tableBuilder =>
            {
                tableBuilder.HasCheckConstraint("ck_database_saved_query_versions_1", "version > 0");
                tableBuilder.HasCheckConstraint("ck_database_saved_query_versions_2", "status IN ('draft', 'published', 'archived')");
                tableBuilder.HasCheckConstraint(
                    "ck_database_saved_query_versions_3",
                    isPostgres
                        ? "char_length(descriptor_hash) = 64 AND descriptor_hash ~ '^[0-9a-f]{64}$'"
                        : "length(descriptor_hash) = 64 AND descriptor_hash NOT GLOB '*[^0-9a-f]*'");
                tableBuilder.HasCheckConstraint(
                    "ck_database_saved_query_versions_4",
                    isPostgres
                        ? "char_length(sql_text) > 0 AND octet_length(sql_text) <= 16384"
                        : "length(sql_text) > 0 AND length(CAST(sql_text AS BLOB)) <= 16384");
                tableBuilder.HasCheckConstraint("ck_database_saved_query_versions_5", "length(parameters_json) <= 16384");
                tableBuilder.HasCheckConstraint("ck_database_saved_query_versions_6", "length(columns_json) <= 16384");
                tableBuilder.HasCheckConstraint("ck_database_saved_query_versions_7", "length(allowed_uses_json) <= 256");
                tableBuilder.HasCheckConstraint("ck_database_saved_query_versions_8", "default_row_limit BETWEEN 1 AND 1000");
                tableBuilder.HasCheckConstraint("ck_database_saved_query_versions_9", "max_row_limit BETWEEN 1 AND 5000 AND max_row_limit >= default_row_limit");
                tableBuilder.HasCheckConstraint("ck_database_saved_query_versions_10", "timeout_seconds BETWEEN 1 AND 30");
                tableBuilder.HasCheckConstraint("ck_database_saved_query_versions_11", "(status = 'draft' AND published_at IS NULL AND archived_at IS NULL) OR (status = 'published' AND published_at IS NOT NULL AND archived_at IS NULL) OR (status = 'archived' AND published_at IS NOT NULL AND archived_at IS NOT NULL)");
            });
            entity.HasIndex(e => new { e.OrganizationId, e.ConnectionId }).HasDatabaseName("database_saved_query_versions_connection");
            entity.HasIndex(e => new { e.OrganizationId, e.QueryId, e.Version }).HasDatabaseName("database_saved_query_versions_query");
        });
    }

    internal static readonly string[] SqliteSchemaExtensions =
    [
        "CREATE UNIQUE INDEX database_connections_org_name\n    ON database_connections (organization_id, name COLLATE NOCASE)\n    WHERE status <> 'deleted'",
        "CREATE UNIQUE INDEX database_saved_queries_org_name\n    ON database_saved_queries (organization_id, name COLLATE NOCASE)\n    WHERE status <> 'deleted'",
        "CREATE TRIGGER database_saved_queries_published_retarget\nBEFORE UPDATE ON database_saved_queries\nWHEN OLD.published_version IS NOT NULL AND (\n    NEW.organization_id IS NOT OLD.organization_id\n    OR NEW.query_id IS NOT OLD.query_id\n    OR NEW.connection_id IS NOT OLD.connection_id\n    OR NEW.project_id IS NOT OLD.project_id)\nBEGIN\n    SELECT RAISE(ABORT, 'published query parent cannot be retargeted');\nEND",
        "CREATE TRIGGER database_saved_query_versions_archived_immutable\nBEFORE UPDATE ON database_saved_query_versions\nWHEN OLD.status = 'archived'\nBEGIN\n    SELECT RAISE(ABORT, 'archived query version is immutable');\nEND",
        "CREATE TRIGGER database_saved_query_versions_published_delete\nBEFORE DELETE ON database_saved_query_versions\nWHEN OLD.status IN ('published', 'archived')\n    AND EXISTS (\n        SELECT 1 FROM database_saved_queries q\n        WHERE q.organization_id = OLD.organization_id\n          AND q.query_id = OLD.query_id\n          AND q.status <> 'deleted')\nBEGIN\n    SELECT RAISE(ABORT, 'published query version cannot be deleted');\nEND",
        "CREATE TRIGGER database_saved_query_versions_published_immutable\nBEFORE UPDATE ON database_saved_query_versions\nWHEN OLD.status = 'published' AND (\n    NEW.organization_id IS NOT OLD.organization_id\n    OR NEW.query_id IS NOT OLD.query_id\n    OR NEW.version IS NOT OLD.version\n    OR NEW.connection_id IS NOT OLD.connection_id\n    OR NEW.project_id IS NOT OLD.project_id\n    OR NEW.descriptor_hash IS NOT OLD.descriptor_hash\n    OR NEW.sql_text IS NOT OLD.sql_text\n    OR NEW.parameters_json IS NOT OLD.parameters_json\n    OR NEW.columns_json IS NOT OLD.columns_json\n    OR NEW.allowed_uses_json IS NOT OLD.allowed_uses_json\n    OR NEW.default_row_limit IS NOT OLD.default_row_limit\n    OR NEW.max_row_limit IS NOT OLD.max_row_limit\n    OR NEW.timeout_seconds IS NOT OLD.timeout_seconds\n    OR NEW.created_by IS NOT OLD.created_by\n    OR NEW.created_at IS NOT OLD.created_at\n    OR NEW.published_at IS NOT OLD.published_at\n    OR NEW.status NOT IN ('published', 'archived')\n    OR (NEW.status = 'published' AND NEW.archived_at IS NOT NULL)\n    OR (NEW.status = 'archived' AND NEW.archived_at IS NULL)\n)\nBEGIN\n    SELECT RAISE(ABORT, 'published query version is immutable');\nEND",
    ];
}
