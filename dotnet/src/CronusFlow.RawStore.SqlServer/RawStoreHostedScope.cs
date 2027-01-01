using CronusFlow.Platform;
using Microsoft.Data.SqlClient;

namespace CronusFlow.RawStore.SqlServer;

public sealed class RawStoreScopeException : Exception
{
    public RawStoreScopeException(string message, string code = "scope_invalid")
        : base(message)
    {
        Code = code;
    }

    public string Code { get; }
}

public sealed class RawStoreAreaDisabledException : Exception
{
    public RawStoreAreaDisabledException(string area)
        : base($"The hosted raw-store area '{area}' is disabled by default.")
    {
        Area = area;
    }

    public string Area { get; }

    public string Code => "hosted_area_disabled";
}

/// <summary>Verified server-side tenant scope. Client input never creates this type.</summary>
public sealed class RawStoreTenantScope : IEquatable<RawStoreTenantScope>
{
    private RawStoreTenantScope(string organizationId, string? actorUserId)
    {
        OrganizationId = organizationId;
        ActorUserId = actorUserId;
    }

    public string OrganizationId { get; }

    public string? ActorUserId { get; }

    internal static RawStoreTenantScope Create(string organizationId, string? actorUserId = null)
    {
        Validate(organizationId, nameof(organizationId));
        if (actorUserId is not null)
        {
            Validate(actorUserId, nameof(actorUserId));
        }

        return new RawStoreTenantScope(organizationId, actorUserId);
    }

    public static RawStoreTenantScope FromPlatformScope(PlatformModuleScope scope)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return Create(scope.OrganizationId);
    }

    public bool Equals(RawStoreTenantScope? other) =>
        other is not null
        && string.Equals(OrganizationId, other.OrganizationId, StringComparison.Ordinal)
        && string.Equals(ActorUserId, other.ActorUserId, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as RawStoreTenantScope);

    public override int GetHashCode() => HashCode.Combine(OrganizationId, ActorUserId);

    /// <summary>
    /// The verified scope is the only accepted tenant. A client-supplied
    /// organization value is rejected, never trusted or merged.
    /// </summary>
    public static RawStoreTenantScope RequireVerified(
        RawStoreTenantScope? verifiedScope,
        string? clientSuppliedOrganizationId)
    {
        if (verifiedScope is null)
        {
            throw new RawStoreScopeException(
                "A verified server-side tenant scope is required.",
                "tenant_scope_missing");
        }

        Validate(verifiedScope.OrganizationId, nameof(verifiedScope));
        if (clientSuppliedOrganizationId is not null)
        {
            throw new RawStoreScopeException(
                "A client-supplied tenant scope is not accepted.",
                "client_scope_rejected");
        }

        return verifiedScope;
    }

    private static void Validate(string value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > RawStoreSqlServerSchema.IdentifierMaxLength
            || value.Any(char.IsControl)
            || value.Contains('\0'))
        {
            throw new RawStoreScopeException(
                $"A bounded non-empty tenant scope of at most {RawStoreSqlServerSchema.IdentifierMaxLength} characters is required.",
                "tenant_scope_invalid");
        }
    }
}

/// <summary>
/// Hosted area gates. Every area starts disabled; route or worker code must
/// explicitly enable only the areas that passed their gates.
/// </summary>
public sealed class RawStoreHostedAreaGate
{
    public const string PlatformIdentity = "platform-identity";
    public const string OrganizationSecurity = "organization-security";
    public const string Connections = "connections";
    public const string Projects = "projects";
    public const string Runs = "runs";
    public const string Artifacts = "artifacts";
    public const string QaBatches = "qa-batches";
    public const string Exports = "exports";
    public const string Deletion = "deletion";
    public const string Retention = "retention";
    public const string ProjectBackup = "project-backup";

    public static readonly string[] AllAreas =
    [
        PlatformIdentity, OrganizationSecurity, Connections, Projects, Runs,
        Artifacts, QaBatches, Exports, Deletion, Retention, ProjectBackup,
    ];

    private readonly HashSet<string> _enabled;

    public RawStoreHostedAreaGate(IEnumerable<string>? enabledAreas = null)
    {
        _enabled = new HashSet<string>(StringComparer.Ordinal);
        if (enabledAreas is null)
        {
            return;
        }

        foreach (var area in enabledAreas)
        {
            if (!AllAreas.Contains(area, StringComparer.Ordinal))
            {
                throw new ArgumentException($"Unknown hosted raw-store area '{area}'.", nameof(enabledAreas));
            }

            _enabled.Add(area);
        }
    }

    public static RawStoreHostedAreaGate Disabled => new();

    public bool IsEnabled(string area) => _enabled.Contains(area);

    public void RequireEnabled(string area)
    {
        if (!IsEnabled(area))
        {
            throw new RawStoreAreaDisabledException(area);
        }
    }
}

/// <summary>Marker for every hosted raw-store writer that requires explicit tenant scope.</summary>
public interface IRawStoreScopedWriter
{
}

/// <summary>
/// One connection/transaction with explicit tenant context. Context is set
/// inside the transaction and cleared on commit, rollback, exception,
/// cancellation and disposal with a non-cancelled token.
/// </summary>
public sealed class RawStoreScopedSession : IAsyncDisposable
{
    private readonly SqlConnection _connection;
    private readonly SqlTransaction _transaction;
    private bool _finished;

    private RawStoreScopedSession(
        RawStoreTenantScope scope,
        SqlConnection connection,
        SqlTransaction transaction)
    {
        Scope = scope;
        _connection = connection;
        _transaction = transaction;
    }

    public RawStoreTenantScope Scope { get; }

    public SqlConnection Connection => _connection;

    public SqlTransaction Transaction => _transaction;

    public static async Task<RawStoreScopedSession> OpenAsync(
        RawStoreSqlServerOptions options,
        RawStoreTenantScope scope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(options);
        var verified = RawStoreTenantScope.RequireVerified(scope, clientSuppliedOrganizationId: null);
        var connection = new SqlConnection(options.Tenant.CreateConnectionString());
        await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
        SqlTransaction? transaction = null;
        try
        {
            transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
            await RawStoreTenantContext.SetAsync(
                    connection,
                    verified.OrganizationId,
                    verified.ActorUserId,
                    cancellationToken,
                    transaction)
                .ConfigureAwait(false);
            return new RawStoreScopedSession(verified, connection, transaction);
        }
        catch
        {
            if (transaction is not null)
            {
                try
                {
                    await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (SqlException)
                {
                }

                await transaction.DisposeAsync().ConfigureAwait(false);
            }

            await ClearIgnoringErrorsAsync(connection).ConfigureAwait(false);
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task CommitAsync(CancellationToken cancellationToken)
    {
        await _transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
        _finished = true;
        await ClearAsync().ConfigureAwait(false);
    }

    public async Task RollbackAsync(CancellationToken cancellationToken)
    {
        await _transaction.RollbackAsync(cancellationToken).ConfigureAwait(false);
        _finished = true;
        await ClearAsync().ConfigureAwait(false);
    }

    public async ValueTask DisposeAsync()
    {
        try
        {
            if (!_finished)
            {
                try
                {
                    await _transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
                }
                catch (InvalidOperationException)
                {
                }
                catch (SqlException)
                {
                }
            }
        }
        finally
        {
            _finished = true;
            await ClearAsync().ConfigureAwait(false);
            await _transaction.DisposeAsync().ConfigureAwait(false);
            await _connection.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task ClearAsync()
    {
        await RawStoreTenantContext.ClearAsync(_connection, CancellationToken.None)
            .ConfigureAwait(false);
    }

    private static async Task ClearIgnoringErrorsAsync(SqlConnection connection)
    {
        try
        {
            await RawStoreTenantContext.ClearAsync(connection, CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (SqlException)
        {
        }
        catch (InvalidOperationException)
        {
        }
    }
}

/// <summary>Hosted route entry guard: disabled area and client scope fail closed.</summary>
public static class RawStoreHostedRoute
{
    public static async Task<RawStoreScopedSession> OpenAsync(
        RawStoreSqlServerOptions options,
        RawStoreHostedAreaGate gate,
        string area,
        RawStoreTenantScope? verifiedScope,
        string? clientSuppliedOrganizationId,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(gate);
        gate.RequireEnabled(area);
        var scope = RawStoreTenantScope.RequireVerified(
            verifiedScope,
            clientSuppliedOrganizationId);
        return await RawStoreScopedSession.OpenAsync(options, scope, cancellationToken)
            .ConfigureAwait(false);
    }
}
