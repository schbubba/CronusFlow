using System.Globalization;
using Microsoft.Data.SqlClient;

namespace CronusFlow.RawStore.SqlServer;

public sealed record RawStoreIdempotencyRequest(
    string OrganizationId,
    string ProjectId,
    string ActorUserId,
    string RouteKey,
    string IdempotencyKey,
    string RequestFingerprint,
    int ResponseStatus,
    string? ResourceId,
    int? ResourceVersion,
    string? ResponseJson,
    string CreatedAt,
    string ExpiresAt);

public sealed record RawStoreIdempotencyRecord(
    string Outcome,
    int ResponseStatus,
    string? ResourceId,
    int? ResourceVersion,
    string? ResponseJson,
    byte[] KeyHash);

/// <summary>
/// Hosted raw-store idempotency write path. A duplicate hash reads the stored
/// row and compares the complete natural key and request fingerprint before
/// it replays a response; a mismatch throws and fails closed.
/// </summary>
public static class RawStoreIdempotencyRepository
{
    public static async Task<RawStoreIdempotencyRecord> WriteAsync(
        SqlConnection connection,
        RawStoreIdempotencyRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(request);
        var hash = RawStoreIdempotencyKey.ComputeHash(
            request.OrganizationId,
            request.ProjectId,
            request.ActorUserId,
            request.RouteKey,
            request.IdempotencyKey);
        try
        {
            await using var insert = connection.CreateCommand();
            insert.CommandText = """
                INSERT INTO dbo.project_subresource_idempotency
                    (organization_id, project_id, actor_user_id, route_key, idempotency_key,
                     request_fingerprint, response_status, resource_id, resource_version,
                     response_json, created_at, expires_at, key_version, key_hash)
                VALUES (@org, @project, @actor, @route, @key, @fingerprint, @status,
                        @resource, @resourceVersion, @response, @created, @expires,
                        @version, @hash);
                """;
            insert.Parameters.AddWithValue("@org", request.OrganizationId);
            insert.Parameters.AddWithValue("@project", request.ProjectId);
            insert.Parameters.AddWithValue("@actor", request.ActorUserId);
            insert.Parameters.AddWithValue("@route", request.RouteKey);
            insert.Parameters.AddWithValue("@key", request.IdempotencyKey);
            insert.Parameters.AddWithValue("@fingerprint", request.RequestFingerprint);
            insert.Parameters.AddWithValue("@status", request.ResponseStatus);
            insert.Parameters.AddWithValue("@resource", (object?)request.ResourceId ?? DBNull.Value);
            insert.Parameters.AddWithValue("@resourceVersion", (object?)request.ResourceVersion ?? DBNull.Value);
            insert.Parameters.AddWithValue("@response", (object?)request.ResponseJson ?? DBNull.Value);
            insert.Parameters.AddWithValue("@created", request.CreatedAt);
            insert.Parameters.AddWithValue("@expires", request.ExpiresAt);
            insert.Parameters.AddWithValue("@version", RawStoreIdempotencyKey.KeyVersion);
            insert.Parameters.AddWithValue("@hash", hash);
            await insert.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
            return new RawStoreIdempotencyRecord(
                "Created",
                request.ResponseStatus,
                request.ResourceId,
                request.ResourceVersion,
                request.ResponseJson,
                hash);
        }
        catch (SqlException exception) when (exception.Number is 2601 or 2627)
        {
            return await ReplayOrFailAsync(connection, request, hash, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static async Task<RawStoreIdempotencyRecord> ReplayOrFailAsync(
        SqlConnection connection,
        RawStoreIdempotencyRequest request,
        byte[] requestedHash,
        CancellationToken cancellationToken)
    {
        await using var select = connection.CreateCommand();
        select.CommandText = """
            SELECT organization_id, project_id, actor_user_id, route_key, idempotency_key,
                   request_fingerprint, response_status, resource_id, resource_version,
                   response_json, key_hash
            FROM dbo.project_subresource_idempotency
            WHERE organization_id = @org AND key_version = @version AND key_hash = @hash;
            """;
        select.Parameters.AddWithValue("@org", request.OrganizationId);
        select.Parameters.AddWithValue("@version", RawStoreIdempotencyKey.KeyVersion);
        select.Parameters.AddWithValue("@hash", requestedHash);
        await using var reader = await select.ExecuteReaderAsync(cancellationToken)
            .ConfigureAwait(false);
        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new RawStoreIdempotencyCollisionException(
                "Idempotency collision check failed: the conflicting row could not be read back.");
        }

        var storedOrg = reader.GetString(0);
        var storedProject = reader.GetString(1);
        var storedActor = reader.GetString(2);
        var storedRoute = reader.GetString(3);
        var storedKey = reader.GetString(4);
        var storedFingerprint = reader.GetString(5);
        var storedStatus = reader.GetInt32(6);
        var storedResourceId = reader.IsDBNull(7) ? null : reader.GetString(7);
        var storedResourceVersion = reader.IsDBNull(8) ? (int?)null : reader.GetInt32(8);
        var storedResponse = reader.IsDBNull(9) ? null : reader.GetString(9);
        var storedHash = (byte[])reader[10];

        RawStoreIdempotencyKey.VerifyNoCollision(
            storedHash,
            storedOrg,
            storedProject,
            storedActor,
            storedRoute,
            storedKey,
            request.OrganizationId,
            request.ProjectId,
            request.ActorUserId,
            request.RouteKey,
            request.IdempotencyKey);
        if (!string.Equals(storedFingerprint, request.RequestFingerprint, StringComparison.Ordinal))
        {
            throw new RawStoreIdempotencyCollisionException(
                "Idempotency collision check failed: the stored request fingerprint differs.");
        }

        return new RawStoreIdempotencyRecord(
            "Replayed",
            storedStatus,
            storedResourceId,
            storedResourceVersion,
            storedResponse,
            storedHash);
    }
}
