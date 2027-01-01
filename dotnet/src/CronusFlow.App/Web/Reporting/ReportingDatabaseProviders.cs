using System.Globalization;
using System.Text.Json;
using CronusFlow.App.Security;
using CronusFlow.App.Web.Databases;
using CronusFlow.Databases;
using CronusFlow.Reporting;

namespace CronusFlow.App.Web.Reporting;

/// <summary>Builds safe reporting descriptors from pinned saved-query versions.</summary>
internal static class ReportingDatabaseDescriptorSupport
{
    public const string ProviderPrefix = "database.";

    public static string ProviderId(string queryId) => $"{ProviderPrefix}{queryId}";

    public static bool TryParseProviderId(string? providerId, out string queryId)
    {
        queryId = string.Empty;
        if (string.IsNullOrWhiteSpace(providerId)
            || !providerId.StartsWith(ProviderPrefix, StringComparison.Ordinal))
        {
            return false;
        }

        var candidate = providerId[ProviderPrefix.Length..];
        if (!DatabaseIds.IsSafeId(candidate))
        {
            return false;
        }

        queryId = candidate;
        return true;
    }

    public static ReportDatasetDescriptor BuildDescriptor(
        DatabaseSavedQueryRecord query,
        DatabaseQueryVersionRecord version,
        DatabaseConnectionRecord connection,
        DatabaseQueryDescriptor queryDescriptor)
    {
        _ = connection;
        var fields = new List<ReportFieldDescriptor>(queryDescriptor.Columns.Count);
        foreach (var column in queryDescriptor.Columns)
        {
            if (!ReportingIdentifiers.IsValid(column.Name))
            {
                throw ProviderChanged();
            }

            var valueType = MapValueType(column.Type);
            var sensitivity = MapSensitivity(column.Sensitivity);
            fields.Add(new ReportFieldDescriptor(
                column.Name,
                column.Label,
                valueType,
                sensitivity,
                Reportable: !string.Equals(
                    sensitivity,
                    ReportSensitivities.Restricted,
                    StringComparison.Ordinal),
                MaxLength: Math.Min(column.MaxTextLength, ReportingLimits.MaxTextLength)));
        }

        var parameters = new List<ReportProviderParameterDescriptor>(queryDescriptor.Parameters.Count);
        foreach (var parameter in queryDescriptor.Parameters)
        {
            if (!ReportingIdentifiers.IsValid(parameter.Name))
            {
                throw ProviderChanged();
            }

            parameters.Add(new ReportProviderParameterDescriptor(
                parameter.Name,
                MapParameterType(parameter.Type),
                parameter.Required,
                parameter.DefaultValue,
                Math.Min(parameter.MaxLength, 500),
                parameter.AllowedValues is { Count: > 0 } ? parameter.AllowedValues : null));
        }

        var maxRowLimit = Math.Min(queryDescriptor.MaxRowLimit, ReportingLimits.MaxRowsPerTable);
        var defaultRowLimit = Math.Min(
            Math.Min(queryDescriptor.DefaultRowLimit, maxRowLimit),
            ReportingLimits.DefaultRowLimit);
        if (defaultRowLimit < 1 || maxRowLimit < defaultRowLimit)
        {
            throw ProviderChanged();
        }

        return new ReportDatasetDescriptor(
            ProviderId(query.QueryId),
            query.Name,
            "Read-only saved query provider.",
            fields,
            defaultRowLimit,
            maxRowLimit)
        {
            QueryVersion = version.Version,
            DescriptorHash = version.DescriptorHash,
            SourceId = query.QueryId,
            ProjectId = query.ProjectId,
            Parameters = parameters,
        };
    }

    public static DatabaseQueryDescriptor ParseDescriptor(DatabaseQueryVersionRecord version)
    {
        try
        {
            using var parameters = JsonDocument.Parse(version.ParametersJson);
            using var columns = JsonDocument.Parse(version.ColumnsJson);
            using var allowedUses = JsonDocument.Parse(version.AllowedUsesJson);
            var descriptor = DatabaseQueryPolicy.BuildDescriptor(
                parameters.RootElement,
                columns.RootElement,
                allowedUses.RootElement,
                version.DefaultRowLimit,
                version.MaxRowLimit,
                version.TimeoutSeconds);
            if (!string.Equals(
                    descriptor.DescriptorHash,
                    version.DescriptorHash,
                    StringComparison.OrdinalIgnoreCase)
                || !descriptor.AllowedUses.Contains(
                    DatabaseUses.Reporting,
                    StringComparer.Ordinal))
            {
                throw ProviderChanged();
            }

            return descriptor;
        }
        catch (ReportingException)
        {
            throw;
        }
        catch (Exception exception) when (
            exception is JsonException
                or DatabaseException
                or ArgumentException
                or InvalidOperationException)
        {
            throw ProviderChanged();
        }
    }

    public static string MapValueType(string type) =>
        type switch
        {
            DatabaseColumnTypes.Text => ReportValueTypes.Text,
            DatabaseColumnTypes.Integer => ReportValueTypes.Integer,
            DatabaseColumnTypes.Number => ReportValueTypes.Number,
            DatabaseColumnTypes.Boolean => ReportValueTypes.Boolean,
            DatabaseColumnTypes.Date => ReportValueTypes.Date,
            DatabaseColumnTypes.DateTime or "timestamp" => ReportValueTypes.DateTime,
            _ => throw ProviderChanged(),
        };

    private static string MapParameterType(string type) =>
        type switch
        {
            DatabaseParameterTypes.Text => ReportValueTypes.Text,
            DatabaseParameterTypes.Integer => ReportValueTypes.Integer,
            DatabaseParameterTypes.Number => ReportValueTypes.Number,
            DatabaseParameterTypes.Boolean => ReportValueTypes.Boolean,
            DatabaseParameterTypes.Date => ReportValueTypes.Date,
            DatabaseParameterTypes.Timestamp or "timestamp" => ReportValueTypes.DateTime,
            _ => throw ProviderChanged(),
        };

    private static string MapSensitivity(string sensitivity) =>
        sensitivity switch
        {
            DatabaseSensitivities.Public => ReportSensitivities.Public,
            DatabaseSensitivities.Internal => ReportSensitivities.Internal,
            DatabaseSensitivities.Confidential => ReportSensitivities.Confidential,
            DatabaseSensitivities.Restricted => ReportSensitivities.Restricted,
            _ => throw ProviderChanged(),
        };

    public static ReportingValidationException ProviderChanged() =>
        Safe(ReportingErrorCodes.ProviderChanged);

    public static ReportingValidationException BindingNotFound() =>
        Safe(ReportingErrorCodes.BindingNotFound);

    private static ReportingValidationException Safe(string code) =>
        new(
            ReportingErrorContract.ProblemFor(code).Message,
            code);

    internal sealed record ProviderState(
        DatabaseSavedQueryRecord Query,
        DatabaseQueryVersionRecord Version,
        DatabaseConnectionRecord Connection,
        DatabaseQueryDescriptor QueryDescriptor,
        ReportDatasetDescriptor Descriptor);

    public static ProviderState? TryLoadCurrent(
        IDatabasesStore databases,
        string organizationId,
        DatabaseSavedQueryRecord query,
        string? projectId)
    {
        if (query.Status != DatabaseQueryStatuses.Active
            || query.PublishedVersion is null)
        {
            return null;
        }

        if (projectId is null && query.ProjectId is not null)
        {
            return null;
        }

        if (projectId is not null
            && query.ProjectId is not null
            && !string.Equals(query.ProjectId, projectId, StringComparison.Ordinal))
        {
            return null;
        }

        var version = databases.GetVersion(
            organizationId,
            query.QueryId,
            query.PublishedVersion.Value);
        if (version is null
            || version.Status != DatabaseQueryVersionStatuses.Published)
        {
            return null;
        }

        var connection = databases.GetConnection(organizationId, query.ConnectionId);
        if (connection is null
            || connection.Status != DatabaseConnectionStatuses.Active)
        {
            return null;
        }

        try
        {
            var queryDescriptor = ParseDescriptor(version);
            var descriptor = BuildDescriptor(query, version, connection, queryDescriptor);
            return new ProviderState(query, version, connection, queryDescriptor, descriptor);
        }
        catch (ReportingException)
        {
            return null;
        }
    }
}
