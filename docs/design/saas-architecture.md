# CronusFlow SaaS architecture

Status: **planning and design record for issue #1290, 2026-12-31.** Written
against `main` at `bad348b5` (the merge of issue #1289). This document is
design and planning only. It does not implement SaaS functionality, change
source code or schemas, add dependencies, or create follow-on issues.

Implementation status (2027-01-02): the Phase 1 control-plane foundation,
raw-store SQL Server provider/lifecycle contracts, and Phase 2 hosted identity
foundation and host/UI integration are implemented. See the
[Phase 1/2 issue map](saas-phase1-phase2-issue-map.md),
[Phase 1 evidence](../reports/saas-phase1-control-plane-evidence-2027-01-01.md)
and [Phase 2 evidence](../reports/saas-phase2-acceptance-evidence-2027-01-02.md).
This document remains the design record. Hosted traffic, billing, pooled routes
and managed RDS proof remain disabled or unverified.

Labels used below:

- **Existing**: present in the repository now, with the source named.
- **Proposed**: part of this design; not built.
- **Decision**: recommended choice for review and approval.
- **Deferred**: deliberately outside the minimum SaaS release; includes
  optional enterprise enhancements and future possibilities until separately
  approved.

Related design records:
[SaaS domain model](saas-domain-model.md),
[SaaS security model](saas-security-model.md),
[SaaS commercial model](saas-commercial-model.md),
[SaaS implementation roadmap](saas-implementation-roadmap.md),
[target architecture](architecture.md),
[deployment topologies](deployment-topologies.md),
[organization and RBAC](organization-rbac.md),
[organization hierarchy](organization-hierarchy.md),
[organization, workforce and governance](organization-workforce-governance.md),
[workflow organization scoping](workflow-organization-scoping.md),
[CronusFlow.Data and EF Core](cronusflow-data-ef-core.md),
[shared database boundaries](cronusflow-data-shared-databases.md),
[security audit](security-audit.md),
[provider credentials](provider-credentials.md),
[user ownership layer](user-ownership-layer.md),
[security overview](../security-overview.md),
[full-instance backup report](../reports/full-instance-backup.md),
[compatibility policy](../compatibility.md),
[operator guide](../operator-guide.md),
[administrator guide](../admin-guide.md), and
[support model](../support.md).

## 1. Executive summary

CronusFlow is a broad, local-first workflow platform. It is not a commercial
business today. The repository records no customers, no revenue and no
validated pricing. Its present deployment model is one .NET host process that
owns one data directory, one Python runtime process, 12 host SQLite stores
plus the Python runtime database `inference.db` (and the vault)
([architecture](architecture.md) §4.5; `FullInstanceBackupService.cs:47-66`).

This record defines the smallest sound design that can turn the same product
into a commercially operated, multi-tenant SaaS while keeping self-hosted
installation as a first-class product. It does not propose a second product or
a rewrite.

### 1.1 What can be reused

The existing platform already contains most of the customer-facing product and
several security primitives that a SaaS offering needs:

- **Organization as the tenant and security boundary.** Every project belongs
  to one organization. Cross-organization access returns 404. Organization
  RBAC, membership, invitations, ownership transfer, service identities,
  agents and lifecycle state are implemented in the security store and
  documented in [organization-rbac.md](organization-rbac.md) and
  [organization-hierarchy.md](organization-hierarchy.md) (D-H1, D-H2, D-H7).
- **Explicit data scoping.** `CronusFlow.Data` has `DataScope`
  (`TrustedSystem` allowlists plus organization/project scopes), an EF save
  interceptor and organization query filters (`dotnet/src/CronusFlow.Data/DataScope.cs`;
  `dotnet/src/CronusFlow.Data/CronusFlowModuleDbContext.cs`).
  Module repositories take explicit organization scopes
  ([cronusflow-data-ef-core.md](cronusflow-data-ef-core.md) D5).
- **Module ownership and schema initialization.** Eight module data projects
  own separate SQLite databases with EF Core models, generated schema
  configurations, model-based fail-closed initialization and
  `storyforge_schema` metadata (`CronusFlow.Data/CronusFlowSchema.cs`).
  SQL Server is used today by the read-only external database adapter.
  PostgreSQL is an optional host-store provider seam with an advisory-lock
  runner (`CronusFlow.Data.PostgreSql/CronusFlowPostgreSqlSchemaRunner.cs`).
  Nothing relies on EF migration history after issue #1289.
- **Workflow and runtime capability.** Declarative packages, durable runs,
  approvals, artifacts, QA, reporting, calendar, email, webhooks and read-only
  databases already enforce organization ownership and use vault-only secrets
  ([workflow-organization-scoping.md](workflow-organization-scoping.md),
  [provider-credentials.md](provider-credentials.md)).
- **Identity building blocks for customers.** Local users, sessions, pairing,
  scoped API tokens, service identities, agent identities and human-only
  checks exist. OAuth 2.1/PKCE is currently used only for the host MCP endpoint
  (`docs/security-network-mode.md`).
- **Audit and recovery.** A separate append-only hash-chained `audit.db` with
  fail-closed mandatory writes, organization-aware audit queries, an isolated
  audit listener and encrypted full-instance backup/restore
  ([security-audit.md](security-audit.md), [full-instance backup](../reports/full-instance-backup.md)).
- **Human and AI authority separation.** Organizational roles and
  responsibilities grant no application permission; AI agents never inherit
  human authority; approvals remain human-only
  ([organization-workforce-governance.md](organization-workforce-governance.md)
  D-OWG-9, D-OWG-10; `SecurityService.cs:540`).

### 1.2 What must change

The current design assumes one trusted operator, one host process, one local
data directory and no commercial relationship:

- **No production platform plane.** Phase 1 implements a local platform
  control-plane foundation with platform operators, customer accounts,
  organization links, provisioning/lifecycle jobs, ownership transfers and
  platform audit in a separate `platform.db`. Production public ingress/TLS,
  multi-host operations, billing/metering, managed storage/KMS and production
  acceptance remain absent. Installation ownership is `user_local_owner` in
  `app.db` (`dotnet/src/CronusFlow.App/Security/SecurityService.cs`).
- **Partial customer federation.** Phase 2 implements OIDC hosted identity,
  separate customer/operator trust paths, hosted sessions, memberships and
  invitations, tenant resolution, credentials and support sessions. It stays
  disabled by default, uses test IdPs in automated evidence, and does not claim
  live IdP acceptance. SAML, SCIM, password reset and self-service registration
  remain absent (`RbacCatalog.cs`, `SecurityService.cs`, `docs/admin-guide.md`).
- **Single-host state.** In-memory idempotency, OAuth state, run scheduler
  locks, rate limiter, background loops and hosted singletons are per process.
  Multiple hosts, HA and SaaS hosting are explicitly unsupported
  ([architecture](architecture.md) §4.5 and §11.2;
  [deployment-topologies.md](deployment-topologies.md) §1).
- **SQLite + local filesystem default.** All organizations share local SQLite
  files and artifact directories. Neither SQL Server nor PostgreSQL is
  verified yet for most host module stores in a hosted pooled data plane, and
  raw `app.db` and `runs.db` remain outside `CronusFlow.Data`
  ([cronusflow-data-ef-core.md](cronusflow-data-ef-core.md) D13;
  [shared database boundaries](cronusflow-data-shared-databases.md)).
- **No commercial model.** No plan, subscription, entitlement, quota, trial,
  usage ledger, invoice or billing-provider integration exists. The only
  feature flags are four hardcoded booleans in
  `HostSettingsService.cs:23`. Provider usage cost is computed by the runtime
  but not persisted or attributed to an organization
  (`src/inference/services/inference_service.py:464`).
- **No tenant-level operations.** Backup/restore is whole-instance only;
  organization removal is soft and partial; there is no per-tenant export,
  hard deletion or retention schedule
  ([organization-rbac.md](organization-rbac.md) §2,
  [full-instance backup](../reports/full-instance-backup.md)).
- **No hosted infrastructure, observability or support access.** There are no
  container images, orchestration, managed database or object storage, public
  TLS/ACME, centralized monitoring, alerting, SIEM or audited support
  impersonation. Only example systemd/Windows/nginx files exist under
  `docs/deploy/`.

### 1.3 Minimum commercially viable SaaS release

**Decision:** the minimum commercially viable SaaS release (MVSR) is a
single-region (pilot approved under `P0-RAW-5`; initial production
region/residency direction recorded under `P0-REG-1`, with no broader
residency promise), operator-hosted shared service that provides:

1. Customer account signup and organization provisioning with tenant
   lifecycle (active, grace, suspended, terminating, deleted).
2. OIDC sign-in (with MFA for owners and platform operators), existing
   organization RBAC, and the existing workflow, project, artifact, reporting,
   calendar, email, webhook and database features.
3. A single pooled data plane with server-side tenant isolation backed by a
   verified relational store (SQL Server approved hosted default; PostgreSQL
   pooled option), object storage and per-tenant export/deletion. SQLite
   remains the self-hosted default and a single-tenant or dedicated option.
4. Self-service subscription checkout through an external billing provider,
   server-enforced plans/entitlements, usage metering for provider/AI cost
   and storage, and dunning/grace behavior.
5. Audited, customer-consented support access; platform operators cannot read
   customer business data otherwise.
6. Automated isolation and regression tests, independent penetration testing,
   backup/PITR, incident response and documented SLOs before general
   availability.

Self-hosted remains free of any cloud dependency and retains its current
single-host SQLite installation. Hosted-only capabilities are gated in the
control plane, not by removing code from the product.

### 1.4 Major cost and complexity drivers

| Driver | Why it is expensive | Where it is addressed |
|---|---|---|
| Multi-host state and background work | Process-local locks, loops, idempotency, rate limiter and schedulers must move to shared, verified coordination. | [architecture](saas-architecture.md) §6, [roadmap](saas-implementation-roadmap.md) Phase 3–4 |
| Tenant isolation proof | Shared storage must enforce tenant scope at every layer; one missed repository or raw store is a cross-tenant breach. | [security model](saas-security-model.md) §3–5 |
| Identity federation | OIDC, MFA, account/org membership, support access and later SAML/SCIM are security-critical surfaces. | [security model](saas-security-model.md) §4 |
| Commercial correctness | Metering, entitlement enforcement, retries, proration and dunning must not overcharge or grant unpaid access. | [commercial model](saas-commercial-model.md) |
| Per-tenant lifecycle and data portability | Export, retention, deletion, backup and restore are currently whole-instance. | [domain model](saas-domain-model.md) §5–6 |
| Hosting operations and support | 24×7 operations, provider-key/cost management, observability, incident response and compliance evidence are ongoing costs. | [architecture](saas-architecture.md) §7, [roadmap](saas-implementation-roadmap.md) Phase 4 and 8 |
| Product breadth | Every module must be tenant-aware, metered where relevant and retested in hosted mode. | [roadmap](saas-implementation-roadmap.md) |

### 1.5 Recommendation classification (summary)

This is an executive summary; the canonical full table is in
[SaaS implementation roadmap](saas-implementation-roadmap.md) §13.3.

| Recommendation | Class |
|---|---|
| One codebase with deployment-neutral control plane/data plane separation; self-hosted remains supported | Required for SaaS |
| Customer account, organization link, tenant lifecycle, provisioning and audited support access | Required for SaaS |
| OIDC login, MFA for privileged roles, existing org RBAC preserved; organization-bound credentials | Required for SaaS |
| Pooled shared SQL Server data plane with RLS (PostgreSQL option) plus explicit scope and server-side tenant context | Required for SaaS |
| External billing provider with server-enforced entitlements and usage ledger | Required for SaaS |
| Per-tenant export, retention and hard deletion | Required for SaaS |
| Multi-host workers, object storage, public TLS, observability, backup/PITR | Required for SaaS |
| Dedicated hosted single-tenant option built from the same host/package | Recommended for SaaS |
| Organization/account self-service UI, usage dashboard, support consent UI | Required for SaaS |
| Database-per-organization tier for customers needing simpler isolation evidence | Recommended for SaaS (later tier) |
| SAML SSO, SCIM, SIEM export, custom roles, customer-managed keys, multi-region residency | Optional enterprise enhancements |
| Multi-level organizational-unit isolation, tenant-defined custom database routing, in-app payment/tax engine, workflow marketplace | Future possibilities not implemented now |

## 2. Current state assessment

The assessment comes from the repository at `bad348b5`. Where an older design
record differs from the code, the code is authoritative and the difference is
noted.

| Area | Current implementation | SaaS consequence |
|---|---|---|
| Host and UI | One .NET host `CronusFlow.App` serves API, SSE and same-origin React UI; `Application.cs` dispatches `web`, `workflow`, `project`, `diagnostics`, `audit`, `backup`, `reporting`, `verify`, `workforce` and `update` (`Application.cs`; `WebCommand.cs`). | API and UI can be reused, but the host assumes one data directory and one process. |
| Python runtime | One FastAPI process for inference, media, provider admin and workflow steps; separate from the host; optional stdio MCP and loopback MCP bridge (`src/inference/main.py`; [deployment-topologies.md](deployment-topologies.md) §1). | Runtime is a natural shared service, but one runtime endpoint and shared vault/provider settings are installation-wide. |
| Persistence | EF module stores: `organization.db`, `workforce.db`, `operations.db`, `reporting.db`, `calendar.db`, `email.db`, `webhooks.db`, `databases.db`; raw SQLite `app.db`, `runs.db`, `audit.db`, `rate-limits.db`; Python `inference.db` with `PRAGMA user_version = 3` (`CronusFlowSchema.cs`; `src/inference/storage/database.py`). Model-based initialization validates existing databases and fails closed (`CronusFlowSchema.cs:110-175`). | Module isolation and descriptors are reusable. Shared physical databases, raw stores and single-host file ownership block pooled multi-tenancy. |
| Organization and governance | `app.db` holds security organizations/RBAC; `organization.db` holds the canonical registry projection, units, closure, relationships, roles, responsibilities, authorities and templates with an outbox bridge (`OrganizationSecurityBridge.cs`; [organization-workforce-governance.md](organization-workforce-governance.md) D-OWG-3). Unit depth is 20; hierarchy depth is 8. | Organization is already the tenant key across modules. A customer account above organizations and a platform operator plane are missing. |
| Workforce and AI | `workforce.db` holds human members, agent definitions, workforce agents, capabilities, service bindings, lifecycle, jobs, positions, assignments and reporting lines (`WorkforceDbContext.cs`; `WorkforceDbContext.Schema.cs`). Agents bind 1:1 to organization service identities and have fixed `read` + `agent` scopes. | Governance records do not grant application permissions (D-OWG-9/10). Hosted runtime must preserve that separation and scope AI spend to a tenant. |
| Identity | Local passwords (PBKDF2), 12-hour sessions, 30-day paired devices, 90-day hashed API tokens, CSRF, login lockout in `rate-limits.db`, organization-bound credentials, `LocalOwner` and `Network` modes (`SecurityService.cs`; `docs/security-network-mode.md`). | Hosted public service needs OIDC, MFA, self-service account recovery, public TLS and tenant resolution. Local mode must stay available for self-hosted. |
| Authorization | Five built-in roles, additive grants, one default-deny route map, human-only routes, organization/project scopes, installation-only permissions for `user_local_owner`, denied requests audited (`RbacCatalog.cs`; `RbacAuthorization*.cs`; `RbacAccess.cs`). | Reusable inside a tenant. Account-level and platform-level roles must be separate and must not grant customer business data. |
| Audit | `audit.db` append-only hash chain, preflight/fail-closed mandatory writes, queryable `organization_id` column, loopback audit listener with optional HTTPS listener (`AuditStore.cs`; [security-audit.md](security-audit.md)). | Good base. Platform-operator audit, tenant audit export and external immutable sink are missing. |
| Data scope | `DataScope` explicit scope, `CronusFlowScopeSaveInterceptor`, EF organization query filters; trusted sources allowlisted (`DataScope.cs`; `CronusFlowModuleDbContext.cs`). Raw stores use route/caller checks. | Strong defense-in-depth in EF modules. Pooled SaaS needs database-level enforcement and must close raw-store gaps. |
| Backup/restore | AES-256-GCM/PBKDF2 full-instance archive with SQLite snapshots, audit-chain validation, reference validation and offline CLI restore into an empty directory (`FullInstanceBackupService*.cs`; `Restore*.cs`). | Whole-instance only; cannot restore or delete one tenant. |
| Artifacts/files | Local content-addressed files under `<data>/projects/<projectId>/artifacts/`, `<data>/organizations/<organizationId>/documents/`, runtime `INFERENCE_ARTIFACT_ROOT` (`architecture.md` §9; `src/inference/workflow/artifacts.py`). | Local disk only; no object storage, tenant prefixes, quotas or signed URLs. |
| Secrets | Runtime AES-256-GCM vault under `data/secrets/`, key protected by OS credential store/DPAPI or owner-only key file; metadata stores hold only vault references (`provider-credentials.md`; `src/inference/storage/vault.py`). | Vault is local-file and OS-account bound; hosted shared runtime needs managed secret storage and tenant-scoped namespaces. |
| Integrations and configuration | Provider/model/pricing settings live in runtime `inference.db` and are installation-wide (`ProviderSettingsEndpoints.cs`); `appsettings.json` plus `CRONUSFLOW__*`/`INFERENCE_*` environment variables configure host/runtime; OAuth app registrations and trusted-relay settings are host-level; user service connections in `app.db` have no `organization_id` (`ConnectionStore.cs`); provider environment fallback remains supported but deprecated (`provider-credentials.md`); 21 integration definitions live in YAML. | Hosted onboarding must scope provider keys/connections per tenant, replace local env/file config with managed configuration, and prevent one tenant's OAuth app or provider key from serving another tenant. |
| Deployment and ops | Folder packages for `win-x64` and `linux-x64` (`scripts/package.sh`, `package.ps1`); host `127.0.0.1:5180`; runtime `127.0.0.1:8080`; example systemd/Windows/nginx files; no containers, IaC, autoscaling, centralized metrics/alerting or automatic update (`docs/deploy/`; [deployment-topologies.md](deployment-topologies.md)). | Hosting stack, observability, scaling and update mechanism must be built or chosen. |
| Commercial | No billing/subscription/entitlement/metering code; static `FeatureFlags` in `HostSettingsService.cs:23`; host in-memory rate limiter (600 ordinary / 60 expensive requests per 60 s per principal) and module limits (`HostRateLimiting.cs`; module `*Limits.cs`); usage cost field exists but is not stored (`src/inference/services/inference_service.py:464`). | Commercial model and enforcement are from scratch. |
| Product readiness evidence | 3,857 primary tests plus 25 browser E2E; 17 CI checks; no independent penetration test, no production code-signing key, no live provider/host acceptance, legal licence wording open (`docs/support.md`). | Strong automated base, but launch requires external security evidence, support capacity and legal readiness. |

### 2.1 Readiness classification

**Reusable now:** organization tenant boundary and RBAC; project/workflow
scoping; service and agent identities; module data architecture and schema
validation; vault-only secret references; audit chain and fail-closed writes;
encrypted backup/restore; workflow/runtime/feature surface; CI and packaging.

**Partial:** multi-user identity (local plus opt-in hosted OIDC; SAML/SCIM
and live IdP acceptance absent); Phase 1 platform control plane and Phase 2
hosted identity foundations (local/SQLite stores, process-local pending
invitation/credential/support state, hosted traffic/billing/pooled routes
disabled); organization lifecycle (no export/hard delete); SQL Server host-store
support (Phase 1 raw-store provider/schema foundation only; managed RDS proof is
roadmap Phase 9 and SQL Server remains the read-only external database adapter
in the default host); PostgreSQL host-store support (generic runner plus
Databases schema only; live tests skipped without `CRONUSFLOW_TEST_POSTGRES_*`;
identifier length limit 63 bytes); organization audit querying; backup
(whole-instance only); quotas/rate limits (process-local, not tenant/plan-aware);
deployment examples (no managed service).

**Absent:** production platform operations, multi-host state and workers,
managed database/object storage/KMS, public ingress/TLS, centralized
observability, billing/metering/entitlements, production support operations,
per-tenant import/export and live identity-provider acceptance.

**Unverified assumptions:** demand and pricing for hosted CronusFlow;
provider API cost per workload; acceptable latency/throughput and licensing
cost for a pooled SQL Server layout (and PostgreSQL pooled option); SQLite
licensing and operational trade-offs for self-hosted and single-tenant or
dedicated deployments; feasibility of multi-host workers without a major
conductor redesign; customer demand for dedicated environments; legal status
of licence and data-processing terms; cost of 24×7 support and compliance
scope. These need validation before commitments (see §8).

## 3. Deployment models and recommendation

### 3.1 Options

| Model | Description | Strengths | Weaknesses | Fit |
|---|---|---|---|---|
| Self-hosted customer-operated (existing) | Customer installs the package and runs host/runtime on their machine or server. | Data control, offline operation, low vendor infrastructure cost, existing packaging. | Customer bears operations, upgrades, backups, TLS and provider keys. | Required, first-class, unchanged default. |
| Shared hosted SaaS (pooled) | Operator runs shared host/runtime pools and shared databases/storage with tenant isolation. | Lowest unit cost, fastest upgrades, self-service onboarding. | Highest engineering and security proof burden; noisy neighbors; shared blast radius. | Recommended default for commercial SaaS. |
| Dedicated hosted (silo) | Operator runs one isolated host/data plane per customer or account, using the same product artifacts. | Strong isolation, simpler per-tenant backup/restore, easy dedicated capacity; can reuse the current single-host package. | Higher cost per customer, slower upgrades, duplicated runtime/provider configuration unless automated. | Recommended option for enterprise or customers needing stronger isolation; useful early design-partner pilot. |
| Shared database vs database-per-organization | Pooled rows vs one database/schema per organization on shared database infrastructure. | Database-per-organization simplifies per-tenant export/restore and reduces row-level leak blast radius. | More connections/catalog objects/migrations and operational tooling; still needs tenant routing. | Recommended tier for stronger-isolation customers; not the initial default. |
| Organizational-unit isolation | Separate data stores or databases for selected organizational units. | Local control for very large internal divisions. | Units are business structure, not security tenants; creates a second isolation model and breaks cross-unit workflows. | Not recommended; units stay inside an organization tenant (D-OWG-4, D-OWG-5). |
| Dedicated database infrastructure | Customer-managed or region-isolated database cluster/account/VPC. | Regulatory, data-residency or customer-managed-key needs. | Highest cost and complexity; dedicated operations per customer. | Optional enterprise enhancement. |

### 3.2 Decision

**Decision D-SaaS-1: one codebase, two planes.** Keep one product codebase
and package for self-hosted and hosted use. Split responsibilities into:

- **Customer data plane:** existing host API/UI, conductor and workers,
  runtime, module databases, tenant artifact storage, customer audit trail.
  It is deployment-neutral: self-hosted runs one data plane locally; hosted
  runs one or more shared pools, or one dedicated silo per customer.
- **Platform control plane:** customer accounts, organization links,
  provisioning and lifecycle, platform operator identity, tenant resolution
  directory, support-access grants, subscriptions/entitlements and usage
  aggregation. Self-hosted installations run an embedded local equivalent
  (single account, `org_local`, no billing) or omit it entirely.

**Decision D-SaaS-2: pooled shared SQL Server is the approved default hosted
data plane (`P0-RAW-5`); PostgreSQL is the pooled option, while SQLite remains the
self-hosted default and single-tenant or dedicated option; dedicated
single-tenant hosted is the isolation upgrade.** The default pooled data plane
uses one shared
managed SQL Server instance or cluster (per region) with organization-scoped
tables, SQL Server row-level security, server-side tenant context and
per-tenant object-storage prefixes. PostgreSQL is an alternative hosted
provider with equivalent forced row-level security and transaction-local
tenant context. SQLite remains the self-hosted default and is an option for
single-tenant or dedicated hosted deployments; it is not the default for
pooled multi-tenant hosting. Customers with regulatory, contractual,
data-residency or performance-isolation needs can be placed on a dedicated
silo (same host/runtime artifacts, separate database and storage) or a
database-per-organization tier. Organizational units are never an isolation
boundary.

Hosted database options:

| Option | Best fit | Tenant isolation | Notes |
|---|---|---|---|
| SQL Server | Approved default for pooled hosted service (`P0-RAW-5`). | RLS security policies with server-side session context and non-owner application role. | Pilot target: Amazon RDS for SQL Server 2022 Standard Edition, Multi-AZ, in `us-east-1` (§5.3.1). Limits and proof conditions are in §5.3.1; cost model remains Phase 0 work. |
| PostgreSQL | Alternative hosted provider for teams with PostgreSQL standards or managed-service preference. | Forced RLS with transaction-local tenant context and non-owner application role. | Existing host-store provider seam; requires the same hosted parity and live proof. |
| SQLite | Self-hosted default and single-tenant or dedicated hosted option. | Server-side repository scope and single-file boundary; no pooled multi-tenant RLS. | Existing layout unchanged; not the default for pooled multi-tenant hosting. |

**Decision D-SaaS-3: self-hosted keeps the local SQLite path and has no cloud
dependency.** Hosted capabilities imported into the product must degrade to a
local equivalent: local accounts remain, local organization RBAC remains,
SQLite remains the self-hosted provider, backups remain local, and no feature
requires phone-home. Billing and hosted plan limits apply only to hosted
accounts; optional offline licence files for paid self-hosted support are a
future possibility, not MVSR.

**Decision D-SaaS-4: public internet exposure is a new security boundary.**
The current [deployment-topologies.md](deployment-topologies.md) §6.2 and
`SECURITY.md` exclude public internet exposure. A hosted SaaS offering must
add a public ingress/WAF, publicly trusted TLS, DDoS protection, tenant
rate limiting and the security verification in
[saas-security-model.md](saas-security-model.md) before accepting untrusted
internet clients.

### 3.3 Self-hosted parity rules

- No hosted-only fork of the application, API or workflow engine.
- The control plane is an optional composition module; a self-hosted install
  does not require the control-plane database or internet access.
- Organization/project data stays in module-owned databases in both modes.
- New tenant columns or RLS policies must not break SQLite self-hosted
  initialization. Schema differences stay behind module descriptors and
  provider extensions ([cronusflow-data-ef-core.md](cronusflow-data-ef-core.md)
  D6, D8, D15).
- Hosted-only features (self-service signup, billing, SSO, support portal)
  are separate packages/routes or configuration-gated, not conditions that
  weaken self-hosted security.

## 4. Tenant and organization boundaries

### 4.1 Concepts

| Concept | Meaning | Owner | Existing or proposed |
|---|---|---|---|
| Platform operator | CronusFlow staff identity that operates the hosted service. Never a customer organization member by default. | CronusFlow | Proposed |
| Customer account | Commercial and legal customer that owns one or more customer organizations and a subscription. | Customer | Proposed |
| Customer organization | Existing `organization` record; the tenant and security boundary for projects, workflows, artifacts, members and settings. | Customer | Existing (`organization-rbac.md` §1; D-OWG-3) |
| Customer-managed subordinate organization | Another customer organization under the same customer account, managed by account administration. It remains its own tenant boundary and does not inherit data access from a sibling or parent. | Customer | Proposed link; existing organization record |
| Organizational unit | Division, department, team, branch or office inside one organization. Business structure, not a tenant or permission scope. | Customer organization | Existing (`organization.db`; D-OWG-5) |
| Hierarchy parent link | Existing metadata-only `organizations.parent_organization_id` link between separate organizations (max depth 8). Never grants access, billing or administration (D-H2, D-H12). | Customer | Existing |
| Workforce identity | Organization-scoped human member or AI workforce agent. | Customer organization | Existing (`workforce.db`; D-OWG-6/7) |
| Service identity | Organization-owned non-human authentication principal. | Customer organization | Existing (`app.db`) |

**Decision D-SaaS-5:** the existing organization remains the only tenant
boundary and data-ownership key. Add a first-class customer account above
organizations; do not overload `organizations.parent_organization_id` with
billing, ownership or group-administration semantics, because D-H2 and D-H12
explicitly prohibit that. A customer account links to its organizations
through explicit account-organization membership rows. Account owners can
manage the account, its organizations and billing; access to each
organization's business data still comes from organization membership or the
explicit account-to-organization owner grant made at provisioning. Subordinate
organizations never implicitly share data, workflows, artifacts or members.

**Decision D-SaaS-6:** platform operator identity is separate from customer
identity and from installation ownership. It lives in the control plane, uses
a different authentication path (workforce SSO with MFA), and has no
organization RBAC grants. Support or emergency access requires an explicit,
time-bound, audited grant in the customer's account (see
[saas-security-model.md](saas-security-model.md) §6).

Full entity definitions, relationships and lifecycle states are in
[saas-domain-model.md](saas-domain-model.md).

### 4.2 Tenant resolution

Tenant context is determined server-side for every request:

1. Authenticate the credential (session/OIDC session, API token, service
   token, agent token).
2. Resolve the account/organization from the credential binding, verified
   membership, or a verified host/issuer mapping for the tenant slug. A
   client-supplied `organizationId` is only a selector checked against the
   authenticated principal's membership; it never establishes access.
3. Establish an immutable `TenantContext` (account, organization, principal,
   scopes, request id) for the request or background job.
4. Apply RBAC, explicit `DataScope`, database RLS with server-side tenant
   context, storage prefix checks and audit organization id from that
   context.

Unknown, inactive or cross-account tenant selectors return the same 404/403
hiding behavior as today (`organization-rbac.md` §5). Hosted background
workers, outbox dispatchers, workflows and runtime step calls carry an
explicit organization/tenant context and cannot run under an ambient "all
tenants" scope except allowlisted platform maintenance identities.

## 5. Hosting architecture

### 5.1 Target hosted topology

```text
Internet clients (browser, native shell, API, MCP, webhooks)
        │ HTTPS (public CA), WAF/rate limits
        ▼
Ingress / API gateway (TLS termination, request limits, tenant routing)
        │  verified identity + tenant context
        ├─────────────────────────────────────────────┐
        ▼                                             ▼
CronusFlow host pool (stateless .NET)        Platform control plane
  - API, SSE, UI static assets                 - operator SSO/MFA
  - auth/session/RBAC/tenant admission         - accounts, org links, lifecycle
  - conductor/worker pool (shared queues)      - subscription/entitlements/usage
  - audit producer + customer audit store      - support access grants
        │                                             │
        ├── shared SQL Server data plane ◄────────────┘ (account/subscription data)
        │     - module schemas, RLS, PITR (PostgreSQL option)
        ├── object storage (tenant-prefixed artifacts, reports, exports)
        ├── managed secret store / KMS (tenant-namespaced secrets)
        ├── job queue + scheduler (durable, leased, tenant-tagged)
        └── observability + immutable audit/log sink
        │ internal mTLS or private network
        ▼
Python runtime pool (inference, media, workflow steps)
  - stateless workers, tenant-scoped per-request context
  - no shared filesystem state except managed artifact store / database
        │
        ▼
Model/media providers, email, calendar, webhook endpoints
```

### 5.2 Component responsibilities

| Component | Owns | Must not own |
|---|---|---|
| Ingress/gateway | Public TLS, WAF, request size/rate limits, routing to host/control plane | Business authorization, tenant data decisions |
| Host API + UI | Customer-facing API/UI, auth admission, organization RBAC, tenant context, cross-module orchestration, SSE | Provider keys, customer business data outside its tenant scope, billing payment instruments |
| Control plane | Platform operator identity, customer accounts, account-organization links, provisioning/lifecycle state, subscriptions/entitlements, usage aggregation, support grants, tenant directory | Customer business data, workflow prompts/artifacts, raw provider keys |
| Conductor/worker pool | Run planning, scheduling, leases, retries, outbox dispatch, tenant-tagged jobs | HTTP presentation, provider credentials, cross-tenant scans |
| Python runtime | Inference, media, step handlers, provider routing, runtime-side policy enforcement | Projects, artifacts as source of truth, tenant lifecycle decisions |
| SQL Server data plane (PostgreSQL option) | Module metadata per organization, RLS enforcement, backups/PITR | Provider secrets, payment instruments, raw unencrypted credentials |
| Object storage | Content-addressed artifacts, uploads, generated reports/exports under tenant prefixes | Authorization decisions without host-signed access |
| Secret store/KMS | Tenant-namespaced integration/connection secrets and encryption keys | Business data, tokens in plaintext logs |
| Billing provider (external) | Payment methods, invoices, tax, receipts, dunning attempts, proration calculation | Tenant access decisions, usage truth, customer business data |
| Observability/SIEM | Metrics, traces, logs with tenant labels, alerting, immutable audit copy | Customer-visible secrets or unredacted payloads |
| Platform staff | Operate infrastructure, respond to incidents, support access only by grant | Unrestricted customer business data access |

### 5.3 Hosting options

| Area | MVSR recommendation (approved pilot marked) | Later option | Self-hosted baseline |
|---|---|---|---|
| Compute | Approved pilot baseline: container images on Amazon ECS Fargate in private subnets behind an ALB and WAF; one managed runtime, no custom orchestration (§5.3.1). | Per-customer dedicated namespace/silo. | Existing folder package + systemd/Task examples. |
| Database | Approved pilot: Amazon RDS for Microsoft SQL Server 2022 Standard Edition, Multi-AZ DB instance, private subnets, TLS required, automated backups/PITR (§5.3.1). PostgreSQL remains an alternative managed provider; SQLite supports single-tenant or dedicated deployments. | Database-per-organization or dedicated cluster. | SQLite files (current default). |
| Object storage | Approved pilot: Amazon S3 in the same region with SSE-KMS, block public access, tenant/org prefixes and short-lived signed URLs (§5.3.1). | Customer-managed bucket/key. | Local files under data directory. |
| Secrets | Approved pilot: AWS Secrets Manager and AWS KMS for credentials, signing keys and encryption keys (§5.3.1); runtime vault retained for self-hosted and optionally as application-level namespace in hosted mode. | Customer-managed keys (BYOK). | Existing runtime vault + OS key protection. |
| Queue/scheduler | Durable shared queue/DB-backed job table with leases and tenant tags; replace in-process loops one by one. | Managed workflow/queue service if justified. | In-process loops (current). |
| Runtime | Shared runtime pool with per-request tenant context, provider keys resolved from tenant namespace or platform pool; enforce per-tenant concurrency and spend limits. | Dedicated runtime pool per enterprise tenant. | One local runtime process. |
| TLS/ingress | Approved pilot: AWS Application Load Balancer with an ACM public certificate (TLS 1.2 minimum), AWS WAF and Shield Standard, reverse proxy that preserves authority, trusted proxy handling (§5.3.1). Current host rejects `X-Forwarded-*` (`WebRequestGuard.cs`); hosted mode still needs an explicit, tested trusted-proxy design. | Private networking/VPN for enterprise silo. | Local CA or operator certificate behind private network. |
| Observability | Metrics/traces/log aggregation with tenant labels, alerting, on-call runbooks, SLO dashboards; host currently has no metrics endpoint (`SystemEndpoints.cs`). | SIEM integration, anomaly detection. | Local JSONL logs/diagnostics/health endpoints. |
| Availability | Multi-zone managed SQL Server/object storage (PostgreSQL option), multiple API/worker/runtime replicas behind health checks, staged rollout, documented RTO/RPO and drills. Single-host self-hosted remains single point of failure by design. | Active-active or multi-region, automated failover per residency tier. | One host/runtime process; operator-managed availability. |
| Release | Build once, promote same images/package; rolling or blue/green with schema backward compatibility; production signing key; staged rollout. | Progressive delivery per tenant/region. | Folder install/upgrade/rollback scripts. |

### 5.3.1 Approved managed hosting target (`P0-RAW-5`)

Approved on 2026-12-31 for the hosted proof and initial single-region pilot.
This is a design decision only; it does not provision infrastructure. Initial
region/residency, identity and billing directions are recorded in `P0-REG-1`,
`P0-ID-1` and `P0-BILL-1` (single-region `us-east-1`, WorkOS preferred,
Paddle MoR preferred; no accounts or contracts). The exact RDS 16.0 engine build
and provider storage/I/O maxima in `us-east-1` are blocked until the cloud
account is available. Before the managed-target proof, read the current
RDS-supported SQL Server 2022 Standard build in `us-east-1`, pin that build,
record the exact build and provider limits in the proof report, and confirm
RDS feature support for RLS, `SESSION_CONTEXT` and `sp_getapplock`. The
project limits and pilot caps below apply regardless.

- **Provider and region:** Amazon Web Services, `us-east-1` (N. Virginia),
single region for the pilot. Use Multi-AZ RDS and multiple container tasks
across availability zones. Do not treat this as a broader data-residency
promise: `P0-REG-1` records initial single-region customer data with vendor
metadata/backups possibly outside the region, subject to DPA and counsel
wording.
- **Database target:** Amazon RDS for Microsoft SQL Server 2022 Standard
  Edition, major version 16.0, compatibility level 160, Multi-AZ DB instance,
  license included, private VPC subnets, no public access and TLS required.
  The exact build is blocked on cloud-account provisioning; pin the current
  RDS 16.0 build in `us-east-1` before the proof and record it in the proof
  report. Do not allow an unscheduled minor upgrade to change the proof
  target.
- **Pilot sizing and storage:** `db.m6i.xlarge` (4 vCPU, 16 GiB memory) with
  100 GiB encrypted storage and an autoscaling cap of 1 TiB. Alert at 70%
  (700 GiB). This is the baseline for the hosted cost model (`P0-COST-1`,
  #1303). Keep large
  artifacts, reports and exports in Amazon S3, not in the database. Confirm
  the instance class, storage autoscaling and I/O limits in `us-east-1`
  before provisioning; if any choice is unsupported, stop and update this
  decision before the proof. Provision a larger tier and rerun the proof
  before exceeding the pilot cap.
- **Store layout:** one RDS instance per pilot region hosts two separate
  databases: the platform identity store and the tenant data store. Each
  store has a separate schema owner/migration login and separate application
  logins per service role. No application login has access to both stores or
  permission for cross-database queries. The tenant data store enforces the
  `D-SaaS-RAW-1` boundary with RLS; the platform identity store uses role
  permissions without tenant RLS.
- **Connections and workers:** SQL Server 2022 has a default `max worker
  threads` value of 512 for a 4-vCPU instance and a maximum of 32,767 user
  connections. Pilot pool ceilings are design limits capped at 70 connections
  total:
  API/control plane 40 connections total (two tasks × 20), worker 20 total
  (two tasks × 10), reporting/export 8 total and migration/owner 2 total.
  If a role scales past two tasks, lower its per-task pool so the role total
  stays under its ceiling. Use a bounded acquisition timeout and keep long
  reports on a separate pool. If sustained CPU, worker-thread or lock waits
  breach the proof threshold, scale to 8 vCPU and rerun the proof.
- **Locks and application locks:** SQL Server escalates row or page locks to
  a table lock at about 5,000 locks per statement under default settings.
  Index `organization_id`, keep transactions short and bound batch size.
  Use `sp_getapplock` only to serialize schema initialization and migration:
  one migration job at a time, a 60-second timeout and fail-closed behavior.
  Do not use application locks for tenant authorization. The proof must
  measure lock waits and deadlocks under concurrent tenants and roles.
- **Collation and identifiers:** use database collation
  `Latin1_General_100_CI_AS_SC` (case-insensitive, accent-sensitive,
  supplementary characters). Use explicit `Latin1_General_100_BIN2` for
  identifiers, hashes and tokens that must be case-sensitive. Map every
  existing `COLLATE NOCASE` rule to an explicit case rule during the proof.
  SQL Server identifiers are limited to 128 characters; schema validation must
  check generated object names against that limit.
- **RLS and tenant context:** The proof target requires SQL Server 2022 RLS,
  `SESSION_CONTEXT` and `sp_getapplock`; confirm RDS feature support on the
  pinned build before the proof. Use a schema-bound inline table-valued
  predicate with `FILTER` and `BLOCK` over the direct `organization_id` column.
  Set tenant context at transaction start with `sp_set_session_context`; clear
  or reset it before pooled reuse and on exception paths. The application role
  is not `db_owner` or `sysadmin` and does not hold `ALTER ANY SECURITY
  POLICY`; schema changes run under the separate owner/migration role. RLS
  and context-reset tests are required for the proof.
- **Backup and PITR:** RDS automated backups provide point-in-time recovery
  within the region. Use a 7-day pilot retention window; confirm the maximum
  provider retention and PITR options in `us-east-1` at provisioning.
  Multi-AZ synchronous standby is for failover, not backup. Encrypt storage
  with AWS KMS. `P0-RAW-4` (#1305) approves a 7-day PITR pilot window plus
  daily encrypted snapshots kept for 30 days; PostgreSQL uses equivalent
  provider backup/PITR when selected; SQLite uses file snapshots for
  self-hosted and single-tenant/dedicated deployments. Pilot targets are RPO
  15 minutes and RTO 8 hours, reviewed before paid GA. The separate tenant
  tier uses the same baseline with per-tenant restore. Per-organization
  logical export stays a separate restore option and does not replace
  provider backups; restore must reapply `P0-DEL-1` deletion before customer
  access. Provider configuration, retention confirmation and a measured
  managed restore drill moved to [SaaS roadmap](saas-implementation-roadmap.md) Phase 9 and remain blocked by #1323 (#1359/#1360 closed as deferred; #1305 validation report).
- **Object storage:** Amazon S3 in `us-east-1` with SSE-KMS using a
  platform-owned AWS KMS key, Block Public Access, a TLS-only bucket policy,
  tenant/org prefixes, lifecycle rules and short-lived presigned URLs.
- **Secrets and keys:** AWS Secrets Manager for database credentials,
  provider tokens and signing keys; platform-owned AWS KMS customer managed
  keys for RDS, S3 and Secrets Manager. Use IAM task roles and distinct
  database credentials per store and service role. Rotate credentials and
  never place plaintext secrets in images, environment files or logs.
  Tenant-provided customer-managed keys (BYOK) remain a later enterprise
  option.
- **TLS, ingress and runtime:** Application Load Balancer in public subnets
  with an ACM public certificate, TLS 1.2 minimum, AWS WAF and Shield
  Standard, HSTS and the trusted-proxy design in
  [saas-security-model.md](saas-security-model.md). Run API, control-plane,
  worker and runtime containers on Amazon ECS Fargate in private subnets.
  Keep RDS, S3 and Secrets Manager off the public internet. Use CloudWatch
  logs, metrics and alarms with tenant labels.
- **PostgreSQL and SQLite boundaries:** PostgreSQL is not enabled in the
  pilot. If offered as a pooled option, it must use forced RLS,
  transaction-local tenant settings, a non-owner application role and a
  pooler that preserves transaction boundaries, then pass its own live proof.
  Phase 0 decision `P0-PG-1` (#1326, 2027-01-01) explicitly defers that pool
  option until the live proof passes. SQLite remains the self-hosted default
  and the single-tenant or dedicated option; it is not a pooled multi-tenant
  default and its self-hosted layout stays unchanged.
- **Gates:** This decision removes `P0-RAW-5` as a decision blocker for proof
  issues #1298 and #1299. Routine proof tests can start on SQL Server 2022
  with compatibility level 160 and the same collation. Validation on the
  managed RDS target needs an approved cloud account and budget; the #1323
  proof remains blocked externally and its remaining acceptance is in
  [SaaS roadmap](saas-implementation-roadmap.md) Phase 9
  ([status report](../reports/managed-rds-sql-server-proof-status-2027-01-01.md)).
  The #1325 local RLS stress proof passed for the Organization slice only
  ([report](../reports/sql-server-rls-stress-proof-2027-01-01.md)). The #1298
  local raw-store slice proof recorded 45 PASS, 0 FAIL, 1 BLOCKED (key-width
  blocker) and conditional GO for the local isolation pattern / NO-GO for
  pooled hosted enablement
  ([report](../reports/sql-server-raw-store-pooled-proof-2027-01-01.md)).
  The #1315 Organization collation audit records explicit `BIN2` rules and
  passing SQL Server/SQLite/architecture suites
  ([audit](organization-sqlserver-collation-audit.md)); the raw-store
  collation gap remains. The #1305 backup validation report records local
  backup evidence and `P0-RAW-4` approval
  ([report](../reports/backup-recovery-export-deletion-validation-2027-01-01.md)).
  Hosted
  module areas follow the progressive gates in `P0-LAUNCH-1` (#1322) and stay
  disabled by default until their own proof, security review and approval
  pass. No hosted route is enabled until the proofs pass and the Phase 0
  go/no-go review is recorded. The 2027-01-01 decisions record the cost model
  (`P0-COST-1`, #1303) and the initial identity, billing, residency and account
  direction (`P0-ID-1`, `P0-BILL-1`, `P0-REG-1`, `P0-ACCT-1`, #1300/#1329/#1330).
  Numeric prices remain `P0-COM-2`; vendor contracts, counsel review and support
  staffing remain launch prerequisites, not completed facts.

### 5.4 Persistence and isolation recommendation

**Default:** shared SQL Server data plane, shared module tables with mandatory
`organization_id`, SQL Server RLS keyed to server-side tenant context set in
each transaction and cleared before pooled reuse
([saas-security-model.md](saas-security-model.md) §3.3), explicit `DataScope`
in repositories, and tenant-prefixed object storage. PostgreSQL is an
alternative hosted provider using forced RLS and a transaction-local tenant
setting; SQLite remains the self-hosted default and a single-tenant or
dedicated option, not the pooled multi-tenant default. Each module keeps its
own schema owner and repository boundary; do not introduce a generic
multi-tenant ORM framework. Module descriptors and
`provider`/`schema_version` metadata stay; hosted schema evolution follows the
explicit forward protocol in [saas-domain-model.md](saas-domain-model.md) §7.1
(D8, D13 in [cronusflow-data-ef-core.md](cronusflow-data-ef-core.md)).

**Stronger isolation warranted when:**

- A contract, regulation or customer security review requires separate
  databases, keys or infrastructure (use database-per-organization or
  dedicated silo).
- Data residency requires a different region or legal entity (use regional
  pool or dedicated region).
- A tenant has sustained heavy AI/media load that would harm other tenants
  (isolate runtime/workload pool, and optionally database).
- The customer requires customer-managed keys or backup isolation.

**Not recommended:** isolation by organizational unit, per-project database,
or a separate SaaS code path. Organizational units remain business structure;
projects belong to organizations; a second implementation would duplicate
business logic and weaken tenant consistency.

Detailed data-model ownership, export format and schema evolution are in
[saas-domain-model.md](saas-domain-model.md) §5 and §7; connection management
and enforcement are in [saas-security-model.md](saas-security-model.md) §3.

## 6. Shared state, workers and scaling

The current host cannot run as a multi-instance service because these states
are process-local or filesystem-bound:

- in-memory idempotency result store for `POST /api/runs` and
  `POST /api/projects` (`architecture.md` §2.1);
- OAuth state and MCP delegation state;
- run lease/resume sweep and `StepScheduler` (one scheduler per host;
  default 2 steps/run and 4 steps/host; `architecture.md` §7.3);
- operations/webhooks/email/reporting outbox loops, email send/inbound loops,
  calendar sync, organization sync, diagnostics/retention, backup schedule;
- in-memory `HostRateLimiting` buckets (600 ordinary / 60 expensive requests
  per 60 s; max 4 event streams per principal);
- one configured runtime endpoint per host, runtime admission queue depth 2
  and runtime operational settings that need restart
  ([deployment-topologies.md](deployment-topologies.md) §3; `docs/inference-service.md`);
- SQLite file locks and schema/startup locks (`CronusFlowSchemaCoordinator`,
  `.cronusflow-schema.lock`, `.full-backup.lock`).

**Decision D-SaaS-7:** hosted mode moves shared coordination to verified
durable stores before horizontal scaling: database-backed leases and job
claims, shared idempotency records, shared rate-limit counters, tenant-aware
worker loops, and runtime workload admission per tenant. Every job carries
its tenant context; workers cannot scan across tenants except allowlisted
maintenance operations. This is not a new generic framework: reuse module
outbox/lease/idempotency patterns and the hosted relational provider (SQL
Server default; PostgreSQL option). SQLite remains the self-hosted and
single-tenant or dedicated option.

Scaling stages:

1. **MVSR:** one region, one shared data plane, a small number of identical
   host and worker processes with shared queued work and SQL Server (or the
   PostgreSQL option); runtime pool separated from API hosts.
2. **Growth:** separate API, worker, runtime and reporting pools; tenant-aware
   concurrency and AI/media quotas; read replicas if reports need them.
3. **Enterprise:** dedicated silos and/or regional deployments, with the
   control plane remaining shared (or single-tenant control plane per
   contract).

## 7. Operations, backup, recovery and retention

### 7.1 Operator and customer responsibilities

| Area | SaaS operator (CronusFlow) | Customer |
|---|---|---|
| Hosting, compute, database/storage infrastructure | Provision, patch, scale, monitor, secure and maintain platform and shared managed services. | Choose plan/region/tier; manage own users and content; follow acceptable-use terms. |
| Application updates and schema evolution | Build, test, stage and deploy host/runtime images and schema upgrades; maintain rollback/PITR. Dedicated hosted environments are updated by operator unless contracted otherwise. | Keep integrations/provider accounts within supported versions; report defects; no infrastructure patching in pooled/dedicated hosted tiers. Self-hosted customer patches/upgrades their own install. |
| Backups, recovery and availability | Managed backups/PITR, restore drills, regional availability, incident response and status communication within published SLOs. | Maintain own exported copies where required by policy; test imports; inform operator of critical business times. |
| Provider keys, credentials and AI usage | Operate platform-pooled provider credentials and secret/KMS management if plan includes pooled keys; meter usage; monitor abuse/cost. | Provide and rotate customer-owned provider/connection credentials; use supported providers; pay plan/usage charges; keep own API keys confidential. |
| Tenant content, members, roles and workflow packages | Host and protect data, enforce isolation, provide admin tools; do not inspect content except approved support access or legal obligation. | Manage members, roles, service identities, AI workforce authority, organization units, projects, workflows, artifacts and data retention decisions; ensure lawful content and permissions. |
| Identity configuration and security settings | Operate platform identity, MFA enrollment support, SSO/SCIM setup runbooks (enterprise), session/security defaults, audit pipeline. | Configure customer OIDC/SAML/SCIM attributes, account roles, organization policies, user lifecycle and MFA adoption; report suspected compromise promptly. |
| Audit, support and security evidence | Provide customer audit export, platform audit, support-access controls, penetration-test summary/trust evidence, vulnerability handling and DPA/subprocessor list. | Review audit/usage reports, approve/deny support access, report incidents, perform customer-side security reviews and user access reviews. |
| Billing and tax | Provide service meter/records, integrate billing provider, apply plan/grace/suspension policy. | Maintain valid payment method, billing contact, tax information and comply with terms; manage upgrades/cancellations. |
| User support | Provide documented support channel, severity/targets, platform escalation and incident communication per purchased tier. | Use agreed support channels, provide safe reproduction details without secrets, respond to requests needed for support consent or security incidents. |
| Data export, termination and deletion | Execute export/deletion jobs, provide deletion certificate, retain only legally required records. | Request export/termination, confirm deletion after export, retain own copies as required. |
| Compliance and certification evidence | Maintain controls and evidence for any independently audited scope; never claim certification without audit. | Maintain own compliance obligations for its content, users, integrations and use of the service. |
| Enterprise dedicated environment | Provision/operate dedicated silo or database-per-organization placement, key management and onboarding runbook. | Provide contract/DPA details, IdP metadata, network/residency requirements and designated security/support contacts. |

### 7.2 Operations requirements

| Requirement | Current state | Proposed for hosted SaaS |
|---|---|---|
| Provisioning | `POST /api/organizations` self-service inside one install; no cross-install provisioning (`RbacEndpoints.Organizations.cs:102`). | Idempotent control-plane provisioning job creates account, organization, initial owner membership, module data scope and tenant storage prefix; retries are safe. |
| Upgrades | Folder install with version switch and rollback; schema initialization fails closed on version mismatch (`docs/install-and-upgrade.md`; `CronusFlowSchema.cs`). | Versioned service deployments; staged rollout with automated rollback; schema changes use the forward schema-upgrade protocol in [saas-domain-model.md](saas-domain-model.md) §7.1 and run as controlled deployment jobs, not request-path DDL. |
| Backup | Whole-instance encrypted archive (`FullInstanceBackupService*.cs`). | `P0-RAW-4` (#1305): SQL Server automated backups + PITR with 7-day pilot window plus daily encrypted snapshots 30 days; PostgreSQL equivalent when selected; SQLite file snapshots self-hosted/dedicated; object-storage versioning/lifecycle; periodic restore drills; per-tenant export/restore path; provider backup/PITR config and managed restore drill moved to roadmap Phase 9 and blocked by #1323. |
| Recovery targets | Not documented as SLA; local restore is manual offline CLI. | `P0-RAW-4` pilot targets: RPO 15 minutes and RTO 8 hours; measured restore drill required and tighter targets reviewed before paid GA; separate tenant tier uses same baseline with per-tenant restore. Targets are not claims until measured; managed RDS drill moved to roadmap Phase 9 and blocked by #1323. |
| Monitoring | Local health endpoints, JSONL logs, optional runtime `/v1/metrics`, diagnostics bundle. | Central metrics/logs/traces with tenant labels, SLOs, alerting, audit-pipeline monitoring, runtime/provider cost monitoring, on-call runbooks. |
| Retention | Per-module constants; full-instance audit/log retention; no universal layer. | Central per-tenant retention policy with deletion jobs and certificates; audit retention separated from business data; legal holds for enterprise contracts if approved. |
| Incident response | `docs/support.md` best-effort GitHub issues only; no 24×7 SLA. | Defined severity levels, on-call, customer notification, breach workflow and post-incident review. Documentation and staffing are required before GA. |
| Support access | None; installation owner sees only organizations they own (`RbacService.cs:134-183`). | Time-bound support grant with customer consent, reason, scope and full audit; break-glass with dual approval and post-review. |
| Data export | Whole-instance backup; project Markdown export; Operations JSON/CSV; reports; audit export. | Per-organization export package (metadata, content, artifacts, audit subset) and deletion certificate. |

## 8. Open decisions and assumptions to validate

Before implementation starts, the owner must resolve or approve:

1. **Hosted pricing and packaging:** `P0-COM-1` (#1327) approves the small
   plan catalog, provider-key, feature-gating and grace policy. The #1303 cost
   model is recorded 2027-01-01 under `P0-COST-1`; numeric prices, trial
   length, limits, overage rates and final refund/grace values remain
   `P0-COM-2` deferred until approved by the named owner.
2. **Primary hosting provider/region and managed service choices:** the
   pilot target is approved in §5.3.1 and Phase 0 decision log `P0-RAW-5`
   (Amazon RDS SQL Server 2022 Standard Edition, `us-east-1`). PostgreSQL as
   a pooled option, SQLite for single-tenant or dedicated deployments and
   managed object storage are recorded there. `P0-REG-1` (#1300) records the
   initial single-region `us-east-1` customer data direction and discloses
   that vendor metadata/backups may be outside the region; no broader
   residency promise is approved. Future regional pools or dedicated regions
   need a separate decision.
3. **Billing provider and merchant-of-record role:** `P0-BILL-1` (#1300,
   #1329) records Paddle as the preferred MoR behind the provider-neutral
   boundary in [saas-commercial-model.md](saas-commercial-model.md) §6, with
   Stripe Managed Payments plus Metronome as fallback. No vendor account,
   contract or dependency exists; quotes, tax coverage and DPA review remain
   required.
4. **Tenant isolation tier defaults and account structure:** pooled remains
   the default; dedicated stays deferred under `P0-PILOT-1`. `P0-ACCT-1`
   (#1330) approves account-level billing for multi-organization accounts and
   platform-assisted ownership transfer with consent and audit. Organization
   remains the tenant boundary; account roles grant no business-data access.
5. **Identity provider:** `P0-ID-1` (#1300, #1329) records WorkOS AuthKit as
   the preferred hosted customer identity provider, Auth0 as fallback, a
   separate workforce OIDC identity provider with mandatory MFA for platform
   operators and account owners, and SAML/SCIM in Phase 7. Clerk and Entra
   External ID were not selected in this evaluation. No vendor account or
   contract exists; pricing, DPA and subprocessor review remain required.
6. **Support/SLA commitments and staffing:** `P0-SUPPORT-1` (#1302) records
   planning assumptions only. `docs/support.md` still promises no SLA and no
   cloud support; hosted support is not offered. A named support lead,
   backup/on-call, published channel and funded plan remain launch gates.
7. **Legal and licence confirmation:** `P0-LEGAL-1` (#1302) records the
   required counsel scope: terms, privacy, DPA, subprocessors, refunds,
   retention/export, residency wording, liability and support disclaimers.
   `LICENSE` remains proprietary/all-rights-reserved pending counsel and a
   contracting entity name; no legal clearance or compliance certification is
   claimed.
8. **Compliance scope** (SOC 2/ISO/HIPAA/PCI); this record does not claim any
   certification and treats compliance evidence as a separate program.
9. **Dedicated hosted pilot** before pooled GA: deferred under `P0-PILOT-1`
   (#1324, 2027-01-01); not before pooled MVSR. Revisit only with a paid
   design-partner commitment, approved gates, exit plan and budget.
10. **SQL Server parity for all module stores**, including schema model
    support, triggers, filtered indexes, CHECK constraints, collation and
    raw `app.db`/`runs.db` boundaries. #1315 records the Organization module
    collation audit/test evidence; the #1298 raw-store slice proof is recorded
    with a key-width blocker and raw-store collation gap. PostgreSQL parity is
    also required when PostgreSQL is offered as an option; SQLite self-hosted
    stays on its existing path. Existing live PostgreSQL tests are skipped by
    default in CI (`PersistenceTestSupport.cs:176`; `dotnet/README.md:513`);
    SQL Server host-store proof and live tests must be completed and managed
    RDS proof (#1323) remains blocked; remaining acceptance is in roadmap
    Phase 9.

## 9. Consistency and review notes

- The organization hierarchy design (D-H2, D-H12) says parent links grant no
  billing or group administration. This record keeps that rule and adds a
  separate customer account relation and account roles; the parent link is
  not repurposed.
- Governance/organization roles never grant CronusFlow permissions
  (D-OWG-9/10). Account/platform roles are separate from organization
  application RBAC and never grant business data access by themselves.
- `cronusflow-data-ef-core.md` still has a status line calling the record
  "proposed" and `organization-workforce-governance.md` still says nothing is
  implemented; the code and current schema initialization record in #1289 are
  authoritative. This record treats those status lines as stale.
- Earlier planning descriptions predate #1289 (they name module migration
  files). This record cites the current model-based schema initialization in
  `CronusFlowSchema.cs`.
- Documents in this set do not create follow-on issues, implementation
  branches or implementation work. They are delivered on a documentation
  branch. Proposed follow-on issues in the roadmap are for later owner
  approval only.
