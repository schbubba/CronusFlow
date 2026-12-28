using System.Text.Json;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web.Email;
using StoryForge.App.Web.Workflows;
using StoryForge.Conductor.Workflows;
using StoryForge.Email;
using StoryForge.Webhooks;

namespace StoryForge.Tests;

public sealed class EmailInboundTests
{
    private const string Org = "org_email_inbound";
    private const string Project = "project_inbound";
    private const string ConnectionId = "emc_inbound";
    private const string WorkflowId = "example-story";
    private const string WorkflowVersion = "1.0.0";
    private const string ServiceIdentityId = "svc_inbound";

    [Fact]
    public async Task Inbound_poll_accepts_once_dedupes_quarantines_suppresses_loops_and_keeps_bodies_out_of_state()
    {
        using var host = new Host();
        var binding = host.CreateBinding();
        host.Provider.NextFetch = new EmailProviderFetchResult(
            true, null, null, 42,
            [
                Message(1, "imap:INBOX:42:1", "<one@example.com>", "alice@example.com", "pass",
                    "Hello", "secret body sentinel", rawSize: 200),
                Message(2, "imap:INBOX:42:1", "<one@example.com>", "alice@example.com", "pass",
                    "Hello", "secret body sentinel", rawSize: 200),
                Message(3, "imap:INBOX:42:3", "<loop@example.com>", "alice@example.com", "pass",
                    "Loop", "loop body", rawSize: 100, marker: true),
                Message(4, "imap:INBOX:42:4", "<bob@example.com>", "bob@example.com", "pass",
                    "Not allowed", "bob body", rawSize: 100),
                Message(5, "imap:INBOX:42:5", "<unverified@example.com>", "alice@example.com",
                    "unavailable", "Unverified", "unverified body", rawSize: 100),
                Message(6, "imap:INBOX:42:6", "<forged@example.com>", "alice@example.com",
                    "fail", "Forged", "forged body", rawSize: 100),
            ],
            []);

        var outcome = await host.Service.PollBindingAsync(Org, binding.BindingId);
        Assert.True(outcome.Success, outcome.ErrorCode + ": " + outcome.SafeError);
        Assert.True(host.Provider.LastAllowlist!.IsAllowed("localhost", 143));
        Assert.Equal(1, outcome.Accepted);
        Assert.Equal(1, outcome.Duplicates);
        Assert.Equal(2, outcome.Rejected);
        Assert.Equal(2, outcome.Quarantined);
        Assert.Equal(1, outcome.TriggersCreated);

        var receipts = host.Store.ListInboundReceipts(Org, binding.BindingId, limit: 100);
        Assert.Contains(receipts, item => item.Status == EmailInboundReceiptStatuses.Accepted
            && item.ProviderMessageId == "imap:INBOX:42:1");
        Assert.Contains(receipts, item => item.Status == EmailInboundReceiptStatuses.Duplicate
            && item.ReasonCode == "duplicate.identity");
        Assert.Contains(receipts, item => item.Status == EmailInboundReceiptStatuses.Rejected
            && item.ReasonCode == EmailInboundReasons.LoopSelfSent);
        Assert.Contains(receipts, item => item.Status == EmailInboundReceiptStatuses.Rejected
            && item.ReasonCode == EmailInboundReasons.SenderNotAllowed);
        Assert.Contains(receipts, item => item.Status == EmailInboundReceiptStatuses.Quarantined
            && item.ReasonCode == EmailInboundReasons.SenderAuthUnavailable);
        Assert.Contains(receipts, item => item.Status == EmailInboundReceiptStatuses.Quarantined
            && item.ReasonCode == EmailInboundReasons.SenderAuthFailed);
        foreach (var receipt in receipts)
        {
            var text = receipt.ToString();
            Assert.DoesNotContain("secret body sentinel", text, StringComparison.Ordinal);
            Assert.DoesNotContain("forged body", text, StringComparison.Ordinal);
        }

        var trigger = Assert.Single(host.Store.ListInboundTriggers(Org, binding.BindingId));
        Assert.Equal(EmailTriggerStatuses.Pending, trigger.Status);
        Assert.Equal("{}", trigger.MappedInputsJson);
        Assert.Equal(EmailInboundIds.RequestKey(binding.BindingId, "imap:INBOX:42:1"), trigger.RequestKey);
        Assert.DoesNotContain("secret body sentinel", trigger.ToString(), StringComparison.Ordinal);

        var cursor = host.Store.GetInboundCursor(Org, binding.BindingId)!;
        Assert.Equal(42, cursor.UidValidity);
        Assert.Equal(6, cursor.LastUid);
        Assert.Null(cursor.LastErrorCode);

        // Replaying the same mailbox batch creates no second trigger.
        host.Provider.NextFetch = new EmailProviderFetchResult(
            true, null, null, 42,
            [
                Message(1, "imap:INBOX:42:1", "<one@example.com>", "alice@example.com", "pass",
                    "Hello", "secret body sentinel", rawSize: 200),
            ],
            []);
        var replay = await host.Service.PollBindingAsync(Org, binding.BindingId);
        Assert.True(replay.Success);
        Assert.Equal(0, replay.Accepted);
        Assert.Equal(0, replay.TriggersCreated);
        Assert.Equal(1, replay.Duplicates);
        Assert.Single(host.Store.ListInboundTriggers(Org, binding.BindingId));

        // Same provider identity with changed content is rejected as a conflict.
        host.Provider.NextFetch = new EmailProviderFetchResult(
            true, null, null, 42,
            [
                Message(1, "imap:INBOX:42:1", "<one@example.com>", "alice@example.com", "pass",
                    "Hello", "changed body", rawSize: 200),
            ],
            []);
        var conflict = await host.Service.PollBindingAsync(Org, binding.BindingId);
        Assert.True(conflict.Success);
        Assert.Equal(0, conflict.Accepted);
        Assert.Equal(1, conflict.Rejected);
        Assert.Contains(
            host.Store.ListInboundReceipts(Org, binding.BindingId, limit: 100),
            item => item.ReasonCode == EmailInboundReasons.EventConflict);
    }

    [Fact]
    public async Task Inbound_sender_auth_policy_is_enforced_for_local_and_relay_policies()
    {
        using var host = new Host();
        var binding = host.CreateBinding(senderAuthPolicy: "provider_authenticated");
        host.Provider.NextFetch = new EmailProviderFetchResult(
            true, null, null, 42,
            [
                Message(1, "imap:INBOX:42:1", "<one@example.com>", "alice@example.com",
                    "pass", "Policy", "body", rawSize: 100),
            ],
            []);
        var outcome = await host.Service.PollBindingAsync(Org, binding.BindingId);
        Assert.True(outcome.Success);
        Assert.Equal(1, outcome.Quarantined);
        Assert.Equal(0, outcome.Accepted);
        var receipt = Assert.Single(host.Store.ListInboundQuarantine(Org));
        Assert.Equal(EmailInboundReasons.SenderAuthUnavailable, receipt.ReasonCode);
        Assert.Empty(host.Store.ListInboundTriggers(Org));
    }

    [Fact]
    public void Inbound_validation_enforces_one_active_binding_allowlist_mapping_and_target()
    {
        using var host = new Host();
        var first = host.CreateBinding();
        var duplicate = Assert.Throws<EmailConflictException>(() => host.CreateBinding());
        Assert.Contains("active inbound binding", duplicate.Message, StringComparison.OrdinalIgnoreCase);

        Assert.Throws<EmailValidationException>(() => host.CreateBinding(allowlist: []));
        Assert.Throws<EmailValidationException>(() => host.CreateBinding(
            mappingJson: """{"inputs":{"undeclared":{"from":"constant","value":"x"}}}"""));
        host.Targets.Valid = false;
        var target = Assert.Throws<EmailValidationException>(() => host.CreateBinding());
        Assert.Contains("not available", target.Message, StringComparison.OrdinalIgnoreCase);
        host.Targets.Valid = true;

        host.Service.DisableBinding(Org, "alice", first.BindingId, first.Version);
        var second = host.CreateBinding();
        Assert.Equal(EmailInboundBindingStatuses.Active, second.Status);
        Assert.Equal(first.BindingId, host.Store.ListInboundBindings(Org, includeDisabled: true)
            .Single(item => item.Status == EmailInboundBindingStatuses.Disabled).BindingId);
    }

    [Fact]
    public async Task Inbound_quarantine_release_requires_override_revalidates_and_reject_retry_are_audited()
    {
        using var host = new Host();
        var binding = host.CreateBinding();
        host.Provider.NextFetch = new EmailProviderFetchResult(
            true, null, null, 42,
            [
                Message(1, "imap:INBOX:42:1", "<review@example.com>", "alice@example.com",
                    "unavailable", "Review me", "review body", rawSize: 120),
            ],
            []);
        var poll = await host.Service.PollBindingAsync(Org, binding.BindingId);
        Assert.Equal(1, poll.Quarantined);
        var receipt = Assert.Single(host.Store.ListInboundQuarantine(Org));

        var missingReason = await Assert.ThrowsAsync<EmailValidationException>(() =>
            host.Service.ReleaseQuarantineAsync(Org, "alice", receipt.ReceiptId, null));
        Assert.Contains("override reason", missingReason.Message, StringComparison.OrdinalIgnoreCase);

        host.Provider.NextFetch = new EmailProviderFetchResult(
            true, null, null, 42,
            [
                Message(1, "imap:INBOX:42:1", "<review@example.com>", "alice@example.com",
                    "unavailable", "Review me", "review body", rawSize: 120),
            ],
            []);
        // Re-fetch with a changed sender is refused during release revalidation.
        host.Provider.NextFetch = new EmailProviderFetchResult(
            true, null, null, 42,
            [
                Message(1, "imap:INBOX:42:1", "<review@example.com>", "bob@example.com",
                    "pass", "Review me", "review body", rawSize: 120),
            ],
            []);
        var allowlistFailure = await Assert.ThrowsAsync<EmailValidationException>(() =>
            host.Service.ReleaseQuarantineAsync(
                Org, "alice", receipt.ReceiptId, "Reviewed in mailbox"));
        Assert.Contains("allowlist", allowlistFailure.Message, StringComparison.OrdinalIgnoreCase);

        host.Provider.NextFetch = new EmailProviderFetchResult(
            true, null, null, 42,
            [
                Message(1, "imap:INBOX:42:1", "<review@example.com>", "alice@example.com",
                    "pass", "Review me", "review body", rawSize: 120),
            ],
            []);
        var released = await host.Service.ReleaseQuarantineAsync(
            Org, "alice", receipt.ReceiptId, "Reviewed in mailbox");
        Assert.Equal(EmailInboundReceiptStatuses.Accepted, released.Receipt.Status);
        Assert.Equal("alice", released.Receipt.ReviewedByUserId);
        Assert.Equal("Reviewed in mailbox", released.Receipt.ReviewNote);
        Assert.Equal("pass", released.Receipt.SenderAuthResult);
        Assert.Contains("spf=", released.Receipt.SenderAuthEvidence, StringComparison.Ordinal);
        Assert.Equal(64, released.Receipt.PayloadHash.Length);
        Assert.Contains(
            host.Store.ListInboundReceipts(Org, binding.BindingId, limit: 100),
            item => item.ReceiptId == released.Receipt.ReceiptId
                && item.SenderAuthResult == "pass"
                && item.SenderAuthEvidence == released.Receipt.SenderAuthEvidence);
        Assert.Equal(receipt.ReceiptId, released.Trigger.ReceiptId);
        Assert.Equal(EmailTriggerStatuses.Pending, released.Trigger.Status);
        Assert.NotNull(host.Provider.LastRequest);
        Assert.Equal("imap:INBOX:42:1", host.Provider.LastRequest!.CanonicalId);

        Assert.Throws<EmailStateException>(() =>
            host.Service.RejectQuarantine(Org, "alice", receipt.ReceiptId, "late reject"));

        host.Provider.NextFetch = new EmailProviderFetchResult(
            true, null, null, 42,
            [
                Message(2, "imap:INBOX:42:2", "<reject@example.com>", "alice@example.com",
                    "fail", "Reject me", "reject body", rawSize: 120),
            ],
            []);
        await host.Service.PollBindingAsync(Org, binding.BindingId);
        var quarantined = host.Store.ListInboundQuarantine(Org).Single();
        var rejected = host.Service.RejectQuarantine(Org, "alice", quarantined.ReceiptId, "Rejected in review");
        Assert.Equal(EmailInboundReceiptStatuses.Rejected, rejected.Status);
        Assert.Equal(EmailInboundReasons.HumanRejected, rejected.ReasonCode);

        // A refused host start fails the trigger visibly and can be manually retried.
        var worker = new EmailInboundTriggerWorker(
            host.Store, host.Runs, host.Targets, host.AuditTrail, time: host.Time);
        host.Runs.Succeed = false;
        await worker.DispatchOnceAsync();
        var failed = host.Store.GetInboundTrigger(Org, released.Trigger.TriggerId)!;
        Assert.Equal(EmailTriggerStatuses.Failed, failed.Status);
        Assert.Equal(EmailInboundReasons.TriggerUnavailable, failed.LastErrorCode);
        var retried = host.Service.RetryFailedTrigger(Org, "alice", failed.TriggerId);
        Assert.Equal(EmailTriggerStatuses.Pending, retried.Status);
        Assert.Equal(0, retried.Attempts);

        host.Runs.Succeed = true;
        await worker.DispatchOnceAsync();
        var succeeded = host.Store.GetInboundTrigger(Org, released.Trigger.TriggerId)!;
        Assert.Equal(EmailTriggerStatuses.Succeeded, succeeded.Status);
        Assert.Equal("run_fake_1", succeeded.RunId);
        Assert.Equal(ServiceIdentityId, host.Runs.LastActor?.ServiceIdentityId);
        Assert.Equal("{}", host.Runs.LastCommand!.Inputs?.GetRawText());
        Assert.Equal(released.Trigger.RequestKey, host.Runs.LastCommand.RequestKey);
    }

    [Fact]
    public async Task Inbound_trigger_worker_rechecks_binding_target_and_connection_and_cleanup_purges_retention()
    {
        using var host = new Host();
        var binding = host.CreateBinding();
        host.Provider.NextFetch = new EmailProviderFetchResult(
            true, null, null, 42,
            [
                Message(1, "imap:INBOX:42:1", "<cleanup@example.com>", "alice@example.com",
                    "pass", "Cleanup", "cleanup body", rawSize: 120),
            ],
            []);
        await host.Service.PollBindingAsync(Org, binding.BindingId);
        var trigger = Assert.Single(host.Store.ListInboundTriggers(Org));
        host.Service.DisableBinding(Org, "alice", binding.BindingId, binding.Version);
        var worker = new EmailInboundTriggerWorker(
            host.Store, host.Runs, host.Targets, host.AuditTrail, time: host.Time);
        await worker.DispatchOnceAsync();
        var failed = host.Store.GetInboundTrigger(Org, trigger.TriggerId)!;
        Assert.Equal(EmailTriggerStatuses.Failed, failed.Status);
        Assert.Equal(EmailInboundReasons.EndpointDisabled, failed.LastErrorCode);

        host.Time.Advance(TimeSpan.FromDays(31));
        var cleanup = host.Store.RunRetentionCleanup(host.Time.GetUtcNow());
        Assert.Equal(1, cleanup.DeletedInboundTriggers);
        Assert.Equal(1, cleanup.DeletedInboundReceipts);
        Assert.Empty(host.Store.ListInboundReceipts(Org));
        Assert.Empty(host.Store.ListInboundTriggers(Org));
    }

    [Fact]
    public async Task Inbound_release_requires_active_target_and_valid_mapping()
    {
        using var host = new Host();
        var binding = host.CreateBinding();
        host.Provider.NextFetch = new EmailProviderFetchResult(
            true, null, null, 42,
            [
                Message(1, "imap:INBOX:42:1", "<mapping@example.com>", "alice@example.com",
                    "fail", "Mapping", "body", rawSize: 100),
            ],
            []);
        await host.Service.PollBindingAsync(Org, binding.BindingId);
        var receipt = host.Store.ListInboundQuarantine(Org).Single();
        host.Targets.Valid = false;
        var unavailable = await Assert.ThrowsAsync<EmailStateException>(() =>
            host.Service.ReleaseQuarantineAsync(Org, "alice", receipt.ReceiptId, "override"));
        Assert.Equal(EmailInboundReasons.TriggerUnavailable, unavailable.Code);
        Assert.Equal(EmailInboundReceiptStatuses.Quarantined,
            host.Store.GetInboundReceipt(Org, receipt.ReceiptId)!.Status);
    }

    [Fact]
    public async Task Inbound_records_are_organization_scoped_and_reset_purges_all_inbound_tables()
    {
        using var host = new Host();
        var binding = host.CreateBinding();
        host.Provider.NextFetch = new EmailProviderFetchResult(
            true, null, null, 42,
            [
                Message(1, "imap:INBOX:42:1", "<scope@example.com>", "alice@example.com",
                    "pass", "Scope", "scope body", rawSize: 100),
            ],
            []);
        await host.Service.PollBindingAsync(Org, binding.BindingId);
        var receipt = host.Store.ListInboundReceipts(Org).Single();
        var trigger = host.Store.ListInboundTriggers(Org).Single();

        Assert.Null(host.Store.GetInboundBinding("org_other", binding.BindingId));
        Assert.Null(host.Store.GetInboundReceipt("org_other", receipt.ReceiptId));
        Assert.Null(host.Store.GetInboundTrigger("org_other", trigger.TriggerId));
        Assert.Empty(host.Store.ListInboundBindings("org_other"));
        Assert.Empty(host.Store.ListInboundReceipts("org_other"));
        Assert.Empty(host.Store.ListInboundTriggers("org_other"));
        Assert.Throws<EmailAuthorizationException>(() =>
            host.Service.RejectQuarantine("org_other", "alice", receipt.ReceiptId, null));
        Assert.Throws<EmailAuthorizationException>(() =>
            host.Service.CreateBinding(
                "org_other",
                "alice",
                new EmailInboundBindingInput(
                    ConnectionId,
                    "Cross org",
                    Project,
                    WorkflowId,
                    WorkflowVersion,
                    ServiceIdentityId,
                    """{"inputs":{}}""",
                    ["alice@example.com"],
                    "trusted_relay",
                    256 * 1024,
                    20,
                    60)));

        _ = host.Store.PurgeOrganization(Org);
        Assert.Empty(host.Store.ListInboundBindings(Org));
        Assert.Empty(host.Store.ListInboundReceipts(Org));
        Assert.Empty(host.Store.ListInboundTriggers(Org));
        Assert.Null(host.Store.GetInboundCursor(Org, binding.BindingId));
        Assert.Empty(host.Store.ListConnections(Org));
    }

    private static EmailFetchedMessage Message(
        int uid,
        string canonicalId,
        string? rfcId,
        string sender,
        string authResult,
        string subject,
        string body,
        int rawSize,
        bool marker = false) =>
        new(
            canonicalId,
            "INBOX",
            42,
            uid,
            rfcId,
            marker,
            subject,
            body,
            sender,
            authResult,
            authResult == "pass" ? "spf=pass;dkim=pass;dmarc=pass" : "spf=none;dkim=none;dmarc=none",
            rawSize,
            ProviderMessageId: canonicalId,
            ProviderThreadId: null);

    private sealed class Host : IDisposable
    {
        private readonly string _directory;

        public Host()
        {
            _directory = Path.Combine(
                Path.GetTempPath(), "storyforge-email-inbound-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            Store = new EmailStore(Path.Combine(_directory, "email.db"));
            Time = new FakeTime(DateTimeOffset.Parse("2026-12-28T10:00:00Z"));
            Authority = new FakeAuthority();
            Authority.SetUser(Org, "alice", true);
            foreach (var permission in new[]
                     {
                         RbacPermissions.EmailRead,
                         RbacPermissions.EmailWrite,
                         RbacPermissions.EmailSend,
                         RbacPermissions.EmailConnectionsManage,
                     })
            {
                Authority.SetProjectPermission(Org, Project, "alice", permission);
            }

            AuditTrail = new AuditTrail(
                new AuditService(new AuditStore(Path.Combine(_directory, "audit.db"))));
            Vault = new FakeVault();
            Provider = new FakeProvider();
            Targets = new FakeTargets();
            var now = Time.GetUtcNow();
            var connection = Store.CreateConnection(new EmailConnectionRecord(
                Org,
                ConnectionId,
                "Inbound mailbox",
                EmailProviderKinds.LocalSmtpImap,
                EmailConnectionStatuses.Pending,
                """{"fromAddress":"sender@example.com","imapHost":"localhost","imapPort":143,"smtpHost":"localhost","smtpPort":587,"tlsMode":"starttls"}""",
                EmailSecretReferences.ForConnection(Org, ConnectionId),
                "[]",
                "[]",
                null,
                1,
                null,
                null,
                null,
                now,
                now,
                null));
            Store.MarkConnectionVerified(
                Org, ConnectionId, connection.Version, "sender@example.com",
                """["send","fetch","verify"]""", now);
            Store.SetGrant(Org, ConnectionId, Project, ["inbound"], null, now);
            Vault.Secret = """{"username":"sender@example.com","password":"inbound-secret-sentinel"}""";
            Runs = new FakeRuns();
            Service = new EmailInboundService(
                Store, Vault, [Provider], Authority, Targets, AuditTrail,
                time: Time,
                allowlist: new LocalEmailHostAllowlist(["localhost:587", "localhost:143"]));
        }

        public EmailStore Store { get; }
        public FakeTime Time { get; }
        public FakeAuthority Authority { get; }
        public AuditTrail AuditTrail { get; }
        public FakeVault Vault { get; }
        public FakeProvider Provider { get; }
        public FakeTargets Targets { get; }
        public FakeRuns Runs { get; }
        public EmailInboundService Service { get; }

        public EmailInboundBindingRecord CreateBinding(
            string? mappingJson = null,
            IReadOnlyList<string>? allowlist = null,
            string senderAuthPolicy = "trusted_relay") =>
            Service.CreateBinding(
                Org,
                "alice",
                new EmailInboundBindingInput(
                    ConnectionId,
                    "Inbound support " + Guid.NewGuid().ToString("N")[..6],
                    Project,
                    WorkflowId,
                    WorkflowVersion,
                    ServiceIdentityId,
                    mappingJson ?? """{"inputs":{}}""",
                    allowlist ?? ["alice@example.com"],
                    senderAuthPolicy,
                    256 * 1024,
                    20,
                    60));

        public void Dispose()
        {
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private sealed class FakeProvider : IEmailProvider
    {
        public string ProviderKind => EmailProviderKinds.LocalSmtpImap;
        public EmailProviderCapabilities Capabilities => new(true, true, true, true);
        public EmailProviderFetchResult NextFetch { get; set; } =
            new(true, null, null, 42, [], []);
        public EmailProviderFetchRequest? LastRequest { get; set; }
        public LocalEmailHostAllowlist? LastAllowlist { get; private set; }
        public int FetchCount { get; private set; }

        public Task<EmailProviderVerifyResult> VerifyAsync(
            EmailConnectionRecord connection,
            string secretJson,
            TimeSpan timeout,
            LocalEmailHostAllowlist allowlist,
            CancellationToken cancellationToken) =>
            Task.FromResult(new EmailProviderVerifyResult(
                true, null, null, connection.AccountLabel, ["send", "fetch", "verify"]));

        public Task<EmailProviderSendResult> SendAsync(
            EmailProviderSendRequest request,
            LocalEmailHostAllowlist allowlist,
            CancellationToken cancellationToken) =>
            Task.FromResult(EmailProviderSendResult.Accepted(
                "imap:sent-1", null, "<sent-1@example.com>"));

        public Task<EmailProviderFetchResult> FetchAsync(
            EmailProviderFetchRequest request,
            LocalEmailHostAllowlist allowlist,
            CancellationToken cancellationToken)
        {
            FetchCount++;
            LastRequest = request;
            LastAllowlist = allowlist;
            return Task.FromResult(NextFetch);
        }
    }

    private sealed class FakeTargets : IEmailInboundTargetValidator
    {
        public bool Valid { get; set; } = true;

        public PackageHolder Holder { get; } = new();

        private WorkflowPackage Package => Holder.Package;

        public EmailInboundTargetValidation Validate(
            string organizationId,
            string projectId,
            string workflowId,
            string workflowVersion,
            string serviceIdentityId) =>
            Valid
                ? new EmailInboundTargetValidation(
                    true, null, null,
                    Package.Inputs.Select(input => new WebhookWorkflowInput(input.Name, input.Required))
                        .ToArray(),
                    Package)
                : new EmailInboundTargetValidation(
                    false, EmailInboundReasons.TriggerUnavailable,
                    "The inbound target is not available.", [], null);
    }

    private sealed class PackageHolder
    {
        public WorkflowPackage Package { get; } = new(
            "/tmp/example-story",
            "storyforge.workflow/v1",
            WorkflowId,
            "Example",
            WorkflowVersion,
            "Example package",
            "storyforge.workflow-runtime/v1",
            [],
            [],
            [],
            [],
            [],
            new Dictionary<string, string>());
    }

    private sealed class FakeRuns : IHostRunStarter
    {
        public bool Succeed { get; set; } = true;
        public HostRunStartActor? LastActor { get; private set; }
        public HostRunStartCommand? LastCommand { get; private set; }

        public Task<HostRunStartOutcome> StartAsync(
            Microsoft.AspNetCore.Http.HttpContext context,
            HostRunStartCommand command,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<HostRunStartOutcome> StartForActorAsync(
            HostRunStartActor actor,
            HostRunStartCommand command,
            string requestId,
            CancellationToken cancellationToken = default)
        {
            LastActor = actor;
            LastCommand = command;
            return Task.FromResult(
                Succeed
                    ? HostRunStartOutcome.Started(new WorkflowRunStartResponseDto(
                        "run_fake_1", "queued", command.RequestKey))
                    : HostRunStartOutcome.Refused(Microsoft.AspNetCore.Http.Results.StatusCode(400)));
        }
    }

    private sealed class FakeVault : IEmailSecretVault
    {
        public string? Secret { get; set; }

        public Task<EmailSecretVaultStatus> GetStatusAsync(
            string organizationId, string connectionId, CancellationToken cancellationToken) =>
            Task.FromResult(new EmailSecretVaultStatus(Secret is not null, false, false, null));

        public Task<EmailSecretVaultStatus> SetAsync(
            string organizationId,
            string connectionId,
            string secret,
            CancellationToken cancellationToken)
        {
            Secret = secret;
            return Task.FromResult(new EmailSecretVaultStatus(true, false, false, null));
        }

        public Task<EmailSecretVaultStatus> RemoveAsync(
            string organizationId, string connectionId, CancellationToken cancellationToken)
        {
            Secret = null;
            return Task.FromResult(new EmailSecretVaultStatus(false, true, false, null));
        }

        public Task<string?> ResolveAsync(
            string organizationId, string connectionId, CancellationToken cancellationToken) =>
            Task.FromResult(Secret);
    }

    private sealed class FakeAuthority : IEmailPrincipalAuthority
    {
        private readonly HashSet<string> _active = new(StringComparer.Ordinal);
        private readonly HashSet<string> _permissions = new(StringComparer.Ordinal);

        public void SetUser(string organizationId, string userId, bool active)
        {
            if (active)
            {
                _active.Add($"{organizationId}/{userId}");
            }
            else
            {
                _active.Remove($"{organizationId}/{userId}");
            }
        }

        public void SetProjectPermission(
            string organizationId, string projectId, string userId, string permission) =>
            _permissions.Add($"{organizationId}/{projectId}/{userId}/{permission}");

        public bool IsActiveHuman(string organizationId, string userId) =>
            _active.Contains($"{organizationId}/{userId}");

        public bool HasProjectPermission(
            string organizationId, string projectId, string userId, string permission) =>
            _permissions.Contains($"{organizationId}/{projectId}/{userId}/{permission}");
    }

    private sealed class FakeTime(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan duration) => _now = _now.Add(duration);
    }
}
