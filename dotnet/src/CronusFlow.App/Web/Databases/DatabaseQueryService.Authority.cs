using System.Diagnostics;
using System.Text.Json;
using CronusFlow.App.Audit;
using CronusFlow.App.Security;
using CronusFlow.Databases;

namespace CronusFlow.App.Web.Databases;

internal sealed partial class DatabaseQueryService
{
    private void RequireHumanOrganizationPermission(
        RbacPrincipal principal,
        string organizationId,
        string permission)
    {
        if (!DatabaseIds.IsSafeOrganizationId(organizationId)
            || !_rbac.IsActive(principal)
            || !principal.IsUser
            || principal.IsAgent
            || !_rbac.CanSeeOrganization(principal, organizationId)
            || !_rbac.HasOrganizationPermission(principal, organizationId, permission))
        {
            throw Forbidden();
        }
    }

    private void RequireExecuteAuthority(
        RbacPrincipal principal,
        string organizationId,
        string use)
    {
        if (!_rbac.IsActive(principal)
            || principal.IsAgent
            || !_rbac.CanSeeOrganization(principal, organizationId)
            || !_rbac.HasOrganizationPermission(
                principal,
                organizationId,
                RbacPermissions.DatabasesExecute))
        {
            throw Forbidden();
        }

        if (use is DatabaseQueryExecutionUses.Test or DatabaseQueryExecutionUses.Reporting
            && !principal.IsUser)
        {
            throw Forbidden();
        }
    }

    private void RequireProjectScopeAuthority(
        RbacPrincipal principal,
        string organizationId,
        string projectId,
        string use)
    {
        var project = _rbac.GetProject(projectId);
        if (project is null
            || !string.Equals(
                RbacService.EffectiveOrganizationId(project),
                organizationId,
                StringComparison.Ordinal))
        {
            throw new DatabaseNotFoundException("The database query project scope was not found.");
        }

        var permission = use switch
        {
            DatabaseQueryExecutionUses.Workflow => RbacPermissions.WorkflowExecute,
            DatabaseQueryExecutionUses.Reporting => RbacPermissions.ReportingGenerate,
            _ => RbacPermissions.ProjectRead,
        };
        if (!_rbac.HasProjectPermission(principal, projectId, permission))
        {
            throw Forbidden();
        }
    }

    private DatabaseConnectionRecord LoadActiveConnection(
        string organizationId,
        string connectionId)
    {
        var record = _store.GetConnection(organizationId, connectionId);
        if (record is null || record.Status == DatabaseConnectionStatuses.Deleted)
        {
            throw new DatabaseNotFoundException("The database connection was not found.");
        }

        if (record.Status != DatabaseConnectionStatuses.Active)
        {
            throw new DatabaseException(
                409,
                DatabaseErrorCodes.Disabled,
                "The database connection is disabled.");
        }

        return record;
    }

    private static DatabaseConnectionConfig ParseConnectionConfig(
        DatabaseConnectionRecord connection)
    {
        var config = DatabaseConnectionConfig.Parse(connection.ConfigJson);
        if (!DatabaseEngines.IsValid(config.Engine))
        {
            throw new DatabaseException(
                400,
                DatabaseErrorCodes.UnsupportedEngine,
                "The database connection engine is not supported.");
        }

        return config;
    }

    private string? ResolveTargetPolicy(
        string organizationId,
        DatabaseConnectionConfig config)
    {
        if (config.IsSqlite)
        {
            return _pathPolicy.ResolveSqlitePath(organizationId, config);
        }

        _egressPolicy.ValidateTargetConfiguration(organizationId, config.Engine, config);
        return null;
    }

    private async Task<DatabaseAdapterConnection> BuildAdapterConnectionAsync(
        string organizationId,
        DatabaseConnectionRecord connection,
        DatabaseConnectionConfig config,
        string? sqliteTarget,
        CancellationToken cancellationToken)
    {
        DatabaseAdapterPinnedTarget? pinned = null;
        if (!config.IsSqlite)
        {
            var destination = await _egressPolicy
                .ResolvePinnedDestinationAsync(organizationId, config.Engine, config, cancellationToken)
                .ConfigureAwait(false);
            pinned = new DatabaseAdapterPinnedTarget(
                destination.PinnedAddress.ToString(),
                destination.Port,
                destination.TlsServerName);
        }

        return new DatabaseAdapterConnection(
            config,
            sqliteTarget,
            pinned,
            organizationId,
            connection.ConnectionId,
            connection.Version);
    }

    private IDatabaseAdapter GetAdapter(DatabaseConnectionConfig config)
    {
        if (!_adapters.TryGetValue(config.Engine, out var adapter))
        {
            throw new DatabaseException(
                503,
                DatabaseErrorCodes.AdapterUnavailable,
                "The database adapter is not available in this build.");
        }

        adapter.ValidateConfiguration(config);
        return adapter;
    }

    private async Task<string?> ResolveSecretIfNeededAsync(
        string organizationId,
        DatabaseConnectionRecord connection,
        DatabaseConnectionConfig config,
        CancellationToken cancellationToken)
    {
        if (config.IsSqlite)
        {
            return null;
        }

        if (connection.SecretReference is null
            || !DatabaseSecretReferences.IsValidFor(
                connection.SecretReference,
                organizationId,
                connection.ConnectionId))
        {
            throw new DatabaseException(
                409,
                DatabaseErrorCodes.SecretMissing,
                "The database connection has no managed secret reference.");
        }

        try
        {
            return await _vault.ResolveAsync(
                    organizationId,
                    connection.ConnectionId,
                    cancellationToken)
                .ConfigureAwait(false)
                ?? throw new DatabaseException(
                    409,
                    DatabaseErrorCodes.SecretMissing,
                    "The database connection secret is missing.");
        }
        catch (DatabaseVaultException)
        {
            throw new DatabaseException(
                503,
                DatabaseErrorCodes.VaultUnavailable,
                "The credential vault is not available; the database operation was refused.");
        }
    }
}
