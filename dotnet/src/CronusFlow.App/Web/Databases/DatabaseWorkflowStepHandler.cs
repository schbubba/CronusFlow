using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using CronusFlow.App.Security;
using CronusFlow.Core.Workflows;
using CronusFlow.Databases;

namespace CronusFlow.App.Web.Databases;

/// <summary>
/// Host-owned <c>database.query@1.0.0</c> workflow step. Packages name only a
/// saved query, connection and bounded limits; the host resolves the run
/// principal and executes through the single read-only query runner.
/// </summary>
internal sealed class DatabaseWorkflowStepHandler : IHostWorkflowStepHandler
{
    public const string StepTypeId = "database.query";
    public const string StepTypeVersion = "1.0.0";

    private const string ParametersInput = "parameters";
    private const string ResultOutput = "result";
    private const int MaxParameterNameLength = 128;

    private static readonly HashSet<string> AllowedConfiguration = new(
        ["connectionId", "queryId", "queryVersion", "rowLimit"],
        StringComparer.Ordinal);

    private static readonly HashSet<string> AllowedInputs = new(
        [ParametersInput],
        StringComparer.Ordinal);

    private static readonly JsonSerializerOptions RowValueJson = new(JsonSerializerDefaults.Web);

    private readonly DatabaseQueryService _queries;
    private readonly RbacService _rbac;

    public DatabaseWorkflowStepHandler(
        DatabaseQueryService queries,
        RbacService rbac)
    {
        ArgumentNullException.ThrowIfNull(queries);
        ArgumentNullException.ThrowIfNull(rbac);
        _queries = queries;
        _rbac = rbac;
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

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!TryResolveScope(context, out var organizationId, out var projectId, out var scopeError))
            {
                return scopeError!;
            }

            if (!TryResolvePrincipal(context, organizationId, out var principal, out var principalError))
            {
                return principalError!;
            }

            if (!TryReadConfiguration(
                    configuration,
                    out var connectionId,
                    out var queryId,
                    out var queryVersion,
                    out var rowLimit,
                    out var configurationError))
            {
                return configurationError!;
            }

            if (!TryReadParameters(inputs, out var parameters, out var parameterError))
            {
                return parameterError!;
            }

            var result = await _queries
                .ExecuteAsync(
                    new DatabaseQueryExecutionRequest(
                        organizationId,
                        projectId,
                        connectionId,
                        queryId,
                        queryVersion,
                        DatabaseQueryExecutionUses.Workflow,
                        principal,
                        parameters,
                        rowLimit,
                        ExpectedDescriptorHash: null,
                        TimeoutSeconds: null,
                        RequestId: context.TraceId,
                        RunId: context.RunId),
                    cancellationToken)
                .ConfigureAwait(false);
            if (!result.Descriptor.AllowedUses.Contains(DatabaseUses.Workflow, StringComparer.Ordinal))
            {
                return Failure(
                    DatabaseErrorCodes.QueryBlocked,
                    "The saved query is not enabled for workflow use.");
            }

            if (result.Descriptor.Columns.Any(column =>
                    column.Sensitivity is not (DatabaseSensitivities.Public or DatabaseSensitivities.Internal)))
            {
                return Failure(
                    DatabaseErrorCodes.QueryBlocked,
                    "Workflow use permits only public and internal columns.");
            }

            if (result.RowCount > DatabaseLimits.MaxWorkflowRows
                || result.Rows.Count > DatabaseLimits.MaxWorkflowRows)
            {
                return Failure(
                    DatabaseErrorCodes.ResultLimitExceeded,
                    "The query result exceeds the workflow row limit.");
            }

            if (result.ByteCount > DatabaseLimits.MaxWorkflowBytes)
            {
                return Failure(
                    DatabaseErrorCodes.ResultTooLarge,
                    "The query result exceeds the workflow byte limit.");
            }

            return HostWorkflowStepResult.Success(
                new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                {
                    [ResultOutput] = BuildResult(result),
                });
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (DatabaseException exception)
        {
            if (string.Equals(exception.Code, DatabaseErrorCodes.Cancelled, StringComparison.Ordinal)
                && cancellationToken.IsCancellationRequested)
            {
                throw new OperationCanceledException(cancellationToken);
            }

            return Failure(exception.Code, Bound(exception.Message));
        }
        catch (Exception)
        {
            return Failure(
                DatabaseErrorCodes.InternalError,
                "The database query step failed.");
        }
    }

    private bool TryResolveScope(
        HostWorkflowStepContext context,
        out string organizationId,
        out string? projectId,
        out HostWorkflowStepResult? failure)
    {
        organizationId = context.OrganizationId?.Trim() ?? string.Empty;
        projectId = string.IsNullOrWhiteSpace(context.ProjectId)
            ? null
            : context.ProjectId.Trim();
        if (string.IsNullOrWhiteSpace(organizationId) && projectId is not null)
        {
            var project = _rbac.GetProject(projectId);
            if (project is not null)
            {
                organizationId = RbacService.EffectiveOrganizationId(project);
            }
        }

        if (string.IsNullOrWhiteSpace(organizationId)
            || !DatabaseIds.IsSafeOrganizationId(organizationId))
        {
            failure = Failure(
                DatabaseErrorCodes.ValidationFailed,
                "The database query step needs a resolved organization.");
            return false;
        }

        if (projectId is not null && !DatabaseIds.IsSafeId(projectId))
        {
            failure = Failure(
                DatabaseErrorCodes.ValidationFailed,
                "The database query step project scope is invalid.");
            return false;
        }

        failure = null;
        return true;
    }

    private static bool TryResolvePrincipal(
        HostWorkflowStepContext context,
        string organizationId,
        out RbacPrincipal principal,
        out HostWorkflowStepResult? failure)
    {
        principal = null!;
        if (!string.IsNullOrWhiteSpace(context.ExecutingAgentId))
        {
            failure = Failure(
                DatabaseErrorCodes.PrincipalDenied,
                "Agent-initiated database workflow runs are denied.");
            return false;
        }

        if (!string.IsNullOrWhiteSpace(context.ExecutingServiceIdentityId))
        {
            var serviceId = context.ExecutingServiceIdentityId.Trim();
            if (!DatabaseIds.IsSafeId(serviceId))
            {
                failure = Failure(
                    DatabaseErrorCodes.PrincipalDenied,
                    "The database query step service identity is not valid.");
                return false;
            }

            // The service identity is authoritative; a delegating human is
            // provenance only and is never a fallback.
            principal = new RbacPrincipal(
                RbacPrincipal.ServiceType,
                serviceId,
                OrganizationId: organizationId);
            failure = null;
            return true;
        }

        if (!string.IsNullOrWhiteSpace(context.InitiatedByUserId))
        {
            var userId = context.InitiatedByUserId.Trim();
            if (!DatabaseIds.IsSafeId(userId))
            {
                failure = Failure(
                    DatabaseErrorCodes.PrincipalDenied,
                    "The database query step initiator is not valid.");
                return false;
            }

            principal = new RbacPrincipal(
                RbacPrincipal.UserType,
                userId,
                OrganizationId: organizationId);
            failure = null;
            return true;
        }

        failure = Failure(
            DatabaseErrorCodes.PrincipalDenied,
            "The database query step requires an active human or service principal.");
        return false;
    }

    private static bool TryReadConfiguration(
        IReadOnlyDictionary<string, string> configuration,
        out string connectionId,
        out string queryId,
        out int? queryVersion,
        out int? rowLimit,
        out HostWorkflowStepResult? failure)
    {
        connectionId = string.Empty;
        queryId = string.Empty;
        queryVersion = null;
        rowLimit = null;
        failure = null;

        if (configuration.Keys.Any(key => !AllowedConfiguration.Contains(key)))
        {
            failure = Failure(
                DatabaseErrorCodes.ValidationFailed,
                "The database query step configuration contains an unsupported field.");
            return false;
        }

        if (!configuration.TryGetValue("connectionId", out var rawConnectionId)
            || !TrySafeIdentifier(rawConnectionId, out connectionId))
        {
            failure = Failure(
                DatabaseErrorCodes.ValidationFailed,
                "The database query step needs a safe connection identifier.");
            return false;
        }

        if (!configuration.TryGetValue("queryId", out var rawQueryId)
            || !TrySafeIdentifier(rawQueryId, out queryId))
        {
            failure = Failure(
                DatabaseErrorCodes.ValidationFailed,
                "The database query step needs a safe saved-query identifier.");
            return false;
        }

        if (configuration.TryGetValue("queryVersion", out var rawVersion))
        {
            if (!TryInteger(rawVersion, 1, 1_000_000, out var parsedVersion))
            {
                failure = Failure(
                    DatabaseErrorCodes.ValidationFailed,
                    "The database query step version must be a positive integer.");
                return false;
            }

            queryVersion = parsedVersion;
        }

        if (configuration.TryGetValue("rowLimit", out var rawRowLimit))
        {
            if (!TryInteger(rawRowLimit, 1, DatabaseLimits.MaxWorkflowRows, out var parsedRowLimit))
            {
                failure = Failure(
                    DatabaseErrorCodes.ValidationFailed,
                    "The database query step row limit must be between 1 and 1000.");
                return false;
            }

            rowLimit = parsedRowLimit;
        }

        return true;
    }

    private static bool TryReadParameters(
        IReadOnlyDictionary<string, JsonNode?> inputs,
        out JsonElement? parameters,
        out HostWorkflowStepResult? failure)
    {
        parameters = null;
        failure = null;
        if (inputs.Keys.Any(key => !AllowedInputs.Contains(key)))
        {
            failure = Failure(
                DatabaseErrorCodes.ValidationFailed,
                "The database query step received an unsupported input.");
            return false;
        }

        if (!inputs.TryGetValue(ParametersInput, out var node) || node is null)
        {
            return true;
        }

        if (node is not JsonObject)
        {
            failure = Failure(
                DatabaseErrorCodes.ParameterInvalid,
                "Query parameters must be a JSON object.");
            return false;
        }

        try
        {
            using var document = JsonDocument.Parse(node.ToJsonString());
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                failure = Failure(
                    DatabaseErrorCodes.ParameterInvalid,
                    "Query parameters must be a JSON object.");
                return false;
            }

            var count = 0;
            foreach (var property in root.EnumerateObject())
            {
                count++;
                if (count > DatabaseLimits.MaxParameters
                    || string.IsNullOrWhiteSpace(property.Name)
                    || property.Name.Length > MaxParameterNameLength
                    || property.Value.ValueKind is not (
                        JsonValueKind.String
                        or JsonValueKind.Number
                        or JsonValueKind.True
                        or JsonValueKind.False))
                {
                    failure = Failure(
                        DatabaseErrorCodes.ParameterInvalid,
                        "Query parameters must be bounded named scalar values.");
                    return false;
                }
            }

            parameters = root.Clone();
            return true;
        }
        catch (JsonException)
        {
            failure = Failure(
                DatabaseErrorCodes.ParameterInvalid,
                "Query parameters must be a JSON object.");
            return false;
        }
    }

    private static JsonObject BuildResult(DatabaseQueryResult result)
    {
        var columns = new JsonArray();
        foreach (var column in result.Descriptor.Columns)
        {
            columns.Add(new JsonObject
            {
                ["name"] = column.Name,
                ["label"] = column.Label,
                ["type"] = column.Type,
                ["sensitivity"] = column.Sensitivity,
            });
        }

        var rows = new JsonArray();
        foreach (var row in result.Rows)
        {
            var rowObject = new JsonObject();
            foreach (var column in result.Descriptor.Columns)
            {
                row.TryGetValue(column.Name, out var value);
                rowObject[column.Name] = JsonSerializer.SerializeToNode(value, RowValueJson);
            }

            rows.Add(rowObject);
        }

        return new JsonObject
        {
            ["queryId"] = result.QueryId,
            ["queryVersion"] = result.QueryVersion,
            ["connectionId"] = result.ConnectionId,
            ["descriptorHash"] = result.DescriptorHash,
            ["columns"] = columns,
            ["rows"] = rows,
            ["rowCount"] = result.RowCount,
            ["truncated"] = result.Truncated,
            ["byteCount"] = result.ByteCount,
            ["durationMs"] = result.DurationMs,
        };
    }

    private static bool TrySafeIdentifier(string? raw, out string value)
    {
        value = string.Empty;
        if (string.IsNullOrWhiteSpace(raw)
            || !string.Equals(raw, raw.Trim(), StringComparison.Ordinal)
            || !DatabaseIds.IsSafeId(raw))
        {
            return false;
        }

        value = raw;
        return true;
    }

    private static bool TryInteger(string? raw, int minimum, int maximum, out int value)
    {
        value = 0;
        return !string.IsNullOrWhiteSpace(raw)
            && string.Equals(raw, raw.Trim(), StringComparison.Ordinal)
            && int.TryParse(raw, NumberStyles.None, CultureInfo.InvariantCulture, out value)
            && value >= minimum
            && value <= maximum;
    }

    private static HostWorkflowStepResult Failure(string code, string message) =>
        HostWorkflowStepResult.Failure(code, message);

    private static string Bound(string? message)
    {
        if (string.IsNullOrWhiteSpace(message))
        {
            return "The database query step failed.";
        }

        return message.Length <= 300 ? message : message[..300];
    }
}
