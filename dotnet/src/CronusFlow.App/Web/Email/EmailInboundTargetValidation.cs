using CronusFlow.App.Security;
using CronusFlow.App.Web.Workflows;
using CronusFlow.Conductor.Projects;
using CronusFlow.Conductor.Workflows;
using CronusFlow.Core.Projects;
using CronusFlow.Email;
using CronusFlow.Webhooks;

namespace CronusFlow.App.Web.Email;

internal sealed record EmailInboundTargetValidation(
    bool Valid,
    string? ReasonCode,
    string? SafeError,
    IReadOnlyList<WebhookWorkflowInput> Inputs,
    WorkflowPackage? Package);

internal interface IEmailInboundTargetValidator
{
    EmailInboundTargetValidation Validate(
        string organizationId,
        string projectId,
        string workflowId,
        string workflowVersion,
        string serviceIdentityId);
}

/// <summary>
/// Host validation for inbound bindings and trigger dispatch: active project
/// in the organization, published workflow package and active service identity
/// with current workflow.execute access.
/// </summary>
internal sealed class HostEmailInboundTargetValidator : IEmailInboundTargetValidator
{
    private readonly ProjectStore _projects;
    private readonly RbacService _rbac;
    private readonly WorkflowCatalog? _catalog;

    public HostEmailInboundTargetValidator(
        ProjectStore projects,
        RbacService rbac,
        WorkflowCatalog? catalog)
    {
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(rbac);
        _projects = projects;
        _rbac = rbac;
        _catalog = catalog;
    }

    public EmailInboundTargetValidation Validate(
        string organizationId,
        string projectId,
        string workflowId,
        string workflowVersion,
        string serviceIdentityId)
    {
        var invalid = new EmailInboundTargetValidation(
            false, EmailInboundReasons.TriggerUnavailable,
            "The inbound target is no longer available.", [], null);
        var project = _projects.Get(projectId);
        if (project is null
            || !string.Equals(
                RbacService.EffectiveOrganizationId(project),
                organizationId, StringComparison.Ordinal)
            || !string.Equals(project.Status, ProjectStatuses.Active, StringComparison.Ordinal))
        {
            return invalid;
        }

        if (_catalog is null)
        {
            return invalid;
        }

        var package = _catalog.FindPackage(organizationId, workflowId, workflowVersion);
        if (package is null)
        {
            return invalid;
        }

        var identity = _rbac.Store.GetServiceIdentity(organizationId, serviceIdentityId);
        if (identity is null
            || !string.Equals(identity.Status, "active", StringComparison.Ordinal)
            || !string.Equals(identity.OrganizationId, organizationId, StringComparison.Ordinal))
        {
            return invalid;
        }

        var principal = new RbacPrincipal(
            RbacPrincipal.ServiceType, identity.ServiceIdentityId);
        if (!_rbac.HasProjectPermission(principal, project, RbacPermissions.WorkflowExecute))
        {
            return invalid;
        }

        return new EmailInboundTargetValidation(
            true,
            null,
            null,
            package.Inputs.Select(input => new WebhookWorkflowInput(input.Name, input.Required)).ToArray(),
            package);
    }
}
