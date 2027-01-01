using Microsoft.EntityFrameworkCore;
using CronusFlow.Data;

namespace CronusFlow.Reporting.Data;

/// <summary>Module-owned transaction port for multi-aggregate Reporting use cases.</summary>
public sealed class ReportingTransactionRunner : IReportingTransactionRunner
{
    private readonly string _databasePath;
    private readonly ReportLimits _limits;

    public ReportingTransactionRunner(string databasePath, ReportLimits? limits = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _databasePath = Path.GetFullPath(databasePath);
        _limits = limits ?? ReportLimits.Default;
    }

    public async Task<T> ExecuteAsync<T>(
        string organizationId,
        Func<IReportingTransaction, CancellationToken, Task<T>> operation,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ReportingRepository.RequireOrganization(organizationId);
        using var context = ReportingModuleDatabase.CreateDbContext(_databasePath);
        context.UseScope(DataScope.ForOrganization(organizationId));
        await using var transaction = await context.Database
            .BeginTransactionAsync(cancellationToken)
            .ConfigureAwait(false);
        var repository = new ReportingRepository(context, _limits);
        try
        {
            var result = await operation(repository, cancellationToken).ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            return result;
        }
        catch
        {
            await transaction.RollbackAsync(CancellationToken.None).ConfigureAwait(false);
            throw;
        }
    }
}
