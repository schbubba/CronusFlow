using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using CronusFlow.App.Audit;
using CronusFlow.App.Security;
using CronusFlow.Conductor.Projects;
using CronusFlow.Databases;

namespace CronusFlow.App.Web.Databases;

/// <summary>
/// Organization-scoped database connection and saved-query management API.
/// Every route is human-only in the RBAC policy. Verify, schema and test routes
/// use the host read-only query service; unsupported engines return safe
/// adapter_unavailable errors.
/// </summary>
internal static partial class DatabasesEndpoints
{
    public static void Map(
        WebApplication app,
        IDatabasesStore store,
        RbacService rbac,
        ProjectStore projects,
        AuditTrail? audit = null,
        IDatabaseSecretVault? secretVault = null,
        DatabaseHostPolicy? policy = null,
        DatabaseQueryService? queryService = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(rbac);
        ArgumentNullException.ThrowIfNull(projects);
        var group = app.MapGroup("/api/organizations/{organizationId}/databases");
        var recorder = new DatabasesAuditRecorder(audit);
        var vault = secretVault ?? new UnavailableDatabaseSecretVault();
        var hostPolicy = policy ?? DatabaseHostPolicy.Empty;
        var pathPolicy = new DatabasePathPolicy(hostPolicy);
        var egressPolicy = new DatabaseEgressPolicy(hostPolicy);
        var resolvedQueryService = queryService
            ?? CreateQueryService(store, rbac, audit, vault, hostPolicy);
        MapConnections(
            group, store, rbac, projects, recorder, vault, pathPolicy, egressPolicy, resolvedQueryService);
        MapQueries(group, store, rbac, projects, recorder, pathPolicy, egressPolicy, resolvedQueryService);
    }

    /// <summary>
    /// Builds the single host query runner so management routes, workflow
    /// steps and reporting providers share one bounded execution path.
    /// </summary>
    internal static DatabaseQueryService CreateQueryService(
        IDatabasesStore store,
        RbacService rbac,
        AuditTrail? audit = null,
        IDatabaseSecretVault? secretVault = null,
        DatabaseHostPolicy? policy = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(rbac);
        var vault = secretVault ?? new UnavailableDatabaseSecretVault();
        var hostPolicy = policy ?? DatabaseHostPolicy.Empty;
        return new DatabaseQueryService(
            store,
            rbac,
            new DatabasePathPolicy(hostPolicy),
            new DatabaseEgressPolicy(hostPolicy),
            vault,
            audit,
            [
                new SqliteDatabaseAdapter(),
                new PostgresqlDatabaseAdapter(),
                new SqlServerDatabaseAdapter(),
            ]);
    }
}
