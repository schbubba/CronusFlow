namespace CronusFlow.Reporting;

/// <summary>Validates catalog metadata, field sensitivity and configured limits.</summary>
public static class ReportCatalogValidator
{
    public const string InvalidCode = "report.catalog.invalid";

    public static ReportCatalog Validate(ReportCatalog catalog)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        var limits = ValidateLimits(catalog.EffectiveLimits);

        if (catalog.SupportedBlocks is null || catalog.SupportedBlocks.Count == 0)
        {
            throw Invalid("supportedBlocks must contain at least one block kind.", InvalidCode);
        }

        foreach (var block in catalog.SupportedBlocks)
        {
            if (!ReportBlockKinds.IsKnown(block))
            {
                throw Invalid($"Unsupported block kind '{block}'.", "report.block.unknown");
            }
        }

        if (catalog.Datasets is null || catalog.Datasets.Count == 0)
        {
            throw Invalid("datasets must contain at least one dataset.", InvalidCode);
        }

        var datasetIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var dataset in catalog.Datasets)
        {
            if (dataset is null)
            {
                throw Invalid("datasets must not contain null entries.", InvalidCode);
            }

            var id = ReportingIdentifiers.Validate(dataset.Id, "dataset.id", InvalidCode);
            if (!datasetIds.Add(id))
            {
                throw Invalid($"Dataset '{id}' is declared more than once.", InvalidCode);
            }

            ReportValidationHelpers.RequireText(dataset.Label, 200, "dataset.label", InvalidCode);
            ReportValidationHelpers.OptionalText(
                dataset.Description,
                1000,
                "dataset.description",
                InvalidCode);

            if (dataset.Fields is null || dataset.Fields.Count == 0)
            {
                throw Invalid($"Dataset '{id}' must declare at least one field.", InvalidCode);
            }

            var fieldNames = new HashSet<string>(StringComparer.Ordinal);
            foreach (var field in dataset.Fields)
            {
                if (field is null)
                {
                    throw Invalid(
                        $"Dataset '{id}' fields must not contain null entries.",
                        InvalidCode);
                }

                var fieldName = ReportingIdentifiers.Validate(
                    field.Name,
                    $"dataset '{id}' field.name",
                    InvalidCode);
                if (!fieldNames.Add(fieldName))
                {
                    throw Invalid(
                        $"Dataset '{id}' declares field '{fieldName}' more than once.",
                        InvalidCode);
                }

                ReportValidationHelpers.RequireText(
                    field.Label,
                    200,
                    $"dataset '{id}' field '{fieldName}' label",
                    InvalidCode);
                if (!ReportValueTypes.IsScalar(field.ValueType))
                {
                    throw Invalid(
                        $"Dataset '{id}' field '{fieldName}' has an unsupported value type.",
                        InvalidCode);
                }

                if (!ReportSensitivities.IsValid(field.Sensitivity))
                {
                    throw Invalid(
                        $"Dataset '{id}' field '{fieldName}' has an invalid sensitivity.",
                        InvalidCode);
                }

                if (field.Sensitivity == ReportSensitivities.Restricted && field.Reportable)
                {
                    throw Invalid(
                        $"Restricted field '{fieldName}' cannot be reportable.",
                        "report.field.not_allowed");
                }

                if (field.MaxLength is < 1 or > ReportingLimits.MaxTextLength)
                {
                    throw Invalid(
                        $"Dataset '{id}' field '{fieldName}' maxLength is outside the allowed range.",
                        InvalidCode);
                }
            }

            if (dataset.DefaultRowLimit < 1
                || dataset.MaxRowLimit < dataset.DefaultRowLimit
                || dataset.MaxRowLimit > limits.MaxRowsPerTable)
            {
                throw Invalid(
                    $"Dataset '{id}' row limits must be between 1 and {limits.MaxRowsPerTable}, with default not above maximum.",
                    InvalidCode);
            }

            ValidateDynamicProviderMetadata(id, dataset);
        }

        return catalog;
    }

    private static void ValidateDynamicProviderMetadata(string id, ReportDatasetDescriptor dataset)
    {
        if (dataset.Parameters is null)
        {
            throw Invalid($"Dataset '{id}' parameters must be a list.", InvalidCode);
        }

        if (dataset.QueryVersion is not null || dataset.DescriptorHash is not null)
        {
            if (dataset.QueryVersion is null || dataset.DescriptorHash is null)
            {
                throw Invalid(
                    $"Dataset '{id}' must pin both queryVersion and descriptorHash.",
                    InvalidCode);
            }

            if (dataset.QueryVersion < 1 || dataset.QueryVersion > ReportingLimits.MaxVersion)
            {
                throw Invalid(
                    $"Dataset '{id}' queryVersion is outside the allowed range.",
                    InvalidCode);
            }

            if (dataset.DescriptorHash.Length != 64
                || dataset.DescriptorHash.Any(character => !char.IsAsciiHexDigit(character)))
            {
                throw Invalid(
                    $"Dataset '{id}' descriptorHash must be a SHA-256 hex digest.",
                    InvalidCode);
            }

            if (dataset.SourceId is not null)
            {
                ReportingIdentifiers.ValidateSourceId(
                    dataset.SourceId,
                    $"dataset '{id}' sourceId",
                    InvalidCode);
            }

            if (dataset.ProjectId is not null)
            {
                ReportingIdentifiers.Validate(
                    dataset.ProjectId,
                    $"dataset '{id}' projectId",
                    InvalidCode);
            }
        }
        else if (dataset.Parameters.Count > 0 || dataset.ProjectId is not null)
        {
            throw Invalid(
                $"Dataset '{id}' declares dynamic metadata without a pinned query version.",
                InvalidCode);
        }

        if (dataset.Parameters.Count > ReportingLimits.MaxParameters)
        {
            throw Invalid(
                $"Dataset '{id}' declares too many parameters.",
                InvalidCode);
        }

        var names = new HashSet<string>(StringComparer.Ordinal);
        foreach (var parameter in dataset.Parameters)
        {
            if (parameter is null)
            {
                throw Invalid(
                    $"Dataset '{id}' parameters must not contain null entries.",
                    InvalidCode);
            }

            var name = ReportingIdentifiers.Validate(
                parameter.Name,
                $"dataset '{id}' parameter.name",
                InvalidCode);
            if (!names.Add(name))
            {
                throw Invalid(
                    $"Dataset '{id}' declares parameter '{name}' more than once.",
                    InvalidCode);
            }

            if (!ReportValueTypes.IsParameterType(parameter.Type)
                || parameter.Type is "enum")
            {
                throw Invalid(
                    $"Dataset '{id}' parameter '{name}' has an unsupported type.",
                    InvalidCode);
            }

            if (parameter.MaxLength is < 1 or > 500)
            {
                throw Invalid(
                    $"Dataset '{id}' parameter '{name}' maxLength is outside the allowed range.",
                    InvalidCode);
            }

            ReportValidationHelpers.OptionalText(
                parameter.DefaultValue,
                500,
                $"dataset '{id}' parameter '{name}' defaultValue",
                InvalidCode);
            if (parameter.AllowedValues is not null)
            {
                if (parameter.AllowedValues.Count == 0 || parameter.AllowedValues.Count > 100)
                {
                    throw Invalid(
                        $"Dataset '{id}' parameter '{name}' allowedValues is not bounded.",
                        InvalidCode);
                }

                foreach (var value in parameter.AllowedValues)
                {
                    ReportValidationHelpers.OptionalText(
                        value,
                        500,
                        $"dataset '{id}' parameter '{name}' allowedValues",
                        InvalidCode);
                }
            }
        }
    }

    public static ReportLimits ValidateLimits(ReportLimits? limits = null)
    {
        var value = limits ?? ReportLimits.Default;
        if (value.DefaultRowLimit < 1 || value.DefaultRowLimit > value.MaxRowsPerTable)
        {
            throw Invalid("DefaultRowLimit must be between 1 and MaxRowsPerTable.", InvalidCode);
        }

        if (value.MaxRowsPerTable < 1 || value.MaxRowsPerTable > ReportingLimits.MaxRowsPerTable)
        {
            throw Invalid(
                $"MaxRowsPerTable must be between 1 and {ReportingLimits.MaxRowsPerTable}.",
                InvalidCode);
        }

        if (value.MaxSections < 1 || value.MaxSections > ReportingLimits.MaxSections)
        {
            throw Invalid(
                $"MaxSections must be between 1 and {ReportingLimits.MaxSections}.",
                InvalidCode);
        }

        if (value.MaxSnapshotBytes < 1 || value.MaxSnapshotBytes > ReportingLimits.MaxSnapshotBytes)
        {
            throw Invalid(
                $"MaxSnapshotBytes must be between 1 and {ReportingLimits.MaxSnapshotBytes}.",
                InvalidCode);
        }

        if (value.MaxOutputBytes < 1 || value.MaxOutputBytes > ReportingLimits.MaxOutputBytes)
        {
            throw Invalid(
                $"MaxOutputBytes must be between 1 and {ReportingLimits.MaxOutputBytes}.",
                InvalidCode);
        }

        if (value.MaxAssets < 1 || value.MaxAssets > ReportingLimits.MaxAssets)
        {
            throw Invalid(
                $"MaxAssets must be between 1 and {ReportingLimits.MaxAssets}.",
                InvalidCode);
        }

        if (value.MaxAssetBytes < 1 || value.MaxAssetBytes > ReportingLimits.MaxAssetBytes)
        {
            throw Invalid(
                $"MaxAssetBytes must be between 1 and {ReportingLimits.MaxAssetBytes}.",
                InvalidCode);
        }

        if (value.SnapshotRetentionDays != ReportingLimits.SnapshotRetentionDays)
        {
            throw Invalid(
                $"SnapshotRetentionDays must be {ReportingLimits.SnapshotRetentionDays} for the first slice.",
                InvalidCode);
        }

        if (value.RenderTimeoutSeconds < 1
            || value.RenderTimeoutSeconds > ReportingLimits.RenderTimeoutSeconds)
        {
            throw Invalid(
                $"RenderTimeoutSeconds must be between 1 and {ReportingLimits.RenderTimeoutSeconds}.",
                InvalidCode);
        }

        return value;
    }

    private static ReportingValidationException Invalid(string message, string code) =>
        new(message, code);
}
