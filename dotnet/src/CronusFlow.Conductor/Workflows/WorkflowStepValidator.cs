using System.Text.RegularExpressions;
using CronusFlow.Core.Time;
using CronusFlow.Core.Workflows;

namespace CronusFlow.Conductor.Workflows;

internal static partial class WorkflowStepValidator
{
    private static readonly Regex PlaceholderPattern = new(
        "\\{\\{([A-Za-z_][A-Za-z0-9_-]*(?:\\.[A-Za-z0-9_-]+)*)\\}\\}",
        RegexOptions.CultureInvariant);

    public static void Validate(
        WorkflowStepDefinition step,
        WorkflowStepTypeDefinition type,
        IReadOnlyDictionary<string, WorkflowModelDefinition> modelsByPath,
        IReadOnlyDictionary<string, WorkflowStepDefinition> stepsById,
        IReadOnlyDictionary<string, WorkflowInputDefinition> inputsByName,
        List<WorkflowDiagnostic> diagnostics)
    {
        var inputPorts = type.Inputs.ToDictionary(port => port.Name, StringComparer.Ordinal);
        var outputPorts = type.Outputs.ToDictionary(port => port.Name, StringComparer.Ordinal);
        var inputNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var input in step.Inputs)
        {
            if (!inputNames.Add(input.Name))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepInvalid,
                    $"Step '{step.Id}' declares input '{input.Name}' more than once.",
                    WorkflowPackageConstants.ManifestFileName);
            }

            if (!inputPorts.TryGetValue(input.Name, out var port))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepPortUnknown,
                    $"Step '{step.Id}' input '{input.Name}' is not declared by '{type.Id}@{type.Version}'.",
                    WorkflowPackageConstants.ManifestFileName);
                continue;
            }

            if (input.ModelPath is null && input.From is null)
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepInvalid,
                    $"Step '{step.Id}' input '{input.Name}' must name a model, an upstream output, or both.",
                    WorkflowPackageConstants.ManifestFileName);
                continue;
            }

            if (input.ModelPath is not null)
            {
                ValidateModelInput(step, input, port, modelsByPath, diagnostics);
            }

            if (input.From is not null)
            {
                ValidateConnection(
                    step,
                    input,
                    port,
                    modelsByPath,
                    stepsById,
                    inputsByName,
                    diagnostics);
            }
        }

        foreach (var required in inputPorts.Values.Where(port => port.Required))
        {
            if (!inputNames.Contains(required.Name))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepPortMissing,
                    $"Step '{step.Id}' needs input '{required.Name}' for '{type.Id}@{type.Version}'.",
                    WorkflowPackageConstants.ManifestFileName);
            }
        }

        var outputNames = new HashSet<string>(StringComparer.Ordinal);
        foreach (var output in step.Outputs)
        {
            if (!outputNames.Add(output.Name))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepInvalid,
                    $"Step '{step.Id}' declares output '{output.Name}' more than once.",
                    WorkflowPackageConstants.ManifestFileName);
            }

            if (!outputPorts.TryGetValue(output.Name, out var port))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepPortUnknown,
                    $"Step '{step.Id}' output '{output.Name}' is not declared by "
                    + $"'{type.Id}@{type.Version}'.",
                    WorkflowPackageConstants.ManifestFileName);
                continue;
            }

            ValidateModelOutput(step, output, port, modelsByPath, diagnostics);
        }

        foreach (var required in outputPorts.Values.Where(port => port.Required))
        {
            if (!outputNames.Contains(required.Name))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepPortMissing,
                    $"Step '{step.Id}' needs output '{required.Name}' for '{type.Id}@{type.Version}'.",
                    WorkflowPackageConstants.ManifestFileName);
            }
        }

        ValidateConfiguration(step, type, diagnostics);
        ValidateService(step, type, diagnostics);
        if (string.Equals(type.Id, "evaluate", StringComparison.Ordinal)
            && string.Equals(type.Version, "1.0.0", StringComparison.Ordinal))
        {
            WorkflowEvaluationValidator.Validate(
                step,
                modelsByPath,
                stepsById,
                diagnostics);
        }

        if (string.Equals(type.Id, "foreach.apply", StringComparison.Ordinal)
            && string.Equals(type.Version, "1.0.0", StringComparison.Ordinal))
        {
            ValidateForeachApply(step, diagnostics);
        }

        if (string.Equals(type.Id, "report.generate", StringComparison.Ordinal)
            && string.Equals(type.Version, "1.0.0", StringComparison.Ordinal))
        {
            ValidateReportGenerate(step, diagnostics);
        }

        if (string.Equals(type.Id, "database.query", StringComparison.Ordinal)
            && string.Equals(type.Version, "1.0.0", StringComparison.Ordinal))
        {
            ValidateDatabaseQuery(step, diagnostics);
        }

        ValidateWhen(step, stepsById, modelsByPath, diagnostics);
        WorkflowValidatorSupport.ValidateMetadata(
            step.Metadata,
            $"Step '{step.Id}'",
            WorkflowPackageConstants.ManifestFileName,
            diagnostics);
    }

    private static void ValidateForeachApply(
        WorkflowStepDefinition step,
        List<WorkflowDiagnostic> diagnostics)
    {
        var operation = step.Configuration.TryGetValue("operation", out var raw)
            ? raw?.Trim() ?? string.Empty
            : string.Empty;
        if (!string.Equals(operation, "select", StringComparison.Ordinal)
            && !string.Equals(operation, "template", StringComparison.Ordinal))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConfigType,
                $"Step '{step.Id}' configuration 'operation' must be 'select' or 'template'.",
                WorkflowPackageConstants.ManifestFileName);
            return;
        }

        if (operation == "select"
            && (!step.Configuration.TryGetValue("fields", out var fields)
                || string.IsNullOrWhiteSpace(fields)))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConfigType,
                $"Step '{step.Id}' configuration 'fields' is required when operation is 'select'.",
                WorkflowPackageConstants.ManifestFileName);
        }

        if (operation == "template"
            && (!step.Configuration.TryGetValue("template", out var template)
                || string.IsNullOrWhiteSpace(template)))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConfigType,
                $"Step '{step.Id}' configuration 'template' is required when operation is 'template'.",
                WorkflowPackageConstants.ManifestFileName);
        }
    }

}
