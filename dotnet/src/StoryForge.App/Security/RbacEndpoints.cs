using Microsoft.AspNetCore.Builder;
using StoryForge.App.Audit;
using StoryForge.Calendar;
using StoryForge.Operations;

namespace StoryForge.App.Security;

/// <summary>
/// Organization, membership, ownership and service-identity routes. The RBAC
/// middleware checks the route permission; handlers validate body values and
/// cross-resource organization boundaries.
/// </summary>
internal static partial class RbacEndpoints
{
    public static void Map(
        WebApplication app,
        SecurityService security,
        RbacService rbac,
        AuditTrail? audit = null,
        IOperationsStore? operations = null,
        ICalendarStore? calendar = null,
        StoryForge.Webhooks.IWebhooksStore? webhooks = null,
        StoryForge.App.Web.Webhooks.IWebhookSecretVault? webhookVault = null,
        StoryForge.Databases.IDatabasesStore? databases = null,
        StoryForge.App.Web.Databases.IDatabaseSecretVault? databaseVault = null,
        StoryForge.Email.IEmailStore? email = null,
        StoryForge.App.Web.Email.IEmailSecretVault? emailVault = null,
        StoryForge.App.Web.Email.EmailOAuthStateStore? emailStates = null,
        StoryForge.Conductor.Projects.ProjectStore? projects = null,
        StoryForge.App.Web.Databases.DatabaseQueryService? databaseQueries = null,
        OrganizationSecurityBridge? organizationSync = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(security);
        ArgumentNullException.ThrowIfNull(rbac);

        MapOrganizations(
            app, security, rbac, audit, operations, calendar, webhooks, webhookVault,
            databases, databaseVault, email, emailVault, emailStates, projects,
            databaseQueries, organizationSync);
        MapAgents(app, rbac, audit);
        MapProjectMembers(app, security, rbac, audit);
    }
}
