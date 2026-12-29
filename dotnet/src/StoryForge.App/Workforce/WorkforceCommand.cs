using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.Data;
using StoryForge.Workforce;
using StoryForge.Workforce.Data;

namespace StoryForge.App.Workforce;

internal enum WorkforceAction
{
    Help,
    Bridge,
}

internal sealed record WorkforceCommandOptions(
    WorkforceAction Action,
    string DataDirectory,
    string? OrganizationId,
    bool Apply,
    string? RevertRunId,
    string ActorPrincipalId,
    bool Json,
    IReadOnlyList<string> UserIds,
    IReadOnlyList<string> AgentIds)
{
    public static WorkforceCommandOptions Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);
        if (args.Count == 0 || args[0] is "--help" or "-h" or "help")
        {
            return new WorkforceCommandOptions(
                WorkforceAction.Help,
                "data",
                null,
                false,
                null,
                "local-owner",
                false,
                [],
                []);
        }

        if (!string.Equals(args[0], "bridge", StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"Unknown workforce action '{args[0]}'. Use 'workforce bridge'.");
        }

        var data = "data";
        string? organizationId = null;
        var apply = false;
        string? revert = null;
        var actor = "local-owner";
        var json = false;
        var userIds = new List<string>();
        var agentIds = new List<string>();
        for (var index = 1; index < args.Count; index++)
        {
            var argument = args[index];
            var value = index + 1 < args.Count ? args[index + 1] : null;
            switch (argument)
            {
                case "--data":
                    data = RequireValue(argument, value);
                    index++;
                    break;
                case "--organization":
                    organizationId = RequireValue(argument, value);
                    index++;
                    break;
                case "--apply":
                    apply = true;
                    break;
                case "--revert":
                    revert = RequireValue(argument, value);
                    index++;
                    break;
                case "--actor":
                    actor = RequireValue(argument, value);
                    index++;
                    break;
                case "--user":
                    userIds.Add(RequireValue(argument, value));
                    index++;
                    break;
                case "--agent":
                    agentIds.Add(RequireValue(argument, value));
                    index++;
                    break;
                case "--json":
                    json = true;
                    break;
                default:
                    throw new ArgumentException(
                        $"Unknown workforce bridge option '{argument}'.");
            }
        }

        if (apply && revert is not null)
        {
            throw new ArgumentException("--apply and --revert cannot be used together.");
        }

        return new WorkforceCommandOptions(
            WorkforceAction.Bridge,
            data,
            organizationId,
            apply,
            revert,
            actor,
            json,
            userIds,
            agentIds);
    }

    private static string RequireValue(string argument, string? value)
    {
        if (string.IsNullOrWhiteSpace(value) || value.StartsWith("--", StringComparison.Ordinal))
        {
            throw new ArgumentException($"{argument} requires a value.");
        }

        return value;
    }
}

internal static class WorkforceCommand
{
    public static async Task<int> RunAsync(
        IReadOnlyList<string> args,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(args);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        WorkforceCommandOptions options;
        try
        {
            options = WorkforceCommandOptions.Parse(args);
        }
        catch (ArgumentException exception)
        {
            await error.WriteLineAsync($"Cannot run 'workforce': {exception.Message}")
                .ConfigureAwait(false);
            return 2;
        }

        if (options.Action == WorkforceAction.Help)
        {
            await output.WriteLineAsync(
                    "Use 'workforce bridge [--data <dir>] [--organization <id>] "
                    + "[--user <id>]... [--agent <id>]... [--apply | --revert <runId>] "
                    + "[--actor <id>] [--json]'.")
                .ConfigureAwait(false);
            return 0;
        }

        try
        {
            var dataDirectory = Path.GetFullPath(options.DataDirectory);
            Directory.CreateDirectory(dataDirectory);
            var workforcePath = Path.Combine(
                dataDirectory,
                WorkforceModuleDatabase.DatabaseFileName);
            var coordinator = new StoryForgeMigrationCoordinator(
                new StoryForgeDataOptions(StoryForgeDataProvider.Sqlite, dataDirectory));
            await coordinator.MigrateAsync(
                    [WorkforceModuleDatabase.CreateDescriptor()],
                    cancellationToken)
                .ConfigureAwait(false);
            HostPermissions.RestrictFile(workforcePath);

            var security = new SecurityStore(Path.Combine(dataDirectory, "app.db"));
            var auditStore = new AuditStore(Path.Combine(dataDirectory, "audit.db"));
            var audit = new AuditTrail(new AuditService(auditStore));
            var services = new ServiceCollection();
            services.AddWorkforceData(workforcePath);
            await using var provider = services.BuildServiceProvider();
            using var scope = provider.CreateScope();
            var bridge = new WorkforceBridgeService(
                security,
                scope.ServiceProvider.GetRequiredService<IWorkforceMemberRepository>(),
                scope.ServiceProvider.GetRequiredService<IWorkforceAgentRepository>(),
                audit);
            WorkforceBridgeResult result;
            if (options.RevertRunId is not null)
            {
                result = await bridge.RevertAsync(
                        options.RevertRunId,
                        options.ActorPrincipalId,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            else if (options.Apply)
            {
                result = await bridge.ApplyAsync(
                        options.OrganizationId,
                        options.ActorPrincipalId,
                        cancellationToken,
                        options.UserIds.Count == 0 ? null : options.UserIds,
                        options.AgentIds.Count == 0 ? null : options.AgentIds)
                    .ConfigureAwait(false);
            }
            else
            {
                result = await bridge.PreviewAsync(
                        options.OrganizationId,
                        options.ActorPrincipalId,
                        cancellationToken,
                        options.UserIds.Count == 0 ? null : options.UserIds,
                        options.AgentIds.Count == 0 ? null : options.AgentIds)
                    .ConfigureAwait(false);
            }

            if (options.Json)
            {
                await output.WriteLineAsync(
                        JsonSerializer.Serialize(result, AuditContract.Json))
                    .ConfigureAwait(false);
            }
            else
            {
                await output.WriteLineAsync(
                        $"workforce bridge {result.Mode}: "
                        + $"{result.Created} created, {result.Skipped} skipped, "
                        + $"{result.Deleted} deleted, {result.Kept} kept"
                        + (result.RunId is null ? string.Empty : $" (run {result.RunId})"))
                    .ConfigureAwait(false);
                foreach (var item in result.Items)
                {
                    await output.WriteLineAsync(
                            $"{item.Action} {item.EntityType} {item.EntityId} "
                            + $"org={item.OrganizationId}"
                            + (item.Reason is null ? string.Empty : $" reason={item.Reason}"))
                        .ConfigureAwait(false);
                }
            }

            return 0;
        }
        catch (Exception exception) when (
            exception is ArgumentException or IOException or UnauthorizedAccessException
            or InvalidDataException or InvalidOperationException
            or WorkforceException or AuditUnavailableException
            or Microsoft.Data.Sqlite.SqliteException)
        {
            await error.WriteLineAsync($"Cannot run 'workforce': {exception.Message}")
                .ConfigureAwait(false);
            return 3;
        }
    }
}
