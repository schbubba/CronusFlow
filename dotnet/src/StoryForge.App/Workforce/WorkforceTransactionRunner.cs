using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using StoryForge.Workforce.Data;

namespace StoryForge.App.Workforce;

/// <summary>
/// Runs a workforce mutation and its mandatory audit record in one module
/// transaction. An audit failure rolls the mutation back.
/// </summary>
internal sealed class WorkforceTransactionRunner
{
    private readonly WorkforceDbContext _context;

    public WorkforceTransactionRunner(WorkforceDbContext context)
    {
        _context = context ?? throw new ArgumentNullException(nameof(context));
    }

    public async Task<T> RunAsync<T>(
        Func<CancellationToken, Task<T>> command,
        Func<T, CancellationToken, Task> afterChange,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(command);
        ArgumentNullException.ThrowIfNull(afterChange);
        var ownsTransaction = _context.Database.CurrentTransaction is null;
        IDbContextTransaction? transaction = null;
        if (ownsTransaction)
        {
            transaction = await _context.Database
                .BeginTransactionAsync(cancellationToken)
                .ConfigureAwait(false);
        }

        try
        {
            var result = await command(cancellationToken).ConfigureAwait(false);
            await afterChange(result, cancellationToken).ConfigureAwait(false);
            if (transaction is not null)
            {
                await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            }

            return result;
        }
        catch
        {
            if (transaction is not null)
            {
                await transaction.RollbackAsync(CancellationToken.None)
                    .ConfigureAwait(false);
            }

            _context.ChangeTracker.Clear();
            throw;
        }
        finally
        {
            if (transaction is not null)
            {
                await transaction.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
