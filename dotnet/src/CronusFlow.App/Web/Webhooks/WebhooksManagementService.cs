using System.Net;
using CronusFlow.App.Security;
using CronusFlow.App.Web.Workflows;
using CronusFlow.Conductor.Projects;
using CronusFlow.Core.Projects;
using CronusFlow.Core.Webhooks;
using CronusFlow.Webhooks;

namespace CronusFlow.App.Web.Webhooks;

/// <summary>
/// Host-side reference validation for webhook management: public target DNS
/// answers, active project in the caller organization, a published workflow
/// version and a service identity with current workflow.execute access.
/// </summary>
internal sealed class WebhooksManagementService
{
    private readonly ProjectStore _projects;
    private readonly RbacService _rbac;
    private readonly WorkflowCatalog? _workflowCatalog;
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> _resolver;

    public WebhooksManagementService(
        ProjectStore projects,
        RbacService rbac,
        WorkflowCatalog? workflowCatalog = null,
        Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>>? addressResolver = null)
    {
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(rbac);
        _projects = projects;
        _rbac = rbac;
        _workflowCatalog = workflowCatalog;
        _resolver = addressResolver ?? PublicWebhookPolicy.DefaultResolver;
    }

    public Task<Uri> ValidateSubscriptionTargetAsync(
        string? targetUrl,
        CancellationToken cancellationToken) =>
        WebhookValidation.ValidateTargetUrlAsync(targetUrl, cancellationToken, _resolver);

    public string? ValidateSubscriptionProject(string organizationId, string? projectId)
    {
        organizationId = WebhookValidation.RequireSafeId(organizationId, "organizationId");
        if (projectId is null)
        {
            return null;
        }

        projectId = WebhookValidation.RequireSafeId(projectId, "projectId");
        var project = _projects.Get(projectId);
        if (project is null
            || !string.Equals(
                RbacService.EffectiveOrganizationId(project),
                organizationId,
                StringComparison.Ordinal))
        {
            throw new WebhookValidationException(
                "projectId must reference a project in the active organization.");
        }

        return projectId;
    }

    public string ValidateInboundEndpoint(
        string organizationId,
        string? projectId,
        string? workflowId,
        string? workflowVersion,
        string? serviceIdentityId,
        string? inputMappingJson)
    {
        organizationId = WebhookValidation.RequireSafeId(organizationId, "organizationId");
        projectId = WebhookValidation.RequireSafeId(projectId, "projectId");
        workflowId = WebhookValidation.RequireSafeId(workflowId, "workflowId");
        serviceIdentityId = WebhookValidation.RequireSafeId(
            serviceIdentityId, "serviceIdentityId");
        workflowVersion = WebhookValidation.ValidateWorkflowVersion(workflowVersion);

        var project = _projects.Get(projectId);
        if (project is null
            || !string.Equals(
                RbacService.EffectiveOrganizationId(project),
                organizationId,
                StringComparison.Ordinal))
        {
            throw new WebhookValidationException(
                "projectId must reference a project in the active organization.");
        }

        if (!string.Equals(project.Status, ProjectStatuses.Active, StringComparison.Ordinal))
        {
            throw new WebhookValidationException(
                "projectId must reference an active project.");
        }

        if (_workflowCatalog is null)
        {
            throw new WebhookValidationException(
                "The workflow catalog is not available for inbound validation.");
        }

        var package = _workflowCatalog.FindPackage(organizationId, workflowId, workflowVersion);
        if (package is null)
        {
            throw new WebhookValidationException(
                $"Published workflow '{workflowId}@{workflowVersion}' was not found.");
        }

        var declaredInputs = package.Inputs
            .Select(input => new WebhookWorkflowInput(input.Name, input.Required))
            .ToArray();
        var normalizedMapping = WebhookInputMapping.ValidateAndNormalize(
            inputMappingJson, declaredInputs);

        var identity = _rbac.Store.GetServiceIdentity(organizationId, serviceIdentityId);
        if (identity is null
            || !string.Equals(identity.Status, "active", StringComparison.Ordinal))
        {
            throw new WebhookValidationException(
                "serviceIdentityId must reference an active service identity in the active organization.");
        }

        var servicePrincipal = new RbacPrincipal(
            RbacPrincipal.ServiceType,
            identity.ServiceIdentityId);
        if (!_rbac.HasProjectPermission(servicePrincipal, project, RbacPermissions.WorkflowExecute))
        {
            throw new WebhookValidationException(
                "serviceIdentityId must have workflow.execute access to the project.");
        }

        return normalizedMapping;
    }
}
