using System.Globalization;
using System.Text;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using CronusFlow.Data;

namespace CronusFlow.Organization.Data.SqlServer;

internal static class OrganizationSqlServerRoleProvisioning
{
    public static readonly string[] DeniedDatabasePermissions =
    [
        "ALTER ANY SECURITY POLICY",
        "ALTER ANY ROLE",
        "ALTER ANY SCHEMA",
        "CREATE TABLE",
        "CREATE VIEW",
        "CREATE FUNCTION",
        "CREATE PROCEDURE",
        "CREATE TYPE",
        "CREATE SYNONYM",
        "VIEW DEFINITION",
    ];

    public static readonly string[] OwnerGrantPermissions =
    [
        "ALTER ANY SECURITY POLICY",
        "ALTER ANY ROLE",
        "ALTER ANY SCHEMA",
        "CREATE TABLE",
        "CREATE VIEW",
        "CREATE FUNCTION",
        "CREATE PROCEDURE",
        "CREATE TYPE",
        "CREATE SYNONYM",
        "VIEW DEFINITION",
    ];

    public static readonly string[] TenantTablePermissions =
    [
        "SELECT",
        "INSERT",
        "UPDATE",
        "DELETE",
    ];

    public static string EnsureRolesSql => $"""
        IF NOT EXISTS (
            SELECT 1
            FROM sys.database_principals
            WHERE name = N'{OrganizationSqlServerSchemaObjects.OwnerRoleName}'
              AND type = N'R')
        BEGIN
            EXEC(N'CREATE ROLE [{OrganizationSqlServerSchemaObjects.OwnerRoleName}];');
        END
        GRANT CONTROL ON SCHEMA::dbo TO [{OrganizationSqlServerSchemaObjects.OwnerRoleName}]
            WITH GRANT OPTION;
        GRANT {string.Join(", ", OwnerGrantPermissions)}
            TO [{OrganizationSqlServerSchemaObjects.OwnerRoleName}]
            WITH GRANT OPTION;
        DECLARE @databaseName sysname = DB_NAME();
        DECLARE @controlSql nvarchar(4000) =
            N'GRANT CONTROL ON DATABASE::' + QUOTENAME(@databaseName) + N' TO ['
            + N'{OrganizationSqlServerSchemaObjects.OwnerRoleName}' + N'] WITH GRANT OPTION;';
        EXEC(@controlSql);
        IF NOT EXISTS (
            SELECT 1
            FROM sys.database_principals
            WHERE name = N'{OrganizationSqlServerSchemaObjects.TenantRoleName}'
              AND type = N'R')
        BEGIN
            EXEC(N'CREATE ROLE [{OrganizationSqlServerSchemaObjects.TenantRoleName}];');
        END
        IF NOT EXISTS (
            SELECT 1
            FROM sys.database_principals
            WHERE name = N'{OrganizationSqlServerSchemaObjects.PlatformRoleName}'
              AND type = N'R')
        BEGIN
            EXEC(N'CREATE ROLE [{OrganizationSqlServerSchemaObjects.PlatformRoleName}];');
        END
        """;

    public static string[] GetTenantTables(IModel model) =>
        model.GetEntityTypes()
            .Where(entityType => entityType.GetTableName() is not null)
            .Where(entityType => entityType.GetProperties().Any(property =>
                !property.IsNullable
                && string.Equals(
                    property.GetColumnName(),
                    "organization_id",
                    StringComparison.OrdinalIgnoreCase)))
            .Select(entityType => entityType.GetTableName()!)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(table => table, StringComparer.Ordinal)
            .ToArray();

    public static string BuildDataPermissionsSql(
        IReadOnlyList<string> tenantTables,
        IReadOnlyList<string> platformTables)
    {
        var builder = new StringBuilder();
        foreach (var table in tenantTables.OrderBy(table => table, StringComparer.Ordinal))
        {
            builder.AppendLine(
                $"GRANT {string.Join(", ", TenantTablePermissions)} ON dbo.[{table}] "
                + $"TO [{OrganizationSqlServerSchemaObjects.TenantRoleName}];");
        }

        foreach (var table in platformTables.OrderBy(table => table, StringComparer.Ordinal))
        {
            builder.AppendLine(
                $"GRANT {string.Join(", ", TenantTablePermissions)} ON dbo.[{table}] "
                + $"TO [{OrganizationSqlServerSchemaObjects.PlatformRoleName}];");
        }

        foreach (var role in new[]
                 {
                     OrganizationSqlServerSchemaObjects.TenantRoleName,
                     OrganizationSqlServerSchemaObjects.PlatformRoleName,
                 })
        {
            foreach (var table in OrganizationSqlServerSchemaObjects.NonTenantTables
                         .OrderBy(table => table, StringComparer.Ordinal))
            {
                builder.AppendLine(
                    $"DENY {string.Join(", ", TenantTablePermissions)} ON dbo.[{table}] TO [{role}];");
            }

            builder.AppendLine(
                $"DENY {string.Join(", ", DeniedDatabasePermissions)} TO [{role}];");
            builder.AppendLine($"DENY ALTER ON SCHEMA::dbo TO [{role}];");
        }

        return builder.ToString();
    }

    public static async Task<bool> IsOwnerOrMigrationAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT CASE
                WHEN COALESCE(IS_MEMBER(N'{OrganizationSqlServerSchemaObjects.OwnerRoleName}'), 0) = 1
                  OR COALESCE(IS_MEMBER(N'db_owner'), 0) = 1
                  OR COALESCE(IS_SRVROLEMEMBER(N'sysadmin'), 0) = 1
                THEN 1
                ELSE 0
            END;
            """;
        var result = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return result is not null
            && Convert.ToInt32(result, CultureInfo.InvariantCulture) == 1;
    }

    public static async Task ApplyAsync(
        DbContext context,
        bool includeTablePermissions,
        CancellationToken cancellationToken)
    {
        await context.Database
            .ExecuteSqlRawAsync(EnsureRolesSql, cancellationToken)
            .ConfigureAwait(false);
        if (!includeTablePermissions)
        {
            return;
        }

        var tenantTables = GetTenantTables(context.Model);
        await context.Database
            .ExecuteSqlRawAsync(
                BuildDataPermissionsSql(
                    tenantTables,
                    OrganizationSqlServerSchemaObjects.PlatformTemplateTables),
                cancellationToken)
            .ConfigureAwait(false);
    }
}
