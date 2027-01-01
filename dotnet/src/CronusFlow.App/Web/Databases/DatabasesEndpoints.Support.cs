using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using CronusFlow.App.Audit;
using CronusFlow.App.Security;
using CronusFlow.Conductor.Projects;
using CronusFlow.Databases;

namespace CronusFlow.App.Web.Databases;

internal static partial class DatabasesEndpoints
{
    private static DatabaseConnectionRecord LoadConnection(
        IDatabasesStore store,
        string organizationId,
        string connectionId)
    {
        var record = store.GetConnection(organizationId, connectionId);
        if (record is null || record.Status == DatabaseConnectionStatuses.Deleted)
        {
            throw new DatabaseNotFoundException("The database connection was not found.");
        }

        return record;
    }

    private static DatabaseSavedQueryRecord LoadQuery(
        IDatabasesStore store,
        string organizationId,
        string queryId)
    {
        var record = store.GetQuery(organizationId, queryId);
        if (record is null || record.Status == DatabaseQueryStatuses.Deleted)
        {
            throw new DatabaseNotFoundException("The saved query was not found.");
        }

        return record;
    }

    private static string? ValidateProjectId(
        ProjectStore projects,
        string organizationId,
        string? projectId)
    {
        if (projectId is null)
        {
            return null;
        }

        if (!DatabaseIds.IsSafeId(projectId))
        {
            throw new DatabaseValidationException("projectId must be a bounded safe identifier.");
        }

        var project = projects.Get(projectId);
        if (project is null
            || !string.Equals(
                RbacService.EffectiveOrganizationId(project),
                organizationId,
                StringComparison.Ordinal))
        {
            throw new DatabaseValidationException(
                "projectId must reference a project in the active organization.");
        }

        return projectId;
    }

    private static async Task ValidatePolicyForSaveAsync(
        string organizationId,
        DatabaseConnectionConfig config,
        DatabasePathPolicy pathPolicy,
        DatabaseEgressPolicy egressPolicy,
        CancellationToken cancellationToken)
    {
        if (config.IsSqlite)
        {
            _ = pathPolicy.ResolveSqlitePath(organizationId, config);
        }
        else
        {
            _ = await egressPolicy.ResolvePinnedDestinationAsync(
                    organizationId, config.Engine, config, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    private static void ValidatePolicyForReadonlyProbe(
        string organizationId,
        DatabaseConnectionRecord connection,
        DatabasePathPolicy pathPolicy,
        DatabaseEgressPolicy egressPolicy)
    {
        var config = DatabaseConnectionConfig.Parse(connection.ConfigJson);
        if (config.IsSqlite)
        {
            _ = pathPolicy.ResolveSqlitePath(organizationId, config);
        }
        else
        {
            _ = egressPolicy.ValidateTargetConfiguration(
                organizationId, connection.Engine, config);
        }
    }

    private static DatabaseQueryVersionDraft ReadDraft(
        JsonElement body,
        DatabaseQueryVersionRecord? existing)
    {
        string? sqlText;
        if (body.TryGetProperty("sqlText", out var sqlElement))
        {
            if (sqlElement.ValueKind == JsonValueKind.Null)
            {
                sqlText = null;
            }
            else if (sqlElement.ValueKind == JsonValueKind.String)
            {
                sqlText = sqlElement.GetString();
            }
            else
            {
                throw new DatabaseValidationException("sqlText must be a string.");
            }
        }
        else
        {
            sqlText = existing?.SqlText;
        }

        if (string.IsNullOrWhiteSpace(sqlText))
        {
            throw new DatabaseValidationException("sqlText is required.");
        }
        var parameters = ReadRawField(body, "parameters", existing?.ParametersJson, required: true)!;
        var columns = ReadRawField(body, "columns", existing?.ColumnsJson, required: true)!;
        var allowedUses = ReadRawField(body, "allowedUses", existing?.AllowedUsesJson, required: true)!;
        var defaultRowLimit = DatabasesEndpointSupport.OptionalInt(body, "defaultRowLimit")
            ?? existing?.DefaultRowLimit
            ?? DatabaseLimits.DefaultRowLimit;
        var maxRowLimit = DatabasesEndpointSupport.OptionalInt(body, "maxRowLimit")
            ?? existing?.MaxRowLimit
            ?? Math.Max(defaultRowLimit, DatabaseLimits.DefaultRowLimit);
        var timeoutSeconds = DatabasesEndpointSupport.OptionalInt(body, "timeoutSeconds")
            ?? existing?.TimeoutSeconds
            ?? DatabaseLimits.DefaultTimeoutSeconds;
        return new DatabaseQueryVersionDraft(
            sqlText!,
            parameters,
            columns,
            allowedUses,
            defaultRowLimit,
            maxRowLimit,
            timeoutSeconds);
    }

    private static string? ReadRawField(
        JsonElement body,
        string name,
        string? existingJson,
        bool required)
    {
        if (body.TryGetProperty(name, out var element))
        {
            return element.ValueKind == JsonValueKind.Null ? null : element.GetRawText();
        }

        if (existingJson is not null)
        {
            return existingJson;
        }

        if (required)
        {
            throw new DatabaseValidationException($"{name} is required.");
        }

        return null;
    }

    private static object ConnectionAuditMetadata(
        DatabaseConnectionRecord record,
        string action) =>
        new
        {
            organizationId = record.OrganizationId,
            connectionId = record.ConnectionId,
            engine = record.Engine,
            status = record.Status,
            configVersion = record.Version,
            action,
        };

    private static async Task TryRestoreSecretAsync(
        IDatabaseSecretVault vault,
        string organizationId,
        string connectionId,
        string? previousSecret,
        CancellationToken cancellationToken)
    {
        try
        {
            if (previousSecret is null)
            {
                await vault.RemoveAsync(organizationId, connectionId, cancellationToken)
                    .ConfigureAwait(false);
            }
            else
            {
                await vault.SetAsync(organizationId, connectionId, previousSecret, cancellationToken)
                    .ConfigureAwait(false);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Rollback is best effort; the original failure is returned.
        }
    }
}
