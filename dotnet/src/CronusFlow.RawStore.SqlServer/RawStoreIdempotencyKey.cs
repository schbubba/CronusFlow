using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace CronusFlow.RawStore.SqlServer;

/// <summary>
/// Collision-safe key for project_subresource_idempotency. The SHA-256 hash
/// fits the 292-byte unique index, and the complete natural key is kept beside
/// it for a fail-closed comparison on every hash match.
/// </summary>
public static class RawStoreIdempotencyKey
{
    public const int KeyVersion = 1;
    public const int OrganizationMaxLength = 128;
    public const int ProjectIdMaxLength = 200;
    public const int ActorUserIdMaxLength = 200;
    public const int RouteKeyMaxLength = 200;
    public const int IdempotencyKeyMaxLength = 200;

    public static byte[] ComputeHash(
        string organizationId,
        string projectId,
        string actorUserId,
        string routeKey,
        string idempotencyKey)
    {
        Validate(organizationId, OrganizationMaxLength, nameof(organizationId));
        Validate(projectId, ProjectIdMaxLength, nameof(projectId));
        Validate(actorUserId, ActorUserIdMaxLength, nameof(actorUserId));
        Validate(routeKey, RouteKeyMaxLength, nameof(routeKey));
        Validate(idempotencyKey, IdempotencyKeyMaxLength, nameof(idempotencyKey));

        using var stream = new MemoryStream();
        stream.WriteByte(KeyVersion);
        WriteField(stream, organizationId);
        WriteField(stream, projectId);
        WriteField(stream, actorUserId);
        WriteField(stream, routeKey);
        WriteField(stream, idempotencyKey);
        return SHA256.HashData(stream.ToArray());
    }

    public static bool NaturalKeyEquals(
        string storedOrganizationId,
        string storedProjectId,
        string storedActorUserId,
        string storedRouteKey,
        string storedIdempotencyKey,
        string organizationId,
        string projectId,
        string actorUserId,
        string routeKey,
        string idempotencyKey) =>
        string.Equals(storedOrganizationId, organizationId, StringComparison.Ordinal)
        && string.Equals(storedProjectId, projectId, StringComparison.Ordinal)
        && string.Equals(storedActorUserId, actorUserId, StringComparison.Ordinal)
        && string.Equals(storedRouteKey, routeKey, StringComparison.Ordinal)
        && string.Equals(storedIdempotencyKey, idempotencyKey, StringComparison.Ordinal);

    public static void VerifyNoCollision(
        byte[] storedHash,
        string storedOrganizationId,
        string storedProjectId,
        string storedActorUserId,
        string storedRouteKey,
        string storedIdempotencyKey,
        string organizationId,
        string projectId,
        string actorUserId,
        string routeKey,
        string idempotencyKey)
    {
        ArgumentNullException.ThrowIfNull(storedHash);
        var requested = ComputeHash(
            organizationId,
            projectId,
            actorUserId,
            routeKey,
            idempotencyKey);
        if (!CryptographicOperations.FixedTimeEquals(storedHash, requested))
        {
            throw new RawStoreIdempotencyCollisionException(
                "Idempotency collision check failed: the stored hash does not match the requested key.");
        }

        if (!NaturalKeyEquals(
                storedOrganizationId,
                storedProjectId,
                storedActorUserId,
                storedRouteKey,
                storedIdempotencyKey,
                organizationId,
                projectId,
                actorUserId,
                routeKey,
                idempotencyKey))
        {
            throw new RawStoreIdempotencyCollisionException(
                "Idempotency hash collision: the complete natural keys differ. The request fails closed.");
        }
    }

    private static void WriteField(Stream stream, string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        Span<byte> length = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(length, bytes.Length);
        stream.Write(length);
        stream.Write(bytes);
    }

    private static void Validate(string value, int maxLength, string parameterName)
    {
        if (string.IsNullOrEmpty(value) || value.Length > maxLength)
        {
            throw new ArgumentException(
                $"The value must be between 1 and {maxLength} characters.",
                parameterName);
        }
    }
}

public sealed class RawStoreIdempotencyCollisionException : Exception
{
    public RawStoreIdempotencyCollisionException(string message)
        : base(message)
    {
    }
}
