using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using CronusFlow.App.Audit;
using CronusFlow.App.Security;
using CronusFlow.Reporting;
using CronusFlow.Reporting.Audit;

namespace CronusFlow.App.Web.Reporting;

internal static partial class ReportingGenerationEndpoints
{
    private static void RecordRequested(
        HttpContext context,
        AuditTrail? audit,
        ReportGenerationDto job)
    {
        var metadata = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["generationId"] = job.GenerationId,
            ["reportKey"] = job.ReportKey,
            ["reportVersion"] = job.DefinitionVersion,
            ["templateKey"] = job.TemplateKey,
            ["templateVersion"] = job.TemplateVersion,
            ["format"] = job.Format,
            ["scopeKind"] = ScopeKind(job),
        };
        if (job.ProjectId is not null)
        {
            metadata["projectId"] = job.ProjectId;
        }

        Record(
            context,
            audit,
            ReportingAuditEvents.GenerationRequested,
            job,
            "request",
            ReportingAuditContract.SuccessOutcome,
            metadata);
    }

    private static void RecordCancelled(
        HttpContext context,
        AuditTrail? audit,
        ReportGenerationDto job,
        string reasonCode)
    {
        var principal = RbacPrincipal.FromContext(context);
        var metadata = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["generationId"] = job.GenerationId,
            ["reportKey"] = job.ReportKey,
            ["reportVersion"] = job.DefinitionVersion,
            ["scopeKind"] = ScopeKind(job),
            ["outcome"] = job.State == ReportingGenerationJobStates.Cancelled
                ? "cancelled"
                : "requested",
            ["format"] = job.Format,
            ["templateKey"] = job.TemplateKey,
            ["templateVersion"] = job.TemplateVersion,
            ["reasonCode"] = reasonCode,
            ["cancelledByUserId"] = principal.Id,
        };
        if (job.ProjectId is not null)
        {
            metadata["projectId"] = job.ProjectId;
        }

        Record(
            context,
            audit,
            ReportingAuditEvents.GenerationCancelled,
            job,
            "cancel",
            ReportingAuditContract.SuccessOutcome,
            metadata);
    }

    private static void RecordDocumentReadIfPresent(
        HttpContext context,
        AuditTrail? audit,
        ReportingGenerationService service,
        ReportGenerationDto job)
    {
        if (audit is null
            || !string.Equals(job.State, ReportingGenerationJobStates.Completed, StringComparison.Ordinal)
            || job.OutputArtifactId is null
            || job.OutputArtifactVersion is null)
        {
            return;
        }

        var bytes = service.OutputByteCount(job);
        if (bytes is null)
        {
            return;
        }

        Record(
            context,
            audit,
            ReportingAuditEvents.DocumentRead,
            job,
            "read",
            ReportingAuditContract.SuccessOutcome,
            DocumentMetadata(job, bytes.Value));
    }

    private static void RecordDownloaded(
        HttpContext context,
        AuditTrail? audit,
        ReportGenerationDownload download)
    {
        Record(
            context,
            audit,
            ReportingAuditEvents.DocumentDownloaded,
            download.Job,
            "download",
            ReportingAuditContract.SuccessOutcome,
            DocumentMetadata(download.Job, download.Bytes.LongLength));
    }

    private static Dictionary<string, object?> DocumentMetadata(
        ReportGenerationDto job,
        long byteCount)
    {
        var metadata = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["artifactId"] = job.OutputArtifactId!,
            ["artifactVersion"] = job.OutputArtifactVersion!.Value,
            ["reportKey"] = job.ReportKey,
            ["reportVersion"] = job.DefinitionVersion,
            ["scopeKind"] = ScopeKind(job),
            ["byteCount"] = byteCount,
            ["format"] = job.Format,
            ["templateVersion"] = job.TemplateVersion,
            ["generationId"] = job.GenerationId,
        };
        if (job.ProjectId is not null)
        {
            metadata["projectId"] = job.ProjectId;
        }

        return metadata;
    }

    private static void Record(
        HttpContext context,
        AuditTrail? audit,
        string eventType,
        ReportGenerationDto job,
        string action,
        string outcome,
        IReadOnlyDictionary<string, object?> metadata)
    {
        if (audit is null)
        {
            return;
        }

        var normalized = ReportingAuditContract.Validate(new ReportingAuditEvent(
            eventType,
            job.OrganizationId,
            action,
            "report_generation",
            job.GenerationId,
            metadata));
        AuditEndpointSupport.Record(
            context,
            audit,
            eventType,
            ReportingAuditEvents.Category,
            action,
            outcome,
            "info",
            "report_generation",
            job.GenerationId,
            normalized);
    }

    private static string ScopeKind(ReportGenerationDto job) =>
        job.ProjectId is null
            ? ReportScopeKinds.Organization
            : ReportScopeKinds.Project;
}
