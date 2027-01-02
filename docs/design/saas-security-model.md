# CronusFlow SaaS security model

Status: **planning and design record for issue #1290, 2026-12-31.** Written
against `main` at `bad348b5`. Design only; no code, schema, dependency or
issue is created. This document does not claim compliance with any standard.

Labels: **Existing** (present now, source named), **Proposed** (not built),
**Decision** (recommended), **Deferred** (outside the minimum SaaS release;
includes optional enterprise enhancements and future possibilities until
separately approved).

Related documents:
[SaaS architecture](saas-architecture.md) (executive summary),
[SaaS domain model](saas-domain-model.md),
[SaaS commercial model](saas-commercial-model.md),
[SaaS implementation roadmap](saas-implementation-roadmap.md),
[security audit](security-audit.md),
[security overview](../security-overview.md),
[network security mode](../security-network-mode.md),
[security policy](../../SECURITY.md),
[organization and RBAC](organization-rbac.md),
[organization hierarchy](organization-hierarchy.md),
[organization, workforce and governance](organization-workforce-governance.md),
[CronusFlow.Data and EF Core](cronusflow-data-ef-core.md),
[provider credentials](provider-credentials.md), and
[deployment topologies](deployment-topologies.md).

## 1. Scope and current security posture

### 1.1 Security goals

1. Tenant isolation is enforced server-side and at the data layer, never by
   UI filtering or naming conventions.
2. Platform operators have no implicit access to customer business data.
3. Customer identity, organization membership, workforce identity, AI
   workforce identity, service identity and application authorization stay
   distinct.
4. Human and AI workforce authority stays explicit, scoped and auditable.
5. Hosted secrets, artifacts, backups and audit trails stay separated by
   tenant and protected in transit and at rest.
6. Fail-closed defaults remain: unknown, incompatible or cross-tenant
   requests are refused and audited.

### 1.2 Existing security position (summary)

The full current-state table, with sources, is in
[SaaS architecture](saas-architecture.md) §2. Security-relevant facts from
that assessment:

- **Boundary:** organization is the tenant boundary; hierarchy parent is
  metadata only (D-H1–D-H12); cross-organization resources return 404
  ([organization-rbac.md](organization-rbac.md)).
- **Authentication:** local passwords (PBKDF2-HMAC-SHA256 600k), 12-hour
  sessions, 30-day paired devices, hashed API/service/MCP tokens, CSRF,
  lockout in `rate-limits.db`; `LocalOwner` loopback mode and TLS-required
  `Network` mode (`SecurityService.cs`; `docs/security-network-mode.md`).
  No OIDC user login, SAML, SCIM, MFA, password reset or self-service signup;
  MCP OAuth 2.1/PKCE is the only OAuth flow (`OAuthClients.cs`).
- **Authorization:** five built-in roles, additive grants, default-deny route
  map, human-only routes, organization/project scope, installation-only
  permissions for `user_local_owner` (`RbacCatalog.cs`;
  `RbacAuthorization*.cs`; `RbacAccess.cs`).
- **Service/AI:** organization-owned service identities; agents bind 1:1,
  have fixed `read`+`agent` scopes, cannot approve and need explicit
  execution gates (`SecurityStore.Rbac.cs:59-137`; `AgentModels.cs:223-261`;
  `SecurityService.cs:523-559`; D-OWG-7/10).
- **Data scope and audit:** `DataScope`, save interceptor and EF query
  filters cover module stores; raw `app.db`/`runs.db` rely on caller/route
  checks (`DataScope.cs`; `CronusFlowModuleDbContext.cs`; D5). Audit is
  append-only hash-chained `audit.db` with fail-closed writes and queryable
  `organization_id` (`AuditStore.cs`; [security-audit.md](security-audit.md)).
- **Secrets/network:** runtime AES-256-GCM vault with OS-bound/owner-only
  key protection and vault-only references (`src/inference/storage/vault.py`;
  [provider-credentials.md](provider-credentials.md)); same-origin UI, no
  CORS, Host/Origin checks, no `X-Forwarded-*` trust, HSTS/security headers,
  1 MiB JSON / 25 MiB upload defaults, process-local rate limits
  (`WebRequestGuard.cs`; `SecurityHeaders.cs`; `HostRateLimiting.cs`).
  Optional Python `inference`/`admin` keys require auth/TLS off loopback
  (`src/inference/security/__init__.py`; `api/dependencies.py`).
- **Evidence limits:** no independent penetration test, security audit or
  HIPAA/SOC 2/ISO certification; public internet and cloud hosting are out
  of scope today; same-OS-account attacker is outside the local boundary
  (`SECURITY.md`; [security-overview.md](../security-overview.md);
  `docs/support.md`).

### 1.3 Gaps a hosted SaaS must close

- No platform identity separate from installation owner; no support access
  or break-glass mechanism.
- No OIDC/SAML/SCIM/MFA/password reset/self-service registration.
- No tenant resolution independent of local active-organization selection.
- No database-level tenant enforcement (RLS), and raw stores lack explicit
  repository scopes for background/CLI/MCP paths.
- All tenants share host SQLite files, local artifact directories, one
  runtime, one vault and one audit store.
- Public ingress, public TLS, trusted proxy handling, DDoS/WAF and tenant
  rate limits do not exist.
- No per-tenant key management, retention/deletion controls, audit
  separation or SIEM export.
- No hosted observability/alerting or incident-response evidence.

## 2. Trust boundaries and assets

### 2.1 Trust boundaries

| Boundary | Untrusted side | Trusted side | Controls required (Proposed in hosted mode) |
|---|---|---|---|
| Internet → ingress | Any client | Ingress, host, control plane | Public TLS, WAF/DDoS, request limits, Host/Origin checks, tenant-aware rate limits, authentication. |
| Customer tenant ↔ tenant | Other customer organizations | One organization's data | Server-side tenant context, RBAC, DataScope, database RLS (SQL Server default; PostgreSQL option), storage prefix checks, negative tests. |
| Customer ↔ customer account | Organization member vs account admin/billing | Account metadata | Distinct account roles; account roles do not grant business data. |
| Customer ↔ platform operator | Customer users | CronusFlow staff | Separate IdP/MFA, no implicit org roles, support grant with consent, break-glass dual approval, audit. |
| Host ↔ runtime | Host HTTP clients / runtime callers | Internal runtime | mTLS or private network, scoped service tokens, per-request tenant context and capability tokens, no shared filesystem state in hosted mode. |
| Application ↔ data services | App containers | SQL Server default (PostgreSQL option), object storage, KMS, queue | Least-privilege credentials per pool, encryption, network policy, RLS, signed URLs, separate tenant prefixes/keys where required. |
| Platform ↔ billing provider | External vendor | Control plane | Signed, idempotent webhooks; no payment instruments in CronusFlow; least data shared. |
| Tenant → external providers | Model/email/calendar/webhook endpoints | Customer/operator integration | Per-tenant credential namespace, egress allowlists/controls, signed webhook payloads, no secret echo. |
| Backup/DR ↔ live system | Restore/archive media | Restored service | Encrypted backups in separate account/key boundary, restore validation into isolated environment, access logging. |
| Audit ↔ application | Application components | Audit store | Append-only, hash chain, restricted credentials, fail-closed mandatory writes, immutable export/SIEM copy. |

### 2.2 Protected assets

- Customer business data: projects, runs, prompts, artifacts, documents,
  reports, calendar/email data, operations records, webhook payloads,
  database connection metadata and query results.
- Identity and credentials: customer identities, sessions, tokens, service
  identities, agent instructions, provider keys, OAuth tokens, webhook
  secrets, billing links.
- Audit evidence and lifecycle records.
- Platform secrets: signing keys, database/object-storage credentials, KMS
  keys, control-plane credentials.
- Commercial data: subscription state, entitlements, invoices, payment
  references, usage records.
- Service availability and capacity.

## 3. Tenant isolation design

### 3.1 Enforcement layers (defense in depth)

1. **Identity and admission:** every request authenticates a credential and
   resolves an immutable tenant context (account, organization, principal,
   scopes). A client-supplied organization or account ID is a selector
   validated against membership, not proof of access.
2. **Authorization:** existing RBAC checks (organization/project roles,
   credential scopes, human-only) plus account/platform role separation. The
   default-deny route map stays authoritative.
3. **Application scope:** every module repository uses explicit
   `DataScope.ForOrganization(...)`. Background jobs, CLI, MCP, export,
   restore and support paths use explicit scopes or an allowlisted trusted
   source, never an ambient tenant context.
4. **Database enforcement:** pooled hosted tables carry `organization_id`,
   and database row-level security compares it to server-side tenant context
   set from the verified request. SQL Server is the approved hosted default
   (`P0-RAW-5`): a
   security policy uses a schema-bound inline table-valued predicate function
   (`WITH SCHEMABINDING`) with `FILTER` and `BLOCK` predicates over
   `SESSION_CONTEXT`. PostgreSQL is an alternative option: forced RLS uses a
   transaction-local setting. The application role is not table owner,
   `db_owner` or `sysadmin` and does not hold `ALTER ANY SECURITY POLICY`; it
   cannot bypass RLS. For the PostgreSQL option it is not the table owner or
   superuser and cannot bypass forced RLS. Module schema validators and tests
   prove the policies exist. Connection and transaction rules are in §3.3.
5. **Storage enforcement:** object keys include organization prefix derived
   server-side; bucket policy denies cross-prefix access by application
   roles; downloads use short-lived host-issued signed URLs or streamed
   responses; tenant storage quota enforced at write admission.
6. **Runtime enforcement:** step capability tokens bind run, step, project,
   organization, connection and expiry (`CapabilityTokenService.cs`;
   `user-ownership-layer.md`). Hosted runtime receives tenant/provider
   context per call, resolves tenant-namespaced secrets and never accepts a
   cross-tenant connection ID.
7. **Audit:** every denial, cross-tenant attempt, lifecycle change, support
   grant and privileged platform action is recorded with organization/account
   ids and outcome.

**Decision D-SaaS-SEC-2: raw-store isolation is an explicit gate.** Raw
`app.db` and `runs.db` have no EF repository scope and rely on caller/route
checks today ([cronusflow-data-ef-core.md](cronusflow-data-ef-core.md) D5;
[shared database boundaries](cronusflow-data-shared-databases.md) D-SHARED-1,
D-SHARED-2). In pooled hosted mode, customer data in these stores must either
(1) move behind scoped repositories with the shared tenant-context contract
and database RLS (SQL Server default; PostgreSQL option) or an equivalent
enforced scope, or (2) be isolated into per-tenant databases/stores with
separate credentials. The chosen option is a named Phase 0 decision gate;
until it passes for a module area, that area's
hosted routes stay disabled in pooled mode. A shared raw SQLite file in one
pooled data directory is not acceptable for hosted customer data.

### 3.2 Pooled vs dedicated tier protections

| Control | Pooled (default) | Database-per-organization | Dedicated silo |
|---|---|---|---|
| Shared database | Yes, RLS required | Shared cluster, separate database/schema per org | Separate database cluster or managed instance |
| Cross-tenant bug blast radius | Shared tables; RLS and app bugs could expose rows | Smaller; database credentials per tenant | Smallest; isolated infrastructure |
| Per-tenant restore | Logical export/restore; PITR shared | Database restore/PITR per tenant | Instance restore |
| Encryption keys | Shared cluster key, optional per-tenant KMS envelope | Per-tenant key option | Customer-managed key possible |
| Noisy neighbor | Tenant quotas and workload scheduling | DB-level isolation | Full instance isolation |
| Recommended use | Self-service SMB/team plans | Customers needing stronger isolation at moderate cost | Regulated/enterprise or contractual requirement |

Unit-level isolation, per-project databases and a separate "SaaS mode"
business implementation are rejected: they add a second isolation model and
duplicate business logic ([saas-architecture.md](saas-architecture.md) §5.4).

### 3.3 Connection management and tenant context

- **Tenant context contract:** one host-level `TenantContext` supplies
  `organization_id`, principal/account ids and request/job ids. Module
  repositories use it for `DataScope`; the data layer's unit of work opens a
  transaction and sets the database tenant context before any query. The
  setting is never trusted from a client header, query parameter or
  unchecked body field. SQL Server default: set `SESSION_CONTEXT` with
  `sp_set_session_context` and clear or reset it before pooled reuse.
  PostgreSQL option: set `app.current_organization_id` with
  `set_config(..., true)` (`SET LOCAL` semantics). SQLite self-hosted and
  single-tenant or dedicated deployments use server-side repository scope
  and their single-file boundary instead of shared-table RLS.
- **RLS context and reset:** every pooled request/worker operation runs in a
  transaction that sets tenant context at the start. SQL Server security
  policies use a schema-bound inline table-valued predicate function
  (`WITH SCHEMABINDING`) with `FILTER` and `BLOCK` predicates over the direct
  `organization_id` column. PostgreSQL uses `FORCE ROW LEVEL SECURITY` and
  `WITH CHECK`. A missing, malformed or mismatched context yields zero rows
  or an error through RLS policy checks; it never falls back to all rows.
  Multi-statement operations keep one transaction/connection. Connection
  return to the pool resets session state; tests cover exception paths and
  next-request isolation, including SQL Server `SESSION_CONTEXT` reset.
- **Pooling:** use a bounded application data-source pool per service
  (API, worker, reporting) with maximum pool size, acquisition timeout,
  command/statement timeout and idle lifetime. Do not rely on session-level
  tenant state surviving reuse; pool reset must clear it. Do not use
  session-level PostgreSQL tenant state with transaction-mode poolers. If an
  external pooler is used, it must preserve transaction boundaries and
  parameterized queries, or tenant context must be set inside every
  transaction. Prepared statements and session defaults (for example the
  PostgreSQL search path when that option is used) are configured per pool,
  not per tenant user input.
- **Least privilege:** the application database role has only needed DML and
  lock/execute rights. On SQL Server it is not table owner, `db_owner` or
  `sysadmin` and does not hold `ALTER ANY SECURITY POLICY`; it cannot bypass
  RLS, alter schema or manage database roles. On PostgreSQL it is not table
  owner or superuser and cannot bypass RLS, alter schema or create roles or
  extensions. DDL runs under a separate migration/initializer role from a
  controlled deployment job, not from request processes.
- **Per-tier routing:**
  - Pooled: one application pool, RLS per transaction (SQL Server default;
    PostgreSQL option); no per-tenant connection strings in
    customer-visible configuration.
  - Database-per-organization: a tenant router selects the organization's
    database and credentials from secret-manager references (not stored in
    customer records), with a per-tenant pool cap and idle eviction to avoid
    unbounded connections on a shared cluster.
  - Dedicated: separate credentials/endpoints per silo; the same repository
    interfaces and tenant context are used, with provider settings injected
    by the silo's secret manager.
- **Limits and fairness:** connection counts are capped per service and, for
  non-pooled tiers, per tenant; long-running reports/workers use separate
  pools/roles from interactive API requests; exhaustion fails closed with a
  bounded error and alerts rather than starving all tenants.
- **Background jobs and trusted scope:** workers claim a tenant-tagged job,
  open a transaction, set tenant context and run under explicit organization
  scope. Allowlisted maintenance/reconciliation uses a separate role/pool
  with audited access; it does not run inside a customer request connection.

### 3.4 Self-hosted parity

Self-hosted remains one trusted operator and one data directory with local
SQLite. Organization isolation and RBAC still apply between local
organizations, but the same-OS-account attacker remains outside the local
boundary, as `SECURITY.md` states. Hosted-only controls (public WAF, RLS,
support grants, billing enforcement) do not weaken or bypass local checks.

## 4. Identity and authorization

### 4.1 Separate identity planes

| Plane | Purpose | Proposed implementation | Must not do |
|---|---|---|---|
| Platform identity | CronusFlow operators | Workforce IdP via OIDC, MFA mandatory, platform roles in control plane | Access customer business data without grant; appear as customer member. |
| Customer identity | Customer sign-in | OIDC Authorization Code + PKCE with a customer-facing identity provider; verified email; session in host; MFA available to all and required for privileged roles by policy | Grant business access without organization membership. |
| Customer account membership | Manage account, billing, organizations | `AccountMember` + account role assignments (domain model §3.2) | Read project/run/artifact content by itself. |
| Organization membership | Application authorization | Existing `role_assignments` and ownership in `app.db`; existing built-in roles | Depend on account role for business data access. |
| Workforce identity | Human/AI organizational actor | Existing `human_members`, positions, assignments in `workforce.db` | Imply application permissions (D-OWG-9/10). |
| AI workforce identity | Bounded AI agent actor | Existing `workforce_agents` + service binding; fixed token scopes `read`+`agent`; explicit execution gate and human approvals | Inherit human permissions/approval authority or call admin routes. |
| Service identity | Organization-owned automation principal | Existing `service_identities` + hashed tokens with `read`/`run`/`approve` scopes | Act as platform operator or cross-organization identity. |
| Scoped API credentials | User/device/API access | Existing sessions, pairing, hashed API tokens, organization-bound credentials | Broaden access beyond credential scopes + RBAC. |

**Decision D-SaaS-SEC-1:** customer and platform authentication are separate
trust paths. The control plane never accepts a customer session as a
platform operator session, and the customer plane never accepts a platform
operator token as a tenant credential. Platform operators do not receive
organization RBAC rows; they access customer data only through an approved
support grant.

### 4.2 Identity, authentication and provisioning options

| Mechanism | Evaluation | Trade-offs | CronusFlow use |
|---|---|---|---|
| OAuth 2.0 / OIDC | Standard delegated sign-in and identity claims; PKCE works for browser/native; mature provider ecosystem; OIDC adds signed identity token over plain OAuth 2.0. | Requires IdP setup and claim mapping; token validation, redirect and session security must be implemented/tested. OAuth alone without identity claims is insufficient for login. | **MVSR required** for customer and platform identity via OIDC Authorization Code + PKCE. Existing OAuth 2.1/PKCE remains for MCP client delegation. |
| SAML 2.0 | Broad enterprise IdP compatibility and existing procurement expectations. | Heavier XML/metadata configuration, certificate/key rollover and per-customer testing; not needed for self-service signup. | Enterprise Phase 7 option per account; not MVSR. |
| SCIM 2.0 | Automated user/group provisioning and deprovisioning from enterprise IdPs. | Mapping groups to roles needs explicit admin config; token scope/rotation and deprovisioning timing risks. | Enterprise Phase 7 option; not MVSR. |
| MFA (WebAuthn/passkeys, TOTP) | Stronger account protection; passkeys/WebAuthn resist phishing; TOTP is widely compatible. | Recovery flows and enrollment friction; SMS/email OTP are weaker and not preferred. | **Required for privileged roles** (platform operators, account owners; other roles by policy), delegated to IdP or local second factor where needed. |
| Scoped API/service tokens | Existing automation path with hashed tokens, expiry, rotation/revocation and organization binding. | Stolen token risk; must stay tenant-bound and least privilege. | Retain for API/service/agent automation; hosted tokens rejected by control plane; MFA not applicable to machine tokens. |
| Device pairing + certificate pinning | Good for self-hosted LAN/native shells and QR onboarding. | Certificate rotation and pin recovery; less relevant for public browser sessions. | Retain for self-hosted/Network mode and native pairing where useful; not a substitute for hosted OIDC/MFA. |
| Local passwords + sessions/CSRF | Works offline for self-hosted; existing PBKDF2, lockout, CSRF and session security. | Hosted self-service recovery, MFA and federation are weaker; increases credential-handling scope. | Retain for self-hosted and explicitly supported hosted fallback; hosted primary uses OIDC and avoids storing customer passwords where possible. |

**Proposed implementation rules:**

- **MVSR:** OIDC Authorization Code + PKCE for customer and platform users;
  MFA enforced by the identity provider and checked at admission for
  platform operators and account owners; secure session cookies (HttpOnly,
  Secure, SameSite) with CSRF for browser writes; device pairing retained
  where useful; scoped API tokens retained.
- **Enterprise (later):** SAML 2.0 SSO per account, SCIM 2.0 user/group
  provisioning into account/organization membership, domain verification,
  customer identity provider configuration. SCIM groups map to account or
  organization roles only by explicit admin configuration; they never grant
  custom roles beyond the existing built-in role model unless a separate
  role design is approved.
- **MFA:** TOTP/WebAuthn if managed locally, or delegated to the IdP.
  Platform operators must not bypass MFA.
- **Sessions:** short-lived hosted access sessions, idle timeout, global
  revocation on password/role change, session list and revoke, separate
  support-access sessions. Existing 12-hour session/30-day device values are
  local defaults and are revisited for public hosting.
- **API tokens and service identities:** organization-bound as today;
  hosted tokens never work across tenants; rotation/revocation audited;
  service identities cannot receive platform/account/audit-admin scopes.
- **Password handling:** if local password auth remains (self-hosted or
  hosted fallback), keep PBKDF2 parameters and reset/verification flows;
  hosted primary uses OIDC and avoids storing customer passwords where
  possible.

### 4.3 Authorization model

- Keep the five built-in organization/project roles and additive grants
  (`RbacCatalog.cs`; [organization-rbac.md](organization-rbac.md) §3).
- Add account roles (`account_owner`, `account_admin`, `account_billing`,
  `account_member`) and platform roles (domain model §3.1–3.2). They are
  separate catalogs and route maps; no implicit union with organization
  roles.
- Permission checks remain permission-based, not role-name-based.
- Human-only and approval rules remain: mutations that create/change
  organizations, memberships, service identities, agents, governance and
  templates stay human-only; AI agents cannot approve (`AgentModels.cs`;
  `RbacService.cs:56-61`). Organizational approval authority
  (`requires_human`, ancestor scope) remains separate from route guards.
- Entitlements are checked as a separate admission step after RBAC, never as
  a replacement for authorization.
- Denials and policy refusals are audited without leaking resource existence
  across tenants.

### 4.4 Human and AI authority

Preserve D-OWG-9 and D-OWG-10 without exception:

- Organizational roles, responsibilities, positions, reporting lines and
  templates grant no CronusFlow application permission.
- AI agents never inherit authority from an equivalent human position or
  role. They need explicit organization-scoped service authorization and
  explicit, audited delegation where a workflow asks them to act.
- Human approval remains mandatory where the product requires it, including
  email send, reporting publication gates and protected workflow approvals.
- Hosted plan or support access cannot grant an agent or service identity
  broader authority than an organization owner could grant.

## 5. Support, emergency access, secrets and audit

### 5.1 Audited support and emergency access

The platform operator must not have unrestricted access to customer business
data ([issue #1290](https://github.com/schbubba/CronusFlow/issues/1290)).

**Proposed support-access flow:**

1. `platform_support` or the customer's account owner opens a
   `SupportAccessGrant` request with account, optional organization, scope
   (`account_metadata`, `organization_read`, `organization_write`,
   `diagnostic_bundle`), reason and time limit.
2. Standard access requires customer consent from an account owner (UI/API
   approval or documented email/contract process) and a second operator
   approval when policy requires it. Consent reference is stored in the
   grant.
3. Approved access is time-bound (default 1–4 hours, maximum bounded),
   read-only unless `organization_write` is explicitly approved, and shown
   in the customer's audit log and support UI. Extensions require new
   approval.
4. Every read/write under the grant records actor operator id, grant id,
   customer consent id, organization, resource type/id and outcome in audit.
   Bulk export or data download under support access is blocked unless the
   scope allows export and the customer approved it.
5. Revocation is immediate and invalidates support sessions.
6. **Break-glass** is reserved for imminent outage or data loss when the
   customer cannot consent. It requires two platform operator approvals
   (`platform_owner` plus another), a strict reason, automatic expiry,
   read-only default, and mandatory post-incident review sent to the
   customer. Break-glass use is reported to the platform owner and appears
   in customer audit.

No impersonation of customer users is part of MVSR. If impersonation is ever
needed, it must be a visibly labelled, consented, time-bound session with
restricted actions and audit; a hidden "login as" feature is rejected.

### 5.2 Secrets and key management

- Hosted mode stores provider keys, integration secrets, OAuth tokens,
  database credentials and signing keys in a managed secret manager/KMS, not
  in local OS-bound files. Tenant secrets use tenant/account namespaced
  names or per-tenant envelopes; audit records only set/removed status.
- The existing runtime vault remains the self-hosted implementation and may
  provide application-level encryption inside hosted mode, but hosted vault
  keys must not depend on a container-local OS keyring or a single pod's
  file. The vault key is managed in KMS/secret manager with rotation and
  backup in a separate trust boundary.
- Provider keys are either tenant-owned (entered by the customer, billed by
  the customer's provider account) or platform-pooled (operator pays and
  meters usage). The two must not be confused; pooled usage is metered for
  entitlements and gross-margin control ([saas-commercial-model.md](saas-commercial-model.md)).
- TLS uses publicly trusted certificates with automated renewal at ingress;
  internal service traffic uses mTLS/private networking. Database and object
  storage traffic uses TLS.
- At rest: database/storage encryption by the managed service plus optional
  per-tenant envelope keys for stronger tiers. Application-level encryption
  may protect particularly sensitive fields, but DB/storage encryption is
  mandatory.
- Secret rotation and revocation have runbooks; logs, diagnostics, traces and
  analytics redact tokens and credentials. The existing redaction rules
  (`DiagnosticRedaction.cs`) are reused and tested in hosted pipelines.

### 5.3 Audit separation and retention

- **Customer audit:** existing organization-scoped audit events remain
  queryable/exportable by that organization's authorized roles (with
  installation/audit permissions adapted to hosted account roles). A tenant
  cannot query another tenant's audit events.
- **Platform audit:** operator sign-in, platform role changes, provisioning,
  lifecycle actions, plan/entitlement overrides, support grants, break-glass
  and access under grants go to a separate platform audit trail. Platform
  audit does not contain customer business content.
- **Immutability and evidence:** retain the hash chain, append-only triggers
  and fail-closed mandatory writes for self-hosted and hosted customer
  audit. Ship copies to an immutable/WORM log sink or SIEM in a separate
  account/project so a compromised application role cannot rewrite history.
- **Retention:** per-tenant retention rules; deletion of tenant data leaves
  only the required audit/legal records. Audit export and retention changes
  are themselves audited.
- Audit access scopes stay separate (`audit-read`, `audit-export`,
  `audit-admin`) and platform operators cannot mint customer audit tokens
  without an approved scope/grant.

## 6. Threat model

Each threat lists the primary boundary, proposed controls and required
verification. "Existing" controls are in the code today; new hosted controls
are Proposed.

| Id | Threat | Primary boundary | Controls | Verification |
|---|---|---|---|---|
| T1 | Cross-tenant read/write by changing IDs or body `organizationId` | Tenant ↔ tenant | Server-side membership check + 404 hiding (Existing); explicit DataScope + query filters (Existing); database RLS with server-side tenant context (SQL Server default; PostgreSQL option) (Proposed); route and repository negative tests. | Automated two-tenant matrix for every route/repository; IDOR tests; RLS direct-SQL tests with wrong/missing tenant context fail closed. |
| T2 | Tenant resolution confusion (host/slug/issuer mismatch, background job without context) | Ingress/app → tenant data | Tenant context derived from verified credential + membership/issuer; selectors validated; jobs carry explicit tenant id; no ambient all-tenant scope; 404 on mismatch. | Spoofed host/header/body tests; job context tests; code check that every repository call sets scope. |
| T3 | Authorization bypass or privilege escalation in account/platform roles | Account/platform ↔ customer data | Separate role catalogs and route maps; account/platform roles grant no org data; default-deny map; human-only rules; atomic role changes + audit. | Role matrix tests per role/route; escalation tests; audit denial tests. |
| T4 | Service identity or API token misuse across tenants | Service/automation → customer data | Organization-bound tokens (Existing); hashed tokens, expiry, rotation, revocation (Existing); hosted tokens never accepted by control plane; scopes checked. | Token binding/rotation/expiry tests; cross-tenant token rejection tests. |
| T5 | AI agent exceeds authority or inherits human permission | AI workforce ↔ application data | Fixed `read`+`agent` scopes (Existing); no approval (Existing); governance separation D-OWG-9/10 (Existing); explicit delegation and execution gates; metered/limited runtime context. | Agent RBAC tests extended for hosted routes; approval-denial tests; governance authority tests. |
| T6 | Malicious or buggy workflow/package reaches other tenants or host | Workflow/runtime → platform | Package validation, no code download, capability tokens bound to run/step/connection (Existing); hosted runtime mTLS/private network; tenant-scoped credentials; egress control; resource limits. | Runtime contract/security tests; negative capability tests; workload sandbox test; provider egress review. |
| T7 | Artifact/document access via guessed paths, shared bucket credentials or long-lived URLs | Storage → tenant data | Tenant prefix enforced server-side; bucket policy; short-lived signed URLs/streamed responses; no path traversal; content-type/caching rules; per-tenant quota. | Storage authorization tests; URL expiry/scope tests; prefix traversal tests; backup export isolation tests. |
| T8 | Secret leakage or vault compromise (provider keys, OAuth tokens, connection secrets) | App/runtime → secrets | Vault-only references (Existing); managed KMS/secret store in hosted mode; tenant namespaces; redaction; no secrets in logs/diagnostics/artifacts; write-only API. | Secret-path/redaction tests; log/DIAG scan; rotation drill; key isolation tests per tier. |
| T9 | Direct database access or shared role bypasses RLS | Data service → tenant data | Non-owner app role; RLS enabled with filter and block rules; connection strings per pool least privilege; no direct developer access to production data; audited break-glass DB access; network isolation. | RLS policy tests as app role; access review evidence; penetration test; DB audit log review. |
| T10 | Platform operator misuse or silent access to customer data | Operator → customer data | No implicit data permission; consented time-bound support grant; break-glass dual approval; full audit; customer-visible support history; bulk-download block; least privilege. | Support grant state/expiry tests; operator-route denial tests; audit coverage tests; periodic access review. |
| T11 | Billing/entitlement tampering or unpaid access | Customer → commercial | Billing webhooks signed/idempotent; plan/entitlement changes only via server services; entitlement checks server-side after RBAC; client cannot set plan/usage; audit overrides. | Webhook signature/replay tests; entitlement enforcement tests at API/run/storage; tampering tests. |
| T12 | Abuse, resource exhaustion and noisy neighbors | Tenant → shared capacity | Tenant-aware rate limits, concurrency quotas, storage and AI spend limits; runtime admission and workload queues; WAF/DDoS; per-tenant metering/alerts. | Load/soak with one abusive tenant; quota tests; queue starvation tests; WAF rules review. |
| T13 | Backup/restore or deletion leaves another tenant's data or restores deleted data | Backup/deletion → tenant data | Per-tenant export scope; restore validation; encrypted backups in separate trust boundary; deletion jobs across all modules/storage/secrets with verification certificates; 30-day cooling-off window and verified deletion certificate (`P0-DEL-1`, #1328); `P0-RAW-4` (#1305) backup/PITR baseline with restore/deletion reapply and managed drill pending Phase 9 (#1323). | Restore isolation tests; deletion cross-module completeness tests; backup access review; DR drill. |
| T14 | Audit tampering, gaps or repudiation | Audit store | Hash chain + append-only triggers + fail-closed preflight (Existing); separate platform/customer audit; immutable sink/SIEM (Proposed); restricted roles. | Audit integrity/retention tests (Existing suite); sink tamper/replay tests; coverage tests for new events. |
| T15 | Supply-chain or dependency compromise | Build/release → runtime | Existing pinned dependencies, lock files, SBOM/licence checks, dependency audit, signing hooks (Existing); production signing key, protected CI, signed images/releases, vulnerability response (Proposed). | CI gates; SBOM comparison; release verification; dependency response drill; penetration test. |
| T16 | Public ingress/proxy misconfiguration (trusted headers, TLS, CORS) | Internet → host | WAF, public TLS, tested reverse-proxy/trusted-header configuration, Host/Origin checks; no cross-origin API; HSTS. | Configuration tests; header/TLS scan; penetration test; deployment checklist evidence. |
| T17 | Identity-provider compromise, OIDC claim confusion or deprovisioning delay grants access to another account/organization | Identity provider → customer session | Separate platform/customer identity planes; issuer/audience/state/nonce validation; verified email and domain mapping; short-lived sessions and global revocation; webhook-signed provisioning; no role grant from IdP claims alone; audited break-glass recovery (`P0-ID-1`). | OIDC negative tests (issuer/audience/nonce/replayed state); webhook signature/replay tests; deprovisioning/revocation test; account/org mapping negative matrix; independent penetration test. |
| T18 | Billing/MoR webhook fraud, replay, tax/data handling failure or provider outage corrupts entitlements or exposes billing data | Billing provider → commercial records | Provider-hosted checkout; no card data stored; raw-body signature verification, event dedupe and idempotency; API reconciliation; no entitlement changes from client; least-privilege billing roles; DPA/subprocessor review; grace/suspension never deletes data (`P0-BILL-1`). | Webhook replay/out-of-order/signature tests; reconciliation mismatch tests; entitlement tampering tests; billing role matrix; provider contract/DPA review. |
| T19 | Data-residency or subprocessor mismatch exposes customer metadata/backups outside the promised region | Vendor/subprocessor → customer data | Single-region AWS `us-east-1` customer data; DPA/subprocessor list and privacy notice disclose vendor metadata and backup locations; data_region immutable; encrypted backups; cross-border support access controlled and audited; no broad residency claim (`P0-REG-1`). | Region/location inventory; subprocessor review; backup restore location check; support-access audit review; counsel review of residency wording. |
| T20 | Account ownership transfer or role change lacks consent, leaves an orphaned organization/account or escalates data access | Account ↔ organization boundary | Explicit platform-assisted transfer runbook; both parties' consent recorded; no data copy; only account/org ownership links change; last-owner guard; MFA for account owners; audit/lifecycle events in both accounts; no break-glass for routine transfers (`P0-ACCT-1`). | Transfer state/consent tests; unauthorized transfer denial; last-owner guard; audit coverage; periodic access review. |
| T21 | Support/SLA staffing gap or key-person absence delays incident response or forces unsafe workarounds | Operations/support → customers | Current best-effort GitHub-only model remains explicit; hosted launch requires a named support lead, backup maintainers, on-call/escalation, incident/status communication, security reporting path and funded staffing; no contractual SLA until approved (`P0-SUPPORT-1`). | On-call rota/escalation exercise; incident communication drill; support-access and break-glass drill; staffing/approval record before launch. |
| T22 | Licence, terms, privacy/DPA or refund/retention wording is missing or contradicts the service, blocking lawful sale or creating false commitments | Legal/policy → commercial and customer | `LICENSE` and terms reviewed by counsel; privacy notice, DPA, subprocessor list, acceptable use, refund/credit/cancellation, retention/deletion, export, residency wording and liability/indemnity reviewed; no compliance/certification claim without audit; MoR tax responsibilities documented (`P0-LEGAL-1`). | Counsel review record; terms/DPA consistency checklist; public-claims review against verified evidence; launch gate sign-off. |

### 6.1 Residual risks and explicit non-claims

- No design or automated test can prove absence of cross-tenant bugs.
  Independent penetration testing and continuous isolation regression tests
  are required before general availability and after material architecture
  changes.
- A same-OS-account attacker remains outside the local self-hosted boundary;
  in hosted mode container/host compromise is mitigated, not eliminated.
- Technical controls do not create compliance certification. SOC 2, ISO
  27001, HIPAA or PCI DSS claims require separate scope, evidence, audits
  and contractual commitments; PCI payment data remains with the billing
  provider.
- The initial identity and billing vendors are selection directions only
  (`P0-ID-1`, `P0-BILL-1`); no account, contract, DPA or vendor security
  evidence is in place, and vendor metadata/backups may be processed outside
  the customer data region (`P0-REG-1`).
- No counsel review has been completed (`P0-LEGAL-1`), and no hosted support
  lead, backup maintainer, on-call rota, published hosted channel, funded
  support plan or contractual SLA exists (`P0-SUPPORT-1`). These are launch
  gates, not completed facts.

### 6.2 Pooled no-go criteria (Phase 0, 2027-01-01)

The service is not offered in pooled hosted mode while any of these is true
(`P0-SEC-1`, #1302):

1. Tenant isolation fails in the managed RDS proof, including cross-tenant
   read/write/insert/update/delete, missing or wrong tenant context, or
   context surviving pooled connection reuse (#1323, #1298; Phase 9).
2. The pooled SQL Server proof has an unresolved isolation/role/context-reset
   or schema-initialization blocker, or the managed target has not confirmed
   the approved build, collation and provider limits. The #1298 local slice
   proof records a key-width blocker and raw-store collation gap
   ([report](../reports/sql-server-raw-store-pooled-proof-2027-01-01.md)), so
   pooled hosted enablement stays disabled; the #1315 Organization collation
   audit closed only the Organization module collation blocker. Pooled
   PostgreSQL stays disabled until its own live forced-RLS proof passes
   (`P0-PG-1`).
3. A hosted module area lacks its own proof, RLS/role coverage, security
   review and required approvals (`P0-LAUNCH-1`); another area's proof is
   never sufficient.
4. Backup/restore, export or deletion validation shows another tenant's data
   can be restored or exposed, or deletion leaves tenant data, files, secrets
   or verification gaps (T13; #1305/#1298). #1305 validated existing backup
   tooling and `P0-RAW-4` targets but records hosted export/deletion jobs and
   the managed restore drill as blockers/gaps
   ([report](../reports/backup-recovery-export-deletion-validation-2027-01-01.md)).
5. Any open Critical/High finding from an independent test, or an untested
   T1–T22 control required for launch, remains.
6. Identity, billing or residency terms are not documented and accepted in
   the DPA/terms, or a vendor/subprocessor prevents the disclosed single-
   region customer-data model (T17–T19).
7. Account roles, ownership transfer, support access or break-glass lack
   consent, audit or last-owner safeguards (T3/T10/T20).
8. Staffing, support process or incident/security reporting are not funded
   and documented for paid hosted launch, or an SLA is promised without
   approval (T21; `P0-SUPPORT-1`).
9. Counsel has not reviewed licence, terms, privacy/DPA, retention/deletion,
   refunds and residency wording, or a compliance certification is claimed
   without an audit (T22; `P0-LEGAL-1`).

## 7. Security verification plan

### 7.1 Automated verification (required in CI)

1. **Tenant isolation matrix:** for every API route and module repository,
   test two organizations and two accounts: read, write, list, SSE, export,
   search, background job and direct object access. Cross-tenant attempts
   must return 404/403, make no mutation and write an audit event.
2. **RLS tests:** connect as the application database role, omit or mismatch
   the tenant context and expect zero rows or refusal. Cover SQL Server
   `SESSION_CONTEXT` reset and PostgreSQL transaction-local settings for the
   option; verify a tenant cannot set another tenant's context through any
   endpoint.
3. **Tenant context tests:** host/slug/issuer mismatch, stale session,
   suspended/terminated tenant, disabled organization, service/agent token
   from another organization.
4. **Authorization role tests:** account/platform role matrix, escalation
   attempts, human-only restrictions, audit denial coverage.
5. **Storage isolation tests:** prefix enforcement, signed URL TTL/scope,
   path traversal, quota enforcement, deletion completeness.
6. **Secret and redaction tests:** no secrets in logs, diagnostics, traces,
   errors, audit metadata or exports; vault/secret-manager failure fails
   closed.
7. **Support-access tests:** request/consent/approval/expiry/revocation,
   operator without grant denied, break-glass dual approval and audit.
8. **Commercial enforcement tests:** plan/entitlement checks at every
   admission point, webhook replay/signature, grace/suspension behavior,
   usage metering idempotency.
9. **Backup/restore/DR tests:** per-tenant restore isolation, restore
   validation, deletion certificate evidence.
10. **Dependency and build gates:** keep existing CI checks; add hosted
    integration tests against real SQL Server (default) and PostgreSQL
    (option), object storage emulator or test account, container image scans
    and SBOM.

### 7.2 Independent and operational verification

- **Independent penetration testing** by a qualified third party before
  general availability, then at least annually and after material tenant,
  identity, storage or hosting changes. Scope includes cross-tenant access,
  platform/support access, authentication, SSO, API tokens, workflow/runtime,
  storage URLs, billing webhooks and infrastructure.
- **Threat-model review** for each phase; update this document when the
  architecture changes.
- **Operational evidence:** access reviews for platform staff and production
  DB/storage roles; key and certificate rotation records; backup restore and
  DR drills; incident-response exercises; vulnerability management SLAs and
  patching evidence; security event monitoring and alert tuning; change
  management and release records; support-grant and break-glass reports.
- **Customer assurance:** a trust/security page and security questionnaire
  answers based on verified evidence only. Do not describe the service as
  "compliant" without a completed audit.
- **Bug bounty or vulnerability disclosure:** a private disclosure path,
  triage targets and safe-harbour terms reviewed by counsel.

### 7.3 Launch gates (no-go criteria)

The hosted service is not generally available unless all are true:

1. Threat-model controls for T1–T22 have automated evidence in CI or
   documented operational evidence and no open Critical/High findings from
   independent testing. Evidence includes isolation/authorization/secret tests
   (T1–T9, T17), support/platform access tests (T10), billing enforcement
   tests (T11, T18), abuse/load/quota tests (T12), restore/deletion drill
   evidence (T13), audit integrity/sink tests (T14), supply-chain/SBOM/
   signed-release gates (T15), proxy/TLS/header scans (T16) and identity/
   billing/residency/transfer/support/legal reviews (T17–T22).
2. Cross-tenant isolation tests cover every route and module; pooled RLS is
   verified as a non-owner database role, and every pooled no-go criterion in
   §6.2 is cleared.
3. Support access, break-glass and account ownership transfer are implemented,
   tested and audited with consent and last-owner safeguards.
4. Backups restore into a clean environment within the published targets and
   per-tenant deletion/export is verified.
5. Production signing keys, secret management, WAF/TLS, monitoring and
   incident-response runbooks are in place.
6. Legal review confirms licence, terms, privacy/DPA/subprocessors, data
   residency wording, refund/retention, liability and support disclaimers, and
   no unverified compliance claim is published.
7. Hosted support staffing, severity targets, channel, incident/status
   communication and security-reporting path are agreed and funded; current
   `docs/support.md` best-effort GitHub-only support is not sufficient for a
   paid hosted SLA.
8. T12–T16 operational evidence is recorded: abusive-tenant load/soak test,
   restore/deletion/audit-sink verification, SBOM and signed-release
   verification, and public ingress/TLS configuration scan.
9. Identity and billing vendor contracts, DPA, subprocessor data locations
   and the initial single-region customer-data boundary are documented and
   accepted; vendor metadata/backups outside the region are disclosed.
10. The Phase 9 #1323 managed RDS proof has passed and the applicable module gates in
    `P0-LAUNCH-1` are cleared; no pooled route is enabled on a blocked proof.

## 8. Classification and open decisions

The canonical cross-cutting classification table is in
[SaaS implementation roadmap](saas-implementation-roadmap.md) §13.3. Security
items added by this model:

- **Required for SaaS:** separate platform/customer identity and tenant
  context; preserved organization RBAC, service identities, human-only and
  AI authority separation; OIDC login and MFA for privileged roles;
  connection management with database RLS (SQL Server default; PostgreSQL
  option) and tenant storage prefixes; consented support access/break-glass;
  managed secrets/KMS, public TLS/WAF, immutable audit sink, monitoring;
  independent penetration test before GA and annually.
- **Recommended for SaaS:** dedicated hosted tier, per-tenant envelope keys,
  customer-visible support grant history.
- **Optional enterprise enhancements:** SAML SSO, SCIM, SIEM export, custom
  roles, customer-managed keys, multi-region residency.
- **Future; do not implement now:** customer impersonation, per-unit
  isolation, generic policy engine.

**Phase 0 outcomes recorded 2027-01-01:** `P0-ID-1` records the identity
provider direction (WorkOS AuthKit preferred, Auth0 fallback, separate
workforce OIDC with mandatory MFA for platform operators, MFA for account
owners, SAML/SCIM in Phase 7); `P0-BILL-1` records the billing/MoR direction;
`P0-REG-1` records initial single-region `us-east-1` customer data with
vendor metadata/backup disclosure; `P0-ACCT-1` records account roles,
account-only metadata visibility and platform-assisted consented ownership
transfer with break-glass limits; `P0-SEC-1` records T17–T22 and the pooled
no-go criteria; `P0-LEGAL-1` records legal/licence review scope; and
`P0-SUPPORT-1` records support/SLA planning assumptions only.

**Proof and backup status (2027-01-01):** `P0-RAW-4` (#1305) approves the
backup/recovery baseline (7-day SQL Server PITR pilot window, 30-day daily
encrypted snapshots, pilot RPO 15 min / RTO 8 h, separate tier per-tenant
restore, self-hosted unchanged); the
[backup validation report](../reports/backup-recovery-export-deletion-validation-2027-01-01.md)
records local backup evidence and hosted lifecycle/managed-RDS gaps. The
#1298 [local raw-store slice proof](../reports/sql-server-raw-store-pooled-proof-2027-01-01.md)
records 45 PASS, 0 FAIL, 1 BLOCKED (key width) and NO-GO for pooled hosted
enablement; the #1315
[Organization collation audit](organization-sqlserver-collation-audit.md) is
recorded for the Organization module only; the raw-store port, collation audit
and hosted lifecycle implementation are in `main` (#1343–#1358); the managed
RDS proof moved to [SaaS roadmap](saas-implementation-roadmap.md) Phase 9
(#1359/#1360 closed as deferred), and #1323 is tracked in the
[external-dependency backlog](../backlog/README.md).

Still open or pending before launch: vendor contracts/DPAs/subprocessor
reviews and pricing, counsel clearance of final terms, funded hosted support
staffing/on-call, compliance scope (no certification claimed), future regional
pool/region expansion, managed RDS proof in
[SaaS roadmap](saas-implementation-roadmap.md) Phase 9 and any contractual SLA. Retention/
legal-hold periods remain under `P0-RAW-2`/`P0-RAW-4`/`P0-DEL-1` with legal
confirmation under `P0-LEGAL-1`; tenant audit export scope follows existing
audit export rules and `P0-DEL-1`/`P0-RAW-2`.

Consistency notes: this model keeps D-H2 (hierarchy grants no access or
billing), D-OWG-9/10 (governance does not grant permissions or AI authority)
and the existing organization tenant boundary. It does not claim compliance,
multi-host readiness, public exposure support, or verified SQL Server or
PostgreSQL host-store parity that do not exist today.
