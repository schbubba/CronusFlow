namespace StoryForge.Databases;

public sealed partial class DatabasesStore
{
    private sealed record Migration(int Version, string Name, string Sql);

    private static readonly Migration[] Migrations =
    [
        new(
            1,
            "databases_foundation",
            """
            CREATE TABLE IF NOT EXISTS database_connections (
                organization_id TEXT NOT NULL CHECK (length(organization_id) BETWEEN 1 AND 128),
                connection_id TEXT NOT NULL CHECK (length(connection_id) BETWEEN 1 AND 128),
                name TEXT NOT NULL CHECK (length(name) BETWEEN 1 AND 120),
                engine TEXT NOT NULL CHECK (engine IN ('sqlite', 'postgresql', 'sqlserver')),
                status TEXT NOT NULL CHECK (status IN ('active', 'disabled', 'deleted')),
                config_json TEXT NOT NULL CHECK (
                    length(config_json) > 0 AND length(CAST(config_json AS BLOB)) <= 8192),
                secret_reference TEXT NULL,
                version INTEGER NOT NULL CHECK (version > 0),
                verified_at TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                deleted_at TEXT NULL,
                PRIMARY KEY (organization_id, connection_id),
                CHECK (
                    (status = 'deleted' AND deleted_at IS NOT NULL)
                    OR (status <> 'deleted' AND deleted_at IS NULL)),
                CHECK (
                    (engine = 'sqlite' AND secret_reference IS NULL)
                    OR (engine <> 'sqlite'
                        AND secret_reference LIKE 'vault://databases/%'))
            );
            CREATE UNIQUE INDEX IF NOT EXISTS database_connections_org_name
                ON database_connections (organization_id, name COLLATE NOCASE)
                WHERE status <> 'deleted';
            CREATE INDEX IF NOT EXISTS database_connections_org_status
                ON database_connections (organization_id, status, created_at, connection_id);

            CREATE TABLE IF NOT EXISTS database_saved_queries (
                organization_id TEXT NOT NULL,
                query_id TEXT NOT NULL CHECK (length(query_id) BETWEEN 1 AND 128),
                name TEXT NOT NULL CHECK (length(name) BETWEEN 1 AND 120),
                connection_id TEXT NOT NULL,
                status TEXT NOT NULL CHECK (
                    status IN ('draft', 'active', 'archived', 'deleted')),
                published_version INTEGER NULL CHECK (
                    published_version IS NULL OR published_version > 0),
                project_id TEXT NULL,
                row_version INTEGER NOT NULL CHECK (row_version > 0),
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                deleted_at TEXT NULL,
                PRIMARY KEY (organization_id, query_id),
                CHECK (
                    (status = 'deleted' AND deleted_at IS NOT NULL)
                    OR (status <> 'deleted' AND deleted_at IS NULL))
            );
            CREATE UNIQUE INDEX IF NOT EXISTS database_saved_queries_org_name
                ON database_saved_queries (organization_id, name COLLATE NOCASE)
                WHERE status <> 'deleted';
            CREATE INDEX IF NOT EXISTS database_saved_queries_org_status
                ON database_saved_queries (organization_id, status, updated_at, query_id);
            CREATE INDEX IF NOT EXISTS database_saved_queries_connection
                ON database_saved_queries (organization_id, connection_id);

            CREATE TABLE IF NOT EXISTS database_saved_query_versions (
                organization_id TEXT NOT NULL,
                query_id TEXT NOT NULL,
                version INTEGER NOT NULL CHECK (version > 0),
                status TEXT NOT NULL CHECK (
                    status IN ('draft', 'published', 'archived')),
                connection_id TEXT NOT NULL,
                project_id TEXT NULL,
                descriptor_hash TEXT NOT NULL CHECK (
                    length(descriptor_hash) = 64
                    AND descriptor_hash NOT GLOB '*[^0-9a-f]*'),
                sql_text TEXT NOT NULL CHECK (
                    length(sql_text) > 0
                    AND length(CAST(sql_text AS BLOB)) <= 16384),
                parameters_json TEXT NOT NULL CHECK (
                    length(parameters_json) <= 16384),
                columns_json TEXT NOT NULL CHECK (
                    length(columns_json) <= 16384),
                allowed_uses_json TEXT NOT NULL CHECK (
                    length(allowed_uses_json) <= 256),
                default_row_limit INTEGER NOT NULL CHECK (
                    default_row_limit BETWEEN 1 AND 1000),
                max_row_limit INTEGER NOT NULL CHECK (
                    max_row_limit BETWEEN 1 AND 5000
                    AND max_row_limit >= default_row_limit),
                timeout_seconds INTEGER NOT NULL CHECK (
                    timeout_seconds BETWEEN 1 AND 30),
                created_by TEXT NULL,
                created_at TEXT NOT NULL,
                published_at TEXT NULL,
                archived_at TEXT NULL,
                PRIMARY KEY (organization_id, query_id, version),
                CHECK (
                    (status = 'draft'
                        AND published_at IS NULL
                        AND archived_at IS NULL)
                    OR (status = 'published'
                        AND published_at IS NOT NULL
                        AND archived_at IS NULL)
                    OR (status = 'archived'
                        AND published_at IS NOT NULL
                        AND archived_at IS NOT NULL))
            );
            CREATE INDEX IF NOT EXISTS database_saved_query_versions_query
                ON database_saved_query_versions (organization_id, query_id, version);
            CREATE INDEX IF NOT EXISTS database_saved_query_versions_connection
                ON database_saved_query_versions (organization_id, connection_id);

            CREATE TABLE IF NOT EXISTS database_idempotency_keys (
                organization_id TEXT NOT NULL,
                idempotency_key TEXT NOT NULL CHECK (
                    length(idempotency_key) BETWEEN 1 AND 128),
                request_fingerprint TEXT NOT NULL CHECK (length(request_fingerprint) = 64),
                response_status INTEGER NOT NULL CHECK (
                    response_status BETWEEN 100 AND 599),
                response_content_type TEXT NOT NULL,
                response_location TEXT NULL,
                response_body TEXT NULL,
                resource_id TEXT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (organization_id, idempotency_key)
            );
            CREATE INDEX IF NOT EXISTS database_idempotency_keys_created
                ON database_idempotency_keys (created_at);

            CREATE TRIGGER IF NOT EXISTS database_saved_query_versions_published_immutable
            BEFORE UPDATE ON database_saved_query_versions
            WHEN OLD.status = 'published' AND (
                NEW.organization_id IS NOT OLD.organization_id
                OR NEW.query_id IS NOT OLD.query_id
                OR NEW.version IS NOT OLD.version
                OR NEW.connection_id IS NOT OLD.connection_id
                OR NEW.project_id IS NOT OLD.project_id
                OR NEW.descriptor_hash IS NOT OLD.descriptor_hash
                OR NEW.sql_text IS NOT OLD.sql_text
                OR NEW.parameters_json IS NOT OLD.parameters_json
                OR NEW.columns_json IS NOT OLD.columns_json
                OR NEW.allowed_uses_json IS NOT OLD.allowed_uses_json
                OR NEW.default_row_limit IS NOT OLD.default_row_limit
                OR NEW.max_row_limit IS NOT OLD.max_row_limit
                OR NEW.timeout_seconds IS NOT OLD.timeout_seconds
                OR NEW.created_by IS NOT OLD.created_by
                OR NEW.created_at IS NOT OLD.created_at
                OR NEW.published_at IS NOT OLD.published_at
                OR NEW.status NOT IN ('published', 'archived')
                OR (NEW.status = 'published' AND NEW.archived_at IS NOT NULL)
                OR (NEW.status = 'archived' AND NEW.archived_at IS NULL)
            )
            BEGIN
                SELECT RAISE(ABORT, 'published query version is immutable');
            END;

            CREATE TRIGGER IF NOT EXISTS database_saved_query_versions_archived_immutable
            BEFORE UPDATE ON database_saved_query_versions
            WHEN OLD.status = 'archived'
            BEGIN
                SELECT RAISE(ABORT, 'archived query version is immutable');
            END;

            CREATE TRIGGER IF NOT EXISTS database_saved_query_versions_published_delete
            BEFORE DELETE ON database_saved_query_versions
            WHEN OLD.status IN ('published', 'archived')
                AND EXISTS (
                    SELECT 1 FROM database_saved_queries q
                    WHERE q.organization_id = OLD.organization_id
                      AND q.query_id = OLD.query_id
                      AND q.status <> 'deleted')
            BEGIN
                SELECT RAISE(ABORT, 'published query version cannot be deleted');
            END;

            CREATE TRIGGER IF NOT EXISTS database_saved_queries_published_retarget
            BEFORE UPDATE ON database_saved_queries
            WHEN OLD.published_version IS NOT NULL AND (
                NEW.organization_id IS NOT OLD.organization_id
                OR NEW.query_id IS NOT OLD.query_id
                OR NEW.connection_id IS NOT OLD.connection_id
                OR NEW.project_id IS NOT OLD.project_id)
            BEGIN
                SELECT RAISE(ABORT, 'published query parent cannot be retargeted');
            END;
            """),
    ];

    /// <summary>
    /// Recreates the strict published/archived immutability triggers inside the
    /// caller's transaction. Rollback methods temporarily drop these triggers
    /// in the same transaction and recreate them before commit; direct SQL can
    /// never perform reverse status transitions.
    /// </summary>
    internal static void RecreateImmutabilityTriggers(
        Microsoft.Data.Sqlite.SqliteConnection connection,
        Microsoft.Data.Sqlite.SqliteTransaction transaction)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TRIGGER IF NOT EXISTS database_saved_query_versions_published_immutable
            BEFORE UPDATE ON database_saved_query_versions
            WHEN OLD.status = 'published' AND (
                NEW.organization_id IS NOT OLD.organization_id
                OR NEW.query_id IS NOT OLD.query_id
                OR NEW.version IS NOT OLD.version
                OR NEW.connection_id IS NOT OLD.connection_id
                OR NEW.project_id IS NOT OLD.project_id
                OR NEW.descriptor_hash IS NOT OLD.descriptor_hash
                OR NEW.sql_text IS NOT OLD.sql_text
                OR NEW.parameters_json IS NOT OLD.parameters_json
                OR NEW.columns_json IS NOT OLD.columns_json
                OR NEW.allowed_uses_json IS NOT OLD.allowed_uses_json
                OR NEW.default_row_limit IS NOT OLD.default_row_limit
                OR NEW.max_row_limit IS NOT OLD.max_row_limit
                OR NEW.timeout_seconds IS NOT OLD.timeout_seconds
                OR NEW.created_by IS NOT OLD.created_by
                OR NEW.created_at IS NOT OLD.created_at
                OR NEW.published_at IS NOT OLD.published_at
                OR NEW.status NOT IN ('published', 'archived')
                OR (NEW.status = 'published' AND NEW.archived_at IS NOT NULL)
                OR (NEW.status = 'archived' AND NEW.archived_at IS NULL)
            )
            BEGIN
                SELECT RAISE(ABORT, 'published query version is immutable');
            END;

            CREATE TRIGGER IF NOT EXISTS database_saved_query_versions_archived_immutable
            BEFORE UPDATE ON database_saved_query_versions
            WHEN OLD.status = 'archived'
            BEGIN
                SELECT RAISE(ABORT, 'archived query version is immutable');
            END;
            """;
        command.ExecuteNonQuery();
    }

    private static readonly string[] EntityTables =
    [
        "database_saved_query_versions",
        "database_saved_queries",
    ];

    private static readonly string[] ConnectionTables =
    [
        "database_connections",
    ];

    private static readonly string[] OrganizationTables =
    [
        "database_idempotency_keys",
        "database_saved_queries",
        "database_saved_query_versions",
        "database_connections",
    ];
}
