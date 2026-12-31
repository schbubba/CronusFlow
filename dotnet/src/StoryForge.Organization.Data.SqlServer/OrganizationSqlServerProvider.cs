using System.Data.Common;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using StoryForge.Data;

namespace StoryForge.Organization.Data.SqlServer;

/// <summary>
/// Optional SQL Server EF Core provider for the Organization module. It is
/// referenced only by host configuration and opt-in tests, never by the default
/// SQLite host composition.
/// </summary>
public sealed class OrganizationSqlServerProvider : IStoryForgeDbContextProvider
{
    private readonly string _connectionString;

    public OrganizationSqlServerProvider(OrganizationSqlServerOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        Options = options;
        _connectionString = options.CreateConnectionString();
    }

    public OrganizationSqlServerOptions Options { get; }

    public StoryForgeDataProvider Provider => StoryForgeDataProvider.SqlServer;

    internal string CreateConnectionString() => _connectionString;

    public void Configure(
        DbContextOptionsBuilder builder,
        StoryForgeDiagnosticsCollector? diagnostics)
    {
        ArgumentNullException.ThrowIfNull(builder);
        _ = diagnostics;
        builder.UseSqlServer(_connectionString);
        builder.ReplaceService<IModelCustomizer, OrganizationSqlServerModelCustomizer>();
        builder.AddInterceptors(new OrganizationSqlServerSessionInterceptor());
    }

    internal sealed class OrganizationSqlServerSessionInterceptor : DbConnectionInterceptor
    {
        private const string SessionSql =
            "SET QUOTED_IDENTIFIER ON; SET ANSI_NULLS ON;";

        public override void ConnectionOpened(
            DbConnection connection,
            ConnectionEndEventData eventData)
        {
            if (connection is SqlConnection)
            {
                using var command = connection.CreateCommand();
                command.CommandText = SessionSql;
                command.ExecuteNonQuery();
            }
        }

        public override async Task ConnectionOpenedAsync(
            DbConnection connection,
            ConnectionEndEventData eventData,
            CancellationToken cancellationToken = default)
        {
            if (connection is SqlConnection)
            {
                await using var command = connection.CreateCommand();
                command.CommandText = SessionSql;
                await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            }
        }
    }
}
