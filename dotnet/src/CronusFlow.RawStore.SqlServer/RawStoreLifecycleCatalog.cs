using CronusFlow.Platform;

namespace CronusFlow.RawStore.SqlServer;

/// <summary>Raw-store ownership, exclusions and dependency orders for hosted lifecycle work.</summary>
public static class RawStoreLifecycleCatalog
{
    public const string ReasonCredentialsSecrets = "credentials_secrets";
    public const string ReasonRawDiagnostics = "raw_diagnostics";
    public const string ReasonLeases = "leases";
    public const string ReasonIdempotency = "idempotency";

    private static readonly Dictionary<string, string> TableModules = new(StringComparer.Ordinal)
    {
        // organization: security, invitations, agents, OAuth/MCP state and connections
        ["role_assignments"] = PlatformModuleNames.Organization,
        ["service_identities"] = PlatformModuleNames.Organization,
        ["service_identity_tokens"] = PlatformModuleNames.Organization,
        ["organization_invitations"] = PlatformModuleNames.Organization,
        ["organization_agents"] = PlatformModuleNames.Organization,
        ["organization_agent_revisions"] = PlatformModuleNames.Organization,
        ["oauth_authorization_codes"] = PlatformModuleNames.Organization,
        ["oauth_mcp_tokens"] = PlatformModuleNames.Organization,
        ["mcp_delegations"] = PlatformModuleNames.Organization,
        ["service_connections"] = PlatformModuleNames.Organization,
        ["project_connection_grants"] = PlatformModuleNames.Organization,
        ["project_connection_defaults"] = PlatformModuleNames.Organization,
        // projects: projects, dated records, QA records
        ["projects"] = PlatformModuleNames.Projects,
        ["project_milestones"] = PlatformModuleNames.Projects,
        ["project_deliverable_targets"] = PlatformModuleNames.Projects,
        ["project_subresource_idempotency"] = PlatformModuleNames.Projects,
        ["project_uploads"] = PlatformModuleNames.Projects,
        ["qa_reports"] = PlatformModuleNames.Projects,
        ["qa_judgments"] = PlatformModuleNames.Projects,
        ["qa_calibrations"] = PlatformModuleNames.Projects,
        ["qa_reviews"] = PlatformModuleNames.Projects,
        // workflows: batch execution metadata
        ["batches"] = PlatformModuleNames.Workflows,
        ["batch_runs"] = PlatformModuleNames.Workflows,
        // runs: runs and run children
        ["runs"] = PlatformModuleNames.Runs,
        ["run_steps"] = PlatformModuleNames.Runs,
        ["run_events"] = PlatformModuleNames.Runs,
        ["run_leases"] = PlatformModuleNames.Runs,
        ["run_feedback"] = PlatformModuleNames.Runs,
        ["approvals"] = PlatformModuleNames.Runs,
        ["approval_rounds"] = PlatformModuleNames.Runs,
        ["run_artifacts"] = PlatformModuleNames.Runs,
        // artifacts: artifact graph, decisions, ratings, revisions, diagnostics
        ["project_artifacts"] = PlatformModuleNames.Artifacts,
        ["project_artifact_edges"] = PlatformModuleNames.Artifacts,
        ["artifact_decisions"] = PlatformModuleNames.Artifacts,
        ["artifact_ratings"] = PlatformModuleNames.Artifacts,
        ["artifact_revisions"] = PlatformModuleNames.Artifacts,
        ["artifact_active_versions"] = PlatformModuleNames.Artifacts,
        ["diagnostic_occurrences"] = PlatformModuleNames.Artifacts,
    };

    private static readonly Dictionary<string, string> ExportExclusions = new(StringComparer.Ordinal)
    {
        ["service_connections"] = ReasonCredentialsSecrets,
        ["service_identity_tokens"] = ReasonCredentialsSecrets,
        ["oauth_authorization_codes"] = ReasonCredentialsSecrets,
        ["oauth_mcp_tokens"] = ReasonCredentialsSecrets,
        ["mcp_delegations"] = ReasonCredentialsSecrets,
        ["diagnostic_occurrences"] = ReasonRawDiagnostics,
        ["run_leases"] = ReasonLeases,
        ["project_subresource_idempotency"] = ReasonIdempotency,
    };

    public static readonly string[] ModuleOrder = BuildModuleOrder();

    public static IReadOnlyCollection<string> TenantTables => TableModules.Keys;

    public static string ModuleForTable(string table)
    {
        if (!TableModules.TryGetValue(table, out var module))
        {
            throw new InvalidOperationException($"No lifecycle module owns tenant table '{table}'.");
        }

        return module;
    }

    public static string[] TablesForModule(string module) =>
        TableModules
            .Where(pair => pair.Value == module)
            .Select(pair => pair.Key)
            .OrderBy(table => table, StringComparer.Ordinal)
            .ToArray();

    public static bool IsExportIncluded(string table) => !ExportExclusions.ContainsKey(table);

    public static string? ExportExclusionReason(string table) =>
        ExportExclusions.TryGetValue(table, out var reason) ? reason : null;

    public static string[] TablesInPurgeOrder(string[] tables)
    {
        var included = tables.ToHashSet(StringComparer.Ordinal);
        var result = new List<string>();
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);

        void Visit(string table)
        {
            if (visited.Contains(table) || !included.Contains(table))
            {
                return;
            }

            if (!visiting.Add(table))
            {
                throw new InvalidOperationException($"Raw-store delete dependency cycle at '{table}'.");
            }

            var definition = RawStoreSqlServerCatalogue.Find(table);
            foreach (var foreignKey in definition.ForeignKeys)
            {
                if (foreignKey.ReferenceTable != table)
                {
                    Visit(foreignKey.ReferenceTable);
                }
            }

            visiting.Remove(table);
            visited.Add(table);
            result.Add(table);
        }

        foreach (var table in tables.OrderBy(name => name, StringComparer.Ordinal))
        {
            Visit(table);
        }

        // Visit adds parents before children for a child-to-parent edge; reverse
        // so children are deleted before the rows they reference.
        result.Reverse();
        return [.. result];
    }

    private static string[] BuildModuleOrder()
    {
        var modules = PlatformModuleNames.All.ToList();
        // Keep only reviewed module names, including modules with no raw tables.
        var dependencies = modules.ToDictionary(
            module => module,
            _ => new HashSet<string>(StringComparer.Ordinal),
            StringComparer.Ordinal);
        foreach (var (table, module) in TableModules)
        {
            var definition = RawStoreSqlServerCatalogue.Find(table);
            foreach (var foreignKey in definition.ForeignKeys)
            {
                var targetModule = TableModules[foreignKey.ReferenceTable];
                if (targetModule != module)
                {
                    // Purge the referencing module before the referenced module.
                    dependencies[module].Add(targetModule);
                }
            }
        }

        var ordered = new List<string>();
        var visiting = new HashSet<string>(StringComparer.Ordinal);
        var visited = new HashSet<string>(StringComparer.Ordinal);

        void Visit(string module)
        {
            if (visited.Contains(module))
            {
                return;
            }

            if (!visiting.Add(module))
            {
                throw new InvalidOperationException($"Raw-store module purge dependency cycle at '{module}'.");
            }

            foreach (var dependency in dependencies[module].OrderBy(name => name, StringComparer.Ordinal))
            {
                Visit(dependency);
            }

            visiting.Remove(module);
            visited.Add(module);
            ordered.Add(module);
        }

        foreach (var module in modules)
        {
            Visit(module);
        }

        // A referencing module must be purged before the modules it references.
        ordered.Reverse();
        return [.. ordered];
    }
}
