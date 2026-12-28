using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;

namespace StoryForge.App.Web.Databases;

internal static class DatabasesAuditEvents
{
    public const string DatabaseCategory = "databases";
    public const string CredentialsCategory = "credentials";

    public const string ConnectionCreated = "database.connection.created";
    public const string ConnectionUpdated = "database.connection.updated";
    public const string ConnectionDisabled = "database.connection.disabled";
    public const string ConnectionEnabled = "database.connection.enabled";
    public const string ConnectionDeleted = "database.connection.deleted";
    public const string SecretUpdated = "database.connection.secret.updated";
    public const string ConnectionVerified = "database.connection.verified";
    public const string SchemaDiscovered = "database.schema.discovered";
    public const string QueryCreated = "database.query.created";
    public const string QueryUpdated = "database.query.updated";
    public const string QueryArchived = "database.query.archived";
    public const string QueryVersionCreated = "database.query.version.created";
    public const string QueryVersionUpdated = "database.query.version.updated";
    public const string QueryVersionPublished = "database.query.version.published";
    public const string QueryVersionArchived = "database.query.version.archived";
    public const string QueryDeleted = "database.query.deleted";
    public const string QueryExecuted = "database.query.executed";
}

internal sealed class DatabasesAuditRecorder
{
    private readonly AuditTrail? _audit;

    public DatabasesAuditRecorder(AuditTrail? audit) => _audit = audit;

    public IResult? Preflight() => AuditEndpointSupport.EnsureAvailable(_audit);

    public void RecordMandatory(
        HttpContext context,
        string eventType,
        string category,
        string action,
        string targetType,
        string targetId,
        object metadata,
        Action? rollback = null,
        string outcome = "success",
        string severity = "info")
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(metadata);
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
            outcome,
            severity,
            targetType,
            targetId,
            metadata,
            rollback: rollback,
            actorType: "human");
    }
}
