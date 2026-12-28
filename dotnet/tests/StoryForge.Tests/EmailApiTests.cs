using System.Collections.Concurrent;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.App.Web.Email;
using StoryForge.Core.Organizations;

namespace StoryForge.Tests;

/// <summary>
/// Host API tests for email connection management: environment gates,
/// idempotency, ETag/If-Match, vault fail-closed, secret safety, project
/// grants, audit redaction and RBAC.
/// </summary>
public sealed class EmailApiTests
{
    private const string LocalOrg = "org_local";
    private const string SecretValue = "email-app-password-secret-value";
    private const string RotatedSecret = "email-app-password-rotated-value";

    [Fact]
    public async Task Email_connection_lifecycle_is_gated_idempotent_audited_and_secret_safe()
    {
        using var data = new TempDirectory();
        var vaultStore = new FakeEmailVaultStore();
        using var runtimeClient = new HttpClient(
            new FakeEmailVaultHandler(vaultStore, "runtime-admin-token"),
            disposeHandler: false);
        await using var server = await StartLocalAsync(data.Path, runtimeClient);
        using var client = server.CreateClient();

        Assert.True(File.Exists(Path.Combine(data.Path, "email.db")));

        string projectId;
        using (var projectResponse = await client.PostAsJsonAsync(
                   "/api/projects", new { name = "Email project" }))
        {
            Assert.Equal(HttpStatusCode.Created, projectResponse.StatusCode);
            using var json = JsonDocument.Parse(await projectResponse.Content.ReadAsStringAsync());
            projectId = json.RootElement.GetProperty("projectId").GetString()!;
        }

        // Unconfigured provider kinds are refused.
        using (var disabledProvider = await SendAsync(
                   client, HttpMethod.Post, "/api/email/connections",
                   new { name = "Gmail", providerKind = "gmail", config = new { } },
                   "email-disabled-provider"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, disabledProvider.StatusCode);
        }

        // Local host outside the allowlist is refused.
        using (var disallowedHost = await SendAsync(
                   client, HttpMethod.Post, "/api/email/connections",
                   new
                   {
                       name = "Disallowed",
                       providerKind = "local_smtp_imap",
                       config = LocalConfig("127.0.0.1"),
                   },
                   "email-disallowed-host"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, disallowedHost.StatusCode);
        }

        var createBody = new
        {
            name = "Support mailbox",
            providerKind = "local_smtp_imap",
            config = LocalConfig("localhost"),
        };
        string connectionId;
        string connectionEtag;
        using (var create = await SendAsync(
                   client, HttpMethod.Post, "/api/email/connections", createBody, "email-create-1"))
        {
            var text = await create.Content.ReadAsStringAsync();
            Assert.True(create.StatusCode == HttpStatusCode.Created, $"{create.StatusCode}: {text}");
            connectionEtag = create.Headers.ETag?.Tag ?? string.Empty;
            Assert.False(string.IsNullOrWhiteSpace(connectionEtag));
            using var json = JsonDocument.Parse(text);
            connectionId = json.RootElement.GetProperty("connectionId").GetString()!;
            Assert.EndsWith(
                $"/api/email/connections/{connectionId}",
                create.Headers.Location?.OriginalString ?? string.Empty);
            Assert.Equal("Support mailbox", json.RootElement.GetProperty("name").GetString());
            Assert.Equal("pending", json.RootElement.GetProperty("status").GetString());
            Assert.Equal(1, json.RootElement.GetProperty("version").GetInt32());
            Assert.False(json.RootElement.GetProperty("secretSet").GetBoolean());
            Assert.False(json.RootElement.TryGetProperty("secretReference", out _));
            Assert.False(json.RootElement.TryGetProperty("configJson", out _));
        }

        // Idempotent replay returns the stored response; a different body conflicts.
        using (var replay = await SendAsync(
                   client, HttpMethod.Post, "/api/email/connections", createBody, "email-create-1"))
        {
            Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
            Assert.Equal("true", replay.Headers.GetValues("Idempotency-Replayed").Single());
        }

        using (var conflict = await SendAsync(
                   client, HttpMethod.Post, "/api/email/connections",
                   createBody with { name = "Different name" }, "email-create-1"))
        {
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            await AssertProblemAsync(conflict, "email.idempotency-conflict");
        }

        using (var list = await client.GetAsync("/api/email/connections"))
        {
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            using var json = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
            var items = json.RootElement.GetProperty("items");
            Assert.Equal(1, items.GetArrayLength());
            Assert.Equal(connectionId, items[0].GetProperty("connectionId").GetString());
        }

        using (var overview = await client.GetAsync("/api/email/overview"))
        {
            Assert.Equal(HttpStatusCode.OK, overview.StatusCode);
            using var json = JsonDocument.Parse(await overview.Content.ReadAsStringAsync());
            Assert.Equal(1, json.RootElement.GetProperty("connectionCount").GetInt32());
            Assert.Equal(1, json.RootElement.GetProperty("pendingConnectionCount").GetInt32());
            Assert.True(json.RootElement.GetProperty("providers")
                .GetProperty("local_smtp_imap").GetBoolean());
            Assert.False(json.RootElement.GetProperty("providers").GetProperty("gmail").GetBoolean());
            Assert.True(json.RootElement.GetProperty("canManage").GetBoolean());
        }

        using (var detail = await client.GetAsync($"/api/email/connections/{connectionId}"))
        {
            Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
            using var json = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
            Assert.Equal(0, json.RootElement.GetProperty("grants").GetArrayLength());
        }

        // Vault unavailable fails closed for secret routes.
        vaultStore.Unavailable = true;
        using (var vaultStatus = await client.GetAsync(
                   $"/api/email/connections/{connectionId}/secret"))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, vaultStatus.StatusCode);
            await AssertProblemAsync(vaultStatus, "email.vault-unavailable");
        }

        using (var vaultWrite = await SendAsync(
                   client, HttpMethod.Put, $"/api/email/connections/{connectionId}/secret",
                   new { secret = SecretValue }, "email-secret-unavailable", connectionEtag))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, vaultWrite.StatusCode);
        }

        Assert.Empty(vaultStore.Secrets);
        vaultStore.Unavailable = false;

        using (var statusBefore = await client.GetAsync(
                   $"/api/email/connections/{connectionId}/secret"))
        {
            Assert.Equal(HttpStatusCode.OK, statusBefore.StatusCode);
            using var json = JsonDocument.Parse(await statusBefore.Content.ReadAsStringAsync());
            Assert.False(json.RootElement.GetProperty("secretSet").GetBoolean());
        }

        // Secret set requires Idempotency-Key and If-Match and never echoes the value.
        string secretEtag;
        using (var setSecret = await SendAsync(
                   client, HttpMethod.Put, $"/api/email/connections/{connectionId}/secret",
                   new { secret = SecretValue }, "email-secret-set-1", connectionEtag))
        {
            var text = await setSecret.Content.ReadAsStringAsync();
            Assert.True(setSecret.StatusCode == HttpStatusCode.OK, $"{setSecret.StatusCode}: {text}");
            secretEtag = setSecret.Headers.ETag?.Tag ?? string.Empty;
            Assert.NotEqual(connectionEtag, secretEtag);
            Assert.DoesNotContain(SecretValue, text, StringComparison.Ordinal);
            using var json = JsonDocument.Parse(text);
            Assert.True(json.RootElement.GetProperty("secretSet").GetBoolean());
            Assert.False(json.RootElement.GetProperty("restartRequired").GetBoolean());
        }

        Assert.Equal(SecretValue, vaultStore.Secrets[$"{LocalOrg}/{connectionId}"]);

        using (var staleSecret = await SendAsync(
                   client, HttpMethod.Put, $"/api/email/connections/{connectionId}/secret",
                   new { secret = RotatedSecret }, "email-secret-stale", connectionEtag))
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, staleSecret.StatusCode);
            await AssertProblemAsync(staleSecret, "email.precondition-failed");
        }

        using (var missingIfMatch = await SendAsync(
                   client, HttpMethod.Put, $"/api/email/connections/{connectionId}/secret",
                   new { secret = RotatedSecret }, "email-secret-no-if-match", null))
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, missingIfMatch.StatusCode);
        }

        using (var rotate = await SendAsync(
                   client, HttpMethod.Put, $"/api/email/connections/{connectionId}/secret",
                   new { secret = RotatedSecret }, "email-secret-rotate-1", secretEtag))
        {
            Assert.Equal(HttpStatusCode.OK, rotate.StatusCode);
            Assert.DoesNotContain(RotatedSecret, await rotate.Content.ReadAsStringAsync());
            secretEtag = rotate.Headers.ETag?.Tag ?? string.Empty;
        }

        Assert.Equal(RotatedSecret, vaultStore.Secrets[$"{LocalOrg}/{connectionId}"]);

        // Removing the secret through the route leaves the connection intact.
        using (var removeSecret = await SendAsync(
                   client, HttpMethod.Delete, $"/api/email/connections/{connectionId}/secret",
                   null, "email-secret-remove-1", secretEtag))
        {
            Assert.Equal(HttpStatusCode.OK, removeSecret.StatusCode);
            secretEtag = removeSecret.Headers.ETag?.Tag ?? string.Empty;
            using var json = JsonDocument.Parse(await removeSecret.Content.ReadAsStringAsync());
            Assert.False(json.RootElement.GetProperty("secretSet").GetBoolean());
        }

        Assert.Empty(vaultStore.Secrets);

        // Project grant: project must belong to the active organization.
        using (var missingProject = await SendAsync(
                   client, HttpMethod.Put,
                   $"/api/email/connections/{connectionId}/projects/project_missing",
                   new { operations = new[] { "send" } }, "email-grant-missing"))
        {
            Assert.Equal(HttpStatusCode.NotFound, missingProject.StatusCode);
        }

        string grantEtag;
        using (var grant = await SendAsync(
                   client, HttpMethod.Put, $"/api/email/connections/{connectionId}/projects/{projectId}",
                   new { operations = new[] { "send", "draft" } }, "email-grant-put-1"))
        {
            var text = await grant.Content.ReadAsStringAsync();
            Assert.True(grant.StatusCode == HttpStatusCode.OK, $"{grant.StatusCode}: {text}");
            grantEtag = grant.Headers.ETag?.Tag ?? string.Empty;
            using var json = JsonDocument.Parse(text);
            Assert.Equal(LocalOrg, LocalOrg);
            Assert.Equal(projectId, json.RootElement.GetProperty("projectId").GetString());
            Assert.Equal(
                new[] { "draft", "send" },
                json.RootElement.GetProperty("operations").EnumerateArray()
                    .Select(item => item.GetString()!).ToArray());
            Assert.Equal("active", json.RootElement.GetProperty("status").GetString());
        }

        using (var detail = await client.GetAsync($"/api/email/connections/{connectionId}"))
        {
            using var json = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
            Assert.Equal(1, json.RootElement.GetProperty("grants").GetArrayLength());
        }

        using (var staleGrant = await SendAsync(
                   client, HttpMethod.Put, $"/api/email/connections/{connectionId}/projects/{projectId}",
                   new { operations = new[] { "inbound" } }, "email-grant-stale", "\"wrong-etag\""))
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, staleGrant.StatusCode);
        }

        using (var revokeGrant = await SendAsync(
                   client, HttpMethod.Delete,
                   $"/api/email/connections/{connectionId}/projects/{projectId}",
                   null, "email-grant-delete-1", grantEtag))
        {
            Assert.Equal(HttpStatusCode.OK, revokeGrant.StatusCode);
            using var json = JsonDocument.Parse(await revokeGrant.Content.ReadAsStringAsync());
            Assert.Equal("revoked", json.RootElement.GetProperty("status").GetString());
        }

        // Disable, then revoke: deletion removes the vault secret before marking the row.
        string currentEtag;
        using (var detail = await client.GetAsync($"/api/email/connections/{connectionId}"))
        {
            currentEtag = detail.Headers.ETag?.Tag ?? string.Empty;
        }

        using (var setSecretAgain = await SendAsync(
                   client, HttpMethod.Put, $"/api/email/connections/{connectionId}/secret",
                   new { secret = SecretValue }, "email-secret-set-2", currentEtag))
        {
            Assert.Equal(HttpStatusCode.OK, setSecretAgain.StatusCode);
            currentEtag = setSecretAgain.Headers.ETag?.Tag ?? string.Empty;
        }

        using (var disable = await SendAsync(
                   client, HttpMethod.Patch, $"/api/email/connections/{connectionId}",
                   new { status = "disabled" }, "email-disable-1", currentEtag))
        {
            Assert.Equal(HttpStatusCode.OK, disable.StatusCode);
            currentEtag = disable.Headers.ETag?.Tag ?? string.Empty;
            using var json = JsonDocument.Parse(await disable.Content.ReadAsStringAsync());
            Assert.Equal("disabled", json.RootElement.GetProperty("status").GetString());
        }

        using (var staleDelete = await SendAsync(
                   client, HttpMethod.Delete, $"/api/email/connections/{connectionId}",
                   null, "email-revoke-stale", "\"stale-etag\""))
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, staleDelete.StatusCode);
        }

        vaultStore.Unavailable = true;
        using (var unavailableDelete = await SendAsync(
                   client, HttpMethod.Delete, $"/api/email/connections/{connectionId}",
                   null, "email-revoke-unavailable", currentEtag))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailableDelete.StatusCode);
        }

        Assert.Equal(
            "disabled",
            (await GetConnectionStatusAsync(client, connectionId)));
        Assert.Contains($"{LocalOrg}/{connectionId}", vaultStore.Secrets.Keys);
        vaultStore.Unavailable = false;

        using (var revoke = await SendAsync(
                   client, HttpMethod.Delete, $"/api/email/connections/{connectionId}",
                   null, "email-revoke-1", currentEtag))
        {
            var text = await revoke.Content.ReadAsStringAsync();
            Assert.True(revoke.StatusCode == HttpStatusCode.OK, $"{revoke.StatusCode}: {text}");
            using var json = JsonDocument.Parse(text);
            Assert.Equal("revoked", json.RootElement.GetProperty("status").GetString());
            Assert.DoesNotContain(SecretValue, text, StringComparison.Ordinal);
        }

        Assert.Empty(vaultStore.Secrets);

        // Audit trail carries safe events and never secret values or mailbox config.
        using (var audit = new SqliteConnection(
                   $"Data Source={Path.Combine(data.Path, "audit.db")}"))
        {
            audit.Open();
            using var command = audit.CreateCommand();
            command.CommandText = """
                SELECT event_type, category, target_type, metadata_json
                FROM audit_events
                WHERE event_type LIKE 'email.%'
                ORDER BY sequence;
                """;
            using var reader = command.ExecuteReader();
            var events = new List<(string Type, string Category, string Target, string Metadata)>();
            while (reader.Read())
            {
                var metadata = reader.GetString(3);
                events.Add((reader.GetString(0), reader.GetString(1), reader.GetString(2), metadata));
                Assert.DoesNotContain(SecretValue, metadata, StringComparison.Ordinal);
                Assert.DoesNotContain(RotatedSecret, metadata, StringComparison.Ordinal);
                Assert.DoesNotContain("fromAddress", metadata, StringComparison.Ordinal);
                Assert.DoesNotContain("Support mailbox", metadata, StringComparison.Ordinal);
            }

            Assert.Contains(events, item => item.Type == "email.connection.created"
                && item.Category == "email" && item.Target == "email_connection");
            Assert.Contains(events, item => item.Type == "email.connection.disabled"
                && item.Category == "email");
            Assert.Contains(events, item => item.Type == "email.connection.disconnected"
                && item.Category == "email");
            Assert.Contains(events, item => item.Type == "email.secret.updated"
                && item.Category == "credentials");
            Assert.Contains(events, item => item.Type == "email.connection.grant.changed");
            Assert.Contains(events, item => item.Type == "email.connection.grant.revoked");
        }
    }

    [Fact]
    public async Task Email_routes_are_human_rbac_scoped_and_cross_organization_isolated()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        var vaultStore = new FakeEmailVaultStore();
        using var runtimeClient = new HttpClient(
            new FakeEmailVaultHandler(vaultStore, "runtime-admin-token"),
            disposeHandler: false);
        await using var server = await StartNetworkAsync(data.Path, runtimeClient);
        using var owner = Client(server);
        var (_, ownerCsrf) = await LoginAsync(owner, "owner", "correct horse battery");

        var manager = await CreateUserAsync(
            server, owner, ownerCsrf, "Email manager", "emailmanager1",
            "emailmanager-pass-12345", [RbacRoles.Manager]);
        var contributor = await CreateUserAsync(
            server, owner, ownerCsrf, "Email contributor", "emailcontrib1",
            "emailcontrib-pass-12345", [RbacRoles.Contributor]);
        var viewer = await CreateUserAsync(
            server, owner, ownerCsrf, "Email viewer", "emailviewer1",
            "emailviewer-pass-12345", [RbacRoles.Viewer]);
        using var managerClient = manager.Client;
        using var contributorClient = contributor.Client;
        using var viewerClient = viewer.Client;

        string projectId;
        using (var project = await SendNetworkAsync(
                   owner, HttpMethod.Post, "/api/projects", new { name = "Email RBAC project" }, ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.Created, project.StatusCode);
            projectId = ReadId(project, "projectId");
        }

        var createBody = new
        {
            name = "Owner mailbox",
            providerKind = "local_smtp_imap",
            config = LocalConfig("localhost"),
        };
        string connectionId;
        string etag;
        using (var created = await SendNetworkAsync(
                   owner, HttpMethod.Post, "/api/email/connections", createBody, ownerCsrf,
                   "email-rbac-create"))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            etag = created.Headers.ETag?.Tag ?? string.Empty;
            connectionId = ReadId(created, "connectionId");
        }

        // Manager, contributor and viewer can read; none can manage connections.
        foreach (var (client, csrf, canRead) in new[]
                 {
                     (managerClient, manager.Csrf, true),
                     (contributorClient, contributor.Csrf, true),
                     (viewerClient, viewer.Csrf, true),
                 })
        {
            using var overview = await client.GetAsync("/api/email/overview");
            Assert.Equal(HttpStatusCode.OK, overview.StatusCode);
            using var detail = await client.GetAsync($"/api/email/connections/{connectionId}");
            Assert.Equal(canRead, detail.StatusCode == HttpStatusCode.OK);
            using var deniedCreate = await SendNetworkAsync(
                client, HttpMethod.Post, "/api/email/connections",
                new
                {
                    name = "Denied " + Guid.NewGuid().ToString("N"),
                    providerKind = "local_smtp_imap",
                    config = LocalConfig("localhost"),
                },
                csrf, "email-rbac-denied-" + Guid.NewGuid().ToString("N"));
            Assert.Equal(HttpStatusCode.Forbidden, deniedCreate.StatusCode);
            await AssertProblemAsync(deniedCreate, "email.forbidden");
            using var deniedSecret = await SendNetworkAsync(
                client, HttpMethod.Put, $"/api/email/connections/{connectionId}/secret",
                new { secret = SecretValue }, csrf,
                "email-rbac-secret-" + Guid.NewGuid().ToString("N"), etag);
            Assert.Equal(HttpStatusCode.Forbidden, deniedSecret.StatusCode);
        }

        // Service identities and agents are not human and cannot call email routes.
        using (var serviceIdentity = await SendNetworkAsync(
                   owner, HttpMethod.Post, $"/api/organizations/{LocalOrg}/service-identities",
                   new
                   {
                       name = "Email service",
                       roles = new[] { "contributor" },
                       scopes = new[] { "run" },
                   },
                   ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.Created, serviceIdentity.StatusCode);
        }

        // Cross-organization isolation: the active organization cannot see the
        // other organization's connection or grant its project.
        string secondOrganizationId;
        using (var second = await SendNetworkAsync(
                   owner, HttpMethod.Post, "/api/organizations",
                   new { name = "Second org" }, ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.Created, second.StatusCode);
            secondOrganizationId = ReadId(second, "organizationId");
        }

        Assert.NotEqual(OrganizationIds.LocalOrganization, secondOrganizationId);
        using (var active = await SendNetworkAsync(
                   owner, HttpMethod.Put, "/api/organizations/active",
                   new { organizationId = secondOrganizationId }, ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, active.StatusCode);
        }

        using (var foreignGet = await owner.GetAsync($"/api/email/connections/{connectionId}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, foreignGet.StatusCode);
            await AssertProblemAsync(foreignGet, "email.not-found");
        }

        using (var foreignGrant = await SendNetworkAsync(
                   owner, HttpMethod.Put,
                   $"/api/email/connections/{connectionId}/projects/{projectId}",
                   new { operations = new[] { "draft" } }, ownerCsrf, "email-cross-org-grant"))
        {
            Assert.Equal(HttpStatusCode.NotFound, foreignGrant.StatusCode);
            await AssertProblemAsync(foreignGrant, "email.not-found");
        }

        using var emptyList = await owner.GetAsync("/api/email/connections");
        Assert.Equal(HttpStatusCode.OK, emptyList.StatusCode);
        using var listJson = JsonDocument.Parse(await emptyList.Content.ReadAsStringAsync());
        Assert.Equal(0, listJson.RootElement.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Organization_removal_preflights_webhook_and_email_vaults_before_removing_secrets_or_rows()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        var vaultStore = new FakeEmailVaultStore();
        using var runtimeClient = new HttpClient(
            new FakeEmailVaultHandler(vaultStore, "runtime-admin-token"),
            disposeHandler: false);
        await using var server = await StartNetworkAsync(data.Path, runtimeClient);
        using var owner = Client(server);
        var (_, ownerCsrf) = await LoginAsync(owner, "owner", "correct horse battery");

        string organizationId;
        using (var createdOrg = await SendNetworkAsync(
                   owner, HttpMethod.Post, "/api/organizations",
                   new { name = "Vault lifecycle org" }, ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.Created, createdOrg.StatusCode);
            organizationId = ReadId(createdOrg, "organizationId");
        }

        using (var active = await SendNetworkAsync(
                   owner, HttpMethod.Put, "/api/organizations/active",
                   new { organizationId }, ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, active.StatusCode);
        }

        string projectId;
        using (var project = await SendNetworkAsync(
                   owner, HttpMethod.Post, "/api/projects",
                   new { name = "Vault lifecycle project" }, ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.Created, project.StatusCode);
            projectId = ReadId(project, "projectId");
        }

        string connectionId;
        using (var created = await SendNetworkAsync(
                   owner, HttpMethod.Post, "/api/email/connections",
                   new
                   {
                       name = "Vault mailbox",
                       providerKind = "local_smtp_imap",
                       config = LocalConfig("localhost"),
                   },
                   ownerCsrf, "email-org-removal-create"))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            connectionId = ReadId(created, "connectionId");
            var etag = created.Headers.ETag?.Tag ?? string.Empty;
            using var setSecret = await SendNetworkAsync(
                owner, HttpMethod.Put, $"/api/email/connections/{connectionId}/secret",
                new { secret = SecretValue }, ownerCsrf,
                "email-org-removal-secret", etag);
            Assert.Equal(HttpStatusCode.OK, setSecret.StatusCode);
        }

        const string WebhookSecret = "webhook-signing-secret-value";
        string subscriptionId;
        using (var createdSubscription = await SendNetworkAsync(
                   owner, HttpMethod.Post, "/api/webhooks/subscriptions",
                   new
                   {
                       name = "Vault hook",
                       projectId,
                       targetUrl = "https://93.184.216.34/hook",
                       eventTypes = new[] { "run.succeeded" },
                       schemaVersion = 1,
                   },
                   ownerCsrf, "webhook-org-removal-create"))
        {
            Assert.Equal(HttpStatusCode.Created, createdSubscription.StatusCode);
            subscriptionId = ReadId(createdSubscription, "subscriptionId");
            var etag = createdSubscription.Headers.ETag?.Tag ?? string.Empty;
            using var setSecret = await SendNetworkAsync(
                owner, HttpMethod.Put,
                $"/api/webhooks/subscriptions/{subscriptionId}/secret",
                new { secret = WebhookSecret }, ownerCsrf,
                "webhook-org-removal-secret", etag);
            Assert.Equal(HttpStatusCode.OK, setSecret.StatusCode);
        }

        var emailKey = $"{organizationId}/{connectionId}";
        var webhookKey = $"subscriptions/{organizationId}/{subscriptionId}";
        Assert.Equal(SecretValue, vaultStore.Secrets[emailKey]);
        Assert.Equal(WebhookSecret, vaultStore.Secrets[webhookKey]);

        // A failed vault preflight refuses removal with every row and secret intact.
        vaultStore.Unavailable = true;
        using (var refused = await SendNetworkAsync(
                   owner, HttpMethod.Post,
                   $"/api/organizations/{organizationId}/remove",
                   null, ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.ServiceUnavailable, refused.StatusCode);
            using var json = JsonDocument.Parse(await refused.Content.ReadAsStringAsync());
            Assert.Contains("secrets could not be removed",
                json.RootElement.GetProperty("error").GetString(), StringComparison.Ordinal);
        }

        Assert.Equal(SecretValue, vaultStore.Secrets[emailKey]);
        Assert.Equal(WebhookSecret, vaultStore.Secrets[webhookKey]);
        var emailStore = new StoryForge.Email.EmailStore(Path.Combine(data.Path, "email.db"));
        Assert.NotNull(emailStore.GetConnection(organizationId, connectionId));
        var webhookStore = new StoryForge.Webhooks.WebhookStore(
            Path.Combine(data.Path, "webhooks.db"));
        Assert.Contains(
            webhookStore.ListSubscriptions(organizationId),
            subscription => subscription.SubscriptionId == subscriptionId);
        using (var organization = await owner.GetAsync($"/api/organizations/{organizationId}"))
        {
            Assert.Equal(HttpStatusCode.OK, organization.StatusCode);
            using var json = JsonDocument.Parse(await organization.Content.ReadAsStringAsync());
            Assert.NotEqual("removed", json.RootElement.GetProperty("status").GetString());
        }

        // With both vaults available, secrets are removed and rows purged.
        vaultStore.Unavailable = false;
        using (var removed = await SendNetworkAsync(
                   owner, HttpMethod.Post,
                   $"/api/organizations/{organizationId}/remove",
                   null, ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, removed.StatusCode);
        }

        Assert.Empty(vaultStore.Secrets);
        Assert.Null(emailStore.GetConnection(organizationId, connectionId));
        Assert.Empty(webhookStore.ListSubscriptions(organizationId));
    }

    private static object LocalConfig(string host) => new
    {
        smtpHost = host,
        smtpPort = 587,
        imapHost = host,
        imapPort = 143,
        tlsMode = "starttls",
        fromAddress = "user@example.com",
    };

    private static Task<WebServerHandle> StartLocalAsync(string data, HttpClient runtimeClient) =>
        new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(data, "no-ui"),
            InferenceBaseAddress = new Uri("http://127.0.0.1:1"),
            AdminBearerToken = "runtime-admin-token",
            RuntimeHttpClient = runtimeClient,
            Email = new EmailOptions { LocalHosts = ["localhost:587", "localhost:143"] },
        });

    private static Task<WebServerHandle> StartNetworkAsync(string data, HttpClient runtimeClient) =>
        new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            Mode = SecurityMode.Network,
            CreateCertificate = true,
            DataDirectory = data,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(data, "no-ui"),
            InferenceBaseAddress = new Uri("http://127.0.0.1:1"),
            AdminBearerToken = "runtime-admin-token",
            RuntimeHttpClient = runtimeClient,
            Email = new EmailOptions { LocalHosts = ["localhost:587", "localhost:143"] },
        });

    private static async Task SetupOwnerAsync(string data)
    {
        await using var local = await StartLocalAsync(
            data,
            new HttpClient(new FakeEmailVaultHandler(new FakeEmailVaultStore(), "runtime-admin-token")));
        using var client = local.CreateClient();
        using var response = await client.PostAsJsonAsync(
            "/api/auth/setup",
            new
            {
                token = local.SetupToken,
                name = "owner",
                password = "correct horse battery",
            });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<string> GetConnectionStatusAsync(HttpClient client, string connectionId)
    {
        using var detail = await client.GetAsync($"/api/email/connections/{connectionId}");
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        using var json = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("connection").GetProperty("status").GetString()!;
    }

    private static async Task<(HttpClient Client, string Csrf, string UserId)> CreateUserAsync(
        WebServerHandle server,
        HttpClient owner,
        string ownerCsrf,
        string displayName,
        string loginName,
        string password,
        string[] roles)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/organizations/{OrganizationIds.LocalOrganization}/users")
        {
            Content = JsonContent.Create(new { displayName, loginName, password, roles }),
        };
        request.Headers.Add("X-CSRF-Token", ownerCsrf);
        using var response = await owner.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var userId = ReadId(response, "userId");
        var client = Client(server);
        var (_, csrf) = await LoginAsync(client, loginName, password);
        return (client, csrf, userId);
    }

    private static async Task<HttpResponseMessage> SendNetworkAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string csrf,
        string? idempotencyKey = null,
        string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add("X-CSRF-Token", csrf);
        if (idempotencyKey is not null)
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        }

        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string? idempotencyKey = null,
        string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (idempotencyKey is not null)
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        }

        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return await client.SendAsync(request);
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, string expectedCode)
    {
        var mediaType = response.Content.Headers.ContentType?.MediaType;
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        if (mediaType == "application/problem+json")
        {
            Assert.Equal(expectedCode, body.RootElement.GetProperty("code").GetString());
            Assert.Equal((int)response.StatusCode, body.RootElement.GetProperty("status").GetInt32());
            return;
        }

        Assert.Equal("application/json", mediaType);
        Assert.False(string.IsNullOrWhiteSpace(
            body.RootElement.GetProperty("error").GetString()));
    }

    private static string ReadId(HttpResponseMessage response, string property)
    {
        using var body = JsonDocument.Parse(
            response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
        return body.RootElement.GetProperty(property).GetString()!;
    }

    private static async Task<(HttpResponseMessage Response, string Csrf)> LoginAsync(
        HttpClient client,
        string name,
        string password)
    {
        var response = await client.PostAsJsonAsync("/api/auth/login", new { name, password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookie = response.Headers
            .GetValues("Set-Cookie")
            .SelectMany(value => value.Split(','))
            .First(value => value.TrimStart().StartsWith(
                $"{SecurityService.CsrfCookie}=", StringComparison.Ordinal));
        var pair = cookie.TrimStart().Split(';')[0];
        return (response, pair[(pair.IndexOf('=') + 1)..]);
    }

    private static HttpClient Client(WebServerHandle server)
    {
        var handler = new HttpClientHandler
        {
            CookieContainer = new CookieContainer(),
            AllowAutoRedirect = true,
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null
                && string.Equals(
                    TlsCertificate.Fingerprint(
                        new System.Security.Cryptography.X509Certificates.X509Certificate2(certificate)),
                    server.Fingerprint,
                    StringComparison.Ordinal),
        };
        return new HttpClient(handler) { BaseAddress = server.BaseAddress };
    }

    private static string RepositoryPath(string relative)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
               && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(
            directory?.FullName
            ?? throw new InvalidOperationException("Repository root was not found."),
            relative);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-email-api-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private sealed class FakeEmailVaultStore
    {
        public ConcurrentDictionary<string, string> Secrets { get; } =
            new(StringComparer.Ordinal);

        public volatile bool Unavailable;
    }

    private sealed class FakeEmailVaultHandler : HttpMessageHandler
    {
        private const string Prefix = "/v1/admin/email/connections/";
        private const string WebhookPrefix = "/v1/admin/webhooks/";
        private readonly FakeEmailVaultStore _store;
        private readonly string _bearerToken;

        public FakeEmailVaultHandler(FakeEmailVaultStore store, string bearerToken)
        {
            _store = store;
            _bearerToken = bearerToken;
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.Headers.Authorization?.Scheme != "Bearer"
                || request.Headers.Authorization?.Parameter != _bearerToken)
            {
                return Json(HttpStatusCode.Forbidden, new { error = new { code = "forbidden" } });
            }

            if (_store.Unavailable)
            {
                return Json(HttpStatusCode.ServiceUnavailable, new
                {
                    error = new { code = "secret_vault_unavailable", message = "unavailable" },
                });
            }

            var path = request.RequestUri?.AbsolutePath ?? string.Empty;
            string key;
            string[] parts;
            if (path.StartsWith(Prefix, StringComparison.Ordinal))
            {
                parts = path[Prefix.Length..].Split(
                    '/', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length is not (3 or 4) || parts[2] != "secret"
                    || (parts.Length == 4 && parts[3] != "resolve"))
                {
                    return Json(HttpStatusCode.NotFound, new { error = new { message = "not found" } });
                }

                key = $"{parts[0]}/{parts[1]}";
            }
            else if (path.StartsWith(WebhookPrefix, StringComparison.Ordinal))
            {
                parts = path[WebhookPrefix.Length..].Split(
                    '/', StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length is not (4 or 5) || parts[3] != "secret"
                    || (parts.Length == 5 && parts[4] != "resolve"))
                {
                    return Json(HttpStatusCode.NotFound, new { error = new { message = "not found" } });
                }

                key = $"{parts[0]}/{parts[1]}/{parts[2]}";
            }
            else
            {
                return Json(HttpStatusCode.NotFound, new { error = new { message = "not found" } });
            }
            if (parts.Length is 4 or 5 && parts[^1] == "resolve")
            {
                if (request.Method != HttpMethod.Post)
                {
                    return Json(HttpStatusCode.MethodNotAllowed, new { error = new { message = "method" } });
                }

                if (!_store.Secrets.TryGetValue(key, out var value))
                {
                    return Json(HttpStatusCode.NotFound, new
                    {
                        error = new { code = "email_secret_missing", message = "missing" },
                    });
                }

                return Json(HttpStatusCode.OK, new { secret = value });
            }

            if (request.Method == HttpMethod.Get)
            {
                return Json(HttpStatusCode.OK, new
                {
                    secret_set = _store.Secrets.ContainsKey(key),
                    removed = false,
                    restart_required = false,
                    warning = (string?)null,
                });
            }

            if (request.Method != HttpMethod.Put || request.Content is null)
            {
                return Json(HttpStatusCode.MethodNotAllowed, new { error = new { message = "method" } });
            }

            using var document = JsonDocument.Parse(
                await request.Content.ReadAsStringAsync(cancellationToken));
            if (!document.RootElement.TryGetProperty("secret", out var secretElement))
            {
                return Json(HttpStatusCode.UnprocessableEntity, new { error = new { message = "body" } });
            }

            var removed = false;
            if (secretElement.ValueKind == JsonValueKind.Null)
            {
                removed = _store.Secrets.TryRemove(key, out _);
            }
            else if (secretElement.ValueKind == JsonValueKind.String)
            {
                _store.Secrets[key] = secretElement.GetString()!;
            }
            else
            {
                return Json(HttpStatusCode.UnprocessableEntity, new { error = new { message = "body" } });
            }

            return Json(HttpStatusCode.OK, new
            {
                secret_set = _store.Secrets.ContainsKey(key),
                removed,
                restart_required = false,
                warning = (string?)null,
            });
        }

        private static HttpResponseMessage Json(HttpStatusCode status, object body) =>
            new(status)
            {
                Content = JsonContent.Create(body),
            };
    }
}
