using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using CronusFlow.App.Security;
using CronusFlow.Core.Projects;
using CronusFlow.Core.Time;
using CronusFlow.Core.Workflows;
using CronusFlow.Reporting;

namespace CronusFlow.App.Web.Reporting;

/// <summary>
/// Host-owned <c>report.generate@1.0.0</c> workflow step. It validates the
/// pinned report reference, resolves the run scope and active human initiator,
/// and queues the existing reporting worker. It never renders or waits.
/// </summary>
internal sealed partial class ReportingWorkflowStepHandler : IHostWorkflowStepHandler
{
    public const string StepTypeId = "report.generate";
    public const string StepTypeVersion = "1.0.0";

    [GeneratedRegex("^[A-Za-z][A-Za-z0-9_-]*(?:\\.[A-Za-z0-9_-]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex IdentifierPattern();

    [GeneratedRegex("^[A-Za-z]{2,3}(?:-[A-Za-z0-9]{2,8})*$", RegexOptions.CultureInvariant)]
    private static partial Regex LocalePattern();

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.:+-]{0,63}$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeTokenPattern();

    private readonly ReportTriggerService _triggers;
    private readonly RbacService _rbac;
    private readonly IProjectStore _projects;
    private readonly TimeProvider _time;

    public ReportingWorkflowStepHandler(
        ReportTriggerService triggers,
        RbacService rbac,
        IProjectStore projects,
        TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(triggers);
        ArgumentNullException.ThrowIfNull(rbac);
        ArgumentNullException.ThrowIfNull(projects);
        _triggers = triggers;
        _rbac = rbac;
        _projects = projects;
        _time = time ?? TimeProvider.System;
    }

    public string TypeId => StepTypeId;

    public string TypeVersion => StepTypeVersion;

    public async Task<HostWorkflowStepResult> ExecuteAsync(
        HostWorkflowStepContext context,
        IReadOnlyDictionary<string, string> configuration,
        IReadOnlyDictionary<string, JsonNode?> inputs,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(configuration);
        ArgumentNullException.ThrowIfNull(inputs);
        await Task.CompletedTask.ConfigureAwait(false);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.IsNullOrWhiteSpace(context.ExecutingServiceIdentityId)
                || !string.IsNullOrWhiteSpace(context.ExecutingAgentId))
            {
                return Forbidden();
            }

            if (string.IsNullOrWhiteSpace(context.InitiatedByUserId))
            {
                return Forbidden();
            }

            var user = _rbac.Store.GetUser(context.InitiatedByUserId);
            if (user is null
                || !string.Equals(user.Status, "active", StringComparison.Ordinal))
            {
                return Forbidden();
            }

            var scope = configuration.TryGetValue("scope", out var configuredScope)
                && !string.IsNullOrWhiteSpace(configuredScope)
                    ? configuredScope.Trim()
                    : "project";
            if (scope is not ("project" or "organization"))
            {
                return Invalid("report.scope.invalid", "The report scope is not valid.");
            }

            var projectId = string.Equals(scope, "project", StringComparison.Ordinal)
                ? context.ProjectId?.Trim()
                : null;
            if (string.Equals(scope, "project", StringComparison.Ordinal)
                && string.IsNullOrWhiteSpace(projectId))
            {
                return Invalid(
                    "report.scope.invalid",
                    "A project-scoped report step needs a project-scoped run.");
            }

            var organizationId = context.OrganizationId?.Trim();
            if (string.IsNullOrWhiteSpace(organizationId)
                && !string.IsNullOrWhiteSpace(projectId))
            {
                var project = _projects.Get(projectId);
                if (project is not null)
                {
                    organizationId = RbacService.EffectiveOrganizationId(project);
                }
            }

            if (string.IsNullOrWhiteSpace(organizationId))
            {
                return Invalid(
                    "report.scope.invalid",
                    "The report step needs a resolved organization.");
            }

            if (!configuration.TryGetValue("reportKey", out var reportKey)
                || !IdentifierPattern().IsMatch(reportKey ?? string.Empty)
                || reportKey!.Length > ReportingIdentifiers.MaxLength)
            {
                return Invalid("report.identifier.invalid", "A report identifier is invalid.");
            }

            if (!configuration.TryGetValue("templateKey", out var templateKey)
                || !IdentifierPattern().IsMatch(templateKey ?? string.Empty)
                || templateKey!.Length > ReportingIdentifiers.MaxLength)
            {
                return Invalid("report.identifier.invalid", "A report identifier is invalid.");
            }

            if (!TryVersion(configuration, "definitionVersion", out var definitionVersion)
                || !TryVersion(configuration, "templateVersion", out var templateVersion))
            {
                return Invalid("report.version.invalid", "A report version is invalid.");
            }

            var format = configuration.TryGetValue("format", out var configuredFormat)
                ? configuredFormat.Trim().ToLowerInvariant()
                : string.Empty;
            if (format is not ("xlsx" or "docx" or "pdf"))
            {
                return Invalid(
                    "report.renderer.unsupported-format",
                    "The report format is not supported.");
            }

            var timeZone = configuration.TryGetValue("timeZone", out var configuredTimeZone)
                && !string.IsNullOrWhiteSpace(configuredTimeZone)
                    ? configuredTimeZone.Trim()
                    : null;
            if (timeZone is not null)
            {
                try
                {
                    timeZone = PlatformTimeZones.RequireIana(timeZone);
                }
                catch (ArgumentException)
                {
                    return Invalid(
                        "report.request.invalid",
                        "The report request is not valid.");
                }
            }

            var locale = configuration.TryGetValue("locale", out var configuredLocale)
                && !string.IsNullOrWhiteSpace(configuredLocale)
                    ? configuredLocale.Trim()
                    : null;
            if (locale is not null
                && (locale.Length > 32 || !LocalePattern().IsMatch(locale)))
            {
                return Invalid("report.request.invalid", "The report request is not valid.");
            }

            if (!TryParameters(inputs, out var parameters))
            {
                return Invalid("report.request.invalid", "The report request is not valid.");
            }

            var sourceVersion = TrySafeToken(context.WorkflowVersion);
            var triggerKey = $"workflow:{context.RunId}:{context.StepId}:{context.Attempt}";
            var now = _time.GetUtcNow();
            var result = _triggers.Submit(
                new ReportTriggerSubmission(
                    organizationId,
                    triggerKey,
                    ReportTriggerKinds.WorkflowStep,
                    ReportTriggerSourceTypes.WorkflowRun,
                    context.RunId,
                    sourceVersion,
                    SourceActionIndex: null,
                    projectId,
                    context.InitiatedByUserId,
                    organizationId,
                    now,
                    reportKey!,
                    definitionVersion,
                    templateKey!,
                    templateVersion,
                    format,
                    parameters,
                    timeZone,
                    locale),
                now);
            var output = new JsonObject
            {
                ["generationId"] = result.Job.GenerationId,
                ["triggerKey"] = result.Trigger.TriggerKey,
                ["state"] = result.Job.State,
                ["reportKey"] = result.Job.ReportKey,
                ["definitionVersion"] = result.Job.DefinitionVersion,
                ["templateKey"] = result.Job.TemplateKey,
                ["templateVersion"] = result.Job.TemplateVersion,
                ["format"] = result.Job.Format,
            };
            return HostWorkflowStepResult.Success(
                new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                {
                    ["generation"] = output,
                });
        }
        catch (ReportingException exception)
        {
            var problem = ReportingErrorContract.ProblemFor(exception.Code);
            return HostWorkflowStepResult.Failure(problem.Code, problem.Message);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            var problem = ReportingErrorContract.ProblemFor(ReportingErrorCodes.RequestFailed);
            return HostWorkflowStepResult.Failure(problem.Code, problem.Message);
        }
    }

    private static HostWorkflowStepResult Forbidden() =>
        HostWorkflowStepResult.Failure(
            ReportingErrorCodes.GenerationForbidden,
            "Report generation requires an active authorized human initiator.");

    private static HostWorkflowStepResult Invalid(string code, string message) =>
        HostWorkflowStepResult.Failure(code, message);

    private static bool TryVersion(
        IReadOnlyDictionary<string, string> configuration,
        string name,
        out int version)
    {
        version = 0;
        return configuration.TryGetValue(name, out var raw)
            && int.TryParse(
                raw,
                NumberStyles.None,
                CultureInfo.InvariantCulture,
                out version)
            && version is >= 1 and <= ReportingIdentifiers.MaxVersion;
    }

    private static string? TrySafeToken(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > 64
            || !string.Equals(value, value.Trim(), StringComparison.Ordinal)
            || !SafeTokenPattern().IsMatch(value))
        {
            return null;
        }

        return value;
    }

    private static bool TryParameters(
        IReadOnlyDictionary<string, JsonNode?> inputs,
        out IReadOnlyDictionary<string, string?> parameters)
    {
        parameters = new Dictionary<string, string?>(StringComparer.Ordinal);
        if (!inputs.TryGetValue("parameters", out var node) || node is null)
        {
            return true;
        }

        if (node is not JsonObject supplied || supplied.Count > ReportingLimits.MaxParameters)
        {
            return false;
        }

        var converted = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var pair in supplied)
        {
            if (string.IsNullOrWhiteSpace(pair.Key)
                || pair.Key.Length > 128
                || pair.Value is null)
            {
                return false;
            }

            if (!TryScalar(pair.Value, out var value))
            {
                return false;
            }

            converted[pair.Key] = value;
        }

        parameters = converted;
        return true;
    }

    private static bool TryScalar(JsonNode node, out string value)
    {
        value = string.Empty;
        if (node is not JsonValue scalar)
        {
            return false;
        }

        if (scalar.TryGetValue<JsonElement>(out var element))
        {
            switch (element.ValueKind)
            {
                case JsonValueKind.String:
                    value = element.GetString() ?? string.Empty;
                    return true;
                case JsonValueKind.Number:
                    if (element.TryGetDecimal(out var number))
                    {
                        value = number.ToString(CultureInfo.InvariantCulture);
                        return true;
                    }

                    return false;
                case JsonValueKind.True:
                    value = "true";
                    return true;
                case JsonValueKind.False:
                    value = "false";
                    return true;
                default:
                    return false;
            }
        }

        if (scalar.TryGetValue<string>(out var text))
        {
            value = text;
            return true;
        }

        if (scalar.TryGetValue<bool>(out var flag))
        {
            value = flag ? "true" : "false";
            return true;
        }

        if (scalar.TryGetValue<int>(out var intValue))
        {
            value = intValue.ToString(CultureInfo.InvariantCulture);
            return true;
        }

        if (scalar.TryGetValue<long>(out var longValue))
        {
            value = longValue.ToString(CultureInfo.InvariantCulture);
            return true;
        }

        if (scalar.TryGetValue<decimal>(out var numberValue))
        {
            value = numberValue.ToString(CultureInfo.InvariantCulture);
            return true;
        }

        if (scalar.TryGetValue<double>(out var doubleValue)
            && double.IsFinite(doubleValue))
        {
            value = doubleValue.ToString("R", CultureInfo.InvariantCulture);
            return true;
        }

        return false;
    }
}
