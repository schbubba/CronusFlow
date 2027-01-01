using System.Text.Json;
using CronusFlow.App;
using CronusFlow.Platform;

namespace CronusFlow.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class PlatformCliTests
{
    [Fact]
    public async Task Platform_cli_bootstraps_manages_accounts_jobs_and_audit_without_self_hosted_data()
    {
        using var temp = new SqliteTestDatabase("cronusflow-platform-cli");
        var data = temp.DataDirectory;

        var bootstrap = await RunAsync(
            "platform", "bootstrap",
            "--id", "op_cli",
            "--issuer", "https://idp.example/operators",
            "--subject", "cli-owner",
            "--name", "CLI Owner",
            "--email", "cli-owner@example.com",
            "--data", data,
            "--json");
        Assert.Equal(0, bootstrap.ExitCode);
        using (var json = JsonDocument.Parse(bootstrap.Output))
        {
            Assert.Equal("op_cli", json.RootElement.GetProperty("operatorId").GetString());
            Assert.Equal("active", json.RootElement.GetProperty("status").GetString());
            Assert.True(json.RootElement.GetProperty("mfaRequired").GetBoolean());
        }

        var status = await RunAsync("platform", "status", "--data", data, "--json");
        Assert.Equal(0, status.ExitCode);
        using (var json = JsonDocument.Parse(status.Output))
        {
            Assert.Equal("platform", json.RootElement.GetProperty("module").GetString());
            Assert.Equal("1", json.RootElement.GetProperty("schemaVersion").GetString());
            Assert.True(json.RootElement.GetProperty("schemaReady").GetBoolean());
            Assert.Equal(1, json.RootElement.GetProperty("operatorCount").GetInt32());
            Assert.Equal("us-east-1", json.RootElement.GetProperty("defaultRegion").GetString());
            Assert.False(json.RootElement.GetProperty("sharedOrgLocalExposed").GetBoolean());
            Assert.False(json.RootElement.GetProperty("hostedTrafficEnabled").GetBoolean());
            Assert.False(json.RootElement.GetProperty("billingEnabled").GetBoolean());
        }

        var statusText = await RunAsync("platform", "status", "--data", data);
        Assert.Equal(0, statusText.ExitCode);
        Assert.Contains("module: platform", statusText.Output, StringComparison.Ordinal);
        Assert.Contains("sharedOrgLocalExposed: False", statusText.Output, StringComparison.Ordinal);

        var create = await RunAsync(
            "platform", "account", "create",
            "--operator", "op_cli",
            "--account", "acc_cli",
            "--name", "CLI Account",
            "--slug", "cli-account",
            "--region", "us-east-1",
            "--billing-email", "cli@example.com",
            "--data", data,
            "--json");
        Assert.Equal(0, create.ExitCode);
        using (var json = JsonDocument.Parse(create.Output))
        {
            Assert.Equal("acc_cli", json.RootElement.GetProperty("accountId").GetString());
            Assert.Equal("pending", json.RootElement.GetProperty("status").GetString());
        }

        Assert.Equal(0, (await RunAsync(
            "platform", "account", "add-member", "--operator", "op_cli", "--account", "acc_cli",
            "--member", "amem_cli", "--user", "user_cli", "--data", data)).ExitCode);
        Assert.Equal(0, (await RunAsync(
            "platform", "account", "accept-member", "--operator", "op_cli", "--account", "acc_cli",
            "--member", "amem_cli", "--data", data)).ExitCode);
        var grant = await RunAsync(
            "platform", "account", "grant-role", "--operator", "op_cli", "--account", "acc_cli",
            "--member", "amem_cli", "--role", "account_owner", "--data", data, "--json");
        Assert.Equal(0, grant.ExitCode);
        using (var json = JsonDocument.Parse(grant.Output))
        {
            Assert.Equal("account_owner", json.RootElement.GetProperty("role").GetString());
        }

        var link = await RunAsync(
            "platform", "account", "link-organization", "--operator", "op_cli", "--account", "acc_cli",
            "--organization", "org_cli", "--relationship", "primary", "--data", data, "--json");
        Assert.Equal(0, link.ExitCode);
        using (var json = JsonDocument.Parse(link.Output))
        {
            Assert.Equal("active", json.RootElement.GetProperty("status").GetString());
        }

        var accountList = await RunAsync(
            "platform", "account", "list", "--operator", "op_cli", "--data", data, "--json");
        Assert.Equal(0, accountList.ExitCode);
        using (var json = JsonDocument.Parse(accountList.Output))
        {
            Assert.Equal(1, json.RootElement.GetArrayLength());
        }

        var accountShow = await RunAsync(
            "platform", "account", "show", "--operator", "op_cli", "--account", "acc_cli", "--data", data, "--json");
        Assert.Equal(0, accountShow.ExitCode);
        using (var json = JsonDocument.Parse(accountShow.Output))
        {
            Assert.Equal("cli-account", json.RootElement.GetProperty("slug").GetString());
        }

        var enqueue = await RunAsync(
            "platform", "job", "enqueue-account",
            "--operator", "op_cli",
            "--idempotency", "idem-cli-001",
            "--account", "acc_cli_job",
            "--organization", "org_cli_job",
            "--organization-name", "CLI Organization",
            "--name", "CLI Job Account",
            "--slug", "cli-job-account",
            "--region", "us-east-1",
            "--billing-email", "cli-job@example.com",
            "--owner-user", "user_cli_job",
            "--data", data,
            "--json");
        Assert.Equal(0, enqueue.ExitCode);
        string jobId;
        using (var json = JsonDocument.Parse(enqueue.Output))
        {
            jobId = json.RootElement.GetProperty("jobId").GetString()!;
            Assert.Equal(ProvisioningJobStatuses.Pending, json.RootElement.GetProperty("status").GetString());
            Assert.Equal("acc_cli_job", json.RootElement.GetProperty("accountId").GetString());
        }

        var jobs = await RunAsync("platform", "job", "list", "--operator", "op_cli", "--data", data, "--json");
        Assert.Equal(0, jobs.ExitCode);
        using (var json = JsonDocument.Parse(jobs.Output))
        {
            Assert.Equal(1, json.RootElement.GetArrayLength());
        }

        var showJob = await RunAsync(
            "platform", "job", "show", "--operator", "op_cli", "--job", jobId, "--data", data, "--json");
        Assert.Equal(0, showJob.ExitCode);
        using (var json = JsonDocument.Parse(showJob.Output))
        {
            Assert.Equal(jobId, json.RootElement.GetProperty("jobId").GetString());
        }

        var lifecycle = await RunAsync(
            "platform", "lifecycle", "account", "--operator", "op_cli", "--account", "acc_cli",
            "--action", "activate_account", "--reason", "cli test", "--data", data, "--json");
        Assert.Equal(0, lifecycle.ExitCode);
        using (var json = JsonDocument.Parse(lifecycle.Output))
        {
            Assert.True(json.RootElement.GetProperty("changed").GetBoolean());
            Assert.Equal("active", json.RootElement.GetProperty("toStatus").GetString());
        }

        var suspend = await RunAsync(
            "platform", "lifecycle", "account", "--operator", "op_cli", "--account", "acc_cli",
            "--action", "suspend_account", "--data", data, "--json");
        Assert.Equal(0, suspend.ExitCode);

        var audit = await RunAsync("platform", "audit", "list", "--operator", "op_cli", "--data", data, "--json");
        Assert.Equal(0, audit.ExitCode);
        using (var json = JsonDocument.Parse(audit.Output))
        {
            var actions = json.RootElement.EnumerateArray()
                .Select(item => item.GetProperty("action").GetString())
                .ToArray();
            Assert.Contains("platform_operator.bootstrapped", actions);
            Assert.Contains("account.created", actions);
            Assert.Contains("provisioning_job.enqueued", actions);
            Assert.Contains(TenantLifecycleEventTypes.AccountActivated, actions);
            Assert.Contains(TenantLifecycleEventTypes.AccountSuspended, actions);
        }

        var denied = await RunAsync(
            "platform", "account", "create", "--operator", "not_an_operator", "--account", "acc_denied",
            "--name", "Denied", "--slug", "denied-cli", "--region", "us-east-1",
            "--billing-email", "denied@example.com", "--data", data);
        Assert.Equal(3, denied.ExitCode);
        Assert.Contains(PlatformErrorCodes.AccessDenied, denied.Error, StringComparison.Ordinal);

        Assert.True(File.Exists(Path.Combine(data, "platform.db")));
        Assert.False(File.Exists(Path.Combine(data, "app.db")));
        Assert.False(File.Exists(Path.Combine(data, "runs.db")));
        Assert.False(Directory.Exists(Path.Combine(data, "org_local")));
    }

    [Fact]
    public async Task Platform_cli_refuses_a_self_hosted_shared_data_directory()
    {
        using var temp = new SqliteTestDatabase("cronusflow-platform-cli-guard");
        Directory.CreateDirectory(Path.Combine(temp.DataDirectory, "org_local"));
        var result = await RunAsync("platform", "status", "--data", temp.DataDirectory, "--json");
        Assert.Equal(3, result.ExitCode);
        Assert.Contains(PlatformErrorCodes.HostedBoundary, result.Error, StringComparison.Ordinal);
        Assert.False(File.Exists(Path.Combine(temp.DataDirectory, "platform.db")));
    }

    [Fact]
    public async Task Platform_cli_runs_ownership_transfer_workflow()
    {
        using var temp = new SqliteTestDatabase("cronusflow-platform-cli-ownership");
        var data = temp.DataDirectory;
        Assert.Equal(0, (await RunAsync(
            "platform", "bootstrap", "--id", "op_cli", "--issuer", "https://idp.example/operators",
            "--subject", "cli-owner", "--name", "CLI Owner", "--email", "cli-owner@example.com",
            "--data", data)).ExitCode);
        Assert.Equal(0, (await RunAsync(
            "platform", "account", "create", "--operator", "op_cli", "--account", "acc_cli",
            "--name", "CLI Account", "--slug", "cli-account", "--region", "us-east-1",
            "--billing-email", "cli@example.com", "--data", data)).ExitCode);
        Assert.Equal(0, (await RunAsync(
            "platform", "account", "add-member", "--operator", "op_cli", "--account", "acc_cli",
            "--member", "amem_old", "--user", "user_old", "--data", data)).ExitCode);
        Assert.Equal(0, (await RunAsync(
            "platform", "account", "accept-member", "--operator", "op_cli", "--account", "acc_cli",
            "--member", "amem_old", "--data", data)).ExitCode);
        Assert.Equal(0, (await RunAsync(
            "platform", "account", "grant-role", "--operator", "op_cli", "--account", "acc_cli",
            "--member", "amem_old", "--role", "account_owner", "--data", data)).ExitCode);
        Assert.Equal(0, (await RunAsync(
            "platform", "account", "add-member", "--operator", "op_cli", "--account", "acc_cli",
            "--member", "amem_new", "--user", "user_new", "--data", data)).ExitCode);
        Assert.Equal(0, (await RunAsync(
            "platform", "account", "accept-member", "--operator", "op_cli", "--account", "acc_cli",
            "--member", "amem_new", "--data", data)).ExitCode);

        var request = await RunAsync(
            "platform", "ownership", "request", "--operator", "op_cli", "--transfer", "tr_cli",
            "--account", "acc_cli", "--kind", "account_owner", "--current-owner", "amem_old",
            "--proposed-user", "user_new", "--proposed-member", "amem_new", "--reason", "verified",
            "--data", data, "--json");
        Assert.Equal(0, request.ExitCode);
        Assert.Equal(0, (await RunAsync(
            "platform", "ownership", "consent", "--transfer", "tr_cli", "--kind", "current_owner",
            "--customer", "amem_old", "--data", data)).ExitCode);
        Assert.Equal(0, (await RunAsync(
            "platform", "ownership", "consent", "--transfer", "tr_cli", "--kind", "proposed_owner",
            "--customer", "amem_new", "--data", data)).ExitCode);
        Assert.Equal(0, (await RunAsync(
            "platform", "ownership", "approve", "--operator", "op_cli", "--transfer", "tr_cli",
            "--note", "verified", "--data", data)).ExitCode);
        var complete = await RunAsync(
            "platform", "ownership", "complete", "--operator", "op_cli", "--transfer", "tr_cli",
            "--data", data, "--json");
        Assert.Equal(0, complete.ExitCode);
        using (var json = JsonDocument.Parse(complete.Output))
        {
            Assert.Equal("completed", json.RootElement.GetProperty("status").GetString());
            Assert.Equal("amem_old", json.RootElement.GetProperty("currentOwnerMemberId").GetString());
        }

        var show = await RunAsync(
            "platform", "ownership", "show", "--operator", "op_cli", "--transfer", "tr_cli",
            "--data", data, "--json");
        Assert.Equal(0, show.ExitCode);
        using (var json = JsonDocument.Parse(show.Output))
        {
            Assert.Equal("completed", json.RootElement.GetProperty("status").GetString());
        }

        var list = await RunAsync(
            "platform", "ownership", "list", "--operator", "op_cli", "--account", "acc_cli",
            "--data", data, "--json");
        Assert.Equal(0, list.ExitCode);
        using (var json = JsonDocument.Parse(list.Output))
        {
            Assert.Contains(json.RootElement.EnumerateArray(), item =>
                item.GetProperty("transferId").GetString() == "tr_cli");
        }
    }

    private static async Task<(int ExitCode, string Output, string Error)> RunAsync(params string[] args)
    {
        using var output = new StringWriter();
        using var error = new StringWriter();
        var exitCode = await Application.RunAsync(args, output, error, standardOutputIsTerminal: false);
        return (exitCode, output.ToString(), error.ToString());
    }
}
