using System.Security.Cryptography;
using System.Text;
using CronusFlow.Platform;

namespace CronusFlow.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class PlatformContractTests
{
    [Fact]
    public async Task Support_access_grant_scope_consent_approval_lifecycle_and_audit()
    {
        using var fixture = new PlatformTestFixture();
        var (_, _, actor) = await fixture.CreateAccountAsync();
        var second = await fixture.Admin.BootstrapOperatorAsync(
            new BootstrapOperatorRequest(
                "op_second",
                "https://idp.example/operators",
                "second-subject",
                "Second Operator",
                "second@example.com",
                "op_owner"),
            CancellationToken.None);
        await fixture.Admin.LinkOrganizationAsync(
            new LinkOrganizationRequest(actor, "acc_demo", "org_support", AccountOrganizationRelationships.Primary),
            CancellationToken.None);
        var owner = PlatformActor.Operator("op_owner");
        var approver = PlatformActor.Operator(second.OperatorId);

        await Assert.ThrowsAsync<PlatformValidationException>(() =>
            fixture.Plane.Support.RequestAsync(
                new RequestSupportAccessRequest(owner, "sup_bad", "acc_demo", "org_support",
                    SupportAccessScopes.AccountMetadata, "bad scope"),
                CancellationToken.None));
        await Assert.ThrowsAsync<PlatformValidationException>(() =>
            fixture.Plane.Support.RequestAsync(
                new RequestSupportAccessRequest(owner, "sup_bad2", "acc_demo", null,
                    SupportAccessScopes.OrganizationRead, "missing org"),
                CancellationToken.None));
        var unlinked = await Assert.ThrowsAsync<PlatformConflictException>(() =>
            fixture.Plane.Support.RequestAsync(
                new RequestSupportAccessRequest(owner, "sup_bad3", "acc_demo", "org_missing",
                    SupportAccessScopes.OrganizationRead, "missing link"),
                CancellationToken.None));
        Assert.Equal("organization_scope_required", unlinked.Code);
        await Assert.ThrowsAsync<PlatformValidationException>(() =>
            fixture.Plane.Support.RequestAsync(
                new RequestSupportAccessRequest(owner, "sup_bad4", "acc_demo", "org_support",
                    SupportAccessScopes.OrganizationWrite, "write without consent"),
                CancellationToken.None));

        var metadata = await fixture.Plane.Support.RequestAsync(
            new RequestSupportAccessRequest(owner, "sup_meta", "acc_demo", null,
                SupportAccessScopes.AccountMetadata, "metadata review"),
            CancellationToken.None);
        Assert.Equal(SupportAccessGrantStatuses.Requested, metadata.Status);
        Assert.Null(metadata.OrganizationId);

        var write = await fixture.Plane.Support.RequestAsync(
            new RequestSupportAccessRequest(owner, "sup_write", "acc_demo", "org_support",
                SupportAccessScopes.OrganizationWrite, "customer approved write",
                "user_owner", "consent-ref-001"),
            CancellationToken.None);
        Assert.Equal("user_owner", write.CustomerConsentByUserId);
        Assert.Equal("consent-ref-001", write.ConsentReference);

        var selfApprove = await Assert.ThrowsAsync<PlatformAccessDeniedException>(() =>
            fixture.Plane.Support.ApproveAsync(new SupportAccessActionRequest(owner, "sup_meta"), CancellationToken.None));
        Assert.Equal(PlatformErrorCodes.AccessDenied, selfApprove.Code);
        var approved = await fixture.Plane.Support.ApproveAsync(
            new SupportAccessActionRequest(approver, "sup_meta"),
            CancellationToken.None);
        Assert.Equal(SupportAccessGrantStatuses.Approved, approved.Status);
        Assert.Equal("op_second", approved.ApprovedByOperatorId);

        var read = await fixture.Plane.Support.RequestAsync(
            new RequestSupportAccessRequest(owner, "sup_read", "acc_demo", "org_support",
                SupportAccessScopes.OrganizationRead, "read support"),
            CancellationToken.None);
        await fixture.Plane.Support.ApproveAsync(new SupportAccessActionRequest(approver, "sup_read"), CancellationToken.None);
        var expires = fixture.Clock.UtcNow.AddHours(1);
        var active = await fixture.Plane.Support.ActivateAsync(
            new ActivateSupportAccessRequest(approver, "sup_read", expires),
            CancellationToken.None);
        Assert.Equal(SupportAccessGrantStatuses.Active, active.Status);
        Assert.Equal(expires, active.ExpiresAt);
        var activeAgain = await fixture.Plane.Support.ActivateAsync(
            new ActivateSupportAccessRequest(approver, "sup_read", expires),
            CancellationToken.None);
        Assert.Equal(active.RowVersion, activeAgain.RowVersion);

        var duplicate = await fixture.Plane.Support.RequestAsync(
            new RequestSupportAccessRequest(owner, "sup_read_2", "acc_demo", "org_support",
                SupportAccessScopes.OrganizationRead, "second concurrent read"),
            CancellationToken.None);
        await fixture.Plane.Support.ApproveAsync(new SupportAccessActionRequest(approver, duplicate.GrantId), CancellationToken.None);
        var duplicateActive = await Assert.ThrowsAsync<PlatformConflictException>(() =>
            fixture.Plane.Support.ActivateAsync(
                new ActivateSupportAccessRequest(approver, duplicate.GrantId, expires),
                CancellationToken.None));
        Assert.Equal(PlatformErrorCodes.Duplicate, duplicateActive.Code);

        var revoked = await fixture.Plane.Support.RevokeAsync(
            new SupportAccessActionRequest(approver, "sup_read", "finished"),
            CancellationToken.None);
        Assert.Equal(SupportAccessGrantStatuses.Revoked, revoked.Status);
        Assert.NotNull(revoked.RevokedAt);

        await fixture.Plane.Support.ApproveAsync(new SupportAccessActionRequest(approver, "sup_write"), CancellationToken.None);
        var expiring = await fixture.Plane.Support.ActivateAsync(
            new ActivateSupportAccessRequest(approver, "sup_write", fixture.Clock.UtcNow.AddMinutes(10)),
            CancellationToken.None);
        fixture.Clock.Advance(TimeSpan.FromMinutes(11));
        var expired = await fixture.Plane.Support.ExpireAsync(
            new SupportAccessActionRequest(PlatformActor.System("clock"), expiring.GrantId),
            CancellationToken.None);
        Assert.Equal(SupportAccessGrantStatuses.Expired, expired.Status);
        Assert.Equal(expired.RowVersion,
            (await fixture.Plane.Support.ExpireAsync(
                new SupportAccessActionRequest(PlatformActor.System("clock"), expiring.GrantId),
                CancellationToken.None)).RowVersion);

        var deniedRequest = await fixture.Plane.Support.RequestAsync(
            new RequestSupportAccessRequest(owner, "sup_deny", "acc_demo", null,
                SupportAccessScopes.DiagnosticBundle, "diagnostics"),
            CancellationToken.None);
        var denied = await fixture.Plane.Support.DenyAsync(
            new SupportAccessActionRequest(approver, deniedRequest.GrantId, "not justified"),
            CancellationToken.None);
        Assert.Equal(SupportAccessGrantStatuses.Denied, denied.Status);
        await Assert.ThrowsAsync<PlatformInvalidTransitionException>(() =>
            fixture.Plane.Support.ApproveAsync(
                new SupportAccessActionRequest(approver, deniedRequest.GrantId),
                CancellationToken.None));

        var audit = await fixture.Store.ListAuditEventsAsync(100, CancellationToken.None);
        Assert.Contains(audit, item => item.Action == "support_grant.requested" && item.AccountId == "acc_demo");
        Assert.Contains(audit, item => item.Action == "support_grant.approved" && item.TargetId == "sup_meta");
        Assert.Contains(audit, item => item.Action == "support_grant.activated" && item.TargetId == "sup_read");
        Assert.Contains(audit, item => item.Action == "support_grant.revoked" && item.TargetId == "sup_read");
        Assert.Contains(audit, item => item.Action == "support_grant.expired" && item.TargetId == "sup_write");
        Assert.Contains(audit, item => item.Action == "support_grant.denied" && item.TargetId == "sup_deny");
    }

    [Fact]
    public async Task Data_export_job_contract_states_support_grant_scope_and_audit()
    {
        using var fixture = new PlatformTestFixture();
        var (_, _, actor) = await fixture.CreateAccountAsync();
        var second = await fixture.Admin.BootstrapOperatorAsync(
            new BootstrapOperatorRequest(
                "op_second",
                "https://idp.example/operators",
                "second-subject",
                "Second Operator",
                "second@example.com",
                "op_owner"),
            CancellationToken.None);
        await fixture.Admin.LinkOrganizationAsync(
            new LinkOrganizationRequest(actor, "acc_demo", "org_export", AccountOrganizationRelationships.Primary),
            CancellationToken.None);
        var owner = PlatformActor.Operator("op_owner");
        var approver = PlatformActor.Operator(second.OperatorId);
        var customer = PlatformActor.Customer("user_owner");

        var grant = await fixture.Plane.Support.RequestAsync(
            new RequestSupportAccessRequest(owner, "sup_export", "acc_demo", "org_export",
                SupportAccessScopes.OrganizationRead, "support export"),
            CancellationToken.None);
        var notActive = await Assert.ThrowsAsync<PlatformConflictException>(() =>
            fixture.Plane.Exports.CreateAsync(
                new CreateDataExportJobRequest(owner, "exp_denied", "acc_demo", "org_export", grant.GrantId),
                CancellationToken.None));
        Assert.Equal("support_grant_required", notActive.Code);

        var unlinked = await Assert.ThrowsAsync<PlatformConflictException>(() =>
            fixture.Plane.Exports.CreateAsync(
                new CreateDataExportJobRequest(customer, "exp_unlinked", "acc_demo", "org_missing"),
                CancellationToken.None));
        Assert.Equal("organization_not_linked", unlinked.Code);
        await Assert.ThrowsAsync<PlatformAccessDeniedException>(() =>
            fixture.Plane.Exports.CreateAsync(
                new CreateDataExportJobRequest(customer, "exp_customer_grant", "acc_demo", "org_export", grant.GrantId),
                CancellationToken.None));

        var customerJob = await fixture.Plane.Exports.CreateAsync(
            new CreateDataExportJobRequest(customer, "exp_customer", "acc_demo", "org_export"),
            CancellationToken.None);
        Assert.Equal(DataExportJobStatuses.Queued, customerJob.Status);
        Assert.Equal("user_owner", customerJob.RequestedByUserId);
        Assert.Null(customerJob.RequestedByOperatorId);

        await fixture.Plane.Support.ApproveAsync(new SupportAccessActionRequest(approver, grant.GrantId), CancellationToken.None);
        await fixture.Plane.Support.ActivateAsync(
            new ActivateSupportAccessRequest(approver, grant.GrantId, fixture.Clock.UtcNow.AddHours(2)),
            CancellationToken.None);
        var operatorJob = await fixture.Plane.Exports.CreateAsync(
            new CreateDataExportJobRequest(owner, "exp_operator", "acc_demo", "org_export", grant.GrantId),
            CancellationToken.None);
        Assert.Equal("op_owner", operatorJob.RequestedByOperatorId);
        Assert.Equal(grant.GrantId, operatorJob.SupportGrantId);

        var incomplete = await Assert.ThrowsAsync<PlatformInvalidTransitionException>(() =>
            fixture.Plane.Exports.CompleteAsync(
                new CompleteDataExportJobRequest(owner, "exp_customer", "tenants/acc_demo/org_export/exports/exp_customer.json",
                    10, new string('a', 64), fixture.Clock.UtcNow.AddDays(1)),
                CancellationToken.None));
        Assert.Equal(PlatformErrorCodes.InvalidTransition, incomplete.Code);

        var running = await fixture.Plane.Exports.StartAsync(
            new DataExportJobActionRequest(owner, "exp_customer"),
            CancellationToken.None);
        Assert.Equal(DataExportJobStatuses.Running, running.Status);
        Assert.NotNull(running.StartedAt);
        var ready = await fixture.Plane.Exports.CompleteAsync(
            new CompleteDataExportJobRequest(owner, "exp_customer", "tenants/acc_demo/org_export/exports/exp_customer.json",
                10, new string('a', 64), fixture.Clock.UtcNow.AddDays(1), "key-ref-1"),
            CancellationToken.None);
        Assert.Equal(DataExportJobStatuses.Ready, ready.Status);
        Assert.NotNull(ready.CompletedAt);
        Assert.Equal("key-ref-1", ready.EncryptionKeyRef);
        Assert.Equal(ready.RowVersion,
            (await fixture.Plane.Exports.CompleteAsync(
                new CompleteDataExportJobRequest(owner, "exp_customer", "tenants/acc_demo/org_export/exports/exp_customer.json",
                    10, new string('a', 64), fixture.Clock.UtcNow.AddDays(1)),
                CancellationToken.None)).RowVersion);

        fixture.Clock.Advance(TimeSpan.FromDays(2));
        var expired = await fixture.Plane.Exports.ExpireAsync(
            new DataExportJobActionRequest(PlatformActor.System("clock"), "exp_customer"),
            CancellationToken.None);
        Assert.Equal(DataExportJobStatuses.Expired, expired.Status);

        var failing = await fixture.Plane.Exports.CreateAsync(
            new CreateDataExportJobRequest(customer, "exp_fail", "acc_demo", "org_export"),
            CancellationToken.None);
        var failed = await fixture.Plane.Exports.FailAsync(
            new FailDataExportJobRequest(owner, failing.ExportId, "export_interrupted", "worker stopped"),
            CancellationToken.None);
        Assert.Equal(DataExportJobStatuses.Failed, failed.Status);
        Assert.Equal("export_interrupted", failed.ErrorCode);
        await Assert.ThrowsAsync<PlatformInvalidTransitionException>(() =>
            fixture.Plane.Exports.StartAsync(new DataExportJobActionRequest(owner, failing.ExportId), CancellationToken.None));

        var cancelling = await fixture.Plane.Exports.CreateAsync(
            new CreateDataExportJobRequest(customer, "exp_cancel", "acc_demo", "org_export"),
            CancellationToken.None);
        var cancelled = await fixture.Plane.Exports.CancelAsync(
            new DataExportJobActionRequest(customer, cancelling.ExportId, "not needed"),
            CancellationToken.None);
        Assert.Equal(DataExportJobStatuses.Cancelled, cancelled.Status);
        Assert.Equal(cancelled.RowVersion,
            (await fixture.Plane.Exports.CancelAsync(
                new DataExportJobActionRequest(customer, cancelling.ExportId),
                CancellationToken.None)).RowVersion);

        var audit = await fixture.Store.ListAuditEventsAsync(200, CancellationToken.None);
        Assert.Contains(audit, item => item.Action == "data_export.queued" && item.OrganizationId == "org_export");
        Assert.Contains(audit, item => item.Action == "data_export.completed" && item.TargetId == "exp_customer");
        Assert.Contains(audit, item => item.Action == "data_export.failed" && item.TargetId == "exp_fail");
        Assert.Contains(audit, item => item.Action == "data_export.cancelled" && item.TargetId == "exp_cancel");
        Assert.Contains(audit, item => item.Action == "data_export.expired" && item.TargetId == "exp_customer");
    }

    [Fact]
    public async Task Deletion_job_contract_states_certificate_retry_and_audit()
    {
        using var fixture = new PlatformTestFixture();
        var (_, _, actor) = await fixture.CreateAccountAsync();
        await fixture.Admin.LinkOrganizationAsync(
            new LinkOrganizationRequest(actor, "acc_demo", "org_del", AccountOrganizationRelationships.Primary),
            CancellationToken.None);
        await Assert.ThrowsAsync<PlatformAccessDeniedException>(() =>
            fixture.Plane.Deletions.CreateAsync(
                new CreateDeletionJobRequest(PlatformActor.Customer("user_owner"), "del_denied", "acc_demo", "org_del",
                    DeletionJobKinds.OrganizationHardDelete),
                CancellationToken.None));
        var unlinked = await Assert.ThrowsAsync<PlatformConflictException>(() =>
            fixture.Plane.Deletions.CreateAsync(
                new CreateDeletionJobRequest(actor, "del_unlinked", "acc_demo", "org_missing",
                    DeletionJobKinds.OrganizationHardDelete),
                CancellationToken.None));
        Assert.Equal("organization_not_linked", unlinked.Code);

        var job = await fixture.Plane.Deletions.CreateAsync(
            new CreateDeletionJobRequest(actor, "del_job", "acc_demo", "org_del",
                DeletionJobKinds.OrganizationHardDelete, fixture.Clock.UtcNow.AddHours(1)),
            CancellationToken.None);
        Assert.Equal(DeletionJobStatuses.Queued, job.Status);
        Assert.Equal(actor.ActorId, job.RequestedByActorId);
        await Assert.ThrowsAsync<PlatformInvalidTransitionException>(() =>
            fixture.Plane.Deletions.BeginVerificationAsync(new DeletionJobActionRequest(actor, "del_job"), CancellationToken.None));
        var running = await fixture.Plane.Deletions.StartAsync(new DeletionJobActionRequest(actor, "del_job"), CancellationToken.None);
        Assert.Equal(DeletionJobStatuses.Running, running.Status);
        Assert.NotNull(running.StartedAt);
        await Assert.ThrowsAsync<PlatformInvalidTransitionException>(() =>
            fixture.Plane.Deletions.CompleteAsync(
                new CompleteDeletionJobRequest(actor, "del_job", "certificates/del_job.json", new string('b', 64)),
                CancellationToken.None));
        var verifying = await fixture.Plane.Deletions.BeginVerificationAsync(
            new DeletionJobActionRequest(actor, "del_job"),
            CancellationToken.None);
        Assert.Equal(DeletionJobStatuses.Verifying, verifying.Status);
        var succeeded = await fixture.Plane.Deletions.CompleteAsync(
            new CompleteDeletionJobRequest(actor, "del_job", "certificates/del_job.json", new string('b', 64)),
            CancellationToken.None);
        Assert.Equal(DeletionJobStatuses.Succeeded, succeeded.Status);
        Assert.Equal("certificates/del_job.json", succeeded.CertificateObjectKey);
        Assert.Equal(new string('b', 64), succeeded.CertificateSha256);
        Assert.NotNull(succeeded.CompletedAt);
        await Assert.ThrowsAsync<PlatformInvalidTransitionException>(() =>
            fixture.Plane.Deletions.RetryAsync(new DeletionJobActionRequest(actor, "del_job"), CancellationToken.None));

        var retryJob = await fixture.Plane.Deletions.CreateAsync(
            new CreateDeletionJobRequest(actor, "del_retry", "acc_demo", "org_del", DeletionJobKinds.RetentionPurge),
            CancellationToken.None);
        await fixture.Plane.Deletions.StartAsync(new DeletionJobActionRequest(actor, retryJob.DeletionId), CancellationToken.None);
        var failed = await fixture.Plane.Deletions.FailAsync(
            new FailDeletionJobRequest(actor, retryJob.DeletionId, "purge_failed", "temporary failure"),
            CancellationToken.None);
        Assert.Equal(DeletionJobStatuses.Failed, failed.Status);
        Assert.Equal("purge_failed", failed.ErrorCode);
        var queued = await fixture.Plane.Deletions.RetryAsync(
            new DeletionJobActionRequest(actor, retryJob.DeletionId, "retry now"),
            CancellationToken.None);
        Assert.Equal(DeletionJobStatuses.Queued, queued.Status);
        Assert.Null(queued.ErrorCode);
        Assert.Null(queued.StartedAt);
        await fixture.Plane.Deletions.StartAsync(new DeletionJobActionRequest(actor, retryJob.DeletionId), CancellationToken.None);
        await fixture.Plane.Deletions.BeginVerificationAsync(new DeletionJobActionRequest(actor, retryJob.DeletionId), CancellationToken.None);
        var retried = await fixture.Plane.Deletions.CompleteAsync(
            new CompleteDeletionJobRequest(actor, retryJob.DeletionId, "certificates/del_retry.json", new string('c', 64)),
            CancellationToken.None);
        Assert.Equal(DeletionJobStatuses.Succeeded, retried.Status);

        var audit = await fixture.Store.ListAuditEventsAsync(200, CancellationToken.None);
        Assert.Contains(audit, item => item.Action == "deletion_job.queued" && item.TargetId == "del_job");
        Assert.Contains(audit, item => item.Action == "deletion_job.started" && item.TargetId == "del_job");
        Assert.Contains(audit, item => item.Action == "deletion_job.verification_started" && item.TargetId == "del_job");
        Assert.Contains(audit, item => item.Action == "deletion_job.succeeded" && item.TargetId == "del_job");
        Assert.Contains(audit, item => item.Action == "deletion_job.failed" && item.TargetId == "del_retry");
        Assert.Contains(audit, item => item.Action == "deletion_job.retried" && item.TargetId == "del_retry");
        Assert.Contains(audit, item => item.Action == "deletion_job.succeeded" && item.TargetId == "del_retry");
    }

    [Fact]
    public async Task Module_registry_collects_counts_failure_evidence_and_is_idempotent()
    {
        var registry = new PlatformModuleRegistry();
        var projects = new TestModuleHook(PlatformModuleNames.Projects, 4, 7) { FailFirstProvision = true };
        var reporting = new TestModuleHook(PlatformModuleNames.Reporting, 2, 3);
        registry.Register(projects);
        registry.Register(reporting);
        var scope = new PlatformModuleScope("acc_hook", "org_hook");

        Assert.Throws<PlatformConflictException>(() => registry.Register(new TestModuleHook(PlatformModuleNames.Projects, 1, 1)));
        Assert.Throws<PlatformValidationException>(() => registry.Register(new TestModuleHook("unknown_module", 1, 1)));
        await Assert.ThrowsAsync<PlatformValidationException>(() =>
            registry.ProvisionAllAsync(new PlatformModuleScope("", "org_hook"), "idem-mod-001", CancellationToken.None));
        await Assert.ThrowsAsync<PlatformValidationException>(() =>
            registry.ProvisionAllAsync(scope, "short", CancellationToken.None));

        var first = await registry.ProvisionAllAsync(scope, "idem-mod-001", CancellationToken.None);
        Assert.False(first.Succeeded);
        Assert.False(first.Complete);
        Assert.Equal(["projects"], first.FailedModules);
        Assert.Contains(PlatformModuleNames.Organization, first.PendingModules);
        Assert.DoesNotContain(PlatformModuleNames.Projects, first.PendingModules);
        var failedEvidence = first.Evidence.Single(item => item.ModuleName == PlatformModuleNames.Projects);
        Assert.False(failedEvidence.Succeeded);
        Assert.Equal("hook_busy", failedEvidence.FailureCode);
        Assert.Equal(0, failedEvidence.RecordsProcessed);
        var reportingEvidence = first.Evidence.Single(item => item.ModuleName == PlatformModuleNames.Reporting);
        Assert.True(reportingEvidence.Succeeded);
        Assert.Equal(2, reportingEvidence.RecordsProcessed);
        Assert.Equal(scope, reportingEvidence.Scope);
        Assert.Equal("idem-mod-001", reportingEvidence.IdempotencyKey);
        Assert.Equal(1, projects.ProvisionCalls);
        Assert.Equal(1, reporting.ProvisionCalls);

        var retry = await registry.ProvisionAllAsync(scope, "idem-mod-001", CancellationToken.None);
        Assert.True(retry.Succeeded);
        Assert.False(retry.Complete);
        Assert.Empty(retry.FailedModules);
        Assert.Equal(2, projects.ProvisionCalls);
        Assert.Equal(1, reporting.ProvisionCalls);
        Assert.Equal(4, retry.Evidence.Single(item => item.ModuleName == PlatformModuleNames.Projects).RecordsProcessed);
        Assert.Equal(2, retry.Evidence.Single(item => item.ModuleName == PlatformModuleNames.Reporting).RecordsProcessed);

        var newKey = await registry.ProvisionAllAsync(scope, "idem-mod-002", CancellationToken.None);
        Assert.True(newKey.Succeeded);
        Assert.Equal(3, projects.ProvisionCalls);
        Assert.Equal(2, reporting.ProvisionCalls);

        var purge = await registry.PurgeAllAsync(scope, "idem-purge-001", CancellationToken.None);
        Assert.True(purge.Succeeded);
        Assert.False(purge.Complete);
        Assert.Equal(7, purge.Evidence.Single(item => item.ModuleName == PlatformModuleNames.Projects).RecordsProcessed);
        Assert.Equal(1, projects.PurgeCalls);
        var purgeRetry = await registry.PurgeAllAsync(scope, "idem-purge-001", CancellationToken.None);
        Assert.True(purgeRetry.Succeeded);
        Assert.Equal(1, projects.PurgeCalls);
        Assert.Equal(1, reporting.PurgeCalls);

        var mismatched = new PlatformModuleRegistry();
        mismatched.Register(new MismatchedEvidenceHook());
        var invalid = await mismatched.ProvisionAllAsync(scope, "idem-bad-001", CancellationToken.None);
        Assert.False(invalid.Succeeded);
        Assert.Equal("invalid_module_evidence", invalid.Evidence.Single().FailureCode);

        var fullRegistry = new PlatformModuleRegistry();
        foreach (var moduleName in PlatformModuleNames.All)
        {
            fullRegistry.Register(new TestModuleHook(moduleName, 1, 1));
        }

        var complete = await fullRegistry.PurgeAllAsync(scope, "idem-complete-001", CancellationToken.None);
        Assert.True(complete.Succeeded);
        Assert.True(complete.Complete);
        Assert.Empty(complete.PendingModules);
        Assert.Equal(PlatformModuleNames.All.Length, complete.Evidence.Count);
    }

    [Fact]
    public async Task Object_storage_contract_scopes_keys_retention_idempotency_and_traversal()
    {
        var storage = new FakeObjectStorage();
        var scope = new ObjectStorageScope("acc_store", "org_store");
        var otherScope = new ObjectStorageScope("acc_other", "org_store");
        var content = Encoding.UTF8.GetBytes("{\"export\":true}");
        var request = new ObjectStoragePutRequest(
            scope,
            "exports/export-1.json",
            content,
            "application/json",
            ObjectStorageRetentionClass.Export,
            new DateTimeOffset(2027, 2, 1, 0, 0, 0, TimeSpan.Zero),
            new Dictionary<string, string> { ["exportId"] = "exp_1" });
        var stored = await storage.PutAsync(request, "idem-obj-001", CancellationToken.None);
        Assert.Equal("tenants/acc_store/org_store/exports/export-1.json", stored.Key);
        Assert.Equal(content.LongLength, stored.SizeBytes);
        Assert.Equal(64, stored.Sha256.Length);
        Assert.Equal(ObjectStorageRetentionClass.Export, stored.RetentionClass);
        Assert.Equal("application/json", stored.ContentType);
        Assert.Equal("exp_1", stored.Metadata["exportId"]);
        Assert.Equal(request.ExpiresAt, stored.ExpiresAt);

        var metadata = await storage.GetMetadataAsync(scope, "exports/export-1.json", CancellationToken.None);
        Assert.Equal(stored, metadata);
        var read = await storage.GetAsync(scope, "exports/export-1.json", CancellationToken.None);
        Assert.NotNull(read);
        Assert.Equal(content, read!.Content);
        Assert.Equal(stored, read.Info);
        Assert.Null(await storage.GetAsync(otherScope, "exports/export-1.json", CancellationToken.None));

        var retry = await storage.PutAsync(request, "idem-obj-001", CancellationToken.None);
        Assert.Equal(stored, retry);
        var newIdempotencySameContent = await storage.PutAsync(request, "idem-obj-002", CancellationToken.None);
        Assert.Equal(stored, newIdempotencySameContent);

        var differentContent = new ObjectStoragePutRequest(
            scope,
            "exports/export-1.json",
            Encoding.UTF8.GetBytes("{\"export\":false}"),
            "application/json",
            ObjectStorageRetentionClass.Export);
        var conflict = await Assert.ThrowsAsync<PlatformConflictException>(() =>
            storage.PutAsync(differentContent, "idem-obj-003", CancellationToken.None));
        Assert.Equal("object_conflict", conflict.Code);
        var idempotencyConflict = await Assert.ThrowsAsync<PlatformConflictException>(() =>
            storage.PutAsync(differentContent, "idem-obj-001", CancellationToken.None));
        Assert.Equal("object_conflict", idempotencyConflict.Code);

        foreach (var badKey in new[] { "../etc/passwd", "/absolute/key", "nested//empty", "back\\slash", "nested/./dot" })
        {
            await Assert.ThrowsAsync<PlatformValidationException>(() =>
                storage.PutAsync(request with { RelativeKey = badKey }, "idem-obj-bad-001", CancellationToken.None));
        }

        await Assert.ThrowsAsync<PlatformValidationException>(() =>
            storage.PutAsync(request, "short", CancellationToken.None));
        await Assert.ThrowsAsync<PlatformValidationException>(() =>
            storage.PutAsync(request with { Scope = new ObjectStorageScope(string.Empty, "org_store") }, "idem-obj-bad-002", CancellationToken.None));
        var certificate = await storage.PutAsync(
            new ObjectStoragePutRequest(
                scope,
                "certificates/deletion-1.json",
                Encoding.UTF8.GetBytes("{\"deleted\":true}"),
                "application/json",
                ObjectStorageRetentionClass.Certificate),
            "idem-obj-004",
            CancellationToken.None);
        Assert.Equal(ObjectStorageRetentionClass.Certificate, certificate.RetentionClass);
        Assert.True(await storage.DeleteAsync(scope, "exports/export-1.json", CancellationToken.None));
        Assert.False(await storage.DeleteAsync(scope, "exports/export-1.json", CancellationToken.None));
        Assert.Null(await storage.GetMetadataAsync(scope, "exports/export-1.json", CancellationToken.None));
        Assert.Null(await storage.GetAsync(scope, "exports/export-1.json", CancellationToken.None));
        Assert.NotNull(await storage.GetAsync(scope, "certificates/deletion-1.json", CancellationToken.None));
    }

    private sealed class TestModuleHook : IPlatformModuleHook
    {
        private readonly int _provisionRecords;
        private readonly int _purgeRecords;

        public TestModuleHook(string moduleName, int provisionRecords, int purgeRecords)
        {
            ModuleName = moduleName;
            _provisionRecords = provisionRecords;
            _purgeRecords = purgeRecords;
        }

        public string ModuleName { get; }

        public bool FailFirstProvision { get; set; }

        public int ProvisionCalls { get; private set; }

        public int PurgeCalls { get; private set; }

        public Task<PlatformModuleOperationEvidence> ProvisionAsync(
            PlatformModuleScope scope,
            string idempotencyKey,
            CancellationToken cancellationToken)
        {
            ProvisionCalls += 1;
            if (FailFirstProvision && ProvisionCalls == 1)
            {
                throw new PlatformConflictException("Module hook busy.", "hook_busy");
            }

            return Task.FromResult(new PlatformModuleOperationEvidence(
                ModuleName,
                "provision",
                scope,
                idempotencyKey,
                true,
                _provisionRecords));
        }

        public Task<PlatformModuleOperationEvidence> PurgeAsync(
            PlatformModuleScope scope,
            string idempotencyKey,
            CancellationToken cancellationToken)
        {
            PurgeCalls += 1;
            return Task.FromResult(new PlatformModuleOperationEvidence(
                ModuleName,
                "purge",
                scope,
                idempotencyKey,
                true,
                _purgeRecords));
        }
    }

    private sealed class MismatchedEvidenceHook : IPlatformModuleHook
    {
        public string ModuleName => PlatformModuleNames.Calendar;

        public Task<PlatformModuleOperationEvidence> ProvisionAsync(
            PlatformModuleScope scope,
            string idempotencyKey,
            CancellationToken cancellationToken) =>
            Task.FromResult(new PlatformModuleOperationEvidence(
                ModuleName,
                "provision",
                new PlatformModuleScope("wrong_account", "org_hook"),
                idempotencyKey,
                true,
                1));

        public Task<PlatformModuleOperationEvidence> PurgeAsync(
            PlatformModuleScope scope,
            string idempotencyKey,
            CancellationToken cancellationToken) =>
            ProvisionAsync(scope, idempotencyKey, cancellationToken);
    }

    private sealed class FakeObjectStorage : IObjectStorage
    {
        private readonly Dictionary<string, (ObjectStorageObject Info, byte[] Content)> _objects = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _idempotency = new(StringComparer.Ordinal);

        public Task<ObjectStorageObject> PutAsync(
            ObjectStoragePutRequest request,
            string idempotencyKey,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = ObjectStorageContract.ValidatePutRequest(request, idempotencyKey);
            var fullKey = ObjectStorageContract.BuildKey(request.Scope, request.RelativeKey);
            var sha = Convert.ToHexString(SHA256.HashData(request.Content)).ToLowerInvariant();
            var idempotencyEntry = $"{fullKey}|{key}";
            if (_idempotency.TryGetValue(idempotencyEntry, out var existingSha))
            {
                if (existingSha != sha)
                {
                    throw new PlatformConflictException(
                        "The idempotency key was used with different object content.",
                        "object_conflict");
                }

                return Task.FromResult(_objects[fullKey].Info);
            }

            if (_objects.TryGetValue(fullKey, out var existing))
            {
                if (existing.Info.Sha256 != sha)
                {
                    throw new PlatformConflictException(
                        "An object with this key already exists with different content.",
                        "object_conflict");
                }

                _idempotency[idempotencyEntry] = sha;
                return Task.FromResult(existing.Info);
            }

            var metadata = request.Metadata is null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(request.Metadata, StringComparer.Ordinal);
            var info = new ObjectStorageObject(
                request.Scope.AccountId,
                request.Scope.OrganizationId,
                request.RelativeKey,
                fullKey,
                request.Content.LongLength,
                sha,
                request.ContentType,
                request.RetentionClass,
                DateTimeOffset.UtcNow,
                request.ExpiresAt,
                metadata);
            _objects[fullKey] = (info, request.Content.ToArray());
            _idempotency[idempotencyEntry] = sha;
            return Task.FromResult(info);
        }

        public Task<ObjectStorageObject?> GetMetadataAsync(
            ObjectStorageScope scope,
            string relativeKey,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ObjectStorageContract.ValidateScopeAndKey(scope, relativeKey);
            var fullKey = ObjectStorageContract.BuildKey(scope, relativeKey);
            return Task.FromResult(_objects.TryGetValue(fullKey, out var entry) ? entry.Info : null);
        }

        public Task<ObjectStorageRead?> GetAsync(
            ObjectStorageScope scope,
            string relativeKey,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ObjectStorageContract.ValidateScopeAndKey(scope, relativeKey);
            var fullKey = ObjectStorageContract.BuildKey(scope, relativeKey);
            return Task.FromResult(_objects.TryGetValue(fullKey, out var entry)
                ? new ObjectStorageRead(entry.Info, entry.Content.ToArray())
                : null);
        }

        public Task<bool> DeleteAsync(
            ObjectStorageScope scope,
            string relativeKey,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            ObjectStorageContract.ValidateScopeAndKey(scope, relativeKey);
            var fullKey = ObjectStorageContract.BuildKey(scope, relativeKey);
            return Task.FromResult(_objects.Remove(fullKey));
        }
    }
}
