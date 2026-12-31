namespace StoryForge.Databases.Data;

/// <summary>
/// Provider-specific PostgreSQL trigger DDL. It is shared with the optional
/// PostgreSQL migration assembly and rollback helper without bringing Npgsql
/// into the module's default SQLite data project.
/// </summary>
internal static class DatabasesPostgreSqlSchemaObjects
{
    internal static readonly Dictionary<string, string[]> RequiredColumns = new(StringComparer.Ordinal)
    {
        ["database_connections"] =
        [
            "organization_id", "connection_id", "name", "engine", "status",
            "config_json", "secret_reference", "version", "verified_at",
            "created_at", "updated_at", "deleted_at",
        ],
        ["database_saved_queries"] =
        [
            "organization_id", "query_id", "name", "connection_id", "status",
            "published_version", "project_id", "row_version", "created_at",
            "updated_at", "deleted_at",
        ],
        ["database_saved_query_versions"] =
        [
            "organization_id", "query_id", "version", "status", "connection_id",
            "project_id", "descriptor_hash", "sql_text", "parameters_json",
            "columns_json", "allowed_uses_json", "default_row_limit",
            "max_row_limit", "timeout_seconds", "created_by", "created_at",
            "published_at", "archived_at",
        ],
        ["database_idempotency_keys"] =
        [
            "organization_id", "idempotency_key", "request_fingerprint",
            "response_status", "response_content_type", "response_location",
            "response_body", "resource_id", "created_at",
        ],
    };

    internal const string PostgreSqlIndexesSql = """
        CREATE UNIQUE INDEX IF NOT EXISTS database_connections_org_name
            ON database_connections (organization_id, lower(name))
            WHERE status <> 'deleted';
        CREATE UNIQUE INDEX IF NOT EXISTS database_saved_queries_org_name
            ON database_saved_queries (organization_id, lower(name))
            WHERE status <> 'deleted';
        """;

    internal static readonly Dictionary<string, string[]> RequiredIndexes = new(StringComparer.Ordinal)
    {
        ["database_connections_org_name"] = ["ON database_connections", "lower(name)", "status <> 'deleted'"],
        ["database_connections_org_status"] = ["ON database_connections"],
        ["database_saved_queries_org_name"] = ["ON database_saved_queries", "lower(name)", "status <> 'deleted'"],
        ["database_saved_queries_org_status"] = ["ON database_saved_queries"],
        ["database_saved_queries_connection"] = ["ON database_saved_queries"],
        ["database_saved_query_versions_query"] = ["ON database_saved_query_versions"],
        ["database_saved_query_versions_connection"] = ["ON database_saved_query_versions"],
        ["database_idempotency_keys_created"] = ["ON database_idempotency_keys"],
    };

    internal static readonly string[] RequiredTriggerNames =
    [
        "database_saved_query_versions_published_immutable",
        "database_saved_query_versions_archived_immutable",
        "database_saved_query_versions_published_delete",
        "database_saved_queries_published_retarget",
    ];

    internal static readonly string[] RequiredFunctionNames =
    [
        "database_saved_query_versions_published_immutable_fn",
        "database_saved_query_versions_archived_immutable_fn",
        "database_saved_query_versions_published_delete_fn",
        "database_saved_queries_published_retarget_fn",
    ];

    internal const string PublishedImmutableFunctionSql = """
        CREATE OR REPLACE FUNCTION database_saved_query_versions_published_immutable_fn()
        RETURNS trigger
        LANGUAGE plpgsql
        AS $$
        BEGIN
            IF OLD.status = 'published' AND (
                NEW.organization_id IS DISTINCT FROM OLD.organization_id
                OR NEW.query_id IS DISTINCT FROM OLD.query_id
                OR NEW.version IS DISTINCT FROM OLD.version
                OR NEW.connection_id IS DISTINCT FROM OLD.connection_id
                OR NEW.project_id IS DISTINCT FROM OLD.project_id
                OR NEW.descriptor_hash IS DISTINCT FROM OLD.descriptor_hash
                OR NEW.sql_text IS DISTINCT FROM OLD.sql_text
                OR NEW.parameters_json IS DISTINCT FROM OLD.parameters_json
                OR NEW.columns_json IS DISTINCT FROM OLD.columns_json
                OR NEW.allowed_uses_json IS DISTINCT FROM OLD.allowed_uses_json
                OR NEW.default_row_limit IS DISTINCT FROM OLD.default_row_limit
                OR NEW.max_row_limit IS DISTINCT FROM OLD.max_row_limit
                OR NEW.timeout_seconds IS DISTINCT FROM OLD.timeout_seconds
                OR NEW.created_by IS DISTINCT FROM OLD.created_by
                OR NEW.created_at IS DISTINCT FROM OLD.created_at
                OR NEW.published_at IS DISTINCT FROM OLD.published_at
                OR NEW.status NOT IN ('published', 'archived')
                OR (NEW.status = 'published' AND NEW.archived_at IS NOT NULL)
                OR (NEW.status = 'archived' AND NEW.archived_at IS NULL)
            ) THEN
                RAISE EXCEPTION 'published query version is immutable' USING ERRCODE = 'check_violation';
            END IF;
            RETURN NEW;
        END;
        $$;
        """;

    internal const string ArchivedImmutableFunctionSql = """
        CREATE OR REPLACE FUNCTION database_saved_query_versions_archived_immutable_fn()
        RETURNS trigger
        LANGUAGE plpgsql
        AS $$
        BEGIN
            IF OLD.status = 'archived' THEN
                RAISE EXCEPTION 'archived query version is immutable' USING ERRCODE = 'check_violation';
            END IF;
            RETURN NEW;
        END;
        $$;
        """;

    internal const string PublishedDeleteFunctionSql = """
        CREATE OR REPLACE FUNCTION database_saved_query_versions_published_delete_fn()
        RETURNS trigger
        LANGUAGE plpgsql
        AS $$
        BEGIN
            IF OLD.status IN ('published', 'archived')
                AND EXISTS (
                    SELECT 1 FROM database_saved_queries q
                    WHERE q.organization_id = OLD.organization_id
                      AND q.query_id = OLD.query_id
                      AND q.status <> 'deleted') THEN
                RAISE EXCEPTION 'published query version cannot be deleted' USING ERRCODE = 'check_violation';
            END IF;
            RETURN OLD;
        END;
        $$;
        """;

    internal const string PublishedRetargetFunctionSql = """
        CREATE OR REPLACE FUNCTION database_saved_queries_published_retarget_fn()
        RETURNS trigger
        LANGUAGE plpgsql
        AS $$
        BEGIN
            IF OLD.published_version IS NOT NULL AND (
                NEW.organization_id IS DISTINCT FROM OLD.organization_id
                OR NEW.query_id IS DISTINCT FROM OLD.query_id
                OR NEW.connection_id IS DISTINCT FROM OLD.connection_id
                OR NEW.project_id IS DISTINCT FROM OLD.project_id
            ) THEN
                RAISE EXCEPTION 'published query parent cannot be retargeted' USING ERRCODE = 'check_violation';
            END IF;
            RETURN NEW;
        END;
        $$;
        """;

    internal const string PublishedImmutableTriggerSql = """
        DROP TRIGGER IF EXISTS database_saved_query_versions_published_immutable ON database_saved_query_versions;
        CREATE TRIGGER database_saved_query_versions_published_immutable
        BEFORE UPDATE ON database_saved_query_versions
        FOR EACH ROW EXECUTE FUNCTION database_saved_query_versions_published_immutable_fn();
        """;

    internal const string ArchivedImmutableTriggerSql = """
        DROP TRIGGER IF EXISTS database_saved_query_versions_archived_immutable ON database_saved_query_versions;
        CREATE TRIGGER database_saved_query_versions_archived_immutable
        BEFORE UPDATE ON database_saved_query_versions
        FOR EACH ROW EXECUTE FUNCTION database_saved_query_versions_archived_immutable_fn();
        """;

    internal const string PublishedDeleteTriggerSql = """
        DROP TRIGGER IF EXISTS database_saved_query_versions_published_delete ON database_saved_query_versions;
        CREATE TRIGGER database_saved_query_versions_published_delete
        BEFORE DELETE ON database_saved_query_versions
        FOR EACH ROW EXECUTE FUNCTION database_saved_query_versions_published_delete_fn();
        """;

    internal const string PublishedRetargetTriggerSql = """
        DROP TRIGGER IF EXISTS database_saved_queries_published_retarget ON database_saved_queries;
        CREATE TRIGGER database_saved_queries_published_retarget
        BEFORE UPDATE ON database_saved_queries
        FOR EACH ROW EXECUTE FUNCTION database_saved_queries_published_retarget_fn();
        """;

    internal const string AllFunctionsSql = PublishedImmutableFunctionSql
        + "\n\n"
        + ArchivedImmutableFunctionSql
        + "\n\n"
        + PublishedDeleteFunctionSql
        + "\n\n"
        + PublishedRetargetFunctionSql;

    internal const string AllTriggersSql = PublishedImmutableTriggerSql
        + "\n\n"
        + ArchivedImmutableTriggerSql
        + "\n\n"
        + PublishedDeleteTriggerSql
        + "\n\n"
        + PublishedRetargetTriggerSql;
}
