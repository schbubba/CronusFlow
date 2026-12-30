using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace StoryForge.Workforce.Data;

/// <summary>
/// Starts a module-database transaction only when the context is not already in
/// one. Repository commands can therefore compose inside a host transaction
/// that also carries the mandatory audit record.
/// </summary>
internal sealed class DatabaseTransactionScope : IAsyncDisposable
{
    private readonly IDbContextTransaction? _transaction;

    private DatabaseTransactionScope(IDbContextTransaction? transaction)
    {
        _transaction = transaction;
    }

    public static async Task<DatabaseTransactionScope> BeginAsync(
        DbContext context,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (context.Database.CurrentTransaction is not null)
        {
            return new DatabaseTransactionScope(null);
        }

        var transaction = await context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        return new DatabaseTransactionScope(transaction);
    }

    public Task CommitAsync(CancellationToken cancellationToken = default) =>
        _transaction is null
            ? Task.CompletedTask
            : _transaction.CommitAsync(cancellationToken);

    public ValueTask DisposeAsync() =>
        _transaction is null
            ? ValueTask.CompletedTask
            : _transaction.DisposeAsync();
}
