using CronusFlow.Data;
using CronusFlow.Platform;
using CronusFlow.Platform.Data;

namespace CronusFlow.Tests;

internal sealed class PlatformTestClock : IPlatformClock
{
    public PlatformTestClock(DateTimeOffset utcNow)
    {
        UtcNow = utcNow;
    }

    public DateTimeOffset UtcNow { get; set; }

    public void Advance(TimeSpan duration) => UtcNow = UtcNow.Add(duration);
}

internal sealed class FakeOrganizationProvisioningPort : IOrganizationProvisioningPort
{
    public Dictionary<string, OrganizationProvisioningResult> Organizations { get; } = new(StringComparer.Ordinal);

    public List<OrganizationProvisioningRequest> Requests { get; } = [];

    public int Calls { get; private set; }

    public int? ThrowAfterCreateOnCall { get; set; }

    public bool AlwaysThrow { get; set; }

    public Task<OrganizationProvisioningResult> EnsureOrganizationAsync(
        OrganizationProvisioningRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Calls += 1;
        if (AlwaysThrow)
        {
            throw new PlatformConflictException("Organization provisioning is unavailable.", "organization_unavailable");
        }

        if (Organizations.TryGetValue(request.OrganizationId, out var existing))
        {
            return Task.FromResult(existing with { Created = false });
        }

        var result = new OrganizationProvisioningResult(request.OrganizationId, request.DisplayName, Created: true);
        Organizations.Add(request.OrganizationId, result);
        Requests.Add(request);
        if (ThrowAfterCreateOnCall == Calls)
        {
            throw new InvalidOperationException("Simulated crash after organization creation.");
        }

        return Task.FromResult(result);
    }
}

internal sealed class PlatformTestFixture : IDisposable
{
    private readonly SqliteTestDatabase _database;
    private bool _disposed;

    public PlatformTestFixture(IOrganizationProvisioningPort? organizationPort = null, DateTimeOffset? start = null)
    {
        _database = new SqliteTestDatabase("cronusflow-platform");
        Clock = new PlatformTestClock(start ?? new DateTimeOffset(2027, 1, 2, 0, 0, 0, TimeSpan.Zero));
        OrganizationPort = organizationPort as FakeOrganizationProvisioningPort ?? new FakeOrganizationProvisioningPort();
        Plane = new PlatformControlPlane(DatabasePath, OrganizationPort, Clock);
    }

    public SqliteTestDatabase Database => _database;

    public string DataDirectory => _database.DataDirectory;

    public string DatabasePath => PlatformModuleDatabase.ResolveDatabasePath(_database.DataDirectory);

    public PlatformTestClock Clock { get; }

    public FakeOrganizationProvisioningPort OrganizationPort { get; }

    public PlatformControlPlane Plane { get; }

    public PlatformStore Store => Plane.Store;

    public PlatformAdminApi Admin => Plane.Admin;

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        var result = await _database.InitializeAsync(PlatformModuleDatabase.CreateDescriptor(), cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        Assert.Equal(CronusFlowSchemaInitializationKind.Created, Assert.Single(result).Kind);
    }

    public async Task<PlatformOperatorRecord> BootstrapOwnerAsync(CancellationToken cancellationToken = default)
    {
        await InitializeAsync(cancellationToken).ConfigureAwait(false);
        return await Admin.BootstrapOperatorAsync(
            new BootstrapOperatorRequest(
                "op_owner",
                "https://idp.example/operators",
                "owner-subject",
                "Platform Owner",
                "owner@example.com"),
            cancellationToken).ConfigureAwait(false);
    }

    public async Task<(CustomerAccountRecord Account, AccountMemberRecord Member, PlatformActor OperatorActor)> CreateAccountAsync(
        string accountId = "acc_demo",
        string slug = "demo-account",
        CancellationToken cancellationToken = default)
    {
        await BootstrapOwnerAsync(cancellationToken).ConfigureAwait(false);
        var actor = PlatformOperator("op_owner");
        var account = await Admin.CreateAccountAsync(
            new CreateCustomerAccountRequest(
                actor,
                accountId,
                "Demo Account",
                "Demo Account Ltd",
                slug,
                IsolationTiers.Pooled,
                "us-east-1",
                "billing@example.com"),
            cancellationToken).ConfigureAwait(false);
        var member = await Admin.AddAccountMemberAsync(
            new AddAccountMemberRequest(actor, accountId, "amem_owner", "user_owner"),
            cancellationToken).ConfigureAwait(false);
        member = await Admin.AcceptAccountMembershipAsync(
            new AcceptAccountMembershipRequest(actor, accountId, "amem_owner"),
            cancellationToken).ConfigureAwait(false);
        return (account, member, actor);
    }

    public async Task<(AccountMemberRecord Member, AccountRoleAssignmentRecord Role)> AddActiveOwnerAsync(
        string accountId,
        string memberId,
        string userId,
        CancellationToken cancellationToken = default)
    {
        var actor = PlatformOperator("op_owner");
        var member = await Admin.AddAccountMemberAsync(
            new AddAccountMemberRequest(actor, accountId, memberId, userId),
            cancellationToken).ConfigureAwait(false);
        member = await Admin.AcceptAccountMembershipAsync(
            new AcceptAccountMembershipRequest(actor, accountId, memberId),
            cancellationToken).ConfigureAwait(false);
        var role = await Admin.GrantAccountRoleAsync(
            new GrantAccountRoleRequest(actor, accountId, memberId, AccountRoles.AccountOwner),
            cancellationToken).ConfigureAwait(false);
        return (member, role);
    }

    public static PlatformActor PlatformOperator(string operatorId) => PlatformActor.Operator(operatorId);

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _database.Dispose();
    }
}
