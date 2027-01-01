using System.Text.RegularExpressions;
using CronusFlow.Core.Time;
using CronusFlow.Core.Workflows;

namespace CronusFlow.Conductor.Workflows;

internal static partial class WorkflowStepValidator
{
    private static void ValidateWhen(
        WorkflowStepDefinition step,
        IReadOnlyDictionary<string, WorkflowStepDefinition> stepsById,
        IReadOnlyDictionary<string, WorkflowModelDefinition> modelsByPath,
        List<WorkflowDiagnostic> diagnostics)
    {
        if (step.When is null)
        {
            return;
        }

        if (!WorkflowWhenCondition.TryParse(step.When, out var condition, out var error))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepInvalid,
                $"Step '{step.Id}' condition '{step.When}' {error}",
                WorkflowPackageConstants.ManifestFileName);
            return;
        }

        if (!stepsById.TryGetValue(condition!.SourceStep, out var source))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConnectionMissing,
                $"Step '{step.Id}' condition reads missing step '{condition.SourceStep}'.",
                WorkflowPackageConstants.ManifestFileName);
            return;
        }

        if (!step.DependsOn.Contains(condition.SourceStep, StringComparer.Ordinal))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConnectionDependency,
                $"Step '{step.Id}' condition reads '{condition.SourceStep}' but does not "
                + $"depend on '{condition.SourceStep}'.",
                WorkflowPackageConstants.ManifestFileName);
        }

        var output = source.Outputs.FirstOrDefault(item =>
            string.Equals(item.Name, condition.SourceOutput, StringComparison.Ordinal));
        if (output is null)
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConnectionMissing,
                $"Step '{step.Id}' condition reads missing output "
                + $"'{condition.SourceStep}.{condition.SourceOutput}'.",
                WorkflowPackageConstants.ManifestFileName);
            return;
        }

        ValidateWhenPath(step, condition, output, modelsByPath, diagnostics);
    }

    private static void ValidateWhenPath(
        WorkflowStepDefinition step,
        WorkflowWhenCondition condition,
        WorkflowStepOutput output,
        IReadOnlyDictionary<string, WorkflowModelDefinition> modelsByPath,
        List<WorkflowDiagnostic> diagnostics)
    {
        if (condition.Path is null
            || !modelsByPath.TryGetValue(output.ModelPath, out var model))
        {
            return;
        }

        var segments = condition.Path.Split('.');
        for (var index = 0; index < segments.Length; index++)
        {
            var segment = segments[index];
            var last = index == segments.Length - 1;
            if (model.Kind != WorkflowDataKind.Object)
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConnectionMissing,
                    $"Step '{step.Id}' condition path '{condition.Path}' goes through "
                    + $"non-object model '{model.Id}'.",
                    WorkflowPackageConstants.ManifestFileName);
                return;
            }

            var field = model.Fields.FirstOrDefault(item =>
                string.Equals(item.Name, segment, StringComparison.Ordinal));
            if (field is null)
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConnectionMissing,
                    $"Step '{step.Id}' condition path '{condition.Path}' names field "
                    + $"'{segment}', which model '{model.Id}' does not declare.",
                    WorkflowPackageConstants.ManifestFileName);
                return;
            }

            if (last)
            {
                return;
            }

            if (field.Type == WorkflowFieldType.Reference)
            {
                if (field.Reference is null
                    || !modelsByPath.TryGetValue(field.Reference, out model))
                {
                    WorkflowValidatorSupport.Add(
                        diagnostics,
                        WorkflowDiagnosticCodes.StepConnectionMissing,
                        $"Step '{step.Id}' condition path '{condition.Path}' uses a "
                        + $"missing model reference.",
                        WorkflowPackageConstants.ManifestFileName);
                    return;
                }

                continue;
            }

            if (field.Type == WorkflowFieldType.Array)
            {
                if (!int.TryParse(
                    segments[index + 1],
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out _))
                {
                    WorkflowValidatorSupport.Add(
                        diagnostics,
                        WorkflowDiagnosticCodes.StepConnectionMissing,
                        $"Step '{step.Id}' condition path '{condition.Path}' needs an "
                        + $"array index after '{segment}'.",
                        WorkflowPackageConstants.ManifestFileName);
                    return;
                }

                index++;
                if (index == segments.Length - 1)
                {
                    return;
                }

                if (field.Items?.Reference is not { } itemReference)
                {
                    WorkflowValidatorSupport.Add(
                        diagnostics,
                        WorkflowDiagnosticCodes.StepConnectionMissing,
                        $"Step '{step.Id}' condition path '{condition.Path}' continues "
                        + $"through array field '{field.Name}', which is not an object array.",
                        WorkflowPackageConstants.ManifestFileName);
                    return;
                }

                if (!modelsByPath.TryGetValue(itemReference, out model))
                {
                    WorkflowValidatorSupport.Add(
                        diagnostics,
                        WorkflowDiagnosticCodes.StepConnectionMissing,
                        $"Step '{step.Id}' condition path '{condition.Path}' uses a "
                        + $"missing model reference.",
                        WorkflowPackageConstants.ManifestFileName);
                    return;
                }

                continue;
            }

            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConnectionMissing,
                $"Step '{step.Id}' condition path '{condition.Path}' continues "
                + $"through field '{field.Name}', which is not an object.",
                WorkflowPackageConstants.ManifestFileName);
            return;
        }
    }

    private static void ValidateConfiguration(
        WorkflowStepDefinition step,
        WorkflowStepTypeDefinition type,
        List<WorkflowDiagnostic> diagnostics)
    {
        var definitions = type.Configuration.ToDictionary(
            definition => definition.Name,
            StringComparer.Ordinal);
        foreach (var key in step.Configuration.Keys)
        {
            if (!definitions.ContainsKey(key))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConfigUnknown,
                    $"Step '{step.Id}' sets configuration '{key}', which "
                    + $"'{type.Id}@{type.Version}' does not declare.",
                    WorkflowPackageConstants.ManifestFileName);
            }
        }

        foreach (var definition in definitions.Values)
        {
            if (!step.Configuration.TryGetValue(definition.Name, out var value))
            {
                if (definition.Required)
                {
                    WorkflowValidatorSupport.Add(
                        diagnostics,
                        WorkflowDiagnosticCodes.StepConfigMissing,
                        $"Step '{step.Id}' needs configuration '{definition.Name}'.",
                        WorkflowPackageConstants.ManifestFileName);
                }

                continue;
            }

            if (definition.Required && string.IsNullOrWhiteSpace(value))
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConfigMissing,
                    $"Step '{step.Id}' configuration '{definition.Name}' must not be empty.",
                    WorkflowPackageConstants.ManifestFileName);
                continue;
            }

            var valid = definition.Type switch
            {
                WorkflowFieldType.String => true,
                WorkflowFieldType.Integer => WorkflowPackageRules.TryParseInteger(value, out _),
                WorkflowFieldType.Number => WorkflowPackageRules.TryParseNumber(value, out _),
                WorkflowFieldType.Boolean => bool.TryParse(value, out _),
                _ => false
            };

            if (!valid)
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConfigType,
                    $"Step '{step.Id}' configuration '{definition.Name}' must be "
                    + $"{definition.Type}.",
                    WorkflowPackageConstants.ManifestFileName);
            }
            else
            {
                double? number = definition.Type switch
                {
                    WorkflowFieldType.Integer
                        when WorkflowPackageRules.TryParseInteger(value, out var integer) => integer,
                    WorkflowFieldType.Number
                        when WorkflowPackageRules.TryParseNumber(value, out var real) => real,
                    _ => null,
                };
                if (number is { } parsed
                    && ((definition.Minimum is { } minimum && parsed < (double)minimum)
                        || (definition.Maximum is { } maximum && parsed > (double)maximum)))
                {
                    var range = definition.Minimum is { } low && definition.Maximum is { } high
                        ? $"between {low} and {high}"
                        : definition.Minimum is { } onlyLow
                            ? $"at least {onlyLow}"
                            : $"at most {definition.Maximum}";
                    WorkflowValidatorSupport.Add(
                        diagnostics,
                        WorkflowDiagnosticCodes.StepConfigType,
                        $"Step '{step.Id}' configuration '{definition.Name}' must be {range}.",
                        WorkflowPackageConstants.ManifestFileName);
                }
            }
        }

        if (step.Configuration.TryGetValue("format", out var format)
            && !string.Equals(type.Id, "report.generate", StringComparison.Ordinal)
            && !string.Equals(format, "json", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(format, "text", StringComparison.OrdinalIgnoreCase))
        {
            WorkflowValidatorSupport.Add(
                diagnostics,
                WorkflowDiagnosticCodes.StepConfigType,
                $"Step '{step.Id}' configuration 'format' must be 'json' or 'text'.",
                WorkflowPackageConstants.ManifestFileName);
        }

        if (step.Configuration.TryGetValue("dueTimeZone", out var dueTimeZone))
        {
            try
            {
                PlatformTimeZones.RequireIana(dueTimeZone);
            }
            catch (ArgumentException)
            {
                WorkflowValidatorSupport.Add(
                    diagnostics,
                    WorkflowDiagnosticCodes.StepConfigType,
                    $"Step '{step.Id}' configuration 'dueTimeZone' must be a known IANA time zone name.",
                    WorkflowPackageConstants.ManifestFileName);
            }
        }

        if (step.Configuration.TryGetValue("template", out var template))
        {
            var templateInputs = string.Equals(type.Id, "foreach.apply", StringComparison.Ordinal)
                ? step.Inputs
                    .Where(input => string.Equals(input.Name, "context", StringComparison.Ordinal))
                    .Select(input => input.Name)
                : step.Inputs.Select(input => input.Name);
            var names = new HashSet<string>(
                step.Configuration.Keys.Concat(templateInputs),
                StringComparer.Ordinal);
            // Internal evaluation feedback is available to a retried step's
            // template without becoming a package input or data-model field.
            names.Add("feedback");
            foreach (var name in type.TemplateNames ?? [])
            {
                names.Add(name);
            }
            foreach (Match match in PlaceholderPattern.Matches(template))
            {
                var name = match.Groups[1].Value;
                var root = name.Split('.')[0];
                if (!names.Contains(root))
                {
                    WorkflowValidatorSupport.Add(
                        diagnostics,
                        WorkflowDiagnosticCodes.StepConfigUnknown,
                        "Step '" + step.Id + "' template placeholder '{{" + name
                        + "}}' names no configuration value or input.",
                        WorkflowPackageConstants.ManifestFileName);
                }
            }
        }
    }
}
