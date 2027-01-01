using System.Text.RegularExpressions;
using CronusFlow.Core.Time;
using CronusFlow.Core.Workflows;

namespace CronusFlow.Conductor.Workflows;

internal static partial class WorkflowStepValidator
{
    private static void ValidateReportGenerate(
        WorkflowStepDefinition step,
        List<WorkflowDiagnostic> diagnostics)
    {
        ValidateReportIdentifier(step, "reportKey", diagnostics);
        ValidateReportIdentifier(step, "templateKey", diagnostics);
        ValidateReportVersion(step, "definitionVersion", diagnostics);
        ValidateReportVersion(step, "templateVersion", diagnostics);

        if (step.Configuration.TryGetValue("format", out var format)
            && !string.Equals(format, "xlsx", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(format, "docx", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(format, "pdf", StringComparison.OrdinalIgnoreCase))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConfigType,
                $"Step '{step.Id}' configuration 'format' must be 'xlsx', 'docx' or 'pdf'.",
                WorkflowPackageConstants.ManifestFileName);
        }

        if (step.Configuration.TryGetValue("scope", out var scope)
            && !string.Equals(scope, "project", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(scope, "organization", StringComparison.OrdinalIgnoreCase))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConfigType,
                $"Step '{step.Id}' configuration 'scope' must be 'project' or 'organization'.",
                WorkflowPackageConstants.ManifestFileName);
        }

        if (step.Configuration.TryGetValue("timeZone", out var timeZone))
        {
            try
            {
                PlatformTimeZones.RequireIana(timeZone);
            }
            catch (ArgumentException)
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConfigType,
                    $"Step '{step.Id}' configuration 'timeZone' must be a known IANA time zone name.",
                    WorkflowPackageConstants.ManifestFileName);
            }
        }

        if (step.Configuration.TryGetValue("locale", out var locale)
            && (string.IsNullOrWhiteSpace(locale)
                || locale.Length > 32
                || !System.Text.RegularExpressions.Regex.IsMatch(
                    locale,
                    "^[A-Za-z]{2,3}(?:-[A-Za-z0-9]{2,8})*$")))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConfigType,
                $"Step '{step.Id}' configuration 'locale' must be a bounded locale such as en-US.",
                WorkflowPackageConstants.ManifestFileName);
        }
    }

    private static void ValidateDatabaseQuery(
        WorkflowStepDefinition step,
        List<WorkflowDiagnostic> diagnostics)
    {
        ValidateDatabaseIdentifier(step, "connectionId", diagnostics);
        ValidateDatabaseIdentifier(step, "queryId", diagnostics);
    }

    private static void ValidateDatabaseIdentifier(
        WorkflowStepDefinition step,
        string name,
        List<WorkflowDiagnostic> diagnostics)
    {
        if (!step.Configuration.TryGetValue(name, out var value)
            || string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        if (value.Length > 128
            || !System.Text.RegularExpressions.Regex.IsMatch(
                value,
                "^[A-Za-z0-9][A-Za-z0-9_.:-]{0,127}$"))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConfigType,
                $"Step '{step.Id}' configuration '{name}' must be a safe database identifier.",
                WorkflowPackageConstants.ManifestFileName);
        }
    }

    private static void ValidateReportIdentifier(
        WorkflowStepDefinition step,
        string name,
        List<WorkflowDiagnostic> diagnostics)
    {
        if (!step.Configuration.TryGetValue(name, out var value)
            || string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        if (value.Length > 64
            || !string.Equals(value, value.Trim(), StringComparison.Ordinal)
            || !System.Text.RegularExpressions.Regex.IsMatch(
                value,
                "^[A-Za-z][A-Za-z0-9_-]*(?:\\.[A-Za-z0-9_-]+)*$"))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConfigType,
                $"Step '{step.Id}' configuration '{name}' must be a reporting identifier.",
                WorkflowPackageConstants.ManifestFileName);
        }
    }

    private static void ValidateReportVersion(
        WorkflowStepDefinition step,
        string name,
        List<WorkflowDiagnostic> diagnostics)
    {
        if (!step.Configuration.TryGetValue(name, out var raw)
            || !WorkflowPackageRules.TryParseInteger(raw, out var version))
        {
            return;
        }

        if (version < 1 || version > 1_000_000)
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConfigType,
                $"Step '{step.Id}' configuration '{name}' must be between 1 and 1000000.",
                WorkflowPackageConstants.ManifestFileName);
        }
    }

    private static void ValidateService(
        WorkflowStepDefinition step,
        WorkflowStepTypeDefinition type,
        List<WorkflowDiagnostic> diagnostics)
    {
        var hasServiceKind = !string.IsNullOrWhiteSpace(step.ServiceKind);
        var hasOperation = !string.IsNullOrWhiteSpace(step.Operation);
        if (!hasServiceKind && !hasOperation)
        {
            return;
        }

        if (type.ServiceKindPrefix is null || type.Operation is null)
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepServiceInvalid,
                $"Step '{step.Id}' uses '{type.Id}@{type.Version}', so it cannot declare serviceKind or operation.",
                WorkflowPackageConstants.ManifestFileName);
            return;
        }

        if (!hasServiceKind || !hasOperation)
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepServiceInvalid,
                $"Step '{step.Id}' must declare both serviceKind and operation together.",
                WorkflowPackageConstants.ManifestFileName);
            return;
        }

        var serviceKind = step.ServiceKind!;
        var prefix = type.ServiceKindPrefix + ":";
        var definitionId = serviceKind.StartsWith(prefix, StringComparison.Ordinal)
            ? serviceKind[prefix.Length..]
            : string.Empty;
        if (definitionId.Length == 0 || !WorkflowContractRules.IsSlug(definitionId))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepServiceInvalid,
                $"Step '{step.Id}' serviceKind '{serviceKind}' must be '{prefix}<integration-id>'.",
                WorkflowPackageConstants.ManifestFileName);
        }

        if (!string.Equals(step.Operation, type.Operation, StringComparison.Ordinal))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepServiceInvalid,
                $"Step '{step.Id}' operation '{step.Operation}' must be '{type.Operation}' for '{type.Id}@{type.Version}'.",
                WorkflowPackageConstants.ManifestFileName);
        }
    }

}
