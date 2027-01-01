using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Organization.Data;

internal sealed partial class OrganizationStructureRepository :
    IOrganizationUnitRepository,
    IOrganizationRelationshipRepository
{
    private readonly OrganizationDbContext _context;
    private readonly TrustedDataScopeSource _trustedScopes;

    public OrganizationStructureRepository(
        OrganizationDbContext context,
        TrustedDataScopeSource? trustedScopes = null)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
        _trustedScopes = trustedScopes ?? OrganizationModuleDatabase.CreateHostTrustedScopeSource();
    }

    private async Task<T> InTransactionAsync<T>(
        Func<Task<T>> action,
        CancellationToken cancellationToken)
    {
        if (_context.Database.CurrentTransaction is not null)
        {
            return await action().ConfigureAwait(false);
        }

        await using var transaction = await _context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        try
        {
            var result = await action().ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return result;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            _context.ChangeTracker.Clear();
            throw;
        }
    }

    private void RequireOrganizationScope(string organizationId)
    {
        if (string.IsNullOrWhiteSpace(organizationId))
        {
            throw new OrganizationValidationException("organizationId is required.");
        }

        DataScopeGuard.ValidateOrganizationScope(_context.ActiveScope, organizationId);
    }

    private static bool IsConstraintViolation(DbUpdateException exception) =>
        exception.InnerException is SqliteException { SqliteErrorCode: 19 };
}
