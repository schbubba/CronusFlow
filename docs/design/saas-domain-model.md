# CronusFlow SaaS domain model

Status: **planning and design record for issue #1290, 2026-12-31.** Written
against `main` at `bad348b5`. Design only; no code, schema or issue is created.

Labels: **Existing** (present now, source named), **Proposed** (part of this
design, not built), **Decision** (recommended), **Deferred** (outside the minimum SaaS release;
includes optional enterprise enhancements and future possibilities until
separately approved).

Related documents:
[SaaS architecture](saas-architecture.md) (executive summary and deployment
model), [SaaS security model](saas-security-model.md),
[SaaS commercial model](saas-commercial-model.md),
[SaaS implementation roadmap](saas-implementation-roadmap.md),
[organization and RBAC](organization-rbac.md),
[organization hierarchy](organization-hierarchy.md),
[organization, workforce and governance](organization-workforce-governance.md),
[workflow organization scoping](workflow-organization-scoping.md),
[CronusFlow.Data and EF Core](cronusflow-data-ef-core.md),
[shared database boundaries](cronusflow-data-shared-databases.md),
[security audit](security-audit.md), and
[user ownership layer](user-ownership-layer.md).

## 1. Summary and decisions

The existing organization is already the tenant and security boundary for
projects, workflows, artifacts, members and service identities
([organization-rbac.md](organization-rbac.md) §1; D-OWG-3 in
[organization-workforce-governance.md](organization-workforce-governance.md)).
The SaaS domain adds a commercial/control-plane layer above it without
changing the meaning of organization IDs, project ownership or organization
RBAC.

| Id | Decision |
|---|---|
| D-SaaS-DM-1 | Keep **Organization** as the tenant and data-ownership boundary. Add **CustomerAccount** above organizations as the commercial and provisioning container. |
| D-SaaS-DM-2 | Link accounts to organizations with explicit first-class `account_organizations` rows. Do not reuse `organizations.parent_organization_id` for billing, ownership or group administration (D-H2, D-H12). |
| D-SaaS-DM-3 | Model platform operators in the control plane separately from customer users, account members and organization members. Platform operators have no organization RBAC grants. |
| D-SaaS-DM-4 | Add two small control-plane modules: `CronusFlow.Platform` (operators, accounts, account memberships, account-organization links, provisioning jobs, lifecycle events, support grants, regions) and `CronusFlow.Commercial` (plans, plan versions, subscriptions, entitlements, usage ledger, billing sync state). Each gets EF-free contracts and a `.Data` project with its own database. |
| D-SaaS-DM-5 | Customer business data stays in customer data-plane module databases (`organization.db`, `workforce.db`, `runs.db`, `projects/`, artifacts and so on). Customer business rows never move into the control-plane database. |
| D-SaaS-DM-6 | Organizational units remain business structure inside one organization and never act as tenant, billing or authorization boundaries (D-OWG-4, D-OWG-5, D-OWG-9). |
| D-SaaS-DM-7 | Lifecycle state is explicit and event-recorded. Account and organization state changes write lifecycle events and mandatory audit events; deletion is a controlled, idempotent, verifiable job with retention rules. |
| D-SaaS-DM-8 | Every proposed relationship is relational, not JSON metadata. No generic tenant framework, no Entity-Attribute-Value tables and no custom role engine are added. |
| D-SaaS-DM-9 | Provisioning and termination are idempotent workflows keyed by an idempotency key and a persistent job row. Partial failure leaves an explicit state and can be retried safely. |
| D-SaaS-DM-11 | SQL Server is the approved hosted relational provider (`P0-RAW-5`: Amazon RDS SQL Server 2022 Standard Edition). PostgreSQL is the pooled alternative; SQLite is the self-hosted default and single-tenant or dedicated option. Pooled enforcement uses provider RLS: SQL Server security policies with server-side session context, or PostgreSQL forced RLS with transaction-local settings. |

## 2. Existing domain model (facts)

### 2.1 Security and organization registry

The security store `app.db` is raw SQLite (`SecurityStore.cs`,
`SecurityStore.Rbac*.cs`) and stays the authorization owner:

- `organizations`: `organization_id` PK, `name`, `description`,
  `parent_organization_id` (nullable, metadata only), `owner_user_id`,
  `status` (`active`, `disabled`, `removed`), timestamps. `org_local` is
  seeded and cannot be removed (`SecurityStore.Rbac.cs:26-36`,
  `SecurityStore.Rbac.cs:138-157`; `organization-rbac.md` §2).
- `role_assignments`: organization or project scope, human user or service
  principal, five built-in roles, `revoked_at` and a partial unique active
  index (`SecurityStore.Rbac.cs:38-57`).
- `service_identities` and `service_identity_tokens`: organization-owned
  non-human principals and hashed tokens with scopes (`SecurityStore.Rbac.cs:59-86`).
- `organization_invitations`: pending/accepted/rejected/revoked invitations
  for an existing local user (`SecurityStore.Rbac.cs:96-111`).
- `user_active_organizations`, `users`, `user_logins`, `sessions`,
  `api_tokens`, `pairing_codes` (`SecurityStore.cs:42-105`;
  `SecurityStore.Rbac.cs:88-116`).
- `organization_agents` and `organization_agent_revisions`: agents bound 1:1
  to a service identity with instruction revisions
  (`SecurityStore.Rbac.cs:118-137`).

`organization.db` is the canonical registry and business structure
(`CronusFlow.Organization.Data`):

- `organizations`: projection with the same `organization_id` as `app.db`,
  display/legal name, kind, status, time zone, locale, timestamps and row
  version (`OrganizationDbContext.cs:532-545`). Sync is maintained by
  `OrganizationSecurityBridge` through an outbox and startup reconciliation
  (`OrganizationSecurityBridge.cs`; D-OWG-3).
- `organization_units`, `organization_unit_closure`,
  `organization_unit_history`: self-referencing unit tree with same-org
  composite foreign key, max depth 20, closure and effective-dated history;
  archive only (`OrganizationDbContext.cs:547-590`;
  `OrganizationStructureLimits.MaxDepth`).
- `organization_relationships`: business links between separate
  organizations (`corporate_parent`, `affiliate`, `partner`, `supplier`,
  `customer`, `other`) with effective dates and source≠target check
  (`OrganizationDbContext.cs:592-605`).
- Governance: `organizational_roles`, `responsibility_definitions`,
  `approval_authorities`, role-authority and role-responsibility junctions,
  `organizational_role_assignments`, `responsibility_assignments`
  (`OrganizationDbContext.cs:607-709`). These grant no CronusFlow
  application permissions (D-OWG-9, D-OWG-10).
- Templates: organization templates, immutable versions, adoptions,
  instantiation and update proposals (`OrganizationDbContext.Schema.cs`).
  Template content is relational and becomes real domain rows on
  instantiation; there is no marketplace (D-OWG-11).

### 2.2 Workforce and projects

`workforce.db` (`CronusFlow.Workforce.Data`) holds organization-scoped
`human_members` (optional logical `user_id`), engagements, contacts,
`agent_definitions`, `workforce_agents`, capabilities, service bindings,
lifecycle events, job definitions/versions, positions, assignments and
reporting lines (`WorkforceDbContext.cs:620-899`;
`WorkforceDbContext.Schema.cs`). Composite `(organization_id, id)` foreign
keys stop cross-organization links (D-OWG-6, D-OWG-7, D-OWG-8).

Projects, runs, artifacts, uploads, batches, QA, reporting documents,
calendar, email, webhooks, databases and operations data are
organization-scoped; module tables carry `organization_id`; projects carry
`projects.organization_id` in `runs.db` (`ProjectStore.cs:76`;
[workflow-organization-scoping.md](workflow-organization-scoping.md) §4).
Cross-organization project access returns 404 (`RbacService.cs:315-360`).

### 2.3 Current gaps for SaaS

- No customer account, account membership or account-organization relation.
- No platform operator or control plane; `user_local_owner` is installation
  owner and also owns `org_local` (`SecurityService.cs:128-135`).
- Organization lifecycle is `active`/`disabled`/`removed`; removal is soft
  and partial (Reporting data is not purged; projects, runs and artifacts
  remain; [organization-rbac.md](organization-rbac.md) §2). No export, hard
  deletion, retention period or termination record exists.
- No tenant region, data-residency or isolation-tier attribute.
- No support-access grant, delegation consent or break-glass record.
- No subscription, entitlement, usage ledger or billing state (see
  [saas-commercial-model.md](saas-commercial-model.md)).
- Audit has a queryable `organization_id` column (`AuditStore.cs:55-92`) but
  no platform-operator audit partition or account-level query scope.

## 3. Proposed control-plane entities

The control plane owns `CronusFlow.Platform` and `CronusFlow.Commercial`.
Both follow the existing persistence rules: EF Core only inside `.Data`,
EF-free module contracts, explicit scope, model-based schema initialization
and no cross-database transactions (D1–D5, D7, D8 in
[cronusflow-data-ef-core.md](cronusflow-data-ef-core.md)). Control-plane
tables are not customer-scoped with organizations; they are platform data
with their own admin authorization. Customer references to organizations are
logical IDs in the same database, not across module databases.

### 3.1 Platform identity

**PlatformOperator** (Proposed):

| Field | Type / rule |
|---|---|
| `operator_id` | Stable internal ID (UUID/ULID), primary key. |
| `issuer`, `subject` | External workforce identity provider issuer and subject; unique together. |
| `display_name`, `email` | Profile data; email change verified by IdP. |
| `status` | `active`, `suspended`, `disabled`. |
| `mfa_required` | Always true for platform operators; enforced at IdP and rechecked in control-plane admission. |
| `created_at`, `updated_at`, `last_seen_at` | Timestamps. |

**PlatformRoleAssignment** (Proposed): `assignment_id` PK,
`operator_id` FK, `role` in
`platform_owner | platform_admin | platform_support | platform_billing | platform_readonly`,
`granted_by_operator_id`, `created_at`, `revoked_at`, optional `reason`.
Partial unique active assignment. Platform roles authorize the control plane
only. They never grant an organization RBAC role or customer data access.

- `platform_owner`: manage operators/roles, approve break-glass, change
  platform configuration.
- `platform_admin`: operate tenants, approve standard provisioning and
  lifecycle changes within policy.
- `platform_support`: view account metadata and open a support-access request;
  cannot read customer data without an approved grant.
- `platform_billing`: manage plans, subscriptions and invoice exceptions;
  no customer data access.
- `platform_readonly`: view platform metadata and aggregate operations
  metrics; no mutations and no customer data.

### 3.2 Customer account

**CustomerAccount** (Proposed):

| Field | Type / rule |
|---|---|
| `account_id` | Stable ID, primary key. |
| `display_name`, `legal_name` | Billing/legal profile; `legal_name` optional until first paid invoice. |
| `slug` | Unique, lowercase, bounded, reserved-word checked; used only for hosted routing if needed, never as an authorization key. |
| `status` | `pending`, `active`, `grace`, `suspended`, `terminating`, `terminated`, `deleted`. |
| `isolation_tier` | `pooled` (default), `database_per_organization`, `dedicated`. |
| `data_region` | Region identifier (for example `us-east-1`); immutable after provisioning unless an approved migration exists. |
| `billing_contact_email` | Non-secret contact. |
| `created_at`, `activated_at`, `updated_at`, `terminated_at` | Timestamps. |
| `row_version` | Optimistic concurrency token. |

**AccountMember** (Proposed): membership of a human user identity in an
account. Fields: `account_member_id` PK, `account_id` FK, `user_id`
(logical identity ID; in hosted mode user identity is backed by OIDC issuer
and subject), `status` (`invited`, `active`, `suspended`, `removed`),
`created_at`, `accepted_at`, `updated_at`, unique active
`(account_id, user_id)`.

**AccountRoleAssignment** (Proposed): `assignment_id` PK, `account_id` FK,
`account_member_id` FK, `role` in
`account_owner | account_admin | account_billing | account_member`,
`granted_by_account_member_id`, `created_at`, `revoked_at`, partial unique
active assignment. Account roles manage account membership, organizations,
subscription and billing, but do not read project/run/artifact data.
Per `P0-ACCT-1` (#1330): `account_owner` manages membership, organization
links, subscription/billing and account lifecycle and requires MFA;
`account_admin` manages membership and organization links and needs MFA by
policy; `account_billing` manages subscription, payment methods, invoices and
billing usage and needs MFA by policy, without organization data access or
membership changes; `account_member` views permitted account metadata and
usage without admin/billing changes. The initial creator of an account
receives `account_owner` and explicit organization `owner` on the provisioned
primary organization. Among customer users, only account roles can see account metadata (legal/
billing profile, billing contact, subscription/invoices, account members and
linked organizations); organization members without an account role see no
account metadata. Platform roles remain governed by §3.1 and support-access
rules.

**AccountOrganization** (Proposed): first-class relation between an account
and a customer organization. Fields: `account_organization_id` PK,
`account_id` FK, `organization_id` (logical ID of an existing
`organizations.organization_id`), `relationship` in
`primary | subordinate`, `status` (`active`, `disabled`, `removed`),
`created_at`, `updated_at`. Unique active `(account_id, organization_id)`
and a partial unique index allowing at most one active `primary` per account.
The primary organization is always derived from the active `primary` row in
this table; `CustomerAccount` stores no separate primary-organization column
that could drift. A subordinate organization is
still its own tenant boundary; the link grants account-level administration
only, not cross-organization data access.

**Decision D-SaaS-DM-10:** account membership is not organization
membership. An account owner may create or archive a subordinate organization
and assign its first owner, but reading business data in an organization
requires an active organization role/ownership grant. Provisioning always
creates an explicit organization owner grant for the chosen user.

### 3.3 Tenant provisioning and lifecycle records

**ProvisioningJob** (Proposed): `job_id` PK, `idempotency_key` unique,
`account_id` nullable FK, `organization_id` nullable, `kind`
(`create_account`, `create_organization`, `suspend`, `resume`, `terminate`),
`status` (`pending`, `running`, `succeeded`, `failed`, `cancelled`), `attempt`,
`requested_by_operator_id` or `requested_by_user_id`, `current_step`,
`error_code`, `error_summary` (redacted), `created_at`, `started_at`,
`finished_at`, `row_version`. Export and deletion have their own
`DataExportJob` and `DeletionJob` state machines and are not written by
provisioning. Jobs run through the durable queue with leases; steps are
idempotent.

**TenantLifecycleEvent** (Proposed): append-only row with `event_id` PK,
`account_id`, `organization_id` nullable, `event_type`, `from_status`,
`to_status`, `actor_type` (`customer`, `platform_operator`, `system`),
`actor_id`, `reason`, `occurred_at`, `metadata_json` bounded non-secret
details. The equivalent audit event is written to the platform audit trail.

**SupportAccessGrant** (Proposed): `grant_id` PK, `account_id` FK,
`organization_id` nullable (null selects an account-level grant; the scope
CHECK constrains which scopes allow null, including `account_metadata` and
account-scoped `diagnostic_bundle`), `scope` (`account_metadata`,
`organization_read`, `organization_write`, `diagnostic_bundle`), `reason`,
`requested_by_operator_id`,
`approved_by_operator_id`, `customer_consent_by_user_id`,
`consent_reference`, `status` (`requested`, `approved`, `active`, `expired`,
`revoked`, `denied`), `starts_at`, `expires_at`, `created_at`,
`revoked_at`. Uniqueness uses two partial unique indexes because
`organization_id` is nullable: for organization-scoped grants, unique active
`(requested_by_operator_id, organization_id, scope)` where `status` is active
and `organization_id IS NOT NULL`; for account-level grants, unique active
`(requested_by_operator_id, account_id, scope)` where `status` is active and
`organization_id IS NULL`. A CHECK constraint enforces scope/organization
consistency: `account_metadata` requires `organization_id IS NULL`;
`organization_read` and `organization_write` require `organization_id IS NOT
NULL`; `diagnostic_bundle` may be account- or organization-scoped and uses
the matching unique index. Write scope is exceptional and requires customer
consent plus break-glass.

**DataExportJob** (Proposed): `export_id` PK, `account_id` FK,
`organization_id`, `requested_by_user_id` or `requested_by_operator_id`,
`support_grant_id` nullable, `status` (`queued`, `running`, `ready`, `failed`,
`expired`, `cancelled`), `format_version`, `object_key`, `size_bytes`,
`sha256`, `encryption_key_ref` (reference only, never key material),
`expires_at`, `created_at`, `started_at`, `completed_at`, `error_code`,
`row_version`. Export runs through the durable queue and module-owned export
contracts; see §5.6.

**DeletionJob** (Proposed): `deletion_id` PK, `account_id`, `organization_id`,
`kind` (`organization_hard_delete`, `account_delete`, `retention_purge`),
`status` (`queued`, `running`, `verifying`, `succeeded`, `failed`),
`requested_by`, `scheduled_for`, `started_at`, `completed_at`,
`certificate_object_key`, `certificate_sha256`, `error_code`, `row_version`.
Deletion uses module-owned purge contracts and verification steps.

**DataRegion** (Proposed, small reference table): `region_id` PK,
`provider`, `location`, `status`, `residency_label`, `is_default`. Used to
validate account and silo placement. Actual infrastructure is managed
outside the application; the table is the authoritative product mapping.

### 3.4 Commercial entities

Plans, plan versions, subscriptions, entitlements, usage records and billing
sync state belong to `CronusFlow.Commercial` and are defined in
[saas-commercial-model.md](saas-commercial-model.md). They reference
`account_id` logically; they are not duplicated in the platform database.

## 4. Relationships

```text
PlatformOperator ──< PlatformRoleAssignment
PlatformOperator ──< SupportAccessGrant >── CustomerAccount / Organization
PlatformOperator ──< ProvisioningJob

CustomerAccount ──< AccountMember ──< AccountRoleAssignment
CustomerAccount ──< AccountOrganization >── Organization (tenant)
CustomerAccount ──< ProvisioningJob
CustomerAccount ──< TenantLifecycleEvent
CustomerAccount ──< Subscription (Commercial) ──< Entitlement snapshot
CustomerAccount ──< UsageRecord (Commercial)

Organization (tenant)
  ├── OrganizationUnit ──< OrganizationUnit (self, max depth 20)
  ├── OrganizationalRole / Responsibility / Authority / Assignments (no app permission)
  ├── HumanMember / WorkforceAgent / Positions (workforce.db)
  ├── ServiceIdentity / Agents / RoleAssignments / Members (app.db)
  ├── Projects ──< Runs / Artifacts / Uploads / QA (runs.db + storage)
  ├── Workflow packages and drafts
  ├── Operations / Calendar / Email / Webhooks / Databases / Reporting records
  └── Audit events (organization_id queryable in audit.db)
```

Rules:

- One account has one or more active organizations; one organization
  belongs to at most one active account (database-level unique index).
- Existing self-hosted organizations have no account row; they remain
  valid local organizations with local RBAC. Hosted provisioning always
  creates an account relation.
- `organizations.parent_organization_id` remains metadata between separate
  organizations (D-H2). If two organizations belong to one account, their
  account relationship is recorded in `account_organizations`, not inferred
  from the parent pointer.
- `organization_relationships` remain business relationship metadata between
  organizations and do not grant access or billing rights.
- Every customer data-plane row remains keyed by its existing
  `organization_id`; no project, run, artifact or member row stores
  `account_id`. This preserves module ownership and existing queries.

## 5. Lifecycle

### 5.1 Customer account

| State | Entry | Allowed behavior | Exit |
|---|---|---|---|
| `pending` | Signup/checkout started, email not verified or first provisioning incomplete. | Limited onboarding access; no production runs. | `active` after provisioning and entitlement; abandoned records expire. |
| `active` | Provisioned, subscription active or valid trial. | Normal service within entitlements. | `grace` after the dunning retry window (state mapping in §5.3); `suspended` on policy/abuse or manual suspension; `terminating` on cancellation/termination. |
| `grace` | Payment failed and dunning retry window ended, or subscription/policy maps here via §5.3. | Customer can read/export data and pay; new expensive runs may be blocked based on policy. | `active` on payment; `suspended` when grace expires. |
| `suspended` | Grace expired, customer request, security hold or policy action. | Sign-in and billing/export may remain available; tenant APIs, runs, workers and integrations blocked; credentials bound to the account fail authentication. | `active` on resolution; `terminating` on termination. |
| `terminating` | Cancellation or approved deletion with export window. | Read/export only (or read-only metadata if suspended); no new work. | `terminated` when export window ends and jobs complete; `deleted` after data deletion. |
| `terminated` | Subscription/service ended. | Data available only for the published retention/export window if applicable. | `deleted` after retention deletion job. |
| `deleted` | Data deleted and certificate written. | Minimal legal/financial metadata retained as required; no customer access. | Terminal. |

Lifecycle changes require the appropriate account role (owner for
termination/suspension unless platform action under policy), write a
`TenantLifecycleEvent` and a mandatory audit event, and are idempotent.
Suspension never deletes data. Deletion requires a prior export option and a
cooling-off period.

### 5.2 Organization

The existing organization states remain (`active`, `disabled`, `removed`;
[organization-rbac.md](organization-rbac.md) §2) with these hosted rules:

- Organization `disabled` maps to blocked member access, matching the
  existing semantics; disabling an account suspends all its organizations
  without rewriting each row's history incorrectly (effective account state
  is evaluated with organization state).
- Organization `removed` is the customer soft-removal state and keeps
  current behavior. Hosted termination adds a controlled hard-delete job
  that purges all module data, files, documents, vault entries and audit
  metadata under policy, and records completion.
- `org_local` is a self-hosted default only. Hosted provisioning must not
  expose a shared `org_local` across tenants. The hosted host build either
  creates a per-organization local equivalent or starts without the seeded
  local organization, while self-hosted keeps the existing bootstrap
  (`SecurityStore.Rbac.cs:138-157`; `WebCommand.cs` startup calls).

**Account and organization ownership transfer (`P0-ACCT-1`, #1330):**
Ownership transfer is a platform-assisted explicit runbook from MVSR launch,
not self-service. Changing `account_owner` requires the current owner's
request (or a documented platform policy when the owner is unavailable),
acceptance and verification of an active account member, audit records and a
last-owner guard (an account cannot lose its last active owner without a
verified replacement). Moving an organization between accounts requires the
recorded consent of both account owners and the organization's owner, an
active target account, no pending provisioning or deletion, and no change to
the organization ID, tenants' data or project history: update the
`AccountOrganization` link and write lifecycle/audit events in both accounts.
The billing provider handles any account-level billing delta, with an audited
commercial exception where needed. Self-service transfer is deferred until
after MVSR. Break-glass is only for imminent outage or data loss (two
platform operator approvals, strict reason, automatic expiry, read-only
default, post-incident review) and never for routine transfer or to bypass
consent. Phase 1 follow-up: account models, transfer request/event fields and
operator runbook. Phase 2 follow-up: account role/MFA/consent enforcement and
APIs. Phase 6 follow-up: customer-facing transfer status. Phase 1 implementation
binds each consent to the exact recorded active owner member and role:
`current_owner` must hold active `account_owner`, `proposed_owner` must match
the proposed active member/user, `organization_owner` must match the recorded
active source-account member, and `target_account_owner` must hold active
`account_owner` in the target account. Operator procedure:
[control-plane operator runbook](../saas-control-plane-runbook.md) section 5.

### 5.3 Lifecycle ownership and state mapping

There is one writer for each state so account and subscription state never
conflict:

- **`CronusFlow.Commercial` owns subscription state.** It consumes provider
  webhooks/reconciliation and writes subscription transitions, emitting a
  durable `SubscriptionStateChanged` outbox event.
- **`CronusFlow.Platform` owns customer-account and lifecycle state.** A
  single `TenantLifecycleService` consumes subscription events and policy
  timers idempotently and is the only component that writes account status,
  lifecycle events and audit. It never lets Commercial or a request handler
  write account rows directly.
- **Organization rows keep existing lifecycle owners** (`RbacEndpoints` /
  `SecurityStore` for explicit customer actions). Account suspension/grace
  is evaluated as an effective state when admission checks run; it does not
  rewrite every organization row. Explicit organization actions remain on
  the existing organization lifecycle path.
- **Precedence:** security hold or platform policy suspension overrides
  subscription-derived state. When lifted, account state is recomputed from
  the current subscription state and timers. Every applied or overridden
  transition records its source (`subscription`, `security`, `customer`,
  `platform`) in the lifecycle event.

| Subscription state | Account state (owned by Platform) | Effective customer access |
|---|---|---|
| `trialing` | `pending` before provisioning completes, then `active` | Trial limits after provisioning; onboarding only before. |
| `active` | `active` | Normal service within plan. |
| `past_due` (initial dunning) | `active` | Normal service while payment retry window runs. |
| `past_due` beyond retry window / `grace` | `grace` | Read/export and billing available; new expensive work may be blocked. |
| `canceled` (period ended) | `terminating` | Read/export export window only; no new work. |
| `suspended` (payment/abuse) | `suspended` | Sign-in/billing/export per policy; tenant APIs/runs/workers blocked. |
| `terminated` | `terminated`, then `deleted` after retention deletion | Retention/deletion policy only. |
| Security or policy hold while subscription is `active` | `suspended` (source `security`/`platform`) | Hold-specific restrictions; return to subscription-derived state when lifted. |

Commercial customer signup starts with `pending` until provisioning succeeds;
a failed provisioning job never activates the account.

### 5.4 Provisioning workflow

**Proposed workflow** (`create_account` / `create_organization`):

1. Validate signup/user identity and idempotency key. Create `pending`
   account + `account_owner` membership (or link an existing verified user).
2. Select region/isolation tier and allocate tenant identifiers and storage
   prefix.
3. Create organization in the security/registry path (transactional where
   one module owns it), create primary `account_organizations` link and
   explicit organization Owner role assignment for the requester.
4. Initialize required module data scopes/schemas for the organization;
   hosted schema initialization is pre-provisioned or idempotently
   verified, never a runtime race between requests.
5. Activate subscription/entitlement (commercial module) or start trial.
6. Create initial audit events, mark account `active` and job `succeeded`.
7. Any failure records the failed step, compensates or marks the job for
   safe retry; partial state is visible to operators. No half-created account
   is treated as active.

### 5.5 Termination and deletion workflow

1. Customer owner or platform operator (with policy/authorization) requests
   termination; schedule cancellation at period end if applicable.
2. `terminating` state blocks new work; export package generation is offered
   and verified during the export window and 30-day cooling-off period. The
   customer may cancel the deletion request during this window. Suspension
   alone never deletes data.
3. Retention timer completes; deletion job enumerates every module-owned
   data set for the organization (through module-owned purge contracts, not
   cross-module SQL), deletes files/objects/secrets, and writes deletion
   records.
4. Verification checks references, object prefix emptiness, schema rows and
   audit trail; a deletion certificate is written to platform metadata.
5. Financial and legally required records remain minimal and are listed in
   the customer terms.

**Phase 0 policy (`P0-DEL-1`, #1328, 2027-01-01):** the cooling-off and
export window is 30 days from customer cancellation or an approved deletion
request. The canonical deletion certificate fields, 7-year record retention,
minimal financial records, backup expiry/reapply rules and Phase 1/6 follow-up
work are in the [Phase 0 decision log](saas-phase0-decision-log.md)
`P0-DEL-1`; diagnostic/operational retention is recorded under `P0-RAW-2`,
backup/restore validation is recorded under `P0-RAW-4` (#1305) and
`P0-LEGAL-1` counsel review confirms legal terms before paid launch.

### 5.6 Tenant export package

An export is an asynchronous, audited job owned by `CronusFlow.Platform`, with
module-owned exporters and existing restore validators reused for verification.

- **Format:** a versioned archive (`.sfexport`, format version 1) with a
  manifest JSON, per-module data files (JSON Lines or module-native exports
  produced by each module's export contract), and content-addressed artifact
  files under a tenant-prefixed object key. The manifest records account and
  organization ids, creation time, module names and schema versions, file
  list with sizes and SHA-256 hashes, audit checkpoint and package format
  version. No vault key, secret value or other tenant's data is included.
- **Content scope for one organization:** organization registry profile,
  units/closure/history, governance roles/responsibilities/authorities and
  assignments, adopted templates (not every template version unless chosen),
  human members/workforce agents/positions/assignments/reporting lines,
  organization members and role assignments (non-secret), projects and
  settings, workflow package/draft content, runs/steps/events/approvals,
  artifacts with versions/lineage/decisions/QA/revisions and content files,
  uploads, batch metadata, operations records, calendar data, email metadata
  permitted by retention policy (not secrets), webhooks subscriptions (secrets
  excluded or marked for re-entry), read-only database metadata (secrets
  excluded), reporting definitions/documents/snapshots, and that
  organization's audit events. Secret values stay in the vault and are not
  exported; the manifest lists them as requiring re-entry.
- **Delivery and encryption:** the archive is encrypted at rest and in
  transit (object-store SSE plus optional archive encryption), stored under a
  tenant export prefix, downloadable only by an authorized account/organization
  role or approved support grant through a short-lived signed URL or streamed
  response. Link expiry and download events are audited; export files expire
  on a configured schedule and deletion is verified.
- **Verification:** before `ready`, the job validates checksums, manifest
  completeness, decodability, audit-chain subset integrity and referential
  references using the existing restore validation patterns
  (`CronusFlowDatabaseMaintenance.ValidateRestoreAsync`, `Restore*.cs`). An
  optional import into an isolated target proves restorability; failures keep
  the job `failed` with a redacted reason and no partial download.
- **Availability:** self-hosted keeps its whole-instance encrypted backup and
  project export; hosted export is per organization/account and does not
  replace provider backup/PITR.

## 6. Lifecycle events and ownership boundaries

| Data | Owner module | Control plane may hold | Notes |
|---|---|---|---|
| Platform operators, roles, support grants, provisioning jobs, account/org links | `CronusFlow.Platform` | All | Not customer business data. |
| Plans, subscriptions, entitlements, usage ledger, billing sync | `CronusFlow.Commercial` | All | References accounts, not customer content. |
| Organization registry projection, units, governance, templates | `CronusFlow.Organization` | `organization_id` only | Existing; no business rows copied to control plane. |
| Workforce members, agents, positions, assignments | `CronusFlow.Workforce` | None | Existing module. |
| Security/RBAC organizations, users, role assignments, service identities, agents and connections | Host `app.db` code (`SecurityStore`, `ConnectionStore`); hosted split by data class under [raw-store decision](saas-raw-store-isolation.md) `D-SaaS-RAW-1` | IDs only | Platform identity tables go to the platform identity store outside tenant RLS; organization security/connection tables go to the tenant data store with `organization_id` and RLS. Split owner: `P0-RAW-6`; connection ownership: `P0-RAW-1`. |
| Projects, runs, artifacts graph, QA, uploads, batches | `runs.db` code (`WorkflowRunStore`, `ProjectStore`, `ProjectStorage`, `QaStore`, `BatchStore`); hosted in the tenant data store under `D-SaaS-RAW-1` | None | Every table needs a direct `organization_id` and tenant RLS. No further per-store split without separate approval. |
| Operations, reporting, calendar, email, webhooks, databases | Respective module `.Data` projects | None | Each owns its organization-scoped data and purge contract. |
| Audit | Audit store (`audit.db` today) | Platform operator events separate from customer audit; cross-links by IDs | Customer audit export filtered by organization/account; no customer content in platform audit. |
| Artifacts/documents/exports | Host file storage today; object storage in hosted mode | Prefix/key metadata only | Tenant/org prefix enforced server-side. |

No module may read another module's tables directly. Account-aware operations
call module contracts (for example a purge contract or provisioning hook).
Cross-module consistency uses outbox/events or idempotent jobs, not
distributed transactions.

## 7. Relational modeling recommendations

1. **Keep IDs stable.** Existing `organization_id`, project and run IDs do
   not change. New IDs are opaque strings, validated as bounded safe IDs
   (matching `DataScope` conventions).
2. **First-class relationships.** Account-organization links, account
   memberships, roles, support grants, lifecycle events, subscription state
   and entitlements are tables with foreign keys, checks and partial unique
   indexes. Do not hide them in JSON columns, org parent pointers or free
   text.
3. **Tenant keys.** Customer data tables keep `organization_id` (already
   present) and add no `account_id`. Pooled RLS policies use server-side
   tenant context derived from verified organization membership
   ([saas-security-model.md](saas-security-model.md) §3.3): SQL Server
   security policies read `SESSION_CONTEXT` by default, and PostgreSQL uses a
   transaction-local setting when selected as the option. Queries for
   control-plane summaries that span an account are explicit, narrow,
   redeployed views/services and never customer content.
4. **No cross-module foreign keys.** `account_id` and `organization_id`
   references from the control plane are logical IDs. Referential integrity
   across modules is enforced by services, reconciliation checks and
   backup/restore validation, matching existing rules.
5. **State machines.** Lifecycle statuses are CHECK constraints; transitions
   go through domain services that write lifecycle/audit events. No generic
   workflow state engine.
6. **Effective dates and concurrency.** Assignment and grant tables use
   effective timestamps and partial unique indexes; mutable aggregates use
   `row_version` optimistic concurrency, as existing modules do.
7. **Secrets.** Credentials, payment instruments and provider keys never
   appear in these tables. They live in the secret manager or external
   billing provider; only non-secret references and status flags are stored.
8. **Persistence placement.** Add `CronusFlow.Platform` and
   `CronusFlow.Commercial` with `.Data` projects, EF models, generated schema
   configurations and `storyforge_schema` initialization descriptors. They
   are optional hosted modules; self-hosted builds need not load them.
9. **Provider portability.** Avoid provider-specific SQL outside module
   schema extensions. SQL Server security policies and PostgreSQL RLS
   policies belong in provider schema extensions and must be validated by
   tests. SQLite self-hosted and single-tenant or dedicated deployments
   remain on the model-based path.
10. **Migration and compatibility.** Existing pre-production schemas fail
    closed on version/provider mismatch (`CronusFlowSchema.cs`). Hosted
    rollout needs an explicit forward schema-upgrade protocol before schema
    changes are shipped; see §7.1. Do not reintroduce an EF migration-history
    API or runtime DDL mutation without a separate approved design
    ([cronusflow-data-ef-core.md](cronusflow-data-ef-core.md) D8;
    `docs/compatibility.md`).

### 7.1 Hosted schema evolution protocol

Issue #1289 removed migration files/history and made initialization
model-based and fail-closed on any version/provider mismatch. Hosted
multi-tenant service cannot take an outage for every pre-production schema
change, so hosted schema evolution uses explicit, approved forward steps
while keeping model validation and `storyforge_schema` as the version record.

1. **Schema version per module descriptor.** `SchemaVersion` increments for
   each shipped change; `storyforge_schema` continues to record
   `module_name`, `schema_version`, `provider`, `initialized_at`. No
   `__EFMigrationsHistory` or `schema_migrations` table is introduced.
2. **Upgrade steps are declared per module and provider.** A module-owned
   `TryUpgradeAsync(fromVersion, toVersion)` contract contains ordered,
   reviewed, idempotent DDL/data steps (for example expand column, backfill
   chunk, add index concurrently, contract old column) plus an expected
   target hash/validation. Steps run inside a controlled deployment job, not
   in request handlers or lazy host startup. SQLite self-hosted remains
   fresh/current-or-fail-closed unless an approved offline upgrade is added.
3. **Expand/contract and compatibility.** Each release is backward compatible
   through a rolling deploy where needed: expand schema and deploy code that
   writes/reads both or new shape, backfill idempotently, then contract in a
   later release after old builds are gone. The previous build must be able
   to run against the expanded schema, or the rollout uses a short maintenance
   window with a pre-change snapshot.
4. **Preconditions and lock:** a deployment job validates the current
   version/provider, takes an advisory lock and a pre-change database
   snapshot/restore point, applies steps sequentially, updates
   `storyforge_schema`, then runs the full model schema validator
   (`CronusFlowModuleDatabase.ValidateDescriptorSchemaAsync`). Any mismatch or
   failed validation stops the rollout and leaves the version unchanged or
   clearly marked for restore; no partial upgrade is treated as current.
5. **Per-module rollout gates:** application instances check the expected
   schema version at startup and fail closed if the database is older/newer
   than the build expects. Deploy the schema step before starting new code;
   do not let mixed versions silently run incompatible queries.
6. **Rollback:** application rollback uses the previous image against a
   compatible expanded schema; incompatible schema rollback restores the
   pre-change snapshot/PITR and the previous build, consistent with the
   repository's backup-plus-previous-build rule. No down migrations are
   promised.
7. **Tests and change control:** each schema change ships with fresh,
   current-idempotent, upgrade-from-previous, incompatible/fail-closed and
   provider-parity tests (SQLite self-hosted, SQL Server hosted default,
   PostgreSQL when the option is offered) plus backup/restore validation.
   Schema steps and model validation run in CI against real temporary
   databases; hosted SQL Server tests are required, not skipped, and the
   PostgreSQL option needs equivalent live tests before pooled use.
8. **Operator/runbook evidence:** deployments record applied step ids,
   versions, checksums, duration, snapshot reference and validator result in
   release/audit evidence. Unexpected state requires an operator runbook and
   does not auto-retry destructive steps.

## 8. Self-hosted and existing-install compatibility

- Existing organizations keep their IDs, roles, projects and data. No
  account is required to use a self-hosted organization.
- If a hosted account is ever offered for a migrated self-hosted install,
  the import/export path is explicit and opt-in; it is not part of MVSR.
- `organizations.parent_organization_id` behavior is unchanged (D-H6, D-H8,
  D-H9, D-H10).
- Organization templates and governance remain business content and do not
  affect billing, entitlements or tenant provisioning until a separate
  approved design links them.
- HR (`CronusFlow.HR`) remains future and is not needed for SaaS
  (D-OWG-12).

## 9. Decisions still open

1. **Resolved under `P0-ACCT-1` (#1330):** billing is account-level in MVSR
   with optional per-organization usage breakdown.
2. **Resolved under `P0-ACCT-1` (#1330):** accounts may hold multiple
   organizations in MVSR; the data model supports multiple and the UI may
   start with the primary organization.
3. **Partly resolved:** cooling-off and deletion evidence are recorded under
   `P0-DEL-1`; diagnostic/operational retention and export scope are recorded
   under `P0-RAW-2` (#1306); backup retention is approved under `P0-RAW-4`
   (#1305) and validation evidence is recorded; legal/or jurisdictional
   confirmation remains `P0-LEGAL-1` (#1302).
4. **Resolved under `P0-ACCT-1` (#1330):** account ownership transfer and
   moving an organization between accounts use a platform-assisted, consented,
   audited runbook from MVSR launch; self-service transfer is deferred until
   after MVSR.
5. **Resolved under `P0-ACCT-1` (#1330):** among customer users, account
   metadata is visible only to account roles; organization members without an
   account role see none; platform roles remain governed by §3.1 and
   support-access rules.
6. **Resolved under `P0-ACCT-1` (#1330):** account/platform role split and
   break-glass limits are recorded there; break-glass requires two platform
   operator approvals, automatic expiry, read-only default and post-incident
   review, and is never used for routine transfers or consent bypass.

## 10. Consistency notes

- This model keeps D-H2/D-H12: no billing or group access through
  `parent_organization_id`; the new account relation is separate.
- It keeps D-OWG-9/D-OWG-10: no organizational role grants application
  permissions or AI authority.
- It keeps D-SHARED-1/D-SHARED-2: `runs.db` and `app.db` are not split here;
  hosted hardening plans their scoped repository/RLS treatment separately
  under D-SaaS-DM-11 and the raw-store decision record.
- No new implementation issues, branches, code, schemas or dependencies are
  created by this design.
