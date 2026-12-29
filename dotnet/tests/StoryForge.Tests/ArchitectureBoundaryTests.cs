using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using StoryForge.App.Web;
using StoryForge.Calendar;
using StoryForge.Conductor.Workflows;
using StoryForge.Core.Artifacts;
using StoryForge.Core.Workflows;
using StoryForge.Data;
using StoryForge.Databases;
using StoryForge.Webhooks;
using StoryForge.Databases.Data;
using StoryForge.Webhooks.Data;
using StoryForge.Operations;
using StoryForge.Operations.Data;

namespace StoryForge.Tests;

/// <summary>
/// The platform assemblies must stay independent of any domain package.
/// </summary>
public sealed class ArchitectureBoundaryTests
{
    [Fact]
    public void Core_does_not_reference_the_conductor()
    {
        var references = typeof(ArtifactGraph).Assembly
            .GetReferencedAssemblies()
            .Select(reference => reference.Name);

        Assert.DoesNotContain("StoryForge.Conductor", references);
    }

    [Fact]
    public void Core_does_not_grant_internals_to_another_storyforge_assembly()
    {
        var friends = typeof(ArtifactGraph).Assembly
            .GetCustomAttributes<InternalsVisibleToAttribute>()
            .Select(attribute => attribute.AssemblyName);

        Assert.DoesNotContain("StoryForge.Conductor", friends);
        Assert.DoesNotContain("StoryForge.App", friends);
    }

    [Fact]
    public void Platform_graph_types_are_owned_by_the_core_assembly()
    {
        Assert.Equal(
            "StoryForge.Core",
            typeof(ArtifactGraph).Assembly.GetName().Name);
        Assert.Equal(
            "StoryForge.Core",
            typeof(ArtifactDiff).Assembly.GetName().Name);
    }

    [Fact]
    public void Workflow_contracts_are_owned_by_the_core_assembly()
    {
        Assert.Equal(
            "StoryForge.Core",
            typeof(WorkflowStepTypeDefinition).Assembly.GetName().Name);
        Assert.Equal(
            "StoryForge.Core",
            typeof(WorkflowCapabilityDefinition).Assembly.GetName().Name);
        Assert.Equal(
            "StoryForge.Conductor",
            typeof(WorkflowPackage).Assembly.GetName().Name);
    }

    [Fact]
    public void App_references_operations_and_operations_does_not_reference_app_or_conductor()
    {
        var appReferences = typeof(WebCommand).Assembly
            .GetReferencedAssemblies()
            .Select(reference => reference.Name);
        var operationsReferences = typeof(IOperationsStore).Assembly
            .GetReferencedAssemblies()
            .Select(reference => reference.Name);

        Assert.Contains("StoryForge.Operations", appReferences);
        Assert.Contains("StoryForge.Operations.Data", appReferences);
        Assert.DoesNotContain("StoryForge.App", operationsReferences);
        Assert.DoesNotContain("StoryForge.Conductor", operationsReferences);
    }

    [Fact]
    public void Conductor_and_core_do_not_reference_operations()
    {
        foreach (var assembly in new[]
                 {
                     typeof(WorkflowPackage).Assembly,
                     typeof(ArtifactGraph).Assembly,
                 })
        {
            var references = assembly
                .GetReferencedAssemblies()
                .Select(reference => reference.Name);
            Assert.DoesNotContain("StoryForge.Operations", references);
        }
    }

    [Fact]
    public void Calendar_references_core_and_app_references_calendar_but_other_modules_do_not()
    {
        var calendarReferences = typeof(CalendarRecord).Assembly
            .GetReferencedAssemblies()
            .Select(reference => reference.Name)
            .ToArray();
        Assert.Contains("StoryForge.Core", calendarReferences);
        Assert.Contains("Microsoft.Data.Sqlite", calendarReferences);
        foreach (var forbidden in new[]
                 {
                     "StoryForge.Operations",
                     "StoryForge.Conductor",
                     "StoryForge.Reporting",
                     "StoryForge.App",
                 })
        {
            Assert.DoesNotContain(forbidden, calendarReferences);
        }

        var appReferences = typeof(WebCommand).Assembly
            .GetReferencedAssemblies()
            .Select(reference => reference.Name)
            .ToArray();
        Assert.Contains("StoryForge.Calendar", appReferences);
        foreach (var assembly in new[]
                 {
                     typeof(IOperationsStore).Assembly,
                     typeof(WorkflowPackage).Assembly,
                     typeof(ArtifactGraph).Assembly,
                 })
        {
            var references = assembly
                .GetReferencedAssemblies()
                .Select(reference => reference.Name);
            Assert.DoesNotContain("StoryForge.Calendar", references);
        }
    }

    [Fact]
    public void Calendar_store_is_the_only_sqlite_writer_in_the_calendar_assembly()
    {
        var root = RepositoryRoot();
        var sourceDirectory = Path.Combine(root, "dotnet", "src", "StoryForge.Calendar");
        var sqliteFiles = Directory
            .GetFiles(sourceDirectory, "*.cs", SearchOption.TopDirectoryOnly)
            .Where(path =>
            {
                var text = File.ReadAllText(path);
                return text.Contains("Microsoft.Data.Sqlite", StringComparison.Ordinal)
                    || text.Contains("SqliteConnection", StringComparison.Ordinal);
            })
            .Select(path => Path.GetRelativePath(sourceDirectory, path).Replace('\\', '/'))
            .ToArray();
        Assert.NotEmpty(sqliteFiles);
        Assert.All(
            sqliteFiles,
            file => Assert.StartsWith("CalendarStore", file, StringComparison.Ordinal));

        // The pure domain files stay free of host, route and provider code and
        // never open another module's database.
        foreach (var file in Directory.GetFiles(sourceDirectory, "*.cs", SearchOption.TopDirectoryOnly))
        {
            var name = Path.GetFileName(file);
            if (name.StartsWith("CalendarStore", StringComparison.Ordinal))
            {
                continue;
            }

            var text = File.ReadAllText(file);
            foreach (var forbidden in new[]
                     {
                         "Microsoft.Data.Sqlite",
                         "SqliteConnection",
                         "MapGet(",
                         "MapPost(",
                         "MapPut(",
                         "MapDelete(",
                         "WebApplication",
                         "RequireAuthorization",
                         "OAuth",
                         "GoogleCalendar",
                         "EventKit",
                         "CalDav",
                         "\"operations.db\"",
                         "\"reporting.db\"",
                         "\"calendar.db\"",
                         "\"runs.db\"",
                         "\"app.db\"",
                     })
            {
                Assert.DoesNotContain(forbidden, text, StringComparison.Ordinal);
            }
        }

        foreach (var file in Directory.GetFiles(sourceDirectory, "*.cs", SearchOption.TopDirectoryOnly))
        {
            var text = File.ReadAllText(file);
            foreach (var forbidden in new[]
                     {
                         "\"operations.db\"",
                         "\"reporting.db\"",
                         "\"inference.db\"",
                         "\"rate-limits.db\"",
                         "\"audit.db\"",
                         "ATTACH DATABASE",
                     })
            {
                Assert.DoesNotContain(forbidden, text, StringComparison.Ordinal);
            }
        }

        var project = File.ReadAllText(Path.Combine(
            sourceDirectory,
            "StoryForge.Calendar.csproj"));
        Assert.Contains("StoryForge.Core.csproj", project, StringComparison.Ordinal);
        Assert.Contains("Microsoft.Data.Sqlite", project, StringComparison.Ordinal);

        var calendarDatabaseFiles = Directory
            .GetFiles(
                Path.Combine(root, "dotnet", "src", "StoryForge.App"),
                "*.cs",
                SearchOption.AllDirectories)
            .Where(path => File.ReadAllText(path).Contains(
                "\"calendar.db\"",
                StringComparison.Ordinal))
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(
            [
                "dotnet/src/StoryForge.App/Web/Settings/FullInstanceBackupService.cs",
                "dotnet/src/StoryForge.App/Web/WebCommand.cs",
            ],
            calendarDatabaseFiles);
    }

    [Fact]
    public void Operations_domain_has_no_sqlite_writer_and_host_names_operations_db_only_for_lifecycle()
    {
        var root = RepositoryRoot();
        var sourceDirectory = Path.Combine(root, "dotnet", "src", "StoryForge.Operations");
        var sqliteFiles = Directory
            .GetFiles(sourceDirectory, "*.cs", SearchOption.AllDirectories)
            .Where(path =>
            {
                var text = File.ReadAllText(path);
                return text.Contains("Microsoft.Data.Sqlite", StringComparison.Ordinal)
                    || text.Contains("SqliteConnection", StringComparison.Ordinal);
            })
            .Select(path => Path.GetRelativePath(sourceDirectory, path).Replace('\\', '/'))
            .ToArray();
        Assert.Empty(sqliteFiles);

        var operationsDatabaseFiles = Directory
            .GetFiles(
                Path.Combine(root, "dotnet", "src", "StoryForge.App"),
                "*.cs",
                SearchOption.AllDirectories)
            .Where(path => File.ReadAllText(path).Contains(
                "\"operations.db\"",
                StringComparison.Ordinal))
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        // WebCommand owns the operations store; the full-instance backup service
        // may name the same database to snapshot and restore it consistently.
        Assert.Equal(
            [
                "dotnet/src/StoryForge.App/Web/Settings/FullInstanceBackupService.cs",
                "dotnet/src/StoryForge.App/Web/WebCommand.cs",
            ],
            operationsDatabaseFiles);
    }

    [Fact]
    public void Data_foundation_is_shared_infrastructure_and_domain_modules_stay_ef_free()
    {
        var dataAssembly = typeof(StoryForgeDataOptions).Assembly;
        Assert.All(
            dataAssembly.GetReferencedAssemblies(),
            reference => Assert.False(
                reference.Name?.StartsWith("StoryForge.", StringComparison.Ordinal) == true,
                $"StoryForge.Data must not reference module {reference.Name}."));
        Assert.All(
            dataAssembly.GetTypes().Where(type =>
                type.IsPublic
                && !type.IsNested
                && type.Namespace is not null
                && !type.Namespace.StartsWith("Coverlet.", StringComparison.Ordinal)),
            type => Assert.Equal("StoryForge.Data", type.Namespace));
        Assert.DoesNotContain(
            dataAssembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type) && !type.IsAbstract);

        foreach (var assembly in new[]
                 {
                     typeof(ArtifactGraph).Assembly,
                     typeof(CalendarRecord).Assembly,
                     typeof(IOperationsStore).Assembly,
                     typeof(DatabaseIds).Assembly,
                     typeof(StoryForge.Email.EmailLimits).Assembly,
                     typeof(StoryForge.Webhooks.WebhookSubscriptionRecord).Assembly,
                     typeof(StoryForge.Reporting.ReportingException).Assembly,
                     typeof(WorkflowPackage).Assembly,
                 })
        {
            var references = assembly.GetReferencedAssemblies().Select(item => item.Name).ToArray();
            Assert.DoesNotContain("Microsoft.EntityFrameworkCore", references);
            Assert.DoesNotContain("Microsoft.EntityFrameworkCore.Sqlite", references);
            Assert.DoesNotContain("StoryForge.Data", references);
            Assert.DoesNotContain("StoryForge.Databases.Data", references);
            Assert.DoesNotContain("StoryForge.Webhooks.Data", references);
            Assert.DoesNotContain("StoryForge.Operations.Data", references);
            Assert.DoesNotContain(
                assembly.GetTypes(),
                type => typeof(DbContext).IsAssignableFrom(type));
        }

        var appReferences = typeof(WebCommand).Assembly.GetReferencedAssemblies().Select(item => item.Name).ToArray();
        Assert.Contains("StoryForge.Data", appReferences);
        Assert.Contains("StoryForge.Databases.Data", appReferences);
        Assert.Contains("StoryForge.Webhooks.Data", appReferences);
        Assert.Contains("StoryForge.Operations.Data", appReferences);
        Assert.DoesNotContain(
            typeof(WebCommand).Assembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type));
        Assert.DoesNotContain(
            typeof(StoryForge.Databases.Data.DatabasesDataRegistration).Assembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type) && type != typeof(DatabasesDbContext));
        Assert.DoesNotContain(
            typeof(WebhooksDataRegistration).Assembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type) && type != typeof(WebhooksDbContext));
        Assert.DoesNotContain(
            typeof(OperationsModuleDatabase).Assembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type) && type != typeof(OperationsDbContext));
        Assert.DoesNotContain(
            typeof(IDatabasesStore).Assembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type));
        Assert.DoesNotContain(
            typeof(WebhookSubscriptionRecord).Assembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type));
        PersistenceTestSupport.AssertContractsDoNotLeakEfTypes(
            typeof(IWebhooksStore),
            typeof(IWebhooksSubscriptionRepository),
            typeof(IWebhooksDeliveryRepository),
            typeof(IWebhooksInboundRepository),
            typeof(IWebhooksIdempotencyRepository),
            typeof(IWebhooksReadQueries),
            typeof(IWebhooksTransactionRunner));
        PersistenceTestSupport.AssertContractsDoNotLeakEfTypes(
            typeof(IOperationsStore),
            typeof(ICoreDefinitionsOperationsRepository),
            typeof(ICoreWorkOperationsRepository),
            typeof(IRulesOperationsRepository),
            typeof(IAutomationOutboxRepository),
            typeof(IResourcesOperationsRepository),
            typeof(IIntegrationsOperationsRepository));
        PersistenceTestSupport.AssertContractsDoNotLeakEfTypes(
            typeof(IDatabasesStore),
            typeof(IDatabasesConnectionRepository),
            typeof(IDatabasesSavedQueryRepository),
            typeof(IDatabasesIdempotencyRepository),
            typeof(IDatabasesAdministrationRepository),
            typeof(IDatabasesReadQueries),
            typeof(IDatabasesTransactionRunner));
    }

    [Fact]
    public void Only_module_data_projects_and_the_composition_root_reference_StoryForge_Data_projects()
    {
        var root = RepositoryRoot();
        var referencing = Directory
            .GetFiles(Path.Combine(root, "dotnet"), "*.csproj", SearchOption.AllDirectories)
            .Where(path => !path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                && !path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            .Where(path =>
            {
                var text = File.ReadAllText(path);
                return text.Contains("StoryForge.Data.csproj", StringComparison.Ordinal)
                    || text.Contains("StoryForge.Databases.Data.csproj", StringComparison.Ordinal)
                    || text.Contains("StoryForge.Webhooks.Data.csproj", StringComparison.Ordinal)
                    || text.Contains("StoryForge.Operations.Data.csproj", StringComparison.Ordinal);
            })
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(
            [
                "dotnet/src/StoryForge.App/StoryForge.App.csproj",
                "dotnet/src/StoryForge.Databases.Data/StoryForge.Databases.Data.csproj",
                "dotnet/src/StoryForge.Operations.Data/StoryForge.Operations.Data.csproj",
                "dotnet/src/StoryForge.Webhooks.Data/StoryForge.Webhooks.Data.csproj",
                "dotnet/tests/StoryForge.Tests/StoryForge.Tests.csproj",
            ],
            referencing);
    }

    [Fact]
    public void Raw_sql_query_filter_bypasses_and_domain_ef_attributes_are_banned_outside_the_allowlist()
    {
        var root = RepositoryRoot();
        var sourceRoot = Path.Combine(root, "dotnet", "src");
        var forbiddenTokens = new[]
        {
            "IgnoreQueryFilters",
            ".FromSql",
            "ExecuteSqlRaw",
            "ExecuteSql",
            ".SqlQuery",
            "GetDbConnection",
        };
        var allowlisted = new HashSet<string>(StringComparer.Ordinal)
        {
            "dotnet/src/StoryForge.Databases.Data/DatabasesRollbackOperations.cs",
        };
        foreach (var path in Directory.GetFiles(sourceRoot, "*.cs", SearchOption.AllDirectories))
        {
            if (path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                || path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                continue;
            }

            var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
            var text = File.ReadAllText(path);
            foreach (var token in forbiddenTokens)
            {
                if (text.Contains(token, StringComparison.Ordinal) && !allowlisted.Contains(relative))
                {
                    Assert.Fail($"{relative} contains banned persistence bypass '{token}'.");
                }
            }
        }

        foreach (var assemblyName in new[] { "StoryForge.Core", "StoryForge.Databases" })
        {
            var directory = Path.Combine(sourceRoot, assemblyName);
            foreach (var path in Directory.GetFiles(directory, "*.cs", SearchOption.AllDirectories))
            {
                if (path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                    || path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                {
                    continue;
                }

                var text = File.ReadAllText(path);
                foreach (var token in new[]
                         {
                             "System.ComponentModel.DataAnnotations",
                             "[Key]",
                             "[Table]",
                             "[Column]",
                             "[MaxLength]",
                             "[ConcurrencyCheck]",
                         })
                {
                    Assert.False(
                        text.Contains(token, StringComparison.Ordinal),
                        $"{Path.GetRelativePath(root, path)} uses EF mapping attribute {token}.");
                }
            }
        }

        var legacyWriterFiles = Directory
            .GetFiles(Path.Combine(sourceRoot, "StoryForge.Databases"), "DatabasesStore*.cs")
            .ToArray();
        Assert.Empty(legacyWriterFiles);

        var rawSqliteAllowlist = new HashSet<string>(StringComparer.Ordinal)
        {
            "dotnet/src/StoryForge.Data/StoryForgeDataOptions.cs",
            "dotnet/src/StoryForge.Data/StoryForgeDiagnostics.cs",
            "dotnet/src/StoryForge.Data/StoryForgeMigration.cs",
            "dotnet/src/StoryForge.Data/StoryForgeMigrationValidation.cs",
            "dotnet/src/StoryForge.Databases.Data/DatabasesModuleDatabase.cs",
            "dotnet/src/StoryForge.Databases.Data/DatabasesSchemaObjects.cs",
            "dotnet/src/StoryForge.Databases.Data/DatabasesRollbackOperations.cs",
            "dotnet/src/StoryForge.Operations.Data/OperationsModuleDatabase.cs",
            "dotnet/src/StoryForge.Operations.Data/OperationsLegacySchema.cs",
            "dotnet/src/StoryForge.Operations.Data/OperationsSchemaObjects.cs",
            "dotnet/src/StoryForge.Webhooks.Data/WebhooksModuleDatabase.cs",
            "dotnet/src/StoryForge.Webhooks.Data/WebhooksSchemaObjects.cs",
        };
        foreach (var project in new[] { "StoryForge.Data", "StoryForge.Databases.Data", "StoryForge.Operations.Data", "StoryForge.Webhooks.Data" })
        {
            foreach (var path in Directory.GetFiles(Path.Combine(sourceRoot, project), "*.cs", SearchOption.AllDirectories))
            {
                if (path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                    || path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
                {
                    continue;
                }

                var relative = Path.GetRelativePath(root, path).Replace('\\', '/');
                if (rawSqliteAllowlist.Contains(relative))
                {
                    continue;
                }

                var text = File.ReadAllText(path);
                foreach (var token in new[] { "SqliteConnection", "CreateCommand(", "ExecuteReader", "ExecuteNonQuery" })
                {
                    Assert.False(
                        text.Contains(token, StringComparison.Ordinal),
                        $"{relative} uses raw SQLite/ADO '{token}' outside the reviewed allowlist.");
                }
            }
        }
    }

    [Fact]
    public void Host_webhook_callers_depend_on_the_module_store_contract()
    {
        var root = RepositoryRoot();
        var appRoot = Path.Combine(root, "dotnet", "src", "StoryForge.App");
        var concretePattern = new System.Text.RegularExpressions.Regex(@"\bWebhookStore\b");
        foreach (var folder in new[] { Path.Combine(appRoot, "Web", "Webhooks"), Path.Combine(appRoot, "Security") })
        {
            foreach (var path in Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories))
            {
                var text = File.ReadAllText(path);
                Assert.False(
                    concretePattern.IsMatch(text),
                    $"{Path.GetRelativePath(root, path)} depends on concrete WebhookStore instead of IWebhooksStore.");
            }
        }

        var webCommand = File.ReadAllText(Path.Combine(appRoot, "Web", "WebCommand.cs"));
        Assert.Contains("GetRequiredService<IWebhooksStore>()", webCommand, StringComparison.Ordinal);
        Assert.Contains("new WebhookStore(webhooksPath)", webCommand, StringComparison.Ordinal);
    }

    [Fact]
    public void Host_operations_callers_depend_on_the_module_store_contract()
    {
        var root = RepositoryRoot();
        var appRoot = Path.Combine(root, "dotnet", "src", "StoryForge.App");
        var concretePattern = new System.Text.RegularExpressions.Regex(@"\bOperationsStore\b");
        foreach (var folder in new[]
                 {
                     Path.Combine(appRoot, "Web", "Operations"),
                     Path.Combine(appRoot, "Web", "Calendar"),
                     Path.Combine(appRoot, "Security"),
                     Path.Combine(appRoot, "Web", "Email"),
                     Path.Combine(appRoot, "Web", "Reporting"),
                 })
        {
            foreach (var path in Directory.GetFiles(folder, "*.cs", SearchOption.AllDirectories))
            {
                var text = File.ReadAllText(path);
                Assert.False(
                    concretePattern.IsMatch(text),
                    $"{Path.GetRelativePath(root, path)} depends on concrete OperationsStore instead of IOperationsStore.");
            }
        }

        var webCommand = File.ReadAllText(Path.Combine(appRoot, "Web", "WebCommand.cs"));
        Assert.Contains("IOperationsStore operationsStore = new OperationsStore(", webCommand, StringComparison.Ordinal);
        Assert.Contains("EnsureOperationsMigratedAsync", webCommand, StringComparison.Ordinal);
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Repository root was not found.");
    }
}
