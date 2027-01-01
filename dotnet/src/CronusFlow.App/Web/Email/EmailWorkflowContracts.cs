using CronusFlow.App.Security;
using CronusFlow.Email;

namespace CronusFlow.App.Web.Email;

internal interface IEmailPrincipalAuthority
{
    bool IsActiveHuman(string organizationId, string userId);

    bool HasProjectPermission(
        string organizationId,
        string projectId,
        string userId,
        string permission);
}

internal sealed class RbacEmailPrincipalAuthority : IEmailPrincipalAuthority
{
    private readonly RbacService _rbac;
    private readonly CronusFlow.Conductor.Projects.ProjectStore _projects;

    public RbacEmailPrincipalAuthority(
        RbacService rbac,
        CronusFlow.Conductor.Projects.ProjectStore projects)
    {
        ArgumentNullException.ThrowIfNull(rbac);
        ArgumentNullException.ThrowIfNull(projects);
        _rbac = rbac;
        _projects = projects;
    }

    public bool IsActiveHuman(string organizationId, string userId)
    {
        var user = _rbac.Store.GetUser(userId);
        if (user is null || !string.Equals(user.Status, "active", StringComparison.Ordinal))
        {
            return false;
        }

        var organization = _rbac.Store.GetOrganization(organizationId);
        return organization is not null
            && string.Equals(organization.Status, "active", StringComparison.Ordinal);
    }

    public bool HasProjectPermission(
        string organizationId,
        string projectId,
        string userId,
        string permission)
    {
        if (!IsActiveHuman(organizationId, userId))
        {
            return false;
        }

        var project = _projects.Get(projectId);
        if (project is null
            || !string.Equals(
                RbacService.EffectiveOrganizationId(project),
                organizationId,
                StringComparison.Ordinal))
        {
            return false;
        }

        var principal = new RbacPrincipal(RbacPrincipal.UserType, userId);
        return _rbac.HasProjectPermission(principal, project, permission);
    }
}

internal sealed record EmailDraftInput(
    string ProjectId,
    string ConnectionId,
    IReadOnlyList<string> To,
    IReadOnlyList<string> Cc,
    IReadOnlyList<string> Bcc,
    string Subject,
    string BodyText,
    IReadOnlyList<EmailDraftAttachment> Attachments,
    string? RunId,
    string? StepId,
    string? OperationId,
    string? WorkItemId);

internal sealed record EmailAttachmentContent(byte[] Bytes, string Sha256);

internal interface IEmailAttachmentContentSource
{
    Task<EmailAttachmentContent?> ResolveAsync(
        string organizationId,
        string projectId,
        EmailDraftAttachment attachment,
        CancellationToken cancellationToken);
}

internal interface IEmailLinkValidator
{
    Task<bool> ValidateAsync(
        string organizationId,
        string projectId,
        string? runId,
        string? stepId,
        string? operationId,
        string? workItemId,
        CancellationToken cancellationToken);
}

internal sealed record EmailSendOutcome(bool Processed, string ResultCode);

internal static class EmailConnectionRecordExtensions
{
    public static string Id(this EmailConnectionRecord record) => record.ConnectionId;
}
