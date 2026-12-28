using System.Diagnostics;
using System.Text.Json;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.Databases;

namespace StoryForge.App.Web.Databases;

internal sealed partial class DatabaseQueryService
{
    private void PreflightAudit()
    {
        if (_audit is null)
        {
            throw AuditUnavailableError();
        }

        try
        {
            _audit.RequireAvailable();
        }
        catch (AuditUnavailableException)
        {
            throw AuditUnavailableError();
        }
    }

    private void RecordExecutionAudit(
        ExecutionAuditInfo info,
        Stopwatch stopwatch,
        string outcome,
        string? errorCode,
        int rowCount,
        long byteCount,
        bool truncated)
    {
        if (_audit is null)
        {
            throw AuditUnavailableError();
        }

        var metadata = new
        {
            organizationId = Bound(info.OrganizationId, 128),
            projectId = info.ProjectId is null ? null : Bound(info.ProjectId, 128),
            queryId = Bound(info.QueryId, 128),
            queryVersion = info.QueryVersion,
            connectionId = Bound(info.ConnectionId, 128),
            use = info.Use,
            actorClass = info.ActorClass,
            outcome,
            rowCount,
            byteCount,
            durationMs = (int)Math.Min(int.MaxValue, stopwatch.ElapsedMilliseconds),
            truncated,
            errorCode,
        };
        var submission = new AuditEventSubmission(
            AuditContract.SchemaVersion,
            null,
            DatabasesAuditEvents.QueryExecuted,
            DatabasesAuditEvents.DatabaseCategory,
            DateTimeOffset.UtcNow,
            outcome == "success" ? "success" : "failure",
            outcome == "success" ? "info" : "warning",
            new AuditActorRef(
                info.ActorType,
                Bound(info.Principal.Id, 128),
                Bound(info.Principal.Id, 128)),
            null,
            new AuditTargetRef("database_query", Bound(info.QueryId, 128)),
            "execute",
            null,
            JsonSerializer.SerializeToElement(metadata, AuditContract.Json),
            new AuditSourceRef(
                AuditService.HostProducer,
                RequestId: info.RequestId,
                CorrelationId: info.RunId ?? info.RequestId));
        try
        {
            _audit.Record(submission);
        }
        catch (AuditUnavailableException)
        {
            throw AuditUnavailableError();
        }
        catch (Exception)
        {
            throw AuditUnavailableError();
        }
    }

    private static DatabaseException Forbidden() =>
        new(
            403,
            DatabaseErrorCodes.PrincipalDenied,
            "You do not have permission to execute this saved query.");

    private static DatabaseException DeadlineError() =>
        new(
            408,
            DatabaseErrorCodes.Deadline,
            "The database query exceeded its timeout.");

    private static DatabaseException CancelledError() =>
        new(
            408,
            DatabaseErrorCodes.Cancelled,
            "The database query was cancelled.");

    private static DatabaseException AuditUnavailableError() =>
        new(
            503,
            DatabaseErrorCodes.AuditUnavailable,
            "The audit store is not available; the database query was refused.");

    private static string Bound(string? value, int maxLength)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return value.Length <= maxLength ? value : value[..maxLength];
    }

    private sealed class ExecutionAuditInfo
    {
        public ExecutionAuditInfo(DatabaseQueryExecutionRequest request)
        {
            OrganizationId = request.OrganizationId;
            ProjectId = request.ProjectId;
            QueryId = request.QueryId;
            QueryVersion = request.QueryVersion;
            ConnectionId = request.ConnectionId;
            Use = request.Use;
            RequestId = request.RequestId;
            RunId = request.RunId;
            Principal = request.Principal;
            ActorType = request.Principal.IsUser
                ? "human"
                : request.Principal.IsAgent ? "agent" : "service";
            ActorClass = ActorType;
        }

        public string OrganizationId { get; }

        public string? ProjectId { get; set; }

        public string QueryId { get; }

        public int? QueryVersion { get; set; }

        public string ConnectionId { get; }

        public string Use { get; }

        public string? RequestId { get; }

        public string? RunId { get; }

        public RbacPrincipal Principal { get; }

        public string ActorType { get; }

        public string ActorClass { get; }
    }
}
