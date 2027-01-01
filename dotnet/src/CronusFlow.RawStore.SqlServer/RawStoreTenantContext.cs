using Microsoft.Data.SqlClient;

namespace CronusFlow.RawStore.SqlServer;

/// <summary>
/// Sets and clears the tenant session context used by the raw-store RLS
/// predicate. The organization key and optional actor key are validated before
/// they are sent to SQL Server.
/// </summary>
public static class RawStoreTenantContext
{
    public const string OrganizationKey = "organization_id";
    public const string ActorKey = "actor_user_id";

    public static async Task SetAsync(
        SqlConnection connection,
        string organizationId,
        string? actorUserId = null,
        CancellationToken cancellationToken = default,
        SqlTransaction? transaction = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ValidateKey(organizationId, nameof(organizationId));
        if (actorUserId is not null)
        {
            ValidateKey(actorUserId, nameof(actorUserId));
        }

        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            EXEC sp_set_session_context @key = N'organization_id', @value = @organization_id, @read_only = 0;
            EXEC sp_set_session_context @key = N'actor_user_id', @value = @actor_user_id, @read_only = 0;
            """;
        command.Parameters.AddWithValue("@organization_id", organizationId);
        command.Parameters.AddWithValue(
            "@actor_user_id",
            (object?)actorUserId ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    public static async Task ClearAsync(
        SqlConnection connection,
        CancellationToken cancellationToken = default,
        SqlTransaction? transaction = null)
    {
        ArgumentNullException.ThrowIfNull(connection);
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            EXEC sp_set_session_context @key = N'organization_id', @value = NULL, @read_only = 0;
            EXEC sp_set_session_context @key = N'actor_user_id', @value = NULL, @read_only = 0;
            """;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static void ValidateKey(string value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > RawStoreSqlServerSchema.IdentifierMaxLength
            || value.Any(char.IsControl)
            || value.Contains('\0'))
        {
            throw new ArgumentException(
                $"A bounded non-empty tenant key of at most {RawStoreSqlServerSchema.IdentifierMaxLength} characters is required.",
                parameterName);
        }
    }
}
