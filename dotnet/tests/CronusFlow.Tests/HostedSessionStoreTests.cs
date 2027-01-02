using CronusFlow.Identity;
using Microsoft.Data.Sqlite;

namespace CronusFlow.Tests;

public sealed class HostedSessionStoreTests
{
    private static readonly DateTimeOffset Start = new(2027, 1, 2, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Initialize_creates_schema_idempotently_and_fails_closed_on_unknown_version()
    {
        using var temp = new SessionTestDirectory();
        var clock = new PlatformTestClock(Start);
        var store = new HostedSessionStore(temp.DatabasePath, clock);

        await store.InitializeAsync(CancellationToken.None);
        await store.InitializeAsync(CancellationToken.None);

        await using (var connection = new SqliteConnection($"Data Source={temp.DatabasePath};Pooling=False"))
        {
            await connection.OpenAsync(CancellationToken.None);
            await using var command = connection.CreateCommand();
            command.CommandText = "SELECT version FROM hosted_session_schema WHERE id = 1;";
            Assert.Equal(1L, await command.ExecuteScalarAsync(CancellationToken.None));

            command.CommandText = "UPDATE hosted_session_schema SET version = 99 WHERE id = 1;";
            Assert.Equal(1, await command.ExecuteNonQueryAsync(CancellationToken.None));
        }

        var error = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            store.InitializeAsync(CancellationToken.None));
        Assert.Equal(HostedIdentityErrorCodes.InvalidConfiguration, error.Code);
    }

    [Fact]
    public async Task Create_get_csrf_and_expiry_work()
    {
        using var temp = new SessionTestDirectory();
        var clock = new PlatformTestClock(Start);
        var store = await CreateStoreAsync(temp.DatabasePath, clock);

        var created = await store.CreateAsync(
            new CreateHostedSessionRequest
            {
                Plane = IdentityPlanes.Customer,
                Issuer = "https://idp.example/customers",
                Subject = "subject-1",
                UserId = "user_1",
                Email = "user@example.com",
                EmailVerified = true,
                DisplayName = "Customer User",
                MfaVerified = true,
                AuthTime = Start.AddMinutes(-1),
                Lifetime = TimeSpan.FromHours(1),
            },
            CancellationToken.None);

        Assert.NotEmpty(created.SessionToken);
        Assert.NotEmpty(created.CsrfToken);
        Assert.NotEqual(created.SessionToken, created.CsrfToken);
        Assert.Equal(0, created.Session.RotationCount);
        Assert.Equal(IdentityPlanes.Customer, created.Session.Plane);

        var loaded = await store.GetByTokenAsync(created.SessionToken, CancellationToken.None);
        Assert.NotNull(loaded);
        Assert.Equal(created.Session.SessionId, loaded.SessionId);
        Assert.Equal("user_1", loaded.UserId);
        Assert.True(loaded.EmailVerified);
        Assert.True(loaded.MfaVerified);
        Assert.Equal(Start.AddMinutes(-1), loaded.AuthTime);
        Assert.True(await store.ValidateCsrfAsync(
            created.SessionToken,
            created.CsrfToken,
            CancellationToken.None));
        Assert.False(await store.ValidateCsrfAsync(
            created.SessionToken,
            "wrong",
            CancellationToken.None));

        clock.Advance(TimeSpan.FromHours(1));
        Assert.Null(await store.GetByTokenAsync(created.SessionToken, CancellationToken.None));
        Assert.False(await store.ValidateCsrfAsync(
            created.SessionToken,
            created.CsrfToken,
            CancellationToken.None));
        Assert.Empty(await store.ListActiveAsync(
            IdentityPlanes.Customer,
            "user_1",
            CancellationToken.None));
    }

    [Fact]
    public async Task Rotation_invalidates_old_token_and_csrf_and_preserves_identity()
    {
        using var temp = new SessionTestDirectory();
        var clock = new PlatformTestClock(Start);
        var store = await CreateStoreAsync(temp.DatabasePath, clock);
        var created = await CreateCustomerSessionAsync(store, "user_1", "subject-1");
        var originalExpiry = created.Session.ExpiresAt;

        var rotated = await store.RotateAsync(created.SessionToken, CancellationToken.None);

        Assert.NotEqual(created.SessionToken, rotated.SessionToken);
        Assert.NotEqual(created.CsrfToken, rotated.CsrfToken);
        Assert.Equal(1, rotated.Session.RotationCount);
        Assert.Equal(originalExpiry, rotated.Session.ExpiresAt);
        Assert.Equal(created.Session.Issuer, rotated.Session.Issuer);
        Assert.Equal(created.Session.Subject, rotated.Session.Subject);
        Assert.Equal(created.Session.Email, rotated.Session.Email);
        Assert.True(rotated.Session.EmailVerified);
        Assert.True(rotated.Session.MfaVerified);

        Assert.Null(await store.GetByTokenAsync(created.SessionToken, CancellationToken.None));
        Assert.False(await store.ValidateCsrfAsync(
            created.SessionToken,
            created.CsrfToken,
            CancellationToken.None));
        Assert.NotNull(await store.GetByTokenAsync(rotated.SessionToken, CancellationToken.None));
        Assert.True(await store.ValidateCsrfAsync(
            rotated.SessionToken,
            rotated.CsrfToken,
            CancellationToken.None));
        Assert.False(await store.ValidateCsrfAsync(
            rotated.SessionToken,
            created.CsrfToken,
            CancellationToken.None));

        var oldRotation = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            store.RotateAsync(created.SessionToken, CancellationToken.None));
        Assert.Equal(HostedIdentityErrorCodes.SessionInvalid, oldRotation.Code);

        var second = await store.RotateAsync(rotated.SessionToken, CancellationToken.None);
        Assert.Equal(2, second.Session.RotationCount);
        Assert.Null(await store.GetByTokenAsync(rotated.SessionToken, CancellationToken.None));
        Assert.NotNull(await store.GetByTokenAsync(second.SessionToken, CancellationToken.None));
    }

    [Fact]
    public async Task Csrf_is_bound_to_one_session()
    {
        using var temp = new SessionTestDirectory();
        var clock = new PlatformTestClock(Start);
        var store = await CreateStoreAsync(temp.DatabasePath, clock);
        var first = await CreateCustomerSessionAsync(store, "user_1", "subject-1");
        var second = await CreateCustomerSessionAsync(store, "user_2", "subject-2");

        Assert.False(await store.ValidateCsrfAsync(
            first.SessionToken,
            second.CsrfToken,
            CancellationToken.None));
        Assert.True(await store.ValidateCsrfAsync(
            second.SessionToken,
            second.CsrfToken,
            CancellationToken.None));
    }

    [Fact]
    public async Task Revoke_logout_by_id_and_revoke_all_are_immediate()
    {
        using var temp = new SessionTestDirectory();
        var clock = new PlatformTestClock(Start);
        var store = await CreateStoreAsync(temp.DatabasePath, clock);
        var first = await CreateCustomerSessionAsync(store, "user_1", "subject-1");
        var second = await CreateCustomerSessionAsync(store, "user_1", "subject-1");
        var operatorSession = await store.CreateAsync(
            new CreateHostedSessionRequest
            {
                Plane = IdentityPlanes.Operator,
                Issuer = "https://idp.example/operators",
                Subject = "operator-1",
                UserId = "op_1",
                Email = "operator@example.com",
                EmailVerified = true,
                DisplayName = "Operator",
                MfaVerified = true,
            },
            CancellationToken.None);

        Assert.True(await store.RevokeAsync(first.SessionToken, CancellationToken.None));
        Assert.False(await store.RevokeAsync(first.SessionToken, CancellationToken.None));
        Assert.Null(await store.GetByTokenAsync(first.SessionToken, CancellationToken.None));
        var revoked = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            store.RotateAsync(first.SessionToken, CancellationToken.None));
        Assert.Equal(HostedIdentityErrorCodes.SessionRevoked, revoked.Code);

        Assert.True(await store.RevokeByIdAsync(second.Session.SessionId, CancellationToken.None));
        Assert.False(await store.RevokeByIdAsync(second.Session.SessionId, CancellationToken.None));
        Assert.Null(await store.GetByTokenAsync(second.SessionToken, CancellationToken.None));

        var third = await CreateCustomerSessionAsync(store, "user_1", "subject-1");
        Assert.Equal(1, await store.RevokeAllForPrincipalAsync(
            IdentityPlanes.Customer,
            "user_1",
            CancellationToken.None));
        Assert.Null(await store.GetByTokenAsync(third.SessionToken, CancellationToken.None));
        Assert.NotNull(await store.GetByTokenAsync(operatorSession.SessionToken, CancellationToken.None));
        Assert.Single(await store.ListActiveAsync(
            IdentityPlanes.Operator,
            "op_1",
            CancellationToken.None));
        Assert.Empty(await store.ListActiveAsync(
            IdentityPlanes.Customer,
            "user_1",
            CancellationToken.None));
    }

    [Fact]
    public async Task Two_store_instances_share_rotation_and_revocation()
    {
        using var temp = new SessionTestDirectory();
        var clock = new PlatformTestClock(Start);
        var hostA = await CreateStoreAsync(temp.DatabasePath, clock);
        var hostB = await CreateStoreAsync(temp.DatabasePath, clock);

        var created = await CreateCustomerSessionAsync(hostA, "user_shared", "subject-shared");
        var fromB = await hostB.GetByTokenAsync(created.SessionToken, CancellationToken.None);
        Assert.NotNull(fromB);
        Assert.Equal(created.Session.SessionId, fromB.SessionId);

        var rotated = await hostB.RotateAsync(created.SessionToken, CancellationToken.None);
        Assert.Null(await hostA.GetByTokenAsync(created.SessionToken, CancellationToken.None));
        Assert.NotNull(await hostA.GetByTokenAsync(rotated.SessionToken, CancellationToken.None));
        Assert.True(await hostA.ValidateCsrfAsync(
            rotated.SessionToken,
            rotated.CsrfToken,
            CancellationToken.None));

        Assert.True(await hostA.RevokeAsync(rotated.SessionToken, CancellationToken.None));
        Assert.Null(await hostB.GetByTokenAsync(rotated.SessionToken, CancellationToken.None));
    }

    [Fact]
    public async Task Concurrent_rotation_has_exactly_one_winner()
    {
        using var temp = new SessionTestDirectory();
        var clock = new PlatformTestClock(Start);
        var hostA = await CreateStoreAsync(temp.DatabasePath, clock);
        var hostB = await CreateStoreAsync(temp.DatabasePath, clock);
        var created = await CreateCustomerSessionAsync(hostA, "user_race", "subject-race");

        var rotateA = hostA.RotateAsync(created.SessionToken, CancellationToken.None);
        var rotateB = hostB.RotateAsync(created.SessionToken, CancellationToken.None);
        try
        {
            await Task.WhenAll(rotateA, rotateB);
        }
        catch (HostedIdentityException)
        {
            // Exactly one caller is expected to fail.
        }

        var results = new[] { rotateA, rotateB }
            .Where(task => task.Status == TaskStatus.RanToCompletion)
            .Select(task => task.Result)
            .ToArray();
        Assert.Single(results);
        Assert.NotNull(await hostA.GetByTokenAsync(results[0].SessionToken, CancellationToken.None));
        Assert.Null(await hostA.GetByTokenAsync(created.SessionToken, CancellationToken.None));

        var failures = new[] { rotateA, rotateB }
            .Where(task => task.IsFaulted)
            .ToArray();
        if (failures.Length == 1)
        {
            var error = await Assert.ThrowsAsync<HostedIdentityException>(() => failures[0]);
            Assert.Equal(HostedIdentityErrorCodes.SessionInvalid, error.Code);
        }
    }

    [Fact]
    public async Task Validation_is_fail_closed_for_bad_input_and_uninitialized_store()
    {
        using var temp = new SessionTestDirectory();
        var clock = new PlatformTestClock(Start);
        var store = new HostedSessionStore(temp.DatabasePath, clock);

        Assert.Null(await store.GetByTokenAsync(" ", CancellationToken.None));
        Assert.False(await store.ValidateCsrfAsync("", "", CancellationToken.None));
        Assert.False(await store.RevokeAsync("missing", CancellationToken.None));
        var notInitialized = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            store.CreateAsync(
                new CreateHostedSessionRequest
                {
                    Plane = IdentityPlanes.Customer,
                    Issuer = "https://idp.example/customers",
                    Subject = "subject-1",
                    UserId = "user_1",
                    Email = "user@example.com",
                    EmailVerified = true,
                    DisplayName = "User",
                    MfaVerified = false,
                },
                CancellationToken.None));
        Assert.Equal(HostedIdentityErrorCodes.InvalidConfiguration, notInitialized.Code);

        await store.InitializeAsync(CancellationToken.None);
        var invalid = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            store.CreateAsync(
                new CreateHostedSessionRequest
                {
                    Plane = "unknown",
                    Issuer = "https://idp.example/customers",
                    Subject = "subject-1",
                    UserId = "user_1",
                    Email = "user@example.com",
                    EmailVerified = true,
                    DisplayName = "User",
                    MfaVerified = false,
                },
                CancellationToken.None));
        Assert.Equal(HostedIdentityErrorCodes.InvalidConfiguration, invalid.Code);
        var missingRotation = await Assert.ThrowsAsync<HostedIdentityException>(() =>
            store.RotateAsync("missing", CancellationToken.None));
        Assert.Equal(HostedIdentityErrorCodes.SessionInvalid, missingRotation.Code);
    }

    private static async Task<HostedSessionStore> CreateStoreAsync(
        string databasePath,
        PlatformTestClock clock)
    {
        var store = new HostedSessionStore(databasePath, clock);
        await store.InitializeAsync(CancellationToken.None);
        return store;
    }

    private static Task<HostedSessionTokens> CreateCustomerSessionAsync(
        IHostedSessionStore store,
        string userId,
        string subject) =>
        store.CreateAsync(
            new CreateHostedSessionRequest
            {
                Plane = IdentityPlanes.Customer,
                Issuer = "https://idp.example/customers",
                Subject = subject,
                UserId = userId,
                Email = $"{userId}@example.com",
                EmailVerified = true,
                DisplayName = $"User {userId}",
                MfaVerified = true,
                AuthTime = Start,
                Lifetime = TimeSpan.FromHours(12),
            },
            CancellationToken.None);

    private sealed class SessionTestDirectory : IDisposable
    {
        public SessionTestDirectory()
        {
            DirectoryPath = Path.Combine(
                Path.GetTempPath(),
                "cronusflow-identity-tests",
                Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(DirectoryPath);
            DatabasePath = Path.Combine(DirectoryPath, "sessions.db");
        }

        public string DirectoryPath { get; }

        public string DatabasePath { get; }

        public void Dispose()
        {
            try
            {
                Directory.Delete(DirectoryPath, recursive: true);
            }
            catch (IOException)
            {
                // Best-effort test cleanup.
            }
            catch (UnauthorizedAccessException)
            {
                // Best-effort test cleanup.
            }
        }
    }
}
