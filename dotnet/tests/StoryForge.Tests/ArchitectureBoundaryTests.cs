using System.Reflection;
using System.Runtime.CompilerServices;
using Microsoft.EntityFrameworkCore;
using StoryForge.App.Web;
using StoryForge.Calendar;
using StoryForge.Calendar.Data;
using StoryForge.Conductor.Workflows;
using StoryForge.Core.Artifacts;
using StoryForge.Core.Workflows;
using StoryForge.Data;
using StoryForge.Databases;
using StoryForge.Email;
using StoryForge.Email.Data;
using StoryForge.Reporting;
using StoryForge.Reporting.Data;
using StoryForge.Webhooks;
using StoryForge.Databases.Data;
using StoryForge.Webhooks.Data;
using StoryForge.Operations;
using StoryForge.Operations.Data;
using StoryForge.Organization;
using StoryForge.Organization.Data;
using StoryForge.Platform;
using StoryForge.Platform.Data;
using StoryForge.Workforce;
using StoryForge.Workforce.Data;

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
        Assert.DoesNotContain("Microsoft.Data.Sqlite", calendarReferences);
        Assert.DoesNotContain("Microsoft.EntityFrameworkCore", calendarReferences);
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
        Assert.Contains("StoryForge.Calendar.Data", appReferences);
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
    public void Calendar_domain_has_no_sqlite_writer_and_host_names_calendar_db_only_for_lifecycle()
    {
        var root = RepositoryRoot();
        var sourceDirectory = Path.Combine(root, "dotnet", "src", "StoryForge.Calendar");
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

        // The pure domain files stay free of host, route and provider code and
        // never open another module's database.
        foreach (var file in Directory.GetFiles(sourceDirectory, "*.cs", SearchOption.TopDirectoryOnly))
        {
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
        Assert.DoesNotContain("Microsoft.Data.Sqlite", project, StringComparison.Ordinal);
        Assert.DoesNotContain("Microsoft.EntityFrameworkCore", project, StringComparison.Ordinal);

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
                     typeof(StoryForge.Organization.OrganizationRecord).Assembly,
                     typeof(WorkforceMemberService).Assembly,
                     typeof(PlatformRules).Assembly,
                     typeof(WorkflowPackage).Assembly,
                 })
        {
            var references = assembly.GetReferencedAssemblies().Select(item => item.Name).ToArray();
            Assert.DoesNotContain("Microsoft.EntityFrameworkCore", references);
            Assert.DoesNotContain("Microsoft.EntityFrameworkCore.Sqlite", references);
            Assert.DoesNotContain("StoryForge.Data", references);
            Assert.DoesNotContain("StoryForge.Calendar.Data", references);
            Assert.DoesNotContain("StoryForge.Databases.Data", references);
            Assert.DoesNotContain("StoryForge.Email.Data", references);
            Assert.DoesNotContain("StoryForge.Reporting.Data", references);
            Assert.DoesNotContain("StoryForge.Webhooks.Data", references);
            Assert.DoesNotContain("StoryForge.Operations.Data", references);
            Assert.DoesNotContain("StoryForge.Organization.Data", references);
            Assert.DoesNotContain("StoryForge.Workforce.Data", references);
            Assert.DoesNotContain(
                assembly.GetTypes(),
                type => typeof(DbContext).IsAssignableFrom(type));
        }

        var appReferences = typeof(WebCommand).Assembly.GetReferencedAssemblies().Select(item => item.Name).ToArray();
        Assert.Contains("StoryForge.Data", appReferences);
        Assert.Contains("StoryForge.Calendar.Data", appReferences);
        Assert.Contains("StoryForge.Databases.Data", appReferences);
        Assert.Contains("StoryForge.Email.Data", appReferences);
        Assert.Contains("StoryForge.Reporting.Data", appReferences);
        Assert.Contains("StoryForge.Webhooks.Data", appReferences);
        Assert.Contains("StoryForge.Operations.Data", appReferences);
        Assert.Contains("StoryForge.Organization.Data", appReferences);
        Assert.Contains("StoryForge.Platform.Data", appReferences);
        Assert.Contains("StoryForge.Platform", appReferences);
        Assert.Contains("StoryForge.Workforce.Data", appReferences);
        Assert.DoesNotContain("StoryForge.Data.PostgreSql", appReferences);
        Assert.DoesNotContain("StoryForge.Databases.Data.PostgreSql", appReferences);
        Assert.DoesNotContain("StoryForge.Organization.Data.SqlServer", appReferences);
        Assert.DoesNotContain("Microsoft.EntityFrameworkCore.SqlServer", appReferences);
        Assert.DoesNotContain("Microsoft.Data.SqlClient", appReferences);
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
            typeof(CalendarModuleDatabase).Assembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type) && type != typeof(CalendarDbContext));
        Assert.DoesNotContain(
            typeof(EmailModuleDatabase).Assembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type) && type != typeof(EmailDbContext));
        Assert.DoesNotContain(
            typeof(ReportingModuleDatabase).Assembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type) && type != typeof(ReportingDbContext));
        Assert.DoesNotContain(
            typeof(OrganizationModuleDatabase).Assembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type) && type != typeof(OrganizationDbContext));
        Assert.DoesNotContain(
            typeof(WorkforceModuleDatabase).Assembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type) && type != typeof(WorkforceDbContext));
        Assert.DoesNotContain(
            typeof(PlatformModuleDatabase).Assembly.GetTypes(),
            type => typeof(DbContext).IsAssignableFrom(type) && type != typeof(PlatformDbContext));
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
        PersistenceTestSupport.AssertContractsDoNotLeakEfTypes(
            typeof(ICalendarStore),
            typeof(ICalendarAdministrationRepository),
            typeof(ICalendarCalendarsRepository),
            typeof(ICalendarEventsRepository),
            typeof(ICalendarFeedsRepository),
            typeof(ICalendarSyncRepository),
            typeof(ICalendarReadQueries),
            typeof(ICalendarTransactionRunner));
        PersistenceTestSupport.AssertContractsDoNotLeakEfTypes(
            typeof(IEmailStore),
            typeof(IEmailConnectionRepository),
            typeof(IEmailWorkflowRepository),
            typeof(IEmailInboundRepository),
            typeof(IEmailIdempotencyRepository),
            typeof(IEmailReadQueries),
            typeof(IEmailTransactionRunner));
        PersistenceTestSupport.AssertContractsDoNotLeakEfTypes(
            typeof(IReportingStore),
            typeof(IReportingDefinitionsRepository),
            typeof(IReportingGenerationRepository),
            typeof(IReportingReadQueries),
            typeof(IReportingTransactionRunner),
            typeof(IReportingTransaction));
        PersistenceTestSupport.AssertContractsDoNotLeakEfTypes(
            typeof(IOrganizationRepository),
            typeof(IOrganizationAdministrationRepository));
        PersistenceTestSupport.AssertContractsDoNotLeakEfTypes(
            typeof(IPlatformOperatorRepository),
            typeof(IAccountRepository),
            typeof(IOwnershipTransferRepository),
            typeof(ITenantLifecycleRepository),
            typeof(ITenantLifecycleService),
            typeof(IProvisioningJobRepository),
            typeof(IProvisioningOperations),
            typeof(ISupportAccessGrantRepository),
            typeof(IDataExportJobRepository),
            typeof(IDeletionJobRepository),
            typeof(IOrganizationProvisioningPort),
            typeof(IPlatformModuleHook),
            typeof(IObjectStorage),
            typeof(IPlatformHealthQuery),
            typeof(IPlatformAuditQuery));
        PersistenceTestSupport.AssertContractsDoNotLeakEfTypes(
            typeof(IWorkforceMemberRepository),
            typeof(IWorkforceMemberService),
            typeof(IWorkforceAgentRepository),
            typeof(IWorkforceAgentService),
            typeof(IWorkforceJobRepository),
            typeof(IWorkforceJobService));
        Assert.DoesNotContain(
            typeof(IWorkforceMemberRepository).Assembly.GetReferencedAssemblies(),
            reference => reference.Name is "Microsoft.EntityFrameworkCore"
                or "Microsoft.EntityFrameworkCore.Sqlite"
                or "Microsoft.Data.Sqlite"
                or "StoryForge.Data"
                or "StoryForge.Workforce.Data");
        Assert.DoesNotContain(
            typeof(IOrganizationRepository).Assembly.GetReferencedAssemblies(),
            reference => reference.Name is "Microsoft.EntityFrameworkCore"
                or "Microsoft.EntityFrameworkCore.Sqlite"
                or "Microsoft.Data.Sqlite"
                or "StoryForge.Data"
                or "StoryForge.Organization.Data");
        Assert.DoesNotContain(
            typeof(IPlatformOperatorRepository).Assembly.GetReferencedAssemblies(),
            reference => reference.Name is "Microsoft.EntityFrameworkCore"
                or "Microsoft.EntityFrameworkCore.Sqlite"
                or "Microsoft.Data.Sqlite"
                or "StoryForge.Data"
                or "StoryForge.Platform.Data");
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
                    || text.Contains("StoryForge.Calendar.Data.csproj", StringComparison.Ordinal)
                    || text.Contains("StoryForge.Databases.Data.csproj", StringComparison.Ordinal)
                    || text.Contains("StoryForge.Email.Data.csproj", StringComparison.Ordinal)
                    || text.Contains("StoryForge.Webhooks.Data.csproj", StringComparison.Ordinal)
                    || text.Contains("StoryForge.Operations.Data.csproj", StringComparison.Ordinal)
                    || text.Contains("StoryForge.Organization.Data.csproj", StringComparison.Ordinal)
                    || text.Contains("StoryForge.Platform.Data.csproj", StringComparison.Ordinal)
                    || text.Contains("StoryForge.Reporting.Data.csproj", StringComparison.Ordinal);
            })
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(
            [
                "dotnet/src/StoryForge.App/StoryForge.App.csproj",
                "dotnet/src/StoryForge.Calendar.Data/StoryForge.Calendar.Data.csproj",
                "dotnet/src/StoryForge.Data.PostgreSql/StoryForge.Data.PostgreSql.csproj",
                "dotnet/src/StoryForge.Databases.Data.PostgreSql/StoryForge.Databases.Data.PostgreSql.csproj",
                "dotnet/src/StoryForge.Databases.Data/StoryForge.Databases.Data.csproj",
                "dotnet/src/StoryForge.Email.Data/StoryForge.Email.Data.csproj",
                "dotnet/src/StoryForge.Operations.Data/StoryForge.Operations.Data.csproj",
                "dotnet/src/StoryForge.Organization.Data.SqlServer/StoryForge.Organization.Data.SqlServer.csproj",
                "dotnet/src/StoryForge.Organization.Data/StoryForge.Organization.Data.csproj",
                "dotnet/src/StoryForge.Platform.Data/StoryForge.Platform.Data.csproj",
                "dotnet/src/StoryForge.Reporting.Data/StoryForge.Reporting.Data.csproj",
                "dotnet/src/StoryForge.Webhooks.Data/StoryForge.Webhooks.Data.csproj",
                "dotnet/src/StoryForge.Workforce.Data/StoryForge.Workforce.Data.csproj",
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
            // Shared schema initializer: executes only module-provided extension DDL
            // (triggers and provider objects) on a newly created empty database.
            "dotnet/src/StoryForge.Data/StoryForgeSchema.cs",
            // Module-owned PostgreSQL schema extension DDL, applied only while
            // initializing an empty PostgreSQL module database.
            "dotnet/src/StoryForge.Databases.Data.PostgreSql/DatabasesPostgreSqlModuleDatabase.cs",
            // Opt-in SQL Server Organization provider: extension DDL, role/permission provisioning and catalog validation.
            "dotnet/src/StoryForge.Organization.Data.SqlServer/OrganizationSqlServerModuleDatabase.cs",
            "dotnet/src/StoryForge.Organization.Data.SqlServer/OrganizationSqlServerRoleProvisioning.cs",
            "dotnet/src/StoryForge.Organization.Data.SqlServer/OrganizationSqlServerSchemaValidator.cs",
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
            "dotnet/src/StoryForge.Data/StoryForgeDatabaseMaintenance.cs",
            "dotnet/src/StoryForge.Data/StoryForgeSchema.cs",
            "dotnet/src/StoryForge.Data/StoryForgeSqliteSchemaValidator.cs",
            "dotnet/src/StoryForge.Calendar.Data/CalendarModuleDatabase.cs",
            "dotnet/src/StoryForge.Calendar.Data/CalendarSchemaObjects.cs",
            "dotnet/src/StoryForge.Databases.Data/DatabasesModuleDatabase.cs",
            "dotnet/src/StoryForge.Databases.Data/DatabasesSchemaObjects.cs",
            "dotnet/src/StoryForge.Databases.Data/DatabasesRollbackOperations.cs",
            "dotnet/src/StoryForge.Email.Data/EmailModuleDatabase.cs",
            "dotnet/src/StoryForge.Email.Data/EmailSchemaObjects.cs",
            "dotnet/src/StoryForge.Operations.Data/OperationsModuleDatabase.cs",
            "dotnet/src/StoryForge.Operations.Data/OperationsSchemaObjects.cs",
            "dotnet/src/StoryForge.Organization.Data/OrganizationModuleDatabase.cs",
            "dotnet/src/StoryForge.Organization.Data/OrganizationSchemaObjects.cs",
            "dotnet/src/StoryForge.Platform.Data/PlatformModuleDatabase.cs",
            "dotnet/src/StoryForge.Platform.Data/PlatformSchemaObjects.cs",
            "dotnet/src/StoryForge.Reporting.Data/ReportingModuleDatabase.cs",
            "dotnet/src/StoryForge.Reporting.Data/ReportingSchemaObjects.cs",
            "dotnet/src/StoryForge.Webhooks.Data/WebhooksModuleDatabase.cs",
            "dotnet/src/StoryForge.Webhooks.Data/WebhooksSchemaObjects.cs",
            "dotnet/src/StoryForge.Workforce.Data/WorkforceModuleDatabase.cs",
            "dotnet/src/StoryForge.Workforce.Data/WorkforceSchemaObjects.cs",
        };
        foreach (var project in new[]
                 {
                     "StoryForge.Data",
                     "StoryForge.Calendar.Data",
                     "StoryForge.Databases.Data",
                     "StoryForge.Email.Data",
                     "StoryForge.Operations.Data",
                     "StoryForge.Organization.Data",
                     "StoryForge.Platform.Data",
                     "StoryForge.Reporting.Data",
                     "StoryForge.Webhooks.Data",
                     "StoryForge.Workforce.Data",
                 })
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
        Assert.Contains("EnsureOperationsInitializedAsync", webCommand, StringComparison.Ordinal);
    }

    [Fact]
    public void Host_calendar_email_reporting_callers_depend_on_module_contracts()
    {
        var root = RepositoryRoot();
        var appRoot = Path.Combine(root, "dotnet", "src", "StoryForge.App");
        var cases = new (string Name, string Concrete, string Contract, string[] Folders, string EnsureMethod)[]
        {
            ("Calendar", "CalendarStore", "ICalendarStore", ["Web/Calendar", "Security"], "EnsureCalendarInitializedAsync"),
            ("Email", "EmailStore", "IEmailStore", ["Web/Email", "Security"], "EnsureEmailInitializedAsync"),
            ("Reporting", "ReportingStore", "IReportingStore", ["Web/Reporting"], "EnsureReportingInitializedAsync"),
        };
        foreach (var item in cases)
        {
            var concretePattern = new System.Text.RegularExpressions.Regex($@"\b{item.Concrete}\b");
            foreach (var folder in item.Folders)
            {
                foreach (var path in Directory.GetFiles(
                             Path.Combine(appRoot, folder),
                             "*.cs",
                             SearchOption.AllDirectories))
                {
                    var text = File.ReadAllText(path);
                    Assert.False(
                        concretePattern.IsMatch(text),
                        $"{Path.GetRelativePath(root, path)} depends on concrete {item.Concrete} instead of {item.Contract}.");
                }
            }

            var webCommand = File.ReadAllText(Path.Combine(appRoot, "Web", "WebCommand.cs"));
            Assert.Contains(item.Contract, webCommand, StringComparison.Ordinal);
            Assert.Contains(item.EnsureMethod, webCommand, StringComparison.Ordinal);
            Assert.Contains("ensureInitialized: false", webCommand, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void No_ef_migration_attributes_or_migration_directories_remain()
    {
        var root = RepositoryRoot();
        var sourceRoot = Path.Combine(root, "dotnet", "src");
        var migrations = Directory.GetDirectories(
            sourceRoot,
            "Migrations",
            SearchOption.AllDirectories);
        Assert.Empty(migrations);
        foreach (var path in Directory.GetFiles(sourceRoot, "*.cs", SearchOption.AllDirectories))
        {
            if (path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.Ordinal)
                || path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.Ordinal))
            {
                continue;
            }

            var text = File.ReadAllText(path);
            Assert.DoesNotContain("[Migration(", text, StringComparison.Ordinal);
            Assert.DoesNotContain("__EFMigrationsHistory", text, StringComparison.Ordinal);
            Assert.DoesNotContain("schema_migrations", text, StringComparison.Ordinal);
        }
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
