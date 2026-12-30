using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using StoryForge.Databases.Data;

namespace StoryForge.Databases.Data.PostgreSql.Migrations;

[DbContext(typeof(DatabasesDbContext))]
[Migration("20261230000001_DatabasesPostgreSqlInitialCreate")]
public sealed class DatabasesPostgreSqlInitialCreate : Migration
{
    public const string MigrationId = "20261230000001_DatabasesPostgreSqlInitialCreate";

    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("""
            CREATE TABLE IF NOT EXISTS schema_migrations (
                version integer PRIMARY KEY,
                name text NOT NULL,
                applied_at text NOT NULL
            );

            CREATE TABLE IF NOT EXISTS database_connections (
                organization_id text NOT NULL CHECK (char_length(organization_id) BETWEEN 1 AND 128),
                connection_id text NOT NULL CHECK (char_length(connection_id) BETWEEN 1 AND 128),
                name text NOT NULL CHECK (char_length(name) BETWEEN 1 AND 120),
                engine text NOT NULL CHECK (engine IN ('sqlite', 'postgresql', 'sqlserver')),
                status text NOT NULL CHECK (status IN ('active', 'disabled', 'deleted')),
                config_json text NOT NULL CHECK (
                    char_length(config_json) > 0 AND octet_length(config_json) <= 8192),
                secret_reference text NULL,
                version integer NOT NULL CHECK (version > 0),
                verified_at text NULL,
                created_at text NOT NULL,
                updated_at text NOT NULL,
                deleted_at text NULL,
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
                ON database_connections (organization_id, lower(name))
                WHERE status <> 'deleted';
            CREATE INDEX IF NOT EXISTS database_connections_org_status
                ON database_connections (organization_id, status, created_at, connection_id);

            CREATE TABLE IF NOT EXISTS database_saved_queries (
                organization_id text NOT NULL,
                query_id text NOT NULL CHECK (char_length(query_id) BETWEEN 1 AND 128),
                name text NOT NULL CHECK (char_length(name) BETWEEN 1 AND 120),
                connection_id text NOT NULL,
                status text NOT NULL CHECK (
                    status IN ('draft', 'active', 'archived', 'deleted')),
                published_version integer NULL CHECK (
                    published_version IS NULL OR published_version > 0),
                project_id text NULL,
                row_version integer NOT NULL CHECK (row_version > 0),
                created_at text NOT NULL,
                updated_at text NOT NULL,
                deleted_at text NULL,
                PRIMARY KEY (organization_id, query_id),
                CHECK (
                    (status = 'deleted' AND deleted_at IS NOT NULL)
                    OR (status <> 'deleted' AND deleted_at IS NULL))
            );
            CREATE UNIQUE INDEX IF NOT EXISTS database_saved_queries_org_name
                ON database_saved_queries (organization_id, lower(name))
                WHERE status <> 'deleted';
            CREATE INDEX IF NOT EXISTS database_saved_queries_org_status
                ON database_saved_queries (organization_id, status, updated_at, query_id);
            CREATE INDEX IF NOT EXISTS database_saved_queries_connection
                ON database_saved_queries (organization_id, connection_id);

            CREATE TABLE IF NOT EXISTS database_saved_query_versions (
                organization_id text NOT NULL,
                query_id text NOT NULL,
                version integer NOT NULL CHECK (version > 0),
                status text NOT NULL CHECK (
                    status IN ('draft', 'published', 'archived')),
                connection_id text NOT NULL,
                project_id text NULL,
                descriptor_hash text NOT NULL CHECK (
                    char_length(descriptor_hash) = 64
                    AND descriptor_hash ~ '^[0-9a-f]{64}$'),
                sql_text text NOT NULL CHECK (
                    char_length(sql_text) > 0
                    AND octet_length(sql_text) <= 16384),
                parameters_json text NOT NULL CHECK (
                    char_length(parameters_json) <= 16384),
                columns_json text NOT NULL CHECK (
                    char_length(columns_json) <= 16384),
                allowed_uses_json text NOT NULL CHECK (
                    char_length(allowed_uses_json) <= 256),
                default_row_limit integer NOT NULL CHECK (
                    default_row_limit BETWEEN 1 AND 1000),
                max_row_limit integer NOT NULL CHECK (
                    max_row_limit BETWEEN 1 AND 5000
                    AND max_row_limit >= default_row_limit),
                timeout_seconds integer NOT NULL CHECK (
                    timeout_seconds BETWEEN 1 AND 30),
                created_by text NULL,
                created_at text NOT NULL,
                published_at text NULL,
                archived_at text NULL,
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
                organization_id text NOT NULL,
                idempotency_key text NOT NULL CHECK (
                    char_length(idempotency_key) BETWEEN 1 AND 128),
                request_fingerprint text NOT NULL CHECK (char_length(request_fingerprint) = 64),
                response_status integer NOT NULL CHECK (
                    response_status BETWEEN 100 AND 599),
                response_content_type text NOT NULL,
                response_location text NULL,
                response_body text NULL,
                resource_id text NULL,
                created_at text NOT NULL,
                PRIMARY KEY (organization_id, idempotency_key)
            );
            CREATE INDEX IF NOT EXISTS database_idempotency_keys_created
                ON database_idempotency_keys (created_at);

            INSERT INTO schema_migrations (version, name, applied_at)
            VALUES (
                1,
                'databases_foundation',
                to_char(now() AT TIME ZONE 'UTC', 'YYYY-MM-DD"T"HH24:MI:SS.MS"Z"'))
            ON CONFLICT (version) DO NOTHING;
            """);
        migrationBuilder.Sql(DatabasesPostgreSqlSchemaObjects.AllFunctionsSql);
        migrationBuilder.Sql(DatabasesPostgreSqlSchemaObjects.AllTriggersSql);
    }

    protected override void Down(MigrationBuilder migrationBuilder) =>
        throw new NotSupportedException("StoryForge EF Core migrations are forward-only.");

    protected override void BuildTargetModel(ModelBuilder modelBuilder)
    {
        // Runtime migrations execute the reviewed SQL above. The context model
        // is defined by DatabasesDbContext configurations.
    }
}
