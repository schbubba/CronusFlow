using System.Security.Cryptography;
using CronusFlow.App.Web.Artifacts;
using CronusFlow.Conductor.Workflows.Runs;
using CronusFlow.Core.Projects;
using CronusFlow.Email;
using CronusFlow.Operations;

namespace CronusFlow.App.Web.Email;

/// <summary>
/// Resolves project artifact versions through the owning artifact read API so
/// email drafts can reference only content the project can still read.
/// </summary>
internal sealed class EmailArtifactAttachmentContentSource
    : IEmailAttachmentContentSource
{
    private readonly ArtifactApi _artifacts;
    private readonly IProjectStore _projects;

    public EmailArtifactAttachmentContentSource(
        ArtifactApi artifacts,
        IProjectStore projects)
    {
        ArgumentNullException.ThrowIfNull(artifacts);
        ArgumentNullException.ThrowIfNull(projects);
        _artifacts = artifacts;
        _projects = projects;
    }

    public Task<EmailAttachmentContent?> ResolveAsync(
        string organizationId,
        string projectId,
        EmailDraftAttachment attachment,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!string.Equals(attachment.ProjectId, projectId, StringComparison.Ordinal))
        {
            return Task.FromResult<EmailAttachmentContent?>(null);
        }

        var project = _projects.Get(projectId);
        if (project is null
            || !string.Equals(project.OrganizationId, organizationId, StringComparison.Ordinal))
        {
            return Task.FromResult<EmailAttachmentContent?>(null);
        }

        ArtifactContent? content;
        try
        {
            content = _artifacts.Content(
                projectId,
                attachment.ArtifactId,
                attachment.Version);
        }
        catch (ArtifactContentUnreadableException)
        {
            return Task.FromResult<EmailAttachmentContent?>(null);
        }

        if (content is null)
        {
            return Task.FromResult<EmailAttachmentContent?>(null);
        }

        var mediaType = content.MediaType
            .Split(';', 2)[0]
            .Trim()
            .ToLowerInvariant();
        if (!string.Equals(
                mediaType,
                attachment.MediaType,
                StringComparison.OrdinalIgnoreCase))
        {
            return Task.FromResult<EmailAttachmentContent?>(null);
        }

        var hash = Convert.ToHexString(SHA256.HashData(content.Bytes))
            .ToLowerInvariant();
        return Task.FromResult<EmailAttachmentContent?>(
            new EmailAttachmentContent(content.Bytes, hash));
    }
}

/// <summary>
/// Checks draft run/step and Operations links against their owning stores.
/// </summary>
internal sealed class EmailHostLinkValidator : IEmailLinkValidator
{
    private readonly IProjectStore _projects;
    private readonly WorkflowRunStore _runs;
    private readonly IOperationsStore _operations;

    public EmailHostLinkValidator(
        IProjectStore projects,
        WorkflowRunStore runs,
        IOperationsStore operations)
    {
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(operations);
        _projects = projects;
        _runs = runs;
        _operations = operations;
    }

    public Task<bool> ValidateAsync(
        string organizationId,
        string projectId,
        string? runId,
        string? stepId,
        string? operationId,
        string? workItemId,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var project = _projects.Get(projectId);
        if (project is null
            || !string.Equals(project.OrganizationId, organizationId, StringComparison.Ordinal))
        {
            return Task.FromResult(false);
        }

        if (!string.IsNullOrWhiteSpace(runId))
        {
            var run = _runs.GetRun(runId);
            if (run is null
                || !string.Equals(run.ProjectId, projectId, StringComparison.Ordinal)
                || (!string.IsNullOrWhiteSpace(run.OrganizationId)
                    && !string.Equals(
                        run.OrganizationId,
                        organizationId,
                        StringComparison.Ordinal)))
            {
                return Task.FromResult(false);
            }

            if (!string.IsNullOrWhiteSpace(stepId)
                && _runs.GetStep(runId, stepId) is null)
            {
                return Task.FromResult(false);
            }
        }
        else if (!string.IsNullOrWhiteSpace(stepId))
        {
            return Task.FromResult(false);
        }

        if (!string.IsNullOrWhiteSpace(operationId)
            && _operations.GetOperation(organizationId, operationId) is null)
        {
            return Task.FromResult(false);
        }

        if (!string.IsNullOrWhiteSpace(workItemId))
        {
            var workItem = _operations.GetWorkItem(organizationId, workItemId);
            if (workItem is null
                || (!string.IsNullOrWhiteSpace(operationId)
                    && !string.Equals(
                        workItem.OperationId,
                        operationId,
                        StringComparison.Ordinal)))
            {
                return Task.FromResult(false);
            }
        }

        return Task.FromResult(true);
    }
}
