using System.Text.RegularExpressions;
using CronusFlow.Core.Time;
using CronusFlow.Core.Workflows;

namespace CronusFlow.Conductor.Workflows;

internal static partial class WorkflowStepValidator
{
    private static void ValidateModelInput(
        WorkflowStepDefinition step,
        WorkflowStepInput input,
        WorkflowPortDefinition port,
        IReadOnlyDictionary<string, WorkflowModelDefinition> modelsByPath,
        List<WorkflowDiagnostic> diagnostics)
    {
        if (!modelsByPath.TryGetValue(input.ModelPath!, out var model))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepModelMissing,
                $"Step '{step.Id}' input '{input.Name}' references missing model "
                + $"'{input.ModelPath}'.",
                WorkflowPackageConstants.ManifestFileName);
        }
        else if (model.Kind != port.Kind)
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepPortType,
                $"Step '{step.Id}' input '{input.Name}' needs {port.Kind} but model "
                + $"'{model.Id}' is {model.Kind}.",
                WorkflowPackageConstants.ManifestFileName);
        }
    }

    private static void ValidateConnection(
        WorkflowStepDefinition step,
        WorkflowStepInput input,
        WorkflowPortDefinition port,
        IReadOnlyDictionary<string, WorkflowModelDefinition> modelsByPath,
        IReadOnlyDictionary<string, WorkflowStepDefinition> stepsById,
        IReadOnlyDictionary<string, WorkflowInputDefinition> inputsByName,
        List<WorkflowDiagnostic> diagnostics)
    {
        var connection = input.From!;
        if (connection.StartsWith("inputs.", StringComparison.Ordinal))
        {
            var inputName = connection["inputs.".Length..];
            if (!inputsByName.TryGetValue(inputName, out var workflowInput))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConnectionMissing,
                    $"Step '{step.Id}' input '{input.Name}' references missing workflow input "
                    + $"'{inputName}'.",
                    WorkflowPackageConstants.ManifestFileName);
            }
            else if (input.ModelPath is not null
                && !string.Equals(
                    input.ModelPath,
                    workflowInput.ModelPath,
                    StringComparison.Ordinal))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConnectionModel,
                    $"Step '{step.Id}' input '{input.Name}' declares model "
                    + $"'{input.ModelPath}', but '{connection}' uses "
                    + $"'{workflowInput.ModelPath}'.",
                    WorkflowPackageConstants.ManifestFileName);
            }
            else if (input.ModelPath is null
                && modelsByPath.TryGetValue(workflowInput.ModelPath, out var inputModel)
                && inputModel.Kind != port.Kind)
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepPortType,
                    $"Step '{step.Id}' input '{input.Name}' needs {port.Kind} but "
                    + $"'{connection}' is {inputModel.Kind}.",
                    WorkflowPackageConstants.ManifestFileName);
            }

            return;
        }

        var dot = connection.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0 || dot == connection.Length - 1)
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConnectionMissing,
                $"Step '{step.Id}' input '{input.Name}' must use '<step>.<output>'.",
                WorkflowPackageConstants.ManifestFileName);
            return;
        }

        var sourceId = connection[..dot];
        var sourceOutput = connection[(dot + 1)..];
        if (!stepsById.TryGetValue(sourceId, out var source))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConnectionMissing,
                $"Step '{step.Id}' input '{input.Name}' references missing step '{sourceId}'.",
                WorkflowPackageConstants.ManifestFileName);
            return;
        }

        var sourcePort = source.Outputs.FirstOrDefault(
            output => output.Name == sourceOutput);
        if (sourcePort is null)
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConnectionMissing,
                $"Step '{step.Id}' input '{input.Name}' references missing output "
                + $"'{connection}'.",
                WorkflowPackageConstants.ManifestFileName);
        }
        else if (input.ModelPath is not null
            && !string.Equals(
                input.ModelPath,
                sourcePort.ModelPath,
                StringComparison.Ordinal))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConnectionModel,
                $"Step '{step.Id}' input '{input.Name}' declares model "
                + $"'{input.ModelPath}', but '{connection}' uses '{sourcePort.ModelPath}'.",
                WorkflowPackageConstants.ManifestFileName);
        }
        else if (input.ModelPath is null
            && modelsByPath.TryGetValue(sourcePort.ModelPath, out var sourceModel)
            && sourceModel.Kind != port.Kind)
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepPortType,
                $"Step '{step.Id}' input '{input.Name}' needs {port.Kind} but "
                + $"'{connection}' is {sourceModel.Kind}.",
                WorkflowPackageConstants.ManifestFileName);
        }

        if (!step.DependsOn.Contains(sourceId, StringComparer.Ordinal))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConnectionDependency,
                $"Step '{step.Id}' reads '{connection}' but does not depend on '{sourceId}'.",
                WorkflowPackageConstants.ManifestFileName);
        }
    }

    private static void ValidateModelOutput(
        WorkflowStepDefinition step,
        WorkflowStepOutput output,
        WorkflowPortDefinition port,
        IReadOnlyDictionary<string, WorkflowModelDefinition> modelsByPath,
        List<WorkflowDiagnostic> diagnostics)
    {
        if (!modelsByPath.TryGetValue(output.ModelPath, out var model))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepModelMissing,
                $"Step '{step.Id}' output '{output.Name}' references missing model "
                + $"'{output.ModelPath}'.",
                WorkflowPackageConstants.ManifestFileName);
        }
        else if (model.Kind != port.Kind)
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepPortType,
                $"Step '{step.Id}' output '{output.Name}' needs {port.Kind} but model "
                + $"'{model.Id}' is {model.Kind}.",
                WorkflowPackageConstants.ManifestFileName);
        }
    }

}
