using System.Text;

namespace CronusFlow.Organization.Data.SqlServer;

internal sealed record OrganizationSqlServerTrigger(string Name, string Table, string Sql);

internal static class OrganizationSqlServerSchemaObjects
{
    public const string PredicateFunctionName = "fn_cronusflow_tenant_predicate";
    public const string TenantPolicyName = "TenantIsolationPolicy";
    // Platform templates are owned by one reserved platform organization key and
    // stay outside tenant access: only storyforge_platform (or db_owner) with the
    // platform session context can read or write those rows. Composite ownership
    // foreign keys keep tenant rows from referencing platform or other-tenant rows.
    public const string PlatformOrganizationId = "__storyforge_platform__";
    public const string OwnerRoleName = "storyforge_organization_owner";
    public const string TenantRoleName = "storyforge_tenant_app";
    public const string PlatformRoleName = "storyforge_platform";

    public static readonly string[] NonTenantTables =
    [
        "storyforge_schema",
    ];

    public static readonly string[] TemplateChildTables =
    [
        "template_job_definition_duties",
        "template_job_definitions",
        "template_policy_associations",
        "template_position_definitions",
        "template_position_responsibilities",
        "template_responsibility_definitions",
        "template_role_authorities",
        "template_role_definitions",
        "template_role_responsibilities",
        "template_schedule_expectations",
        "template_unit_definitions",
        "template_unit_responsibilities",
        "template_workflow_associations",
        "template_workforce_requirements",
    ];

    public static readonly string[] PlatformTemplateTables =
    [
        "organization_templates",
        "organization_template_versions",
        .. TemplateChildTables,
    ];

    public static readonly IReadOnlyList<OrganizationSqlServerTrigger> Triggers = BuildTriggers();

    public static readonly string PredicateFunctionSql = $"""
        CREATE OR ALTER FUNCTION dbo.fn_cronusflow_tenant_predicate
            (@organization_id nvarchar(450))
        RETURNS TABLE
        WITH SCHEMABINDING
        AS
        RETURN (
            SELECT 1 AS [allowed]
            WHERE @organization_id IS NOT NULL
              AND @organization_id COLLATE Latin1_General_100_BIN2 <> N''
              AND @organization_id COLLATE Latin1_General_100_BIN2
                  = CAST(SESSION_CONTEXT(N'organization_id') AS nvarchar(450))
              AND (
                  (@organization_id COLLATE Latin1_General_100_BIN2
                       <> N'{PlatformOrganizationId}'
                   AND ISNULL(IS_MEMBER(N'{PlatformRoleName}'), 0) = 0)
                  OR (@organization_id COLLATE Latin1_General_100_BIN2
                          = N'{PlatformOrganizationId}'
                      AND (ISNULL(IS_MEMBER(N'{PlatformRoleName}'), 0) = 1
                           OR ISNULL(IS_MEMBER(N'db_owner'), 0) = 1))
              )
        );
        """;

    public static readonly string DropTenantPolicySql = """
        IF OBJECT_ID(N'dbo.TenantIsolationPolicy', N'SP') IS NOT NULL
            DROP SECURITY POLICY dbo.TenantIsolationPolicy;
        """;

    private static IReadOnlyList<OrganizationSqlServerTrigger> BuildTriggers()
    {
        var triggers = new List<OrganizationSqlServerTrigger>();
        foreach (var table in TemplateChildTables)
        {
            triggers.Add(DraftChildTrigger(table, "insert", "INSERT", "inserted"));
            triggers.Add(DraftChildTrigger(table, "update", "UPDATE", "inserted, deleted"));
            triggers.Add(DraftChildTrigger(table, "delete", "DELETE", "deleted"));
        }

        triggers.Add(new OrganizationSqlServerTrigger(
            "organization_unit_history_no_delete",
            "organization_unit_history",
            """
            CREATE OR ALTER TRIGGER dbo.organization_unit_history_no_delete
            ON dbo.organization_unit_history
            INSTEAD OF DELETE
            AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS (SELECT 1 FROM deleted)
                BEGIN
                    THROW 50001, 'organization_unit_history rows are append-only', 1;
                END
            END;
            """));
        triggers.Add(new OrganizationSqlServerTrigger(
            "organization_unit_history_close_only",
            "organization_unit_history",
            BuildHistoryCloseOnlyTrigger()));
        triggers.Add(new OrganizationSqlServerTrigger(
            "trg_organization_template_adoptions_template_match",
            "organization_template_adoptions",
            """
            CREATE OR ALTER TRIGGER dbo.trg_organization_template_adoptions_template_match
            ON dbo.organization_template_adoptions
            AFTER INSERT
            AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS (
                    SELECT 1
                    FROM inserted AS i
                    LEFT JOIN dbo.organization_template_versions AS v
                        ON v.template_version_id = i.template_version_id
                    WHERE COALESCE(v.template_id, N'') <> i.template_id
                )
                BEGIN
                    THROW 50003, 'Adoption template_id must match the pinned version.', 1;
                END
            END;
            """));
        triggers.Add(new OrganizationSqlServerTrigger(
            "trg_organization_template_versions_published_delete",
            "organization_template_versions",
            """
            CREATE OR ALTER TRIGGER dbo.trg_organization_template_versions_published_delete
            ON dbo.organization_template_versions
            AFTER DELETE
            AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS (
                    SELECT 1
                    FROM deleted AS d
                    WHERE d.status <> N'draft'
                )
                BEGIN
                    THROW 50004, 'Published template versions are immutable.', 1;
                END
            END;
            """));
        triggers.Add(new OrganizationSqlServerTrigger(
            "trg_organization_template_versions_published_update",
            "organization_template_versions",
            """
            CREATE OR ALTER TRIGGER dbo.trg_organization_template_versions_published_update
            ON dbo.organization_template_versions
            AFTER UPDATE
            AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS (
                    SELECT 1
                    FROM deleted AS d
                    WHERE d.status <> N'draft'
                      AND NOT EXISTS (
                          SELECT 1
                          FROM inserted AS i
                          WHERE i.template_version_id = d.template_version_id
                      )
                )
                BEGIN
                    THROW 50004, 'Published template versions are immutable.', 1;
                END
                IF EXISTS (
                    SELECT 1
                    FROM deleted AS d
                    JOIN inserted AS i
                        ON i.template_version_id = d.template_version_id
                    WHERE d.status <> N'draft'
                      AND (
                          i.template_id <> d.template_id
                          OR i.version_no <> d.version_no
                          OR COALESCE(i.changelog, N'') <> COALESCE(d.changelog, N'')
                          OR COALESCE(i.content_hash, N'') <> COALESCE(d.content_hash, N'')
                          OR COALESCE(i.published_at, N'') <> COALESCE(d.published_at, N'')
                          OR COALESCE(i.published_by_principal_id, N'')
                              <> COALESCE(d.published_by_principal_id, N'')
                          OR i.status NOT IN (N'published', N'deprecated')
                      )
                )
                BEGIN
                    THROW 50004, 'Published template versions are immutable.', 1;
                END
            END;
            """));
        return triggers;
    }

    private static OrganizationSqlServerTrigger DraftChildTrigger(
        string table,
        string operation,
        string eventName,
        string rowSources)
    {
        var name = $"trg_{table}_draft_{operation}";
        var checks = new List<string>();
        foreach (var source in rowSources.Split(',', StringSplitOptions.TrimEntries))
        {
            var alias = source[0].ToString();
            checks.Add($"""
                EXISTS (
                    SELECT 1
                    FROM {source} AS {alias}
                    LEFT JOIN dbo.organization_template_versions AS v
                        ON v.template_version_id = {alias}.template_version_id
                    WHERE COALESCE(v.status, N'') <> N'draft'
                )
                """);
        }

        var condition = string.Join("\n                OR ", checks);
        var sql = $"""
            CREATE OR ALTER TRIGGER dbo.{name}
            ON dbo.{table}
            AFTER {eventName}
            AS
            BEGIN
                SET NOCOUNT ON;
                IF {condition}
                BEGIN
                    THROW 50004, 'Published template versions are immutable.', 1;
                END
            END;
            """;
        return new OrganizationSqlServerTrigger(name, table, sql);
    }

    private static string BuildHistoryCloseOnlyTrigger()
    {
        var immutableColumns = new[]
        {
            "history_id",
            "organization_id",
            "unit_id",
            "valid_from",
            "parent_unit_id",
            "unit_type",
            "name",
            "code",
            "status",
            "change_reason",
            "changed_by_principal_id",
            "recorded_at",
        };
        var differences = string.Join(
            "\n                          OR ",
            immutableColumns.Select(column =>
                $"(i.{column} <> d.{column} OR (i.{column} IS NULL AND d.{column} IS NOT NULL) OR (i.{column} IS NOT NULL AND d.{column} IS NULL))"));
        return $"""
            CREATE OR ALTER TRIGGER dbo.organization_unit_history_close_only
            ON dbo.organization_unit_history
            INSTEAD OF UPDATE
            AS
            BEGIN
                SET NOCOUNT ON;
                IF EXISTS (
                    SELECT 1
                    FROM inserted AS i
                    LEFT JOIN deleted AS d
                        ON d.history_id = i.history_id
                    WHERE d.history_id IS NULL
                )
                OR EXISTS (
                    SELECT 1
                    FROM deleted AS d
                    LEFT JOIN inserted AS i
                        ON i.history_id = d.history_id
                    WHERE i.history_id IS NULL
                )
                OR EXISTS (
                    SELECT 1
                    FROM inserted AS i
                    JOIN deleted AS d
                        ON d.history_id = i.history_id
                    WHERE d.valid_to IS NOT NULL
                       OR i.valid_to IS NULL
                       OR {differences}
                )
                BEGIN
                    THROW 50002, 'organization_unit_history rows are append-only', 1;
                END
                UPDATE target
                SET valid_to = i.valid_to
                FROM dbo.organization_unit_history AS target
                JOIN inserted AS i
                    ON i.history_id = target.history_id
                JOIN deleted AS d
                    ON d.history_id = i.history_id;
            END;
            """;
    }

    internal static string BuildTenantPolicySql(IReadOnlyList<string> tables)
    {
        var builder = new StringBuilder();
        builder.AppendLine("CREATE SECURITY POLICY dbo.TenantIsolationPolicy");
        var definitions = new List<string>();
        foreach (var table in tables)
        {
            definitions.Add(
                $"ADD FILTER PREDICATE dbo.{PredicateFunctionName}([organization_id]) ON dbo.[{table}]");
            definitions.Add(
                $"ADD BLOCK PREDICATE dbo.{PredicateFunctionName}([organization_id]) ON dbo.[{table}] AFTER INSERT");
            definitions.Add(
                $"ADD BLOCK PREDICATE dbo.{PredicateFunctionName}([organization_id]) ON dbo.[{table}] AFTER UPDATE");
        }

        builder.AppendLine("    " + string.Join(",\n    ", definitions));
        builder.AppendLine("    WITH (STATE = ON);");
        return builder.ToString();
    }
}
