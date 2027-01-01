using System.Globalization;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore.Metadata;
using CronusFlow.Data;

namespace CronusFlow.Organization.Data.SqlServer;

internal static partial class OrganizationSqlServerSchemaValidator
{
    private static async Task<CronusFlowSchemaValidation> ValidateRolePermissionsAsync(
        SqlConnection connection,
        SqlTransaction? transaction,
        IModel model,
        CancellationToken cancellationToken)
    {
        var ownerRole = OrganizationSqlServerSchemaObjects.OwnerRoleName;
        var tenantRole = OrganizationSqlServerSchemaObjects.TenantRoleName;
        var platformRole = OrganizationSqlServerSchemaObjects.PlatformRoleName;
        var roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var command = CreateCommand(
            connection,
            transaction,
            """
                SELECT name
                FROM sys.database_principals
                WHERE type = N'R'
                  AND name IN (@ownerRole, @tenantRole, @platformRole);
                """,
            ("@ownerRole", ownerRole),
            ("@tenantRole", tenantRole),
            ("@platformRole", platformRole)))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                roles.Add(reader.GetString(0));
            }
        }

        var missingRoles = new[] { ownerRole, tenantRole, platformRole }
            .Where(role => !roles.Contains(role))
            .OrderBy(role => role, StringComparer.Ordinal)
            .ToArray();
        if (missingRoles.Length > 0)
        {
            return CronusFlowSchemaValidation.Fail(
                $"Required SQL Server roles are missing: {string.Join(", ", missingRoles)}.");
        }

        await using (var command = CreateCommand(
            connection,
            transaction,
            """
                SELECT role_principal.name, member_principal.name
                FROM sys.database_role_members AS membership
                JOIN sys.database_principals AS role_principal
                  ON role_principal.principal_id = membership.role_principal_id
                JOIN sys.database_principals AS member_principal
                  ON member_principal.principal_id = membership.member_principal_id
                WHERE member_principal.name IN (@ownerRole, @tenantRole, @platformRole);
                """,
            ("@ownerRole", ownerRole),
            ("@tenantRole", tenantRole),
            ("@platformRole", platformRole)))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var parent = reader.GetString(0);
                var member = reader.GetString(1);
                return CronusFlowSchemaValidation.Fail(
                    $"SQL Server role '{member}' must remain separate and cannot be a member of '{parent}'.");
            }
        }

        await using (var command = CreateCommand(
            connection,
            transaction,
            """
                SELECT COUNT(*)
                FROM sys.tables AS table_object
                JOIN sys.database_principals AS owner
                  ON owner.principal_id = table_object.principal_id
                WHERE owner.name IN (@tenantRole, @platformRole);
                """,
            ("@tenantRole", tenantRole),
            ("@platformRole", platformRole)))
        {
            var ownedTables = Convert.ToInt32(
                await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
                CultureInfo.InvariantCulture);
            if (ownedTables > 0)
            {
                return CronusFlowSchemaValidation.Fail(
                    "Runtime SQL Server roles must not own Organization schema tables.");
            }
        }

        var actual = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        await using (var command = CreateCommand(
            connection,
            transaction,
            """
                SELECT grantee.name,
                       permission.class,
                       permission.minor_id,
                       CASE
                           WHEN permission.class = 0 THEN N''
                           WHEN permission.class = 3 THEN SCHEMA_NAME(permission.major_id)
                           WHEN permission.class = 1 THEN OBJECT_NAME(permission.major_id)
                           ELSE CONVERT(nvarchar(128), permission.major_id)
                       END,
                       permission.permission_name,
                       permission.state
                FROM sys.database_permissions AS permission
                JOIN sys.database_principals AS grantee
                  ON grantee.principal_id = permission.grantee_principal_id
                WHERE grantee.name IN (@ownerRole, @tenantRole, @platformRole)
                  AND permission.state IN (N'G', N'W', N'D');
                """,
            ("@ownerRole", ownerRole),
            ("@tenantRole", tenantRole),
            ("@platformRole", platformRole)))
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                var grantee = reader.GetString(0);
                var permissionClass = Convert.ToInt32(reader.GetValue(1), CultureInfo.InvariantCulture);
                var minorId = Convert.ToInt32(reader.GetValue(2), CultureInfo.InvariantCulture);
                if (minorId != 0)
                {
                    return CronusFlowSchemaValidation.Fail(
                        $"Unexpected column permission for SQL Server role '{grantee}'.");
                }

                var major = reader.IsDBNull(3) ? string.Empty : reader.GetString(3);
                var permissionName = reader.GetString(4);
                var state = string.Equals(reader.GetString(5), "D", StringComparison.OrdinalIgnoreCase)
                    ? "D"
                    : "G";
                actual.Add(PermissionKey(grantee, permissionClass, major, permissionName, state));
            }
        }

        var expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var table in OrganizationSqlServerRoleProvisioning.GetTenantTables(model))
        {
            foreach (var permission in OrganizationSqlServerRoleProvisioning.TenantTablePermissions)
            {
                expected.Add(PermissionKey(tenantRole, 1, table, permission, "G"));
            }
        }

        foreach (var table in OrganizationSqlServerSchemaObjects.PlatformTemplateTables)
        {
            foreach (var permission in OrganizationSqlServerRoleProvisioning.TenantTablePermissions)
            {
                expected.Add(PermissionKey(platformRole, 1, table, permission, "G"));
            }
        }

        foreach (var role in new[] { tenantRole, platformRole })
        {
            foreach (var table in OrganizationSqlServerSchemaObjects.NonTenantTables)
            {
                foreach (var permission in OrganizationSqlServerRoleProvisioning.TenantTablePermissions)
                {
                    expected.Add(PermissionKey(role, 1, table, permission, "D"));
                }
            }

            foreach (var permission in OrganizationSqlServerRoleProvisioning.DeniedDatabasePermissions)
            {
                expected.Add(PermissionKey(role, 0, string.Empty, permission, "D"));
            }

            expected.Add(PermissionKey(role, 3, SchemaName, "ALTER", "D"));
        }

        foreach (var permission in OrganizationSqlServerRoleProvisioning.OwnerGrantPermissions)
        {
            expected.Add(PermissionKey(ownerRole, 0, string.Empty, permission, "G"));
        }

        expected.Add(PermissionKey(ownerRole, 0, string.Empty, "CONTROL", "G"));
        expected.Add(PermissionKey(ownerRole, 3, SchemaName, "CONTROL", "G"));

        var missing = expected.Except(actual, StringComparer.OrdinalIgnoreCase)
            .OrderBy(key => key, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var unexpected = actual.Except(expected, StringComparer.OrdinalIgnoreCase)
            .OrderBy(key => key, StringComparer.OrdinalIgnoreCase)
            .ToArray();
        if (missing.Length > 0 || unexpected.Length > 0)
        {
            return CronusFlowSchemaValidation.Fail(
                "The SQL Server role permission set does not match the required least-privilege grants "
                + $"(missing: {string.Join(", ", missing)}; unexpected: {string.Join(", ", unexpected)}).");
        }

        return CronusFlowSchemaValidation.Pass();
    }

    private static string PermissionKey(
        string grantee,
        int permissionClass,
        string major,
        string permission,
        string state) =>
        $"{grantee}|{permissionClass}|{major}|{permission}|{state}";
}
