using System.Globalization;
using System.Text.RegularExpressions;
using StoryForge.App.Security;
using StoryForge.Reporting;
using StoryForge.Reporting.Renderers;

namespace StoryForge.App.Web.Reporting;

/// <summary>Validated input for one report trigger submission.</summary>
internal sealed record ReportTriggerSubmission(
    string OrganizationId,
    string TriggerKey,
    string TriggerKind,
    string SourceType,
    string SourceId,
    string? SourceVersion,
    int? SourceActionIndex,
    string? ProjectId,
    string AuthorityUserId,
    string AuthorityOrganizationId,
    DateTimeOffset TriggeredAt,
    string ReportKey,
    int DefinitionVersion,
    string TemplateKey,
    int TemplateVersion,
    string Format,
    IReadOnlyDictionary<string, string?>? Parameters = null,
    string? TimeZone = null,
    string? Locale = null);

/// <summary>
/// Host-owned reporting trigger boundary. It validates the current report
/// version, scope and human authority and delegates atomic persistence to the
/// Reporting store. It never renders or performs external delivery.
/// </summary>
internal sealed class ReportTriggerService
{
    private static readonly Regex LocalePattern = new(
        "^[A-Za-z]{2,3}(?:-[A-Za-z0-9]{2,8})*$",
        RegexOptions.CultureInvariant);

    private readonly IReportingStore _store;
    private readonly ReportPublicationService _publications;
    private readonly RbacService _rbac;
    private readonly IReadOnlyDictionary<string, ReportRendererCapabilities> _renderers;

    public ReportTriggerService(
        IReportingStore store,
        ReportPublicationService publications,
        RbacService rbac,
        IReadOnlyDictionary<string, ReportRendererCapabilities>? renderers = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(publications);
        ArgumentNullException.ThrowIfNull(rbac);
        _store = store;
        _publications = publications;
        _rbac = rbac;
        _renderers = renderers ?? ReportRendererDefaults.Create()
            .GroupBy(item => item.Format, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
    }

    public ReportTriggerCreateResult Submit(
        ReportTriggerSubmission submission,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(submission);
        try
        {
            return SubmitValidated(submission, now);
        }
        catch (ReportingException exception)
        {
            TryRecordRejection(submission, exception.Code, now);
            throw;
        }
    }

    public ReportTriggerCreateResult? FindAcceptedTrigger(
        string organizationId,
        string triggerKey)
    {
        var trigger = _store.GetTriggerByKey(organizationId, triggerKey);
        if (trigger is null)
        {
            return null;
        }

        var job = _store.GetGenerationJob(organizationId, trigger.GenerationId);
        return job is null
            ? null
            : new ReportTriggerCreateResult(job, trigger, Created: false);
    }

    private ReportTriggerCreateResult SubmitValidated(
        ReportTriggerSubmission submission,
        DateTimeOffset now)
    {
        var organizationId = RequireSafeText(
            submission.OrganizationId,
            128,
            "organizationId");
        if (!string.Equals(
                submission.AuthorityOrganizationId,
                organizationId,
                StringComparison.Ordinal))
        {
            throw new ReportingValidationException(
                "The reporting authority organization does not match the trigger.",
                ReportingErrorCodes.GenerationForbidden);
        }

        var definitionVersion = _store.GetDefinitionVersion(
            organizationId,
            submission.ReportKey,
            submission.DefinitionVersion)
            ?? throw new ReportingNotFoundException(
                "Report definition version was not found.",
                "report.version.not_found");
        var templateVersion = _store.GetTemplateVersion(
            organizationId,
            submission.TemplateKey,
            submission.TemplateVersion)
            ?? throw new ReportingNotFoundException(
                "Report template version was not found.",
                "report.version.not_found");
        var definition = definitionVersion.Definition;
        var template = templateVersion.Template;
        if (!string.Equals(
                definition.Status,
                ReportDefinitionStatuses.Published,
                StringComparison.Ordinal)
            || !string.Equals(
                template.Status,
                ReportDefinitionStatuses.Published,
                StringComparison.Ordinal))
        {
            throw new ReportingValidationException(
                "Report definition and template versions must be published.",
                "report.version.not_published");
        }

        ReportCompatibilityValidator.ValidateTemplate(definition, template);
        if (!ReportFormats.IsValid(submission.Format)
            || !_renderers.TryGetValue(submission.Format, out var renderer))
        {
            throw new ReportingValidationException(
                "The report format is not supported by a configured renderer.",
                "report.renderer.unsupported-format");
        }

        ReportCompatibilityValidator.ValidateRenderer(definition, renderer);

        var projectId = string.IsNullOrWhiteSpace(submission.ProjectId)
            ? null
            : RequireSafeText(submission.ProjectId, 128, "projectId");
        var projectScoped = string.Equals(
            definition.Scope.Kind,
            ReportScopeKinds.Project,
            StringComparison.Ordinal);
        if (projectScoped != (projectId is not null))
        {
            throw new ReportingValidationException(
                projectScoped
                    ? "A project-scoped report trigger requires a project id."
                    : "An organization-scoped report trigger must not have a project id.",
                "report.scope.invalid");
        }

        if (projectId is not null
            && !_rbac.CanSeeProject(Authority(submission), projectId))
        {
            throw Forbidden();
        }

        if (!HasAuthority(submission, projectId))
        {
            throw Forbidden();
        }

        var parameters = ReportGenerationRequestValidator.ValidateParameters(
            definition,
            submission.Parameters);
        var timeZone = ValidateTimeZone(submission.TimeZone);
        var locale = ValidateLocale(submission.Locale);
        var triggeredAt = submission.TriggeredAt.ToUniversalTime();
        var fingerprint = ReportGenerationRequestValidator.Fingerprint(
            organizationId,
            projectId,
            ReportGenerationRequestKinds.Generate,
            previousGenerationId: null,
            definition.ReportKey,
            definition.Version,
            template.TemplateKey,
            template.Version,
            submission.Format,
            parameters,
            triggeredAt.ToString("O", CultureInfo.InvariantCulture),
            timeZone,
            locale);
        var authority = Authority(submission);
        var requestInput = new ReportGenerationRequestInput(
            authority.Type,
            authority.Id,
            _rbac.Store.GetUser(authority.Id)?.DisplayName ?? authority.Id,
            submission.AuthorityOrganizationId,
            parameters,
            triggeredAt,
            timeZone,
            locale,
            ReportGenerationRequestKinds.Generate,
            PreviousGenerationId: null);
        var trigger = new ReportTriggerRequest(
            organizationId,
            submission.TriggerKey,
            submission.TriggerKind,
            submission.SourceType,
            submission.SourceId,
            submission.SourceVersion,
            submission.SourceActionIndex,
            projectId,
            submission.AuthorityUserId,
            submission.AuthorityOrganizationId,
            triggeredAt);
        var job = new ReportGenerationJobRequest(
            organizationId,
            projectId,
            definition.ReportKey,
            definition.Version,
            template.TemplateKey,
            template.Version,
            submission.Format,
            submission.TriggerKey,
            fingerprint);
        return _store.CreateTriggeredGeneration(trigger, requestInput, job, now);
    }

    private bool HasAuthority(ReportTriggerSubmission submission, string? projectId)
    {
        var principal = Authority(submission);
        if (!_rbac.IsActive(principal))
        {
            return false;
        }

        if (projectId is not null)
        {
            var project = _rbac.GetProject(projectId);
            return project is not null
                && string.Equals(
                    RbacService.EffectiveOrganizationId(project),
                    submission.OrganizationId,
                    StringComparison.Ordinal)
                && _rbac.CanSeeProject(principal, project.ProjectId)
                && _rbac.HasProjectPermission(principal, project, RbacPermissions.ReportingGenerate)
                && _rbac.HasProjectPermission(principal, project, RbacPermissions.ReportingRead)
                && _rbac.HasProjectPermission(principal, project, RbacPermissions.ProjectRead);
        }

        return _rbac.HasOrganizationPermission(
                principal,
                submission.OrganizationId,
                RbacPermissions.ReportingGenerate)
            && _rbac.HasOrganizationPermission(
                principal,
                submission.OrganizationId,
                RbacPermissions.ReportingRead)
            && _rbac.HasOrganizationPermission(
                principal,
                submission.OrganizationId,
                RbacPermissions.OperationsRead);
    }

    private void TryRecordRejection(
        ReportTriggerSubmission submission,
        string errorCode,
        DateTimeOffset now)
    {
        try
        {
            var scopeKind = string.IsNullOrWhiteSpace(submission.ProjectId)
                ? ReportScopeKinds.Organization
                : ReportScopeKinds.Project;
            _store.RecordRejectedTriggerAudit(
                new ReportTriggerRejectionAudit(
                    submission.OrganizationId,
                    submission.TriggerKey,
                    submission.TriggerKind,
                    submission.SourceType,
                    submission.SourceId,
                    scopeKind,
                    errorCode,
                    string.IsNullOrWhiteSpace(submission.ProjectId)
                        ? null
                        : submission.ProjectId,
                    submission.ReportKey,
                    submission.SourceVersion,
                    submission.AuthorityUserId),
                now);
        }
        catch (ReportingException)
        {
            // The original refusal remains authoritative if the safe rejection
            // audit metadata itself is invalid.
        }
    }

    private static RbacPrincipal Authority(ReportTriggerSubmission submission) =>
        new(
            RbacPrincipal.UserType,
            submission.AuthorityUserId,
            ScopePermissions: null,
            OrganizationId: submission.AuthorityOrganizationId);

    private static string ValidateTimeZone(string? value)
    {
        var zone = string.IsNullOrWhiteSpace(value) ? "UTC" : value.Trim();
        if (zone.Length > 64
            || !TimeZoneInfo.TryFindSystemTimeZoneById(zone, out _))
        {
            throw new ReportingValidationException(
                "The report trigger time zone is not valid.",
                ReportingErrorCodes.RequestInvalid);
        }

        return zone;
    }

    private static string ValidateLocale(string? value)
    {
        var locale = (value ?? "en-US").Trim();
        if (!LocalePattern.IsMatch(locale))
        {
            throw new ReportingValidationException(
                "The report trigger locale is not valid.",
                ReportingErrorCodes.RequestInvalid);
        }

        return locale;
    }

    private static string RequireSafeText(string? value, int maxLength, string field)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > maxLength
            || value.Any(char.IsControl)
            || !string.Equals(value, value.Trim(), StringComparison.Ordinal))
        {
            throw new ReportingValidationException(
                $"{field} is invalid.",
                ReportingErrorCodes.RequestInvalid);
        }

        return value;
    }

    private static ReportingValidationException Forbidden() =>
        new(
            "Report generation is not permitted.",
            ReportingErrorCodes.GenerationForbidden);
}
