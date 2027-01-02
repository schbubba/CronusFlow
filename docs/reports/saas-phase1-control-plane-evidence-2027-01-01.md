# SaaS Phase 1 control-plane acceptance evidence

Status: **Phase 1 control-plane foundation, 2027-01-01.** This record captures
local evidence for the first seven Phase 1 issues (`P1CP-01` to `P1CP-07`,
#1361–#1367) on one feature branch. It does not enable hosted traffic, billing
or a public customer UI. It does not claim managed RDS, RLS or live
identity-provider acceptance. Self-hosted SQLite and local authentication are
unchanged.

Note (2027-01-02): this dated record uses historical `StoryForge.*` project
names. Current names are `CronusFlow.*`; see the
[CronusFlow rebrand verification](cronusflow-rebrand-verification-2027-01-01.md).

Related records:
[Phase 1 and Phase 2 issue map](../design/saas-phase1-phase2-issue-map.md),
[SaaS implementation roadmap](../design/saas-implementation-roadmap.md),
[SaaS domain model](../design/saas-domain-model.md),
[control-plane operator runbook](../saas-control-plane-runbook.md),
[module lifecycle and object-storage contracts](../design/saas-platform-module-lifecycle-contracts.md)
and [documentation index](../README.md).

## 1. Issue evidence map

| Issue | Delivered | Primary tests |
|---|---|---|
| `P1CP-01` #1361 | `StoryForge.Platform` / `StoryForge.Platform.Data` projects; platform schema descriptor and model; 13 control-plane entities plus schema-state table; foreign keys, checks and partial unique indexes; trusted `platform-control-plane` scope; hosted startup guard | `PlatformModuleTests`, `PlatformBoundaryTests`, `ArchitectureBoundaryTests` |
| `P1CP-02` #1362 | Account, member, role, organization-link, ownership-transfer and data-region domain; platform roles; `row_version` concurrency; last-owner guard; ownership-transfer fields/consents/approval; mandatory audit; operator runbook | `PlatformDomainTests`, `PlatformModuleTests` |
| `P1CP-03` #1363 | Operator bootstrap, platform-role authorization, operator admin API/CLI for accounts, organizations, provisioning jobs, lifecycle and health; tenant/org role denial; denied-attempt audit | `PlatformDomainTests`, `PlatformCliTests` |
| `P1CP-04` #1364 | Durable provisioning queue with leases, retry/backoff, idempotency, step checkpoints; provisioning state machine and contract-only organization port; duplicate/crash/retry tests | `PlatformProvisioningTests` |
| `P1CP-05` #1365 | Single-writer account and organization-link lifecycle state machine; invalid-transition refusal; lifecycle events and audit; suspension preserves data; transaction rollback test | `PlatformDomainTests` |
| `P1CP-06` #1366 | `SupportAccessGrant`, `DataExportJob`, `DeletionJob` contracts/states; module provision/purge hooks with counts/failure evidence/idempotent retry/explicit scope; object-storage contract; consumer notes for #1355–#1358 | `PlatformContractTests`, `ArchitectureBoundaryTests` |
| `P1CP-07` #1367 | Boundary tests for no customer data in control plane and contract-only module access; self-hosted boot regression; hosted startup no shared `org_local`; Phase 1 acceptance evidence and tracker/roadmap update | `PlatformBoundaryTests`, `PlatformModuleTests`, `ArchitectureBoundaryTests` |

## 2. Schema and boundary evidence

- Platform schema module name `platform`, file `platform.db`, schema version 1.
- Control-plane tables: `data_regions`, `platform_operators`,
  `platform_role_assignments`, `customer_accounts`, `account_members`,
  `account_role_assignments`, `account_organizations`,
  `account_ownership_transfers`, `provisioning_jobs`,
  `tenant_lifecycle_events`, `support_access_grants`, `data_export_jobs`,
  `deletion_jobs`, `platform_audit_events`, plus `storyforge_schema`.
- Seeded data regions: `us-east-1` (default) and `eu-west-1`.
- Schema tests cover fresh initialization, repeated idempotent initialization,
  newer-version fail-closed, provider mismatch, missing schema record, missing
  index/object fail-closed, check constraints and foreign keys. Schema
  validation uses the existing SQLite model validator.
- Fresh platform initialization creates no `app.db`, `runs.db`, `org_local`
  directory or customer business tables (`organizations`, `organization_units`,
  `organization_roles`, `organization_role_assignments`, `projects`, `runs`,
  `artifacts`, `workflows`, `databases`, `calendar_events`,
  `webhook_subscriptions`, `reporting_definitions`).
- `StoryForge.Platform` has no EF/Data/customer-module references.
  `StoryForge.Platform.Data` references only `StoryForge.Data` and
  `StoryForge.Platform`, and exposes only the platform DbContext.
- Platform and module contracts do not leak EF/SQLite types. Module hooks and
  the organization provisioning port use only explicit scopes, idempotency keys
  and string/count evidence.
- Hosted startup refuses a directory that contains self-hosted `app.db`,
  `runs.db` or `org_local`; it creates only `platform.db` and reports
  `SharedOrgLocalExposed=false`, `HostedTrafficEnabled=false`,
  `BillingEnabled=false`.
- Self-hosted `WebCommand` startup succeeds on a fresh data directory without
  creating `platform.db`; `WebCommand` source does not use control-plane
  storage.

## 3. Behavior evidence

- Operator bootstrap creates one active MFA-required platform owner with audit.
  Subsequent bootstrap requires a platform owner. Platform roles accept only
  the five platform roles. Customer actors and operators without an allowed
  platform role are denied on control-plane routes; denied attempts are
  audited.
- Account lifecycle: duplicate members and roles are rejected; last active
  account-owner revocation fails with `platform.last_owner`; a second owner
  allows revocation of the first; owner-role revocation advances the account
  `row_version` under the concurrency token so concurrent revokes cannot
  remove the last two owners; stale `row_version` profile update fails with
  `platform.row_version_conflict`; active primary organization and single
  active account link rules are enforced.
- Ownership transfer: proposed owner must be active with matching user
  identity; each consent is bound to the exact recorded owner member and role
  (`current_owner` active account owner, `proposed_owner` active proposed
  member/user, `organization_owner` recorded active source member,
  `target_account_owner` active account owner in the target account), and
  forged customer actors are denied; approval and completion require all
  required consents; completion grants the replacement owner before revoking
  the current owner; completed transfer leaves exactly one active owner.
  Organization move requires an active `account_owner` as current owner, an
  active target account and no pending deletion/provisioning; completion
  removes the source link and creates an active link in the target account.
- Platform role boundary: `platform_support` is denied account and organization
  lifecycle transitions; only `platform_owner` and `platform_admin` can mutate
  lifecycle state. Denied attempts are audited.
- Lifecycle: invalid transitions are refused; repeat transitions are
  idempotent without duplicate events/audit; suspend preserves members, roles
  and links; account and organization events/audit are written; duplicate
  audit id rolls back the state change, event and audit together.
- Provisioning: duplicate idempotency request returns the same job/account;
  reusing a key with different account/organization payload fields is refused
  with `idempotency_conflict`; provisioning creates one
  active owner member/role, one organization through the contract port, one
  active primary link and one activation event; crash after organization
  creation, link creation and activation retries idempotently without
  duplicates; expired worker lease is reclaimed; retry waits for
  `available_at`; persistent failure stops at max attempts with terminal error
  evidence; create-organization and transition jobs use the same queue.
- Support access, export and deletion state machines enforce scope,
  consent, separation-of-duties approval, active duplicate prevention,
  certificate/SHA evidence, retry and idempotent repeat behavior, with audit
  rows for each transition.
- Module registry collects per-module record counts and failure evidence,
  honors explicit scope and idempotency key, retries only failed modules and
  caches successful evidence per key. `Complete` is false while any module hook
  is pending and true only when every reviewed module hook is registered and
  succeeded; deletion must fail closed without `Complete`. Object-storage contract tests cover
  tenant-prefixed keys, traversal refusal, metadata/retention, idempotent put
  and delete, and content conflict refusal.

## 4. Local check results

Commands run on 2027-01-01 in the feature worktree:

```text
dotnet build dotnet/src/StoryForge.App/StoryForge.App.csproj --nologo -v minimal
dotnet test dotnet/tests/StoryForge.Tests/StoryForge.Tests.csproj --nologo -v minimal --filter "FullyQualifiedName~Platform|FullyQualifiedName~ArchitectureBoundaryTests"
python scripts/check_docs_links.py
git diff --check
```

Results:

- App build: succeeded, 0 warnings, 0 errors.
- Test filter: **51 passed, 0 failed, 2 skipped** (final run). The 35
  platform-specific facts are `PlatformModuleTests` 8, `PlatformDomainTests` 8,
  `PlatformProvisioningTests` 7, `PlatformContractTests` 5,
  `PlatformCliTests` 3, `PlatformBoundaryTests` 4, plus existing
  `ArchitectureBoundaryTests` and other tests matched by the `Platform`
  filter. The two skipped tests are existing live SQL Server opt-in tests
  (`OrganizationSqlServerTestsRoleAccess` and
  `OrganizationSqlServerTestsTenantIsolation`) that matched the word `Platform`
  in their names; no live SQL Server was used.
- Documentation link check: exit 0.
- `git diff --check`: exit 0.
- New projects have committed `packages.lock.json` files.

No remote CI, managed RDS, RLS, live identity provider, billing or hosted
customer traffic was used. The remote workflows are manually disabled in this
repository; the local check results above are the available evidence.

## 5. Follow-up boundaries

- Hosted identity, OIDC, MFA enforcement, tenant resolution and route
  authorization matrix remain Phase 2 (`P2ID-01` to `P2ID-12`).
- Full hosted raw-store export, deletion, retention and project backup work
  remains `P1RAW-13` to `P1RAW-16` (#1355–#1358); the contracts here are
  consumed by those issues but the hosted storage adapter is not implemented.
- Hosted traffic, customer billing and public customer UI remain disabled.
