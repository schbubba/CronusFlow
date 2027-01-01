using System.Text.Json;
using CronusFlow.App.Security;
using CronusFlow.Operations;
using CronusFlow.Reporting;

namespace CronusFlow.App.Web.Reporting;

internal sealed record ReportRuleActionData(
    string? ProjectId,
    string ReportKey,
    int DefinitionVersion,
    string TemplateKey,
    int TemplateVersion,
    string Format,
    string? TimeZone,
    string? Locale,
    IReadOnlyDictionary<string, string?> Parameters);

internal static class ReportRuleActionValues
{
    public static ReportRuleActionData? Parse(RuleActionDefinition action)
    {
        if (!string.Equals(
                action.Kind,
                RuleCatalogue.ReportGenerateAction,
                StringComparison.Ordinal))
        {
            return null;
        }

        var reportKey = FieldString(action.Fields, "reportKey");
        var definitionVersion = FieldInt(action.Fields, "definitionVersion");
        var templateKey = FieldString(action.Fields, "templateKey");
        var templateVersion = FieldInt(action.Fields, "templateVersion");
        var format = FieldString(action.Fields, "format");
        if (string.IsNullOrWhiteSpace(reportKey)
            || definitionVersion is null or <= 0
            || string.IsNullOrWhiteSpace(templateKey)
            || templateVersion is null or <= 0
            || format is not ("xlsx" or "docx" or "pdf"))
        {
            return null;
        }

        var projectId = LiteralIn(action.Target, "projectId");
        if (projectId is not null && string.IsNullOrWhiteSpace(projectId))
        {
            projectId = null;
        }

        var parameters = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (action.Inputs is not null)
        {
            foreach (var (key, value) in action.Inputs)
            {
                if (!string.IsNullOrWhiteSpace(key))
                {
                    parameters[key] = ScalarText(value);
                }
            }
        }

        return new ReportRuleActionData(
            projectId,
            reportKey,
            definitionVersion.Value,
            templateKey,
            templateVersion.Value,
            format,
            FieldString(action.Fields, "timeZone"),
            FieldString(action.Fields, "locale"),
            parameters);
    }

    public static string? LiteralIn(
        IReadOnlyDictionary<string, JsonElement>? mappings,
        string key)
    {
        if (mappings is null
            || !mappings.TryGetValue(key, out var value)
            || value.ValueKind == JsonValueKind.Object)
        {
            return null;
        }

        return value.ValueKind == JsonValueKind.String ? value.GetString() : null;
    }

    private static string? FieldString(
        IReadOnlyDictionary<string, JsonElement>? fields,
        string key) =>
        LiteralIn(fields, key);

    private static int? FieldInt(
        IReadOnlyDictionary<string, JsonElement>? fields,
        string key)
    {
        if (fields is null || !fields.TryGetValue(key, out var value))
        {
            return null;
        }

        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var number))
        {
            return number;
        }

        if (value.ValueKind == JsonValueKind.String
            && int.TryParse(
                value.GetString(),
                System.Globalization.NumberStyles.None,
                System.Globalization.CultureInfo.InvariantCulture,
                out var parsed))
        {
            return parsed;
        }

        return null;
    }

    private static string? ScalarText(JsonElement value) =>
        value.ValueKind switch
        {
            JsonValueKind.String => value.GetString(),
            JsonValueKind.Number => value.GetRawText(),
            JsonValueKind.True => "true",
            JsonValueKind.False => "false",
            _ => null,
        };
}

/// <summary>
/// Host-owned reporting validation for Operations report-generation rules.
/// Enforces the pinned published report/template versions, scope, bounded
/// parameters and the stored active human reporting authority without
/// requiring interactive presence at scheduled execution.
/// </summary>
internal interface IReportingRuleAuthorityValidator
{
    string? ValidateAuthority(
        string organizationId,
        string authorityUserId,
        string? projectId);

    ReportRuleActionData ValidateRuleAction(
        string organizationId,
        RuleActionDefinition action,
        string? authorityUserId);
}

internal sealed class ReportingRuleAuthorityValidator : IReportingRuleAuthorityValidator
{
    private readonly IReportingStore _store;
    private readonly ReportPublicationService _publications;
    private readonly RbacService _rbac;

    public ReportingRuleAuthorityValidator(
        IReportingStore store,
        ReportPublicationService publications,
        RbacService rbac)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(publications);
        ArgumentNullException.ThrowIfNull(rbac);
        _store = store;
        _publications = publications;
        _rbac = rbac;
    }

    public string? ValidateAuthority(
        string organizationId,
        string authorityUserId,
        string? projectId)
    {
        if (string.IsNullOrWhiteSpace(authorityUserId)
            || authorityUserId.StartsWith("svc_", StringComparison.Ordinal)
            || authorityUserId.StartsWith("agent_", StringComparison.Ordinal))
        {
            return ReportingErrorCodes.GenerationForbidden;
        }

        var user = _rbac.Store.GetUser(authorityUserId);
        if (user is null
            || !string.Equals(user.Status, "active", StringComparison.Ordinal))
        {
            return ReportingErrorCodes.GenerationForbidden;
        }

        var principal = new RbacPrincipal(
            RbacPrincipal.UserType,
            authorityUserId,
            ScopePermissions: null,
            OrganizationId: organizationId);
        if (!_rbac.IsActive(principal))
        {
            return ReportingErrorCodes.GenerationForbidden;
        }

        if (projectId is not null)
        {
            var project = _rbac.GetProject(projectId);
            if (project is null
                || !string.Equals(
                    RbacService.EffectiveOrganizationId(project),
                    organizationId,
                    StringComparison.Ordinal))
            {
                return "project.denied";
            }

            if (!string.Equals(project.Status, "active", StringComparison.Ordinal)
                || !_rbac.CanSeeProject(principal, project.ProjectId)
                || !_rbac.HasProjectPermission(
                    principal, project, RbacPermissions.ReportingGenerate)
                || !_rbac.HasProjectPermission(
                    principal, project, RbacPermissions.ReportingRead)
                || !_rbac.HasProjectPermission(
                    principal, project, RbacPermissions.ProjectRead))
            {
                return ReportingErrorCodes.GenerationForbidden;
            }

            return null;
        }

        if (!_rbac.HasOrganizationPermission(
                principal, organizationId, RbacPermissions.ReportingGenerate)
            || !_rbac.HasOrganizationPermission(
                principal, organizationId, RbacPermissions.ReportingRead)
            || !_rbac.HasOrganizationPermission(
                principal, organizationId, RbacPermissions.OperationsRead))
        {
            return ReportingErrorCodes.GenerationForbidden;
        }

        return null;
    }

    public ReportRuleActionData ValidateRuleAction(
        string organizationId,
        RuleActionDefinition action,
        string? authorityUserId)
    {
        var data = ReportRuleActionValues.Parse(action)
            ?? throw Invalid(
                "report.generate requires literal reportKey, definitionVersion, "
                + "templateKey, templateVersion and format values.");
        if (string.IsNullOrWhiteSpace(authorityUserId))
        {
            throw Invalid(
                "report.generate rules require the publishing human reporting authority.");
        }

        var authorityProblem = ValidateAuthority(
            organizationId, authorityUserId, data.ProjectId);
        if (authorityProblem is not null)
        {
            throw new OperationsValidationException(
                "The publishing human lacks reporting authority for the report scope.",
                authorityProblem);
        }

        var definitionVersion = _store.GetDefinitionVersion(
            organizationId, data.ReportKey, data.DefinitionVersion)
            ?? throw Invalid("The pinned report definition version was not found.");
        var templateVersion = _store.GetTemplateVersion(
            organizationId, data.TemplateKey, data.TemplateVersion)
            ?? throw Invalid("The pinned report template version was not found.");
        var definition = definitionVersion.Definition;
        var template = templateVersion.Template;
        if (!string.Equals(
                definition.Status, ReportDefinitionStatuses.Published, StringComparison.Ordinal)
            || !string.Equals(
                template.Status, ReportDefinitionStatuses.Published, StringComparison.Ordinal))
        {
            throw Invalid("The pinned report definition and template versions must be published.");
        }

        var projectScoped = string.Equals(
            definition.Scope.Kind, ReportScopeKinds.Project, StringComparison.Ordinal);
        if (projectScoped != (data.ProjectId is not null))
        {
            throw Invalid(
                projectScoped
                    ? "A project-scoped report rule requires target.projectId."
                    : "An organization-scoped report rule must not set target.projectId.");
        }

        var renderer = _publications.Renderers.FirstOrDefault(
            item => string.Equals(item.Format, data.Format, StringComparison.Ordinal));
        if (renderer is null)
        {
            throw Invalid("The pinned report format is not supported by a configured renderer.");
        }

        try
        {
            ReportCompatibilityValidator.ValidateTemplate(definition, template);
            ReportCompatibilityValidator.ValidateRenderer(definition, renderer);
            _ = ReportGenerationRequestValidator.ValidateParameters(
                definition, data.Parameters);
        }
        catch (ReportingException)
        {
            throw Invalid(
                "The pinned report version or bounded parameters are not valid for this action.");
        }

        return data;
    }

    private static OperationsValidationException Invalid(string message) =>
        new(message, "operations.rule-invalid");
}
