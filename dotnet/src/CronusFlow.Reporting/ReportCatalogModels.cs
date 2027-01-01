namespace CronusFlow.Reporting;

public sealed record ReportSourceReference(
    string SourceType,
    string SourceId,
    string? SourceVersion,
    string ProviderId,
    DateTimeOffset AsOf,
    int RowCount,
    string? SnapshotHash = null,
    string? OrganizationId = null,
    string? ProjectId = null);

public sealed record ReportFieldDescriptor(
    string Name,
    string Label,
    string ValueType,
    string Sensitivity,
    bool Reportable,
    int? MaxLength = null);

/// <summary>One declared provider parameter exposed through the safe catalog metadata.</summary>
public sealed record ReportProviderParameterDescriptor(
    string Name,
    string Type,
    bool Required,
    string? DefaultValue = null,
    int MaxLength = 500,
    IReadOnlyList<string>? AllowedValues = null);

public sealed record ReportDatasetDescriptor(
    string Id,
    string Label,
    string Description,
    IReadOnlyList<ReportFieldDescriptor> Fields,
    int DefaultRowLimit,
    int MaxRowLimit)
{
    /// <summary>Pinned saved-query version for dynamic providers; null for static providers.</summary>
    public int? QueryVersion { get; init; }

    /// <summary>Descriptor hash pinned with <see cref="QueryVersion"/>.</summary>
    public string? DescriptorHash { get; init; }

    /// <summary>Safe source identifier used in source references.</summary>
    public string? SourceId { get; init; }

    /// <summary>Project scope of a dynamic provider; null means organization scope.</summary>
    public string? ProjectId { get; init; }

    /// <summary>Declared parameter metadata for dynamic providers; empty for static providers.</summary>
    public IReadOnlyList<ReportProviderParameterDescriptor> Parameters { get; init; } = [];
}

public sealed record ReportValue(
    string Type,
    string? Text = null,
    decimal? Number = null,
    bool? Boolean = null,
    DateTimeOffset? Timestamp = null);

public sealed record ReportDatasetColumn(
    string Name,
    string Label,
    string ValueType,
    string Sensitivity);

public sealed record ReportDatasetRow(IReadOnlyList<ReportValue> Cells);

public sealed record ReportDataset(
    string DatasetId,
    string ProviderId,
    IReadOnlyList<ReportDatasetColumn> Columns,
    IReadOnlyList<ReportDatasetRow> Rows,
    int TotalRowCount,
    int ReturnedRowCount,
    bool Truncated,
    DateTimeOffset AsOf,
    string TimeZone,
    IReadOnlyList<ReportSourceReference> SourceReferences,
    string? SnapshotHash = null);

public sealed record ReportCatalog(
    IReadOnlyList<ReportDatasetDescriptor> Datasets,
    IReadOnlySet<string> SupportedBlocks,
    ReportLimits? Limits = null)
{
    public ReportLimits EffectiveLimits => Limits ?? ReportLimits.Default;

    public ReportDatasetDescriptor? FindDataset(string id)
    {
        foreach (var dataset in Datasets ?? [])
        {
            if (string.Equals(dataset.Id, id, StringComparison.Ordinal))
            {
                return dataset;
            }
        }

        return null;
    }
}
