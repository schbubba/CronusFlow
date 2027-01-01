namespace CronusFlow.RawStore.SqlServer;

/// <summary>
/// Generates the SQL Server schema from <see cref="RawStoreSqlServerCatalogue"/>.
/// All table, column, index, constraint and key-width rules live in the typed
/// catalogue; this file only renders DDL and security policy text.
/// </summary>
internal static class RawStoreSqlServerSchema
{
    public const string PlatformModuleName = "raw-store-platform";
    public const string TenantModuleName = "raw-store-tenant";
    public const int SchemaVersion = 1;
    public const int IdentifierMaxLength = 128;
    public const string OwnerRoleName = "storyforge_rawstore_owner";
    public const string PlatformRoleName = "storyforge_raw_platform_app";
    public const string TenantRoleName = "storyforge_raw_tenant_app";
    public const string PredicateFunctionName = "fn_cronusflow_raw_tenant_predicate";
    public const string SecurityPolicyName = "RawStoreTenantIsolationPolicy";
    public const string Bin2Collation = "Latin1_General_100_BIN2";
    public const string LoginNameCollation = "Latin1_General_100_CI_AS_SC";
    public const int MaxClusteredKeyBytes = RawStoreTableDefinition.ClusteredKeyLimitBytes;
    public const int MaxNonclusteredKeyBytes = RawStoreTableDefinition.NonclusteredKeyLimitBytes;

    public static readonly RawStoreTableDefinition[] PlatformTableDefinitions =
        RawStoreSqlServerCatalogue.PlatformTables;

    public static readonly RawStoreTableDefinition[] TenantTableDefinitions =
        RawStoreSqlServerCatalogue.TenantTables;

    public static readonly string[] PlatformTables = PlatformTableDefinitions
        .Select(table => table.Name)
        .ToArray();

    public static readonly string[] TenantTables = TenantTableDefinitions
        .Select(table => table.Name)
        .ToArray();

    public static readonly string[] PlatformAppTables = PlatformTables;

    public static readonly string[] TenantAppTables = TenantTables;

    public static readonly string[] PlatformStatements = BuildStatements(PlatformTableDefinitions);

    public static readonly string[] TenantStatements = BuildStatements(TenantTableDefinitions);

    public static readonly string PredicateFunctionSql = $"""
        CREATE OR ALTER FUNCTION dbo.{PredicateFunctionName}
            (@organization_id nvarchar(128))
        RETURNS TABLE
        WITH SCHEMABINDING
        AS
        RETURN (
            SELECT 1 AS [allowed]
            WHERE @organization_id IS NOT NULL
              AND @organization_id COLLATE {Bin2Collation} <> N''
              AND @organization_id COLLATE {Bin2Collation}
                  = CAST(SESSION_CONTEXT(N'organization_id') AS nvarchar(128))
        );
        """;

    public static readonly string DropSecurityPolicySql = $"""
        IF OBJECT_ID(N'dbo.{SecurityPolicyName}', N'SP') IS NOT NULL
            DROP SECURITY POLICY dbo.{SecurityPolicyName};
        """;

    public static string BuildSecurityPolicySql()
    {
        var parts = new List<string>();
        foreach (var table in TenantTables)
        {
            parts.Add($"ADD FILTER PREDICATE dbo.{PredicateFunctionName}(organization_id) ON dbo.{table}");
            parts.Add($"ADD BLOCK PREDICATE dbo.{PredicateFunctionName}(organization_id) ON dbo.{table} AFTER INSERT");
            parts.Add($"ADD BLOCK PREDICATE dbo.{PredicateFunctionName}(organization_id) ON dbo.{table} AFTER UPDATE");
        }

        return $"""
            CREATE SECURITY POLICY dbo.{SecurityPolicyName}
                {string.Join(",\n    ", parts)}
            WITH (STATE = ON);
            """;
    }

    private static string[] BuildStatements(RawStoreTableDefinition[] tables)
    {
        RawStoreSqlServerCatalogue.Validate();
        var statements = new List<string>();
        foreach (var table in tables)
        {
            statements.Add(BuildCreateTableSql(table));
            foreach (var index in table.Indexes.Where(index => !index.IsConstraint))
            {
                statements.Add(BuildCreateIndexSql(table, index));
            }
        }

        return [.. statements];
    }

    private static string BuildCreateTableSql(RawStoreTableDefinition table)
    {
        var parts = new List<string>();
        foreach (var column in table.Columns)
        {
            parts.Add(BuildColumnSql(column));
        }

        foreach (var index in table.Indexes.Where(index => index.Kind == RawStoreIndexKind.PrimaryKey))
        {
            parts.Add($"CONSTRAINT {index.Name} PRIMARY KEY ({index.ColumnListSql})");
        }

        foreach (var check in table.Checks)
        {
            parts.Add($"CONSTRAINT {check.Name} CHECK ({check.Expression})");
        }

        foreach (var index in table.Indexes.Where(index => index.Kind == RawStoreIndexKind.UniqueConstraint))
        {
            parts.Add($"CONSTRAINT {index.Name} UNIQUE ({index.ColumnListSql})");
        }

        foreach (var foreignKey in table.ForeignKeys)
        {
            parts.Add(
                $"CONSTRAINT {foreignKey.Name} FOREIGN KEY ({string.Join(", ", foreignKey.Columns)}) " +
                $"REFERENCES dbo.{foreignKey.ReferenceTable} ({string.Join(", ", foreignKey.ReferenceColumns)})");
        }

        return $"""
            CREATE TABLE dbo.{table.Name} (
                {string.Join(",\n    ", parts)}
            );
            """;
    }

    private static string BuildColumnSql(RawStoreColumnDefinition column)
    {
        var parts = new List<string> { column.Name, column.SqlType };
        if (column.IsText)
        {
            parts.Add($"COLLATE {column.CollationSql}");
        }

        if (column.Identity)
        {
            parts.Add("IDENTITY(1,1)");
        }

        parts.Add(column.Nullable ? "NULL" : "NOT NULL");
        if (column.DefaultName is not null)
        {
            parts.Add($"CONSTRAINT {column.DefaultName} DEFAULT ({column.DefaultExpression})");
        }

        return string.Join(" ", parts);
    }

    private static string BuildCreateIndexSql(RawStoreTableDefinition table, RawStoreIndexDefinition index)
    {
        var prefix = index.IsUnique ? "CREATE UNIQUE INDEX" : "CREATE INDEX";
        var filter = index.Filter is null ? string.Empty : $"\n    WHERE {index.Filter}";
        return $"{prefix} {index.Name}\n    ON dbo.{table.Name} ({index.ColumnListSql}){filter};";
    }
}
