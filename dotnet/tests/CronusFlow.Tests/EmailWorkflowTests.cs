using System.Text;
using CronusFlow.App.Audit;
using CronusFlow.App.Security;
using CronusFlow.App.Web.Email;
using CronusFlow.Email;

namespace CronusFlow.Tests;

public sealed class EmailWorkflowTests
{
    private const string Org = "org_email_workflow";
    private const string Project = "project_1";
    private const string ConnectionId = "emc_test_connection";

    [Fact]
    public async Task Draft_requires_different_approver_and_sends_once()
    {
        using var host = new Host();
        var draft = await host.Service.CreateDraftAsync(
            Org, "alice", host.Input(), cancellationToken: default);
        Assert.Equal(EmailDraftStatuses.Draft, draft.Status);
        Assert.Equal(1, draft.CurrentVersion);
        Assert.Equal(64, draft.CurrentContentHash.Length);

        host.Service.SubmitDraft(Org, "alice", draft.DraftId, draft.Version);
        var submitted = host.Store.GetDraft(Org, draft.DraftId)!;
        var self = await Assert.ThrowsAsync<EmailAuthorizationException>(() =>
            host.Service.DecideDraftAsync(
                Org, "alice", draft.DraftId, submitted.Version,
                EmailApprovalDecisions.Approved, null));
        Assert.Equal("email.draft.self_approval_forbidden", self.Code);

        var decided = await host.Service.DecideDraftAsync(
            Org, "bob", draft.DraftId, submitted.Version,
            EmailApprovalDecisions.Approved, "looks good");
        Assert.Equal(EmailDraftStatuses.Queued, decided.Draft.Status);
        Assert.NotNull(decided.Send);
        Assert.Equal(EmailSendStatuses.Pending, decided.Send!.Status);
        Assert.Equal(EmailHandoffPhases.None, decided.Send.HandoffPhase);

        var outcome = await host.Service.ProcessSendAsync(Org, decided.Send.SendId, "worker");
        Assert.True(outcome.Processed);
        Assert.Equal(EmailSendStatuses.Succeeded, outcome.ResultCode);
        var sent = host.Store.GetSend(Org, decided.Send.SendId)!;
        Assert.Equal(EmailSendStatuses.Succeeded, sent.Status);
        Assert.Equal(EmailHandoffPhases.ProviderAccepted, sent.HandoffPhase);
        Assert.NotNull(sent.AcceptedAt);
        Assert.NotNull(sent.ProviderMessageId);
        Assert.Equal(1, host.Provider.SendCount);
        Assert.Single(host.Store.ListSends(Org));
        Assert.Equal(EmailDraftStatuses.Sent, host.Store.GetDraft(Org, draft.DraftId)!.Status);

        var again = await host.Service.ProcessSendAsync(Org, decided.Send.SendId, "worker");
        Assert.False(again.Processed);
        Assert.Equal(1, host.Provider.SendCount);
    }

    [Fact]
    public async Task Editing_invalidates_approval_and_expiry_requires_new_version()
    {
        using var host = new Host();
        var draft = await host.Service.CreateDraftAsync(Org, "alice", host.Input());
        host.Service.SubmitDraft(Org, "alice", draft.DraftId, draft.Version);
        var submitted = host.Store.GetDraft(Org, draft.DraftId)!;

        var edited = await host.Service.UpdateDraftAsync(
            Org, "alice", draft.DraftId, submitted.Version,
            host.Input(subject: "Updated subject"));
        Assert.Equal(2, edited.CurrentVersion);
        Assert.Equal(EmailDraftStatuses.Draft, edited.Status);
        Assert.Equal(3, edited.Version);
        Assert.Throws<EmailVersionConflictException>(() => host.Service.SubmitDraft(
            Org, "alice", draft.DraftId, submitted.Version));

        host.Service.SubmitDraft(Org, "alice", draft.DraftId, edited.Version);
        var pending = host.Store.GetDraft(Org, draft.DraftId)!;
        var decided = await host.Service.DecideDraftAsync(
            Org, "bob", draft.DraftId, pending.Version,
            EmailApprovalDecisions.Approved, null);
        Assert.NotNull(decided.Send);

        host.Time.Advance(TimeSpan.FromHours(25));
        var cleanup = host.Service.RunCleanup();
        Assert.Equal(1, cleanup.ExpiredApprovals);
        var expiredSend = host.Store.GetSend(Org, decided.Send!.SendId)!;
        Assert.Equal(EmailSendStatuses.Failed, expiredSend.Status);
        Assert.Equal(EmailSendReasonCodes.ApprovalExpired, expiredSend.LastErrorCode);
        Assert.Equal(EmailDraftStatuses.Expired, host.Store.GetDraft(Org, draft.DraftId)!.Status);
        var retry = Assert.Throws<EmailStateException>(() =>
            host.Service.RetryFailedSend(Org, "bob", decided.Send.SendId));
        Assert.Equal("email.send.approval_expired", retry.Code);

        // A new edit creates a fresh immutable version and a fresh approval is required.
        var expiredDraft = host.Store.GetDraft(Org, draft.DraftId)!;
        var newVersion = await host.Service.UpdateDraftAsync(
            Org, "alice", draft.DraftId, expiredDraft.Version,
            host.Input(subject: "Third version"));
        Assert.Equal(3, newVersion.CurrentVersion);
        Assert.Equal(EmailDraftStatuses.Draft, newVersion.Status);

        host.Time.Advance(TimeSpan.FromDays(8));
        var purge = host.Service.RunCleanup();
        Assert.True(purge.PurgedDraftBodies >= 1 || purge.DeletedSends >= 1);
        Assert.Null(host.Store.GetDraftVersion(
            Org, draft.DraftId, newVersion.CurrentVersion));
    }

    [Fact]
    public async Task Pre_handoff_retry_and_post_handoff_unknown_are_never_duplicated()
    {
        using var host = new Host();
        var draft = await host.Service.CreateDraftAsync(Org, "alice", host.Input());
        host.Service.SubmitDraft(Org, "alice", draft.DraftId, draft.Version);
        var pending = host.Store.GetDraft(Org, draft.DraftId)!;
        var decided = await host.Service.DecideDraftAsync(
            Org, "bob", draft.DraftId, pending.Version,
            EmailApprovalDecisions.Approved, null);
        var sendId = decided.Send!.SendId;

        host.Provider.Next = EmailProviderSendOutcome.PreHandoffRetryable;
        var first = await host.Service.ProcessSendAsync(Org, sendId, "worker");
        Assert.False(first.Processed);
        var retryable = host.Store.GetSend(Org, sendId)!;
        Assert.Equal(EmailSendStatuses.Pending, retryable.Status);
        Assert.Equal(EmailHandoffPhases.None, retryable.HandoffPhase);
        Assert.Equal(1, retryable.Attempts);
        Assert.True(retryable.NextAttemptAt > host.Time.GetUtcNow());

        host.Time.Advance(TimeSpan.FromSeconds(31));
        host.Provider.Next = EmailProviderSendOutcome.Unknown;
        var second = await host.Service.ProcessSendAsync(Org, sendId, "worker");
        Assert.False(second.Processed);
        var unknown = host.Store.GetSend(Org, sendId)!;
        Assert.Equal(EmailSendStatuses.Unknown, unknown.Status);
        Assert.Equal(EmailHandoffPhases.HandoffStarted, unknown.HandoffPhase);
        Assert.Equal(2, unknown.Attempts);
        Assert.Equal(EmailDraftStatuses.Unknown, host.Store.GetDraft(Org, draft.DraftId)!.Status);
        Assert.Contains(
            host.Store.ListExceptions(Org, EmailSendExceptionStatuses.Open),
            exception => exception.SendId == sendId
                && exception.ReasonCode == EmailSendReasonCodes.ProviderUnknown);

        var replay = await host.Service.ProcessSendAsync(Org, sendId, "worker");
        Assert.False(replay.Processed);
        Assert.Equal(2, host.Provider.SendCount);
        var retry = Assert.Throws<EmailStateException>(() =>
            host.Service.RetryFailedSend(Org, "bob", sendId));
        Assert.Equal("email.send.retry_not_allowed", retry.Code);

        var exception = host.Store.ListExceptions(Org).Single();
        var resolved = host.Service.ResolveException(Org, "bob", exception.ExceptionId, "checked mailbox");
        Assert.Equal(EmailSendExceptionStatuses.Resolved, resolved.Status);
        Assert.Equal("bob", resolved.ResolvedByUserId);
    }

    [Fact]
    public async Task Lease_expiry_after_handoff_becomes_unknown_and_approver_is_rechecked()
    {
        using var host = new Host();
        var draft = await host.Service.CreateDraftAsync(Org, "alice", host.Input());
        host.Service.SubmitDraft(Org, "alice", draft.DraftId, draft.Version);
        var pending = host.Store.GetDraft(Org, draft.DraftId)!;
        var decided = await host.Service.DecideDraftAsync(
            Org, "bob", draft.DraftId, pending.Version,
            EmailApprovalDecisions.Approved, null);
        var sendId = decided.Send!.SendId;

        var now = host.Time.GetUtcNow();
        var leased = host.Store.TryLeaseSend(Org, sendId, "crashed-worker", now);
        Assert.NotNull(leased);
        host.Store.MarkHandoffStarted(Org, sendId, "crashed-worker", now);
        host.Time.Advance(TimeSpan.FromSeconds(121));
        Assert.Equal(1, host.Store.ReapExpiredSendLeases(host.Time.GetUtcNow()));
        var unknown = host.Store.GetSend(Org, sendId)!;
        Assert.Equal(EmailSendStatuses.Unknown, unknown.Status);
        Assert.Equal(0, host.Provider.SendCount);
        Assert.Single(host.Store.ListExceptions(Org, EmailSendExceptionStatuses.Open));

        // A different draft with revoked approver permission fails before handoff.
        var draft2 = await host.Service.CreateDraftAsync(Org, "alice", host.Input());
        host.Service.SubmitDraft(Org, "alice", draft2.DraftId, draft2.Version);
        var pending2 = host.Store.GetDraft(Org, draft2.DraftId)!;
        var decided2 = await host.Service.DecideDraftAsync(
            Org, "bob", draft2.DraftId, pending2.Version,
            EmailApprovalDecisions.Approved, null);
        host.Authority.RemoveProjectPermission(Org, Project, "bob", RbacPermissions.EmailSend);
        var denied = await host.Service.ProcessSendAsync(Org, decided2.Send!.SendId, "worker");
        Assert.False(denied.Processed);
        Assert.Equal(EmailSendReasonCodes.ApproverUnauthorized, denied.ResultCode);
        Assert.Equal(0, host.Provider.SendCount);
        var failed = host.Store.GetSend(Org, decided2.Send.SendId)!;
        Assert.Equal(EmailSendStatuses.Failed, failed.Status);
        Assert.Equal(EmailHandoffPhases.None, failed.HandoffPhase);
    }

    [Fact]
    public async Task Post_handoff_audit_failure_keeps_succeeded_send_and_opens_exception()
    {
        using var host = new Host(failingAudit: true);
        var draft = await host.Service.CreateDraftAsync(Org, "alice", host.Input());
        host.Service.SubmitDraft(Org, "alice", draft.DraftId, draft.Version);
        var pending = host.Store.GetDraft(Org, draft.DraftId)!;
        var decided = await host.Service.DecideDraftAsync(
            Org, "bob", draft.DraftId, pending.Version,
            EmailApprovalDecisions.Approved, null);
        var outcome = await host.Service.ProcessSendAsync(Org, decided.Send!.SendId, "worker");
        Assert.True(outcome.Processed);
        var send = host.Store.GetSend(Org, decided.Send.SendId)!;
        Assert.Equal(EmailSendStatuses.Succeeded, send.Status);
        Assert.Equal(EmailHandoffPhases.ProviderAccepted, send.HandoffPhase);
        var exception = host.Store.ListExceptions(Org, EmailSendExceptionStatuses.Open).Single();
        Assert.Equal(EmailSendReasonCodes.AuditGap, exception.ReasonCode);
        Assert.False(exception.Retryable);
        Assert.Equal(1, host.Provider.SendCount);
    }

    [Fact]
    public async Task Project_scope_and_creation_validation_are_enforced()
    {
        using var host = new Host();
        host.Authority.RemoveProjectPermission(Org, Project, "viewer", RbacPermissions.EmailWrite);
        var denied = await Assert.ThrowsAsync<EmailAuthorizationException>(() =>
            host.Service.CreateDraftAsync(Org, "viewer", host.Input()));
        Assert.Equal("email.permission_required", denied.Code);
        var noProject = await Assert.ThrowsAsync<EmailAuthorizationException>(() =>
            host.Service.CreateDraftAsync(Org, "alice", host.Input(projectId: "project_other")));
        Assert.Equal("email.permission_required", noProject.Code);
        var badAddress = await Assert.ThrowsAsync<EmailValidationException>(() =>
            host.Service.CreateDraftAsync(Org, "alice", host.Input(to: ["bad address"])));
        Assert.Contains("email address", badAddress.Message, StringComparison.OrdinalIgnoreCase);
        var tooLong = await Assert.ThrowsAsync<EmailValidationException>(() =>
            host.Service.CreateDraftAsync(Org, "alice", host.Input(subject: new string('x', 201))));
        Assert.Contains("subject", tooLong.Message, StringComparison.OrdinalIgnoreCase);
        var grant = host.Store.GetGrant(Org, ConnectionId, Project)!;
        host.Store.RevokeGrant(Org, ConnectionId, Project, grant.Version, host.Time.GetUtcNow());
        var noGrant = await Assert.ThrowsAsync<EmailAuthorizationException>(() =>
            host.Service.CreateDraftAsync(Org, "alice", host.Input()));
        Assert.Contains("grant", noGrant.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Mime_builder_encodes_headers_filenames_and_parser_rejects_attachments()
    {
        var config = new LocalEmailConfig(
            "localhost", 587, "localhost", 143, "starttls",
            "sender@example.com", "Sender Name", "INBOX");
        var version = new EmailDraftVersionRecord(
            Org, "draft_1", 1, ConnectionId, "sender@example.com",
            null, null, null, null, "Réunion — update", "Hello",
            "[\"to@example.com\"]", "[]", "[]", "[]", new string('a', 64),
            "alice", null, DateTimeOffset.UtcNow);
        var mime = EmailMime.BuildPlainTextMessage(
            config,
            version,
            ["to@example.com"],
            [],
            [],
            [new EmailDraftAttachment(Project, "artifact_1", 1, "Budget 2026.csv", "text/csv", 3)],
            [new EmailProviderAttachment("Budget 2026.csv", "text/csv", Encoding.UTF8.GetBytes("a,b"))],
            "sf-marker");
        Assert.Contains("=?UTF-8?B?", mime, StringComparison.Ordinal);
        Assert.Contains("filename*=UTF-8''Budget%202026.csv", mime, StringComparison.Ordinal);
        Assert.Contains("X-StoryForge-Sent-Marker: sf-marker", mime, StringComparison.Ordinal);
        Assert.True(EmailMime.TryParseBoundedMessage(
            "From: a@example.com\r\nSubject: =?UTF-8?B?SGVsbG8=?=\r\n" +
            "Message-ID: <one@example.com>\r\nContent-Type: text/plain; charset=utf-8\r\n" +
            "Content-Transfer-Encoding: base64\r\n\r\n" + Convert.ToBase64String(Encoding.UTF8.GetBytes("Hello")),
            1024, out var parsed, out var error));
        Assert.Null(error);
        Assert.Equal("Hello", parsed!.Subject);
        Assert.Equal("Hello", parsed.TextBody);
        Assert.False(EmailMime.TryParseBoundedMessage(
            "Content-Type: multipart/mixed; boundary=x\r\n\r\nbody", 1024, out _, out var attachmentError));
        Assert.Equal("email.fetch.attachments_not_allowed", attachmentError);
    }

    private sealed class Host : IDisposable
    {
        private readonly string _directory;
        private readonly EmailWorkflowAudit? _audit;
        private readonly FakeVault _vault = new();

        public Host(bool failingAudit = false)
        {
            _directory = Path.Combine(
                Path.GetTempPath(), "cronusflow-email-workflow-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(_directory);
            Store = new EmailStore(Path.Combine(_directory, "email.db"));
            Time = new FakeTime(DateTimeOffset.Parse("2026-12-28T10:00:00Z"));
            Authority = new FakeAuthority();
            Authority.SetUser(Org, "alice", true);
            Authority.SetUser(Org, "bob", true);
            Authority.SetUser(Org, "viewer", true);
            Authority.SetProjectPermission(Org, Project, "alice", RbacPermissions.EmailWrite);
            Authority.SetProjectPermission(Org, Project, "alice", RbacPermissions.EmailRead);
            Authority.SetProjectPermission(Org, Project, "alice", RbacPermissions.EmailSend);
            Authority.SetProjectPermission(Org, Project, "bob", RbacPermissions.EmailWrite);
            Authority.SetProjectPermission(Org, Project, "bob", RbacPermissions.EmailRead);
            Authority.SetProjectPermission(Org, Project, "bob", RbacPermissions.EmailSend);
            Authority.SetProjectPermission(Org, Project, "viewer", RbacPermissions.EmailRead);
            var audit = new AuditTrail(new AuditService(new AuditStore(Path.Combine(_directory, "audit.db"))));
            _audit = new FailingAudit(audit, failingAudit);
            var now = Time.GetUtcNow();
            var connection = Store.CreateConnection(new EmailConnectionRecord(
                Org,
                ConnectionId,
                "Support mailbox",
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
            Store.MarkConnectionVerified(Org, ConnectionId, connection.Version, "sender@example.com",
                "[\"send\",\"fetch\",\"verify\"]", now);
            Store.SetGrant(Org, ConnectionId, Project, ["draft", "send"], null, now);
            Provider = new FakeProvider();
            _vault.Secret = """{"username":"sender@example.com","smtpPassword":"smtp-secret-sentinel","imapPassword":"imap-secret-sentinel"}""";
            Service = new EmailWorkflowService(
                Store,
                _vault,
                [Provider],
                new LocalEmailHostAllowlist(["localhost:587", "localhost:143"]),
                Authority,
                audit: null,
                time: Time,
                auditSink: _audit);
        }

        public EmailStore Store { get; }
        public FakeTime Time { get; }
        public FakeAuthority Authority { get; }
        public FakeProvider Provider { get; }
        public EmailWorkflowService Service { get; }

        public EmailDraftInput Input(string? subject = null, string projectId = Project, string[]? to = null) =>
            new(
                projectId,
                ConnectionId,
                to ?? ["recipient@example.com"],
                [],
                [],
                subject ?? "Quarterly update",
                "Hello from CronusFlow",
                [],
                null,
                null,
                null,
                null);

        public void Dispose()
        {
            try
            {
                Directory.Delete(_directory, recursive: true);
            }
            catch (IOException)
            {
                // Temp cleanup is best effort.
            }
        }
    }

    private sealed class FailingAudit : EmailWorkflowAudit
    {
        private readonly bool _failOnSucceeded;

        public FailingAudit(AuditTrail audit, bool failOnSucceeded)
            : base(audit)
        {
            _failOnSucceeded = failOnSucceeded;
        }

        public override void Record(
            string eventType,
            string action,
            string targetType,
            string targetId,
            IReadOnlyDictionary<string, object?> metadata,
            string? actorUserId = null,
            string actorType = "human",
            bool bestEffort = false,
            string outcome = "success",
            string severity = "info")
        {
            if (_failOnSucceeded && eventType == EmailAuditEvents.SendSucceeded)
            {
                throw new AuditUnavailableException("Simulated audit failure.");
            }

            base.Record(eventType, action, targetType, targetId, metadata, actorUserId,
                actorType, bestEffort, outcome, severity);
        }
    }

    private sealed class FakeProvider : IEmailProvider
    {
        public string ProviderKind => EmailProviderKinds.LocalSmtpImap;
        public EmailProviderCapabilities Capabilities => new(true, true, true, true);
        public int SendCount { get; private set; }
        public EmailProviderSendOutcome Next { get; set; } = EmailProviderSendOutcome.Accepted;
        public EmailProviderFetchResult FetchResult { get; set; } =
            new(true, null, null, 42, [], []);

        public Task<EmailProviderVerifyResult> VerifyAsync(
            EmailConnectionRecord connection,
            string secretJson,
            TimeSpan timeout,
            LocalEmailHostAllowlist allowlist,
            CancellationToken cancellationToken) =>
            Task.FromResult(new EmailProviderVerifyResult(
                true, null, null, connection.AccountLabel, ["send", "fetch", "verify"]));

        public async Task<EmailProviderSendResult> SendAsync(
            EmailProviderSendRequest request,
            LocalEmailHostAllowlist allowlist,
            CancellationToken cancellationToken)
        {
            SendCount++;
            if (Next == EmailProviderSendOutcome.PreHandoffRetryable)
            {
                return EmailProviderSendResult.PreHandoffRetryable(
                    "provider.retryable", "Temporary provider failure.");
            }

            await request.BeforeHandoff(cancellationToken).ConfigureAwait(false);
            return Next switch
            {
                EmailProviderSendOutcome.Accepted => EmailProviderSendResult.Accepted(
                    "smtp:message-1", null, "<message-1@example.com>"),
                EmailProviderSendOutcome.PreHandoffFailed => EmailProviderSendResult.PreHandoffFailed(
                    "provider.rejected", "Provider rejected the message."),
                EmailProviderSendOutcome.PostHandoffRejected => EmailProviderSendResult.PostHandoffRejected(
                    "provider.rejected", "Provider rejected the message after handoff."),
                _ => EmailProviderSendResult.UnknownResult(
                    "provider.unknown", "Provider outcome is unknown."),
            };
        }

        public Task<EmailProviderFetchResult> FetchAsync(
            EmailProviderFetchRequest request,
            LocalEmailHostAllowlist allowlist,
            CancellationToken cancellationToken) =>
            Task.FromResult(FetchResult);
    }

    private sealed class FakeVault : IEmailSecretVault
    {
        public string? Secret { get; set; }

        public Task<EmailSecretVaultStatus> GetStatusAsync(
            string organizationId,
            string connectionId,
            CancellationToken cancellationToken) =>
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
            string organizationId,
            string connectionId,
            CancellationToken cancellationToken)
        {
            Secret = null;
            return Task.FromResult(new EmailSecretVaultStatus(false, true, false, null));
        }

        public Task<string?> ResolveAsync(
            string organizationId,
            string connectionId,
            CancellationToken cancellationToken) =>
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
            string organizationId,
            string projectId,
            string userId,
            string permission) =>
            _permissions.Add($"{organizationId}/{projectId}/{userId}/{permission}");

        public void RemoveProjectPermission(
            string organizationId,
            string projectId,
            string userId,
            string permission) =>
            _permissions.Remove($"{organizationId}/{projectId}/{userId}/{permission}");

        public bool IsActiveHuman(string organizationId, string userId) =>
            _active.Contains($"{organizationId}/{userId}");

        public bool HasProjectPermission(
            string organizationId,
            string projectId,
            string userId,
            string permission) =>
            _permissions.Contains($"{organizationId}/{projectId}/{userId}/{permission}");
    }

    private sealed class FakeTime(DateTimeOffset start) : TimeProvider
    {
        private DateTimeOffset _now = start;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan duration) => _now = _now.Add(duration);
    }
}
