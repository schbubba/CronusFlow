using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.Email;

namespace StoryForge.App.Web.Email;

internal static class EmailAuditEvents
{
    public const string EmailCategory = "email";
    public const string CredentialsCategory = "credentials";

    public const string ConnectionCreated = "email.connection.created";
    public const string ConnectionChanged = "email.connection.changed";
    public const string ConnectionVerified = "email.connection.verified";
    public const string ConnectionConnected = "email.connection.connected";
    public const string ConnectionDisconnected = "email.connection.disconnected";
    public const string ConnectionDisabled = "email.connection.disabled";
    public const string SecretUpdated = "email.secret.updated";
    public const string GrantChanged = "email.connection.grant.changed";
    public const string GrantRevoked = "email.connection.grant.revoked";
}

/// <summary>
/// Mandatory audit writer for email management. Metadata is limited to a
/// closed allowlist of ids, statuses, versions, counts and booleans; addresses,
/// subjects, message content, tokens and secret values are never accepted.
/// </summary>
internal sealed class EmailAuditRecorder
{
    private static readonly HashSet<string> AllowedMetadataKeys = new(StringComparer.Ordinal)
    {
        "connectionId",
        "grantId",
        "projectId",
        "providerKind",
        "status",
        "version",
        "operations",
        "secretSet",
        "removed",
        "restartRequired",
        "credentialAction",
        "reasonCode",
        "connectionCount",
    };

    private readonly AuditTrail? _audit;

    public EmailAuditRecorder(AuditTrail? audit) => _audit = audit;

    public IResult? Preflight() => AuditEndpointSupport.EnsureAvailable(_audit);

    public void RecordMandatory(
        HttpContext context,
        string eventType,
        string category,
        string action,
        string targetType,
        string targetId,
        IReadOnlyDictionary<string, object?> metadata,
        Action? rollback = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(metadata);
        foreach (var key in metadata.Keys)
        {
            if (!AllowedMetadataKeys.Contains(key))
            {
                rollback?.Invoke();
                throw new EmailValidationException("Audit metadata contains an unapproved field.");
            }
        }

        if (_audit is null)
        {
            rollback?.Invoke();
            throw new AuditUnavailableException("Audit is not configured.");
        }

        AuditEndpointSupport.Record(
            context,
            _audit,
            eventType,
            category,
            action,
            "success",
            "info",
            targetType,
            targetId,
            metadata,
            rollback: rollback,
            actorType: "human");
    }
}
