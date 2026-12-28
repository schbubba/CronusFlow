using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Web.Email;
using StoryForge.Email;

namespace StoryForge.Tests;

public sealed class EmailFoundationTests
{
    private const string OrganizationId = "org_email_foundation";

    [Fact]
    public void Store_persists_connections_grants_versions_and_restore_state()
    {
        var directory = Path.Combine(
            Path.GetTempPath(), "storyforge-email-foundation-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "email.db");
            var store = new EmailStore(path);
            Assert.Equal(EmailLimits.SchemaVersion, store.SchemaVersion);
            var now = DateTimeOffset.UtcNow;
            var config = Config();
            var connectionId = EmailIds.NewConnectionId();
            var record = store.CreateConnection(new EmailConnectionRecord(
                OrganizationId, connectionId, "Support", EmailProviderKinds.LocalSmtpImap,
                EmailConnectionStatuses.Pending, config,
                EmailSecretReferences.ForConnection(OrganizationId, connectionId),
                "[]", "[]", null, 1, null, null, null, now, now, null));
            Assert.Throws<EmailValidationException>(() => store.CreateConnection(new EmailConnectionRecord(
                OrganizationId, EmailIds.NewConnectionId(), "Bad ref", EmailProviderKinds.LocalSmtpImap,
                EmailConnectionStatuses.Pending, config,
                "vault://email/other/emc_x", "[]", "[]", null, 1, null, null, null, now, now, null)));
            var duplicateId = EmailIds.NewConnectionId();
            Assert.Throws<EmailConflictException>(() => store.CreateConnection(new EmailConnectionRecord(
                OrganizationId, duplicateId, "support", EmailProviderKinds.LocalSmtpImap,
                EmailConnectionStatuses.Pending, config,
                EmailSecretReferences.ForConnection(OrganizationId, duplicateId),
                "[]", "[]", null, 1, null, null, null, now, now, null)));

            var updated = store.UpdateConnection(
                OrganizationId,
                record.ConnectionId,
                new EmailConnectionUpdate("Support updated", EmailConnectionStatuses.Disabled, null),
                1,
                now.AddMinutes(1));
            Assert.Equal(2, updated.Version);
            Assert.Equal(EmailConnectionStatuses.Disabled, updated.Status);
            Assert.Throws<EmailVersionConflictException>(() => store.UpdateConnection(
                OrganizationId,
                record.ConnectionId,
                new EmailConnectionUpdate("Stale", null, null),
                1,
                now.AddMinutes(2)));

            var grant = store.SetGrant(
                OrganizationId,
                record.ConnectionId,
                "project_1",
                ["send", "draft"],
                null,
                now.AddMinutes(2));
            Assert.Equal(["draft", "send"], grant.Operations);
            Assert.Equal(EmailGrantStatuses.Active, grant.Status);
            Assert.Equal(1, grant.Version);
            Assert.Throws<EmailValidationException>(() => store.SetGrant(
                OrganizationId, record.ConnectionId, "project_1", ["archive"], null, now));
            Assert.Throws<EmailValidationException>(() => store.SetGrant(
                OrganizationId, record.ConnectionId, "project_1", ["send", "send"], null, now));
            var grant2 = store.SetGrant(
                OrganizationId,
                record.ConnectionId,
                "project_1",
                ["inbound"],
                grant.Version,
                now.AddMinutes(3));
            Assert.Equal(2, grant2.Version);
            Assert.Equal(["inbound"], grant2.Operations);
            Assert.Throws<EmailVersionConflictException>(() => store.SetGrant(
                OrganizationId,
                record.ConnectionId,
                "project_1",
                ["draft"],
                grant.Version,
                now.AddMinutes(4)));

            var fingerprint = new string('a', 64);
            var idempotency = new EmailIdempotencyRecord(
                OrganizationId, "POST /api/email/connections", "key-1", fingerprint,
                201, "application/json", "/api/email/connections/" + record.ConnectionId,
                "{}", record.ConnectionId, now);
            store.SaveIdempotency(idempotency);
            Assert.True(store.TryGetIdempotency(
                OrganizationId, "POST /api/email/connections", "key-1", out var stored));
            Assert.Equal(fingerprint, stored.RequestFingerprint);
            Assert.False(store.TryGetIdempotency(
                "org_other", "POST /api/email/connections", "key-1", out _));

            var revoked = store.RevokeConnection(
                OrganizationId, record.ConnectionId, updated.Version, now.AddMinutes(5));
            Assert.Equal(EmailConnectionStatuses.Revoked, revoked.Status);
            Assert.NotNull(revoked.RevokedAt);
            Assert.Throws<EmailValidationException>(() => store.SetGrant(
                OrganizationId, record.ConnectionId, "project_2", ["draft"], null, now));

            // Restore disables non-revoked rows and keeps revoked rows revoked.
            var otherId = EmailIds.NewConnectionId();
            var other = store.CreateConnection(new EmailConnectionRecord(
                OrganizationId, otherId, "Other", EmailProviderKinds.Gmail,
                EmailConnectionStatuses.Pending, "{}",
                EmailSecretReferences.ForConnection(OrganizationId, otherId),
                "[]", "[]", "person@example.com",
                1, null, null, null, now, now, null));
            var disabled = store.DisableAllForRestore(now.AddMinutes(6));
            Assert.Equal(1, disabled);
            Assert.Equal(
                EmailConnectionStatuses.Revoked,
                store.GetConnection(OrganizationId, record.ConnectionId)!.Status);
            var restoredOther = store.GetConnection(OrganizationId, other.ConnectionId)!;
            Assert.Equal(EmailConnectionStatuses.Disabled, restoredOther.Status);
            Assert.Null(restoredOther.VerifiedAt);
            Assert.Equal(2, restoredOther.Version);

            var purged = store.PurgeOrganization(OrganizationId);
            Assert.True(purged > 0);
            Assert.Empty(store.ListConnections(OrganizationId));
            Assert.False(store.TryGetIdempotency(
                OrganizationId, "POST /api/email/connections", "key-1", out _));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Store_demotes_active_connection_on_config_change_and_clears_verification_on_disable()
    {
        var directory = Path.Combine(
            Path.GetTempPath(), "storyforge-email-verification-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "email.db");
            var store = new EmailStore(path);
            var now = DateTimeOffset.UtcNow;
            var connectionId = EmailIds.NewConnectionId();
            store.CreateConnection(new EmailConnectionRecord(
                OrganizationId, connectionId, "Verified", EmailProviderKinds.LocalSmtpImap,
                EmailConnectionStatuses.Pending, Config(),
                EmailSecretReferences.ForConnection(OrganizationId, connectionId),
                "[]", "[]", null, 1, null, null, null, now, now, null));

            using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                connection.Open();
                using var verify = connection.CreateCommand();
                verify.CommandText = """
                    UPDATE email_connections
                    SET status = 'active', verified_at = $verified, last_verified_at = $verified
                    WHERE organization_id = $org AND connection_id = $connection;
                    """;
                verify.Parameters.AddWithValue("$verified", now.ToString("O"));
                verify.Parameters.AddWithValue("$org", OrganizationId);
                verify.Parameters.AddWithValue("$connection", connectionId);
                verify.ExecuteNonQuery();
            }

            var implicitConfig = EmailValidation.CanonicalConfigJson(
                EmailProviderKinds.LocalSmtpImap,
                JsonDocument.Parse("""
                    {"smtpHost":"localhost","smtpPort":465,"imapHost":"localhost","imapPort":993,
                     "tlsMode":"implicit","fromAddress":"user@example.com"}
                    """).RootElement.Clone());
            var changed = store.UpdateConnection(
                OrganizationId,
                connectionId,
                new EmailConnectionUpdate(null, null, implicitConfig),
                1,
                now.AddMinutes(1));
            Assert.Equal(EmailConnectionStatuses.Pending, changed.Status);
            Assert.Null(changed.VerifiedAt);
            Assert.Null(changed.LastVerifiedAt);
            Assert.Equal(2, changed.Version);

            using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                connection.Open();
                using var verify = connection.CreateCommand();
                verify.CommandText = """
                    UPDATE email_connections
                    SET status = 'active', verified_at = $verified, last_verified_at = $verified
                    WHERE organization_id = $org AND connection_id = $connection;
                    """;
                verify.Parameters.AddWithValue("$verified", now.ToString("O"));
                verify.Parameters.AddWithValue("$org", OrganizationId);
                verify.Parameters.AddWithValue("$connection", connectionId);
                verify.ExecuteNonQuery();
            }

            var disabled = store.UpdateConnection(
                OrganizationId,
                connectionId,
                new EmailConnectionUpdate(null, EmailConnectionStatuses.Disabled, null),
                2,
                now.AddMinutes(2));
            Assert.Equal(EmailConnectionStatuses.Disabled, disabled.Status);
            Assert.Null(disabled.VerifiedAt);
            Assert.Null(disabled.LastVerifiedAt);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Store_expires_idempotency_records_rejects_overwrite_and_rejects_newer_schema()
    {
        var directory = Path.Combine(
            Path.GetTempPath(), "storyforge-email-idempotency-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "email.db");
            var store = new EmailStore(path);
            var now = DateTimeOffset.UtcNow;
            var fingerprint = new string('a', 64);
            store.SaveIdempotency(new EmailIdempotencyRecord(
                OrganizationId, "POST /api/email/connections", "expired-key", fingerprint,
                201, "application/json", null, "{}", null,
                now.AddHours(-(EmailLimits.IdempotencyRetentionHours + 1))));
            Assert.False(store.TryGetIdempotency(
                OrganizationId, "POST /api/email/connections", "expired-key", out _, now));

            var fresh = new EmailIdempotencyRecord(
                OrganizationId, "POST /api/email/connections", "fresh-key", fingerprint,
                201, "application/json", null, "{}", null, now);
            store.SaveIdempotency(fresh);
            Assert.Throws<EmailConflictException>(() => store.SaveIdempotency(
                fresh with { RequestFingerprint = new string('b', 64) }));
            Assert.True(store.TryGetIdempotency(
                OrganizationId, "POST /api/email/connections", "fresh-key", out var stored, now));
            Assert.Equal(fingerprint, stored.RequestFingerprint);

            store.SaveIdempotency(new EmailIdempotencyRecord(
                OrganizationId, "POST /api/email/connections", "older-key", fingerprint,
                201, "application/json", null, "{}", null, now.AddHours(-25)));
            Assert.Equal(1, store.PurgeIdempotencyBefore(OrganizationId, now.AddHours(-24)));
            Assert.False(store.TryGetIdempotency(
                OrganizationId, "POST /api/email/connections", "older-key", out _, now));
            Assert.True(store.TryGetIdempotency(
                OrganizationId, "POST /api/email/connections", "fresh-key", out _, now));
            Assert.Equal(0, store.PurgeAllIdempotencyBefore(now.AddHours(-24)));

            using (var connection = new SqliteConnection($"Data Source={path};Pooling=False"))
            {
                connection.Open();
                using var future = connection.CreateCommand();
                future.CommandText = """
                    INSERT INTO schema_migrations (version, name, applied_at)
                    VALUES (99, 'future_schema', $applied);
                    """;
                future.Parameters.AddWithValue("$applied", now.ToString("O"));
                future.ExecuteNonQuery();
            }

            var error = Assert.Throws<EmailSchemaVersionException>(() => new EmailStore(path));
            Assert.Contains("99", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            Directory.Delete(directory, recursive: true);
        }
    }

    [Fact]
    public void Options_default_off_and_local_hosts_are_exact_allowlisted()
    {
        var options = new EmailOptions();
        Assert.False(options.IsProviderEnabled(EmailProviderKinds.LocalSmtpImap));
        Assert.False(options.IsProviderEnabled(EmailProviderKinds.Gmail));
        Assert.False(options.IsProviderEnabled(EmailProviderKinds.MicrosoftGraph));
        Assert.Throws<EmailValidationException>(() =>
            options.ValidateConnectionConfig(EmailProviderKinds.LocalSmtpImap, Config()));

        var enabled = new EmailOptions { LocalHosts = ["localhost:587", "localhost:143"] }.Validate();
        Assert.True(enabled.IsProviderConfigured(EmailProviderKinds.LocalSmtpImap));
        enabled.ValidateConnectionConfig(EmailProviderKinds.LocalSmtpImap, Config());
        Assert.Throws<EmailValidationException>(() => enabled.ValidateConnectionConfig(
            EmailProviderKinds.LocalSmtpImap,
            EmailValidation.CanonicalConfigJson(
                EmailProviderKinds.LocalSmtpImap,
                JsonDocument.Parse("""
                    {"smtpHost":"127.0.0.1","smtpPort":587,"imapHost":"localhost","imapPort":143,
                     "tlsMode":"starttls","fromAddress":"user@example.com"}
                    """).RootElement.Clone())));
        Assert.ThrowsAny<Exception>(() => new EmailOptions { LocalHosts = ["*:587"] }.Validate());
        Assert.ThrowsAny<Exception>(() => new EmailOptions { LocalHosts = ["localhost:25"] }.Validate());
        Assert.Throws<EmailValidationException>(() => enabled.ValidateConnectionConfig(
            EmailProviderKinds.LocalSmtpImap,
            EmailValidation.CanonicalConfigJson(
                EmailProviderKinds.LocalSmtpImap,
                JsonDocument.Parse("""
                    {"smtpHost":"localhost","smtpPort":25,"imapHost":"localhost","imapPort":143,
                     "tlsMode":"starttls","fromAddress":"user@example.com"}
                    """).RootElement.Clone())));
        Assert.Throws<EmailValidationException>(() => enabled.ValidateConnectionConfig(
            EmailProviderKinds.LocalSmtpImap,
            EmailValidation.CanonicalConfigJson(
                EmailProviderKinds.LocalSmtpImap,
                JsonDocument.Parse("""
                    {"smtpHost":"localhost","smtpPort":993,"imapHost":"localhost","imapPort":143,
                     "tlsMode":"implicit","fromAddress":"user@example.com"}
                    """).RootElement.Clone())));
        Assert.ThrowsAny<Exception>(() => new EmailOptions
        {
            Google = new EmailGoogleOptions { Enabled = true },
        }.Validate());
        Assert.False(new EmailOptions
        {
            Google = new EmailGoogleOptions
            {
                Enabled = true,
                ClientId = "id",
                RedirectUri = "https://host.example/oauth/callback",
            },
        }.IsProviderEnabled(EmailProviderKinds.MicrosoftGraph));
    }

    [Fact]
    public void OAuth_state_is_provider_user_org_bound_single_use_and_expiring()
    {
        var now = DateTimeOffset.UtcNow;
        var options = new EmailOptions
        {
            Google = new EmailGoogleOptions
            {
                Enabled = true,
                ClientId = "client-id",
                RedirectUri = "https://host.example/oauth/callback",
            },
            Microsoft = new EmailMicrosoftOptions
            {
                Enabled = true,
                ClientId = "ms-client",
                TenantId = "tenant",
                RedirectUri = "https://host.example/ms/callback",
            },
            LocalHosts = ["localhost:587", "localhost:143"],
        }.Validate();
        var store = new EmailOAuthStateStore();
        var issued = store.Issue(
            options,
            "gmail",
            "user_1",
            OrganizationId,
            "https://host.example/oauth/callback",
            "/email?tab=connections",
            now);
        Assert.NotEmpty(issued.State);
        Assert.NotEmpty(issued.CodeVerifier);
        Assert.Equal(
            EmailOAuthStateStore.CodeChallenge(issued.CodeVerifier),
            Convert.ToBase64String(
                    System.Security.Cryptography.SHA256.HashData(
                        System.Text.Encoding.ASCII.GetBytes(issued.CodeVerifier)))
                .TrimEnd('=').Replace('+', '-').Replace('/', '_'));
        Assert.False(store.TryConsume(
            issued.State, "microsoft_graph", "https://host.example/oauth/callback",
            "user_1", OrganizationId, now, out _));
        Assert.False(store.TryConsume(
            issued.State, "gmail", "https://host.example/oauth/callback",
            "user_1", OrganizationId, now, out _));

        var second = store.Issue(
            options, "gmail", "user_1", OrganizationId, null, null, now);
        Assert.True(store.TryConsume(
            second.State, "gmail", "https://host.example/oauth/callback",
            "user_1", OrganizationId, now.AddMinutes(1), out var consumed));
        Assert.Equal(second.CodeVerifier, consumed!.CodeVerifier);
        Assert.False(store.TryConsume(
            second.State, "gmail", "https://host.example/oauth/callback",
            "user_1", OrganizationId, now.AddMinutes(1), out _));

        var expired = store.Issue(
            options, "microsoft_graph", "user_2", OrganizationId, null, "/email", now);
        Assert.False(store.TryConsume(
            expired.State, "microsoft_graph", "https://host.example/ms/callback",
            "user_2", OrganizationId, now.AddMinutes(11), out _));

        Assert.Throws<EmailOAuthStateException>(() => store.Issue(
            options, "gmail", "user_1", OrganizationId, "https://evil.example/callback", null, now));
        Assert.Throws<EmailOAuthStateException>(() => store.Issue(
            options, "gmail", "user_1", OrganizationId, null, "https://evil.example/return", now));
        Assert.Throws<EmailValidationException>(() => store.Issue(
            options, "gmail", "bad/user", OrganizationId, null, null, now));
        Assert.Equal("/email", EmailOAuthStateStore.NormalizeReturnRoute(null));
        Assert.Null(EmailOAuthStateStore.NormalizeReturnRoute("//evil.example"));
        var pending = store.Issue(options, "gmail", "user_1", OrganizationId, null, null, now);
        Assert.Equal(1, store.ClearOrganization(OrganizationId));
        Assert.False(store.TryConsume(
            pending.State, "gmail", "https://host.example/oauth/callback",
            "user_1", OrganizationId, now, out _));
    }

    private static string Config() =>
        EmailValidation.CanonicalConfigJson(
            EmailProviderKinds.LocalSmtpImap,
            JsonDocument.Parse("""
                {"smtpHost":"localhost","smtpPort":587,"imapHost":"localhost","imapPort":143,
                 "tlsMode":"starttls","fromAddress":"user@example.com"}
                """).RootElement.Clone());
}
