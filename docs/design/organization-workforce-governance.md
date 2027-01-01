# Organization, workforce and governance architecture

Status: **approved design record (#1218), 2026-12-29.** Written against
`main` at `230d1e8a` as the investigation requested for expanding the
organization model beyond organization units (#1208), and approved at #1218
with the open decisions resolved in section 18.2. This record is a design and
planning decision only. **Nothing in it is implemented yet.**

Labels used below:

- **Existing**: present in the repository now, with the source named.
- **Proposed**: part of this design. Approved at #1218; each slice still
  needs its own implementation issue.
- **Decision**: the recommended design choice, approved at #1218.
- **Deferred**: deliberately outside this design.

Related documents: [target architecture](architecture.md),
[organization-aware roles and RBAC](organization-rbac.md),
[organization hierarchy](organization-hierarchy.md),
[declarative agents](declarative-agents.md),
[CronusFlow.Data and EF Core adoption](cronusflow-data-ef-core.md),
[shared database boundaries](cronusflow-data-shared-databases.md),
[security audit](security-audit.md),
[workflow organization scoping](workflow-organization-scoping.md),
[compatibility policy](../compatibility.md), and
[documentation index](../README.md).

Related issues: [#1208 organizational units](https://github.com/schbubba/CronusFlow/issues/1208),
[#1209 organization hierarchy](https://github.com/schbubba/CronusFlow/issues/1209),
[#1218 design approval](https://github.com/schbubba/CronusFlow/issues/1218).

## 1. Summary

**Goal:** evolve CronusFlow from a single flat `organizations` row plus global
application role grants into an explicit, normalized Organization, Workforce and
Governance domain that can model real businesses, their human and AI workforce,
and the organizational context future HR workflows need, without weakening the
current tenant boundary, permission checks or `CronusFlow.Data` architecture.

**Decision in one sentence:** add two typed, module-owned databases
(`organization.db` and `workforce.db`) with normalized effective-dated
entities, keep application permissions exclusively in the existing
security/RBAC domain, and keep future HR in a separate `CronusFlow.HR` module
that references workforce and organizational context by ID.

### 1.1 Decisions at a glance

| Id | Area | Decision |
| --- | --- | --- |
| D-OWG-1 | Modules | Three domain modules: `CronusFlow.Organization` (organization, units, organizational roles, responsibilities, approval authority, templates), `CronusFlow.Workforce` (human members, AI workforce records, job definitions, positions, assignments, reporting), and future `CronusFlow.HR`. Each has `CronusFlow.<Module>` EF-free contracts and `CronusFlow.<Module>.Data` persistence. Existing `CronusFlow.App` security store stays the authorization owner. |
| D-OWG-2 | Persistence | `organization.db` is owned by `CronusFlow.Organization.Data`; `workforce.db` is owned by `CronusFlow.Workforce.Data`; future `hr.db` by `CronusFlow.HR.Data`. One physical database, one schema owner. No new tables in `app.db` or `runs.db`. |
| D-OWG-3 | Organization identity | The canonical organization record moves to `organization.db.organizations` with the **same `organization_id` values** as `app.db.organizations`. The security store keeps an auth enforcement projection in `app.db` until a later identity consolidation, kept in sync through the migration bridge, outbox events and a reconciliation check. No tenant ID changes. |
| D-OWG-4 | Hierarchy split | The existing `organizations.parent_organization_id` relation (#1210) remains a **metadata navigation link between separate organizations** and is never converted automatically into an OrganizationUnit or organization relationship. Inside one organization, structure is modeled with `organization_units`. Separate-organization legal or business links use `organization_relationships`. |
| D-OWG-5 | Unit tree | `organization_units` has a self-referencing nullable `parent_unit_id` with a composite same-organization foreign key, a closure table for descendants, effective-dated history rows, and archive (never hard delete) semantics. Cycle and cross-organization checks are enforced transactionally in the domain service and verified by an integrity check command. |
| D-OWG-6 | Workforce identity | Human workforce members are organization-scoped `human_members` independent of `users`; `user_id` is an optional logical link. Multiple organizational affiliations are multiple member rows linked to the same user or to separate people with no login. Authentication, workforce identity, organizational structure and HR records remain separate. |
| D-OWG-7 | AI workforce | AI agents become first-class workforce participants through separate `agent_definitions` (type), `workforce_agents` (organization-owned instance with lifecycle), `agent_capabilities`, `agent_service_bindings` (links to `service_identities` in `app.db`, logical), `agent_lifecycle_events` and successor records. A service identity is an authentication principal, never an organizational actor. |
| D-OWG-8 | Positions | `job_definitions` (with versions and duties), `positions` (authorized places in units) and `position_assignments` (effective-dated occupancy by a human member or an agent) are separate entities. Titles, positions, organizational roles and authorization roles are never the same table or field. |
| D-OWG-9 | Governance | Organizational roles, responsibilities and approval authorities live in `organization.db` with their own assignment tables (organization or unit scope, human or agent holder, effective dates). They grant **no** CronusFlow application permission. Application permissions remain in `RbacCatalog`/`role_assignments` in the security store. |
| D-OWG-10 | Authority separation | An organizational position, job title, responsibility or reporting line never implies a CronusFlow permission. An AI agent never inherits human authority from an equivalent position, role or reporting line; an agent needs its own explicit authorization grant or an explicitly scoped, audited delegation record. |
| D-OWG-11 | Templates | `organization_templates` and immutable `organization_template_versions` hold relational template content (units, positions, roles, responsibilities, workforce requirements, policies, workflow and schedule associations). Instantiation creates real domain rows stamped with template provenance. Adopted versions are pinned; updates are proposals applied through explicit, previewed diff operations. |
| D-OWG-12 | Future HR | `CronusFlow.HR` owns recruitment, onboarding, goals, reviews, feedback, training, compensation-related, disciplinary and offboarding records in a separate database, keyed to workforce member and preserving a review-period snapshot of organizational context. Not implemented now. |
| D-OWG-13 | Migration | Migration is phased and additive: existing organizations, parent links, memberships, role assignments, agents, service identities and project/org-scoped data keep their current meaning and IDs. No automatic conversion of legacy records into units, positions or organizational roles. |
| D-OWG-14 | Compatibility | Existing organization, member, invitation, RBAC, agent, project and lifecycle API routes keep their behavior. New capabilities use additive routes and permissions; breaking changes, if any, follow a deprecation window under `docs/compatibility.md`. |

**Non-goals:** no implementation in this change; no replacement of the
authorization model; no shared database transaction across modules; no change
to `app.db`/`runs.db` raw SQLite ownership; no group-organization permission
inheritance; no HR feature delivery; no template marketplace backend; no
payroll or benefits computation.

## 2. Method

The assessment inspected the repository at `230d1e8a` directly: the security
store and RBAC endpoints, agent services and tables, project store, Operations
schema, `CronusFlow.Data` scope and repository conventions, shared database
decisions, backup/restore and audit code, OpenAPI contracts, UI organization
pages, and the existing design records listed above. Where a design record
describes behavior as planned rather than shipped, this document relies on the
code paths named in section 3 and labels planned behavior as **Proposed**.

## 3. Current architecture assessment

### 3.1 What exists today

| Area | Current implementation | Assessment |
| --- | --- | --- |
| Organization | `app.db.organizations`: `organization_id` PK, `name`, nullable `description`, `owner_user_id`, `status` (`active`/`disabled`/`removed`), timestamps, nullable `parent_organization_id` with index. No FK, no CHECK constraints on parent, no effective dates, no profile/policy columns. Raw SQLite through `SecurityStore.Rbac*.cs`. | Organization is simultaneously the tenant, the security subject and the business profile. That is a reasonable start, but there is no domain entity for the business itself: no legal identity, configuration or policy ownership, and no separate-organization relationship model. |
| Organization hierarchy | `parent_organization_id` added in #1210 with API, UI and audit (`organization.parent.changed`). Documented as metadata only, no inheritance of access. | Legitimate and should be preserved as-is. It is navigation between separate tenants, **not** internal structure. Do not migrate it into organization units. |
| Organization units | Not implemented. #1208 is an open design spike. | The main structural gap. No departments, divisions, teams, branches or business units. Operations teams are unrelated routing directories. |
| Membership | Derived from active `role_assignments` plus owner; `user_active_organizations` stores one active organization per user. | Membership is an artifact of authorization grants. There is no workforce person, engagement, start/end date or history independent of login. A person without a login cannot be represented. |
| Authorization | `role_assignments`: `scope_type` CHECK (`organization`,`project`), `principal_type` CHECK (`user`,`service`), `role_id` CHECK (`owner`,`administrator`,`manager`,`contributor`,`viewer`), `assigned_by_user_id`, `created_at`, `revoked_at`; partial unique active assignment. Permissions in `RbacCatalog`; route mapping with `humanOnly` flags. | Solid authorization model for application permissions and tenant enforcement. It conflates business role names (Manager, Administrator) with application permission sets, has no unit scope, no custom roles and no history rows beyond `revoked_at`. It must remain the only source of application permissions. |
| Service identities and agents | `service_identities` and `service_identity_tokens` in `app.db`; `organization_agents(agent_id PK, service_identity_id UNIQUE FK, current_instruction_revision)` and immutable `organization_agent_revisions` (instructions + hash). Fixed token scopes `read` and `agent`; human-only approvals; no autonomous loop. | Agents are stored as instruction records bound 1:1 to one service identity. There is no agent definition versus instance distinction, no organizational ownership, assignment, capability, operational status or retirement model. Instruction revisions are a form of configuration history but not workforce lifecycle history. |
| Projects and organization scope | `runs.db.projects` has nullable legacy `organization_id` backfilled to `org_local`, no FK. Organization-scoped resources validate the organization in their own module. | Tenant scoping is by convention and per-module checks. Projects have no unit or position association, which is acceptable; future project staffing can reference workforce assignments without changing project tenancy. |
| Operations | `operations.db` teams and queues hold `user_id` lists; parties, records and templates are generic JSON schema/fields. | Correct as operational routing and generic data capture. Operations teams are **not** organization units; no change is proposed to their schema. |
| Workflow packages and policies | Declarative workflow packages and workflow organization scoping exist; no organizational policy or approval-authority entity. | Template-driven workflow associations can be added in the template model without changing workflow package evaluation. |
| Audit | `audit.db` events store organization context in metadata JSON, not as a queryable `organization_id` column. Parent-link changes write mandatory `organization.parent.changed`. | Audit coverage patterns are good, but organization-scoped queries and HR-sensitive access filtering need an indexed organization column or projection. |
| Persistence architecture | `operations.db` on EF Core via `CronusFlow.Operations.Data`; `app.db` and `runs.db` stay raw SQLite (D-H7); `CronusFlow.Data` provides scope, fail-closed guards, model-based schema initialization/validation, backups and verification gates. | The approved module pattern is directly reusable for the new modules. New domain data should not be added to `app.db`. |
| UI | Organizations page: organization list, hierarchy section, members, invitations, service identities, agents, lifecycle actions. | Organization administration is centered on security principals. There is no org chart, unit management, workforce directory, position or role management. |

### 3.2 Where domain concepts live in metadata or embedded configuration

| Concept | How it is represented now | Verdict |
| --- | --- | --- |
| Organization types, policies, schedules, reporting expectations | Not represented | **Become first-class** in `organization.db` or template content when introduced. |
| Organization units and hierarchy | Not represented; Operations teams are routing lists | **Become first-class** (`organization_units`). Do not reuse `operations.db` teams. |
| Organizational roles and responsibilities | Only application role names in `role_assignments`; responsibilities only as free text | **Become first-class** in governance tables, separate from authorization roles. |
| Approval authority | Implicit in `humanOnly` route flags and workflow approvals | **Become first-class** for business approvals in `organization.db`; keep route `humanOnly` as a separate authorization guard. |
| Job definitions, positions, assignments | Not represented | **Become first-class** in `workforce.db`. |
| Human workforce members | Implicit in `users` + role assignments | **Become first-class** (`human_members`), linked optionally to `users`. |
| AI agents | `organization_agents` row + instructions revisions + service identity | **Become first-class** workforce entities in `workforce.db`; keep instruction revisions as agent configuration history. |
| Agent capabilities and execution boundaries | Fixed token scopes `read`/`agent`; instruction text | Keep authorization scopes in security; add declarative capability rows for planning and matching, never as permission grants. |
| Invitation roles | `organization_invitations.roles_json` JSON array of built-in role IDs | Remains a security-domain invitation payload. Not a governance model. Acceptable as bounded transport metadata. |
| Template definitions | None for organizations; generic Operations templates and workflow packages exist for their own domains | **Become first-class** versioned template tables. Keep workflow package format unchanged. |
| Generic metadata / JSON | Operations generic records, audit metadata, UI preferences | **Remain metadata.** Not replaced by this design. |

### 3.3 What must be preserved

- Organization as the tenant and security boundary, including `org_local`,
  `parent_organization_id` semantics and the absence of implicit cross-organization
  access.
- The existing authorization catalog, route mapping, `humanOnly` guard,
  active-organization rules and credential organization binding.
- Agent instruction revisions, human-only approvals and fixed agent token scopes.
- Operations teams/queues as routing directories, projects in `runs.db`, and
  `additive` lifecycle, backup, restore and audit behavior.
- `app.db` and `runs.db` remaining raw SQLite with their current owners.

## 4. Identified design and maintainability problems

| Id | Problem | Impact | Resolution direction |
| --- | --- | --- | --- |
| P1 | Organization is only a minimal row inside the security store | Cannot hold profile, configuration, policies, lifecycle history or separate-organization relationships; any change touches the authentication subsystem. | Dedicated Organization module and database (D-OWG-2, D-OWG-3). |
| P2 | No internal organizational structure | Cannot model departments, divisions, teams, branches or reorganizations; #1208 blocked. | `organization_units` with parent tree, closure table and history (D-OWG-5). |
| P3 | Membership equals authorization grant | People without logins, contractors, future hires and people on leave cannot exist; ending employment is coupled to revoking login; no employment dates or history. | Workforce member entity independent of authentication (D-OWG-6). |
| P4 | Business roles are application roles | Owner/Administrator/Manager/Contributor/Viewer mix business meaning with permission sets; "Manager" in a business sense is not expressible, and creating a governance role would grant permissions. | Separate organizational roles, responsibilities and authority from authorization roles (D-OWG-9, D-OWG-10). |
| P5 | No positions or job definitions | No authorized places, vacancies, titles, levels, reporting lines, concurrent/temporary assignments or historical occupancy. | JobDefinition, Position, PositionAssignment, effective-dated reporting (D-OWG-8). |
| P6 | AI agents are instruction rows bound 1:1 to a service identity | No separation of definition, instance and execution identity; no suspension, retirement, replacement, capability or assignment model; scaling or rotating credentials changes the agent record. | First-class AI workforce records with separate service bindings (D-OWG-7). |
| P7 | No versioned organization templates | Reusable operating structures cannot be defined or instantiated, and there is no way to evolve a template without mutating existing organizations. | Template and immutable template version model with explicit adoption (D-OWG-11). |
| P8 | No organizational history or effective dating | Reorganizations overwrite state; past reporting, positions and unit membership cannot be reconstructed; future reviews cannot capture "context at the time". | Effective-dated history tables plus provenance on assignments and roles (sections 5–7). |
| P9 | Organization data split across `app.db` conventions with no FKs | Integrity relies on application checks; no composite constraints, no module ownership, no schema tests. | Typed module databases with PK/FK/CHECK/unique constraints and module verification gates. |
| P10 | Audit organization context only in JSON metadata | Organization-scoped audit queries, HR-sensitive filtering and retention are hard to enforce. | Project `organization_id` onto audit records for new module events; keep existing metadata keys compatible. |
| P11 | Future HR would be forced into the security store or generic metadata | Sensitive employment and performance data would sit next to authentication data with ordinary org-admin access. | Separate `CronusFlow.HR` module, database, permissions and retention boundary (D-OWG-12). |
| P12 | Cross-module references are untyped strings | Organization-scoped modules refer to organizations by string with per-module validation. | New modules own strong local FKs, reference other modules by logical IDs validated in application services, and expose reconciliation queries; no cross-database FKs or transactions. |

## 5. Domain model and module boundaries

### 5.1 Modules and ownership

| Module | Persistence | Owns | Does not own |
| --- | --- | --- | --- |
| `CronusFlow.Organization` | contracts, EF-free | Organization profile and lifecycle state projection, separate-organization relationships, organization units and hierarchy history, organizational roles, responsibilities catalog, approval authorities, role/responsibility assignments, organization templates and adoption. | People, agents, positions, login, permissions, application role grants. |
| `CronusFlow.Organization.Data` | `organization.db` (EF Core) | DbContext, entities, configurations, migrations, repositories, read models, outbox. | Business rules that span modules; host endpoints. |
| `CronusFlow.Workforce` | contracts, EF-free | Human workforce members, engagements, contact points, AI agent definitions/instances/capabilities/service bindings/lifecycle, job definitions and versions, positions, position responsibilities, position reporting, position assignments, member reporting lines. | Authorization grants, application roles, unit tree rules, HR processes. |
| `CronusFlow.Workforce.Data` | `workforce.db` (EF Core) | Same as above for persistence. | — |
| `CronusFlow.HR` (future) | contracts, EF-free | Recruitment, onboarding tasks, goals, performance reviews with context snapshot, feedback, training/qualifications, compensation-related records, disciplinary processes, offboarding. | Workforce identity, organization structure, permissions. |
| `CronusFlow.HR.Data` (future) | `hr.db` (EF Core) | HR persistence with restricted permissions and retention. | — |
| `CronusFlow.App` security store | `app.db` (raw SQLite, existing) | Authentication, users, logins, sessions/tokens, service identities, organization security projection, invitations, RBAC catalog and application `role_assignments`, agent instruction revisions, human-only enforcement. | Organizational structure, positions, workforce identity, governance roles. |
| `CronusFlow.Data` | shared infrastructure | `DataScope`, fail-closed guards, DbContext conventions, model-based schema initialization coordinator, backup/restore/purge/reset registration, verification gates, outbox/inbox primitives. | Domain entities. |
| `CronusFlow.Contracts` | shared contracts | Cross-cutting API DTO primitives and error contracts only. | Domain entities or module business types. |
| Operations, Projects, Workflows, Calendar, Reporting, Audit, Databases, Email, Webhooks | existing modules | Their own data and organization scoping. | Organization structure or workforce data. |

### 5.2 Dependencies

The dotted links below are logical IDs only; they are not assembly or database
references.

```mermaid
graph TD
  App["CronusFlow.App (host, composition root, endpoints)"]
  Org["CronusFlow.Organization"]
  Wf["CronusFlow.Workforce"]
  HR["CronusFlow.HR (future)"]
  Sec["Security store / RBAC (app.db)"]
  Ops["Operations / Projects / Workflows / Reporting / Audit"]
  Data["CronusFlow.Data (shared infrastructure)"]
  App --> Org
  App --> Wf
  App --> HR
  App --> Sec
  App --> Ops
  Org --> Data
  Wf --> Data
  HR --> Data
  HR --> Wf
  HR --> Org
  Wf -. "logical refs: unit_id, responsibility_id" .-> Org
  Org -. "logical refs: workforce member / agent ids" .-> Wf
```

Rules:

- **Decision:** `Organization` and `Workforce` do not reference each other's
  assemblies. Cross-module references are logical IDs (strings) validated by
  application services or orchestrated by the host; `Workforce` depends on unit
  and responsibility IDs only by value. `CronusFlow.HR` may reference both
  contracts. No circular assembly dependency is allowed; architecture tests
  enforce the direction and the EF-free contracts rule.
- The host orchestrates multi-module operations (for example creating a
  position requires a unit from Organization and a job definition from
  Workforce) through application services and sagas/outbox with compensation,
  never a cross-database transaction. Where one module needs a cross-module
  pre-check (for example whether a unit still has open positions before
  Organization archives it), the host application service performs the check
  through a port implemented by the host adapter; the Organization service
  never calls Workforce directly.
- Existing modules integrate read-only or by ID: projects may later reference
  `position_assignment_id` / `unit_id` as logical IDs; workflows may read
  approval authority definitions through a query contract; audit records include
  `organization_id`; service identities stay in the security store and are
  referenced by `agent_service_bindings`.
- **Decision:** organizational governance rules live in the Organization module
  services, not in the host endpoints. The host maps HTTP routes to module
  application services and adds no business logic.

### 5.3 Entity ownership map

| Entity | Module | Database |
| --- | --- | --- |
| Organization (profile is columns on `organizations`), OrganizationRelationship | Organization | `organization.db` |
| OrganizationUnit, OrganizationUnitClosure, OrganizationUnitHistory | Organization | `organization.db` |
| OrganizationalRole, Responsibility, ApprovalAuthority, OrgRoleAuthority, OrgRoleAssignment, ResponsibilityAssignment | Organization | `organization.db` |
| OrganizationTemplate, OrganizationTemplateVersion and template content tables, OrganizationTemplateAdoption, TemplateUpdateProposal | Organization | `organization.db` |
| HumanMember, MemberEngagement, MemberContactPoint | Workforce | `workforce.db` |
| AgentDefinition, WorkforceAgent, AgentCapability, AgentServiceBinding, AgentLifecycleEvent (replacement uses `superseded_by_agent_id` plus an `AgentLifecycleEvent`) | Workforce | `workforce.db` |
| JobDefinition, JobDefinitionVersion, JobDefinitionDuty | Workforce | `workforce.db` |
| Position, PositionResponsibility, PositionReportingRelationship, PositionAssignment, MemberReportingLine | Workforce | `workforce.db` |
| (future) Requisition, OnboardingPlan, Goal, PerformanceReview, ReviewContextSnapshot, Feedback, TrainingRecord, CompensationRecord, DisciplinaryCase, OffboardingPlan | HR | `hr.db` |

## 6. Relational model

### 6.1 Conventions

- **Identifiers:** string UUID/prefix IDs generated by the domain
  (`unit_...`, `pos_...`), matching existing repository ID style. The
  organization keeps the existing `org_...` value as its canonical ID.
- **Timestamps:** `created_at`, `updated_at` are UTC ISO-8601 text in SQLite and
  `timestamptz` under PostgreSQL, following `CronusFlow.Data` conventions.
- **Effective dating:** every history-sensitive table has `effective_from`
  (required) and `effective_to` (nullable = open-ended), inclusive-from,
  exclusive-to. Effective-dated rows are never updated in the past; corrections
  insert a new row or use an explicit, audited amend operation.
- **Soft delete:** domain records use status lifecycle values (`active`,
  `archived`, `ended`, `retired`); hard deletion is limited to unpublished draft
  template content and rejected test fixtures. No deleting referenced rows.
- **Concurrency:** each mutable aggregate root has a `row_version` integer
  (optimistic concurrency token). EF Core maps it as a concurrency token; a
  conflicting write returns 409.
- **Tenant isolation:** every table below carries `organization_id NOT NULL`
  except global template definitions with `owner_organization_id NULL`
  (platform visibility only). Every repository query takes an organization ID
  from a validated `DataScope`; the persistence guard fails closed when the
  scope organization and entity organization differ.
- **Constraints:** same-organization references use composite foreign keys on
  `(organization_id, id)` with a unique index on `(organization_id, id)` on the
  referenced table, not only application checks.

### 6.2 Organization database (`organization.db`)

#### `organizations`

Canonical business entity and tenant record.

| Column | Type | Rules |
| --- | --- | --- |
| `organization_id` | string | PK; same value as the existing security organization ID |
| `display_name` | string(200) | required |
| `legal_name` | string(300) | optional |
| `description` | string(2000) | optional |
| `organization_kind` | string(40) | optional; controlled catalog (`company`, `department_of_group`, `nonprofit`, `sole_trader`, `other`) |
| `status` | string(20) | required; `active`, `disabled`, `removed`; mirrors the security lifecycle (no separate business suspension status exists in this design) |
| `timezone` | string(64) | optional IANA name |
| `default_locale` | string(16) | optional |
| `created_at`, `updated_at` | timestamp | required |
| `row_version` | integer | required; default 1 |

Constraints and indexes: PK `(organization_id)`; CHECK status enum; index on
`status`. Separate-organization relations are represented only by
`organization_relationships`; no denormalized parent/policy pointer exists on
this table. `organization_id` is shared with the security store; status
changes are driven by the security lifecycle through an outbox message and
reconciliation (section 15).

#### `organization_relationships`

Typed relation between **separate** organizations. Does not grant access.

| Column | Type | Rules |
| --- | --- | --- |
| `relationship_id` | string | PK |
| `source_organization_id` | string | required FK -> `organizations` |
| `target_organization_id` | string | required FK -> `organizations` |
| `relationship_type` | string(40) | required; `corporate_parent`, `affiliate`, `partner`, `supplier`, `customer`, `other` |
| `effective_from`, `effective_to` | date | required / nullable |
| `status` | string(20) | `active`, `ended` |
| `notes` | string(500) | optional |
| `created_at`, `updated_at` | timestamp | required |
| `row_version` | integer | required |

Constraints: CHECK `source_organization_id <> target_organization_id`; CHECK
`effective_to IS NULL OR effective_to > effective_from`; unique active partial
index on `(source_organization_id, target_organization_id, relationship_type)
WHERE status = 'active'`; indexes on both organization columns and on
`relationship_type`. "Corporate parent" here records group ownership between
independent tenants; it is not the same as `organizations.parent_organization_id`
(D-OWG-4) and grants no permission.

#### `organization_units`

Subdivision inside one organization. Current state row; history is in
`organization_unit_history`.

| Column | Type | Rules |
| --- | --- | --- |
| `unit_id` | string | PK |
| `organization_id` | string | required FK -> `organizations` |
| `parent_unit_id` | string | optional; composite FK `(organization_id, parent_unit_id)` -> `organization_units(organization_id, unit_id)` |
| `unit_type` | string(40) | required; `division`, `department`, `team`, `branch`, `business_unit`, `office`, `other` |
| `name` | string(200) | required |
| `code` | string(40) | optional short code |
| `description` | string(1000) | optional |
| `status` | string(20) | required; `active`, `archived` |
| `effective_from` | date | required |
| `effective_to` | date | optional; set on archival |
| `source_template_version_id` | string | optional provenance (logical, same DB template version) |
| `source_template_element_key` | string | optional provenance |
| `created_at`, `updated_at` | timestamp | required |
| `row_version` | integer | required |

Constraints: PK `(unit_id)`; unique `(organization_id, unit_id)` for composite
FKs; CHECK `parent_unit_id IS NULL OR parent_unit_id <> unit_id`; CHECK type and
status enums; CHECK `effective_to IS NULL OR effective_to > effective_from`.
Indexes: `(organization_id, parent_unit_id)`, unique partial
`(organization_id, parent_unit_id, lower(name)) WHERE status = 'active'`
(active sibling name uniqueness; SQLite expression index handled by a stored
normalized `name_normalized` column for provider portability), unique partial
`(organization_id, code) WHERE code IS NOT NULL AND status = 'active'`.

Cross-organization prevention: the composite parent FK makes a cross-organization
parent impossible in the schema. Cycle prevention: the domain service updates
`organization_units` and `organization_unit_closure` in one transaction,
rejects any move where the new parent is the unit itself or a descendant, and
writes a `parent_changed` history row; a verification command rechecks the
closure invariant. Minimum transitive closures cannot encode "no cycles" alone,
so the service check plus closure integrity check is the enforcement, and a
provider trigger is an optional defense in depth.

Archival and deletion:

- Archiving a unit sets `status = 'archived'` and `effective_to`. Closure rows
  are retained unchanged so historical descendant queries still work; active
  queries filter on unit status. Archiving is blocked while the unit has active
  child units; children must be moved or archived first, and the host pre-check
  below also rejects archival while open positions exist in the unit.
- Archiving a unit does not touch positions or assignments. The host
  application service resolves a pre-check port (implemented by a host adapter
  over the Workforce query contract) before calling the Organization archive
  operation: if the unit still has open positions, the request is rejected with
  a conflict and the operator must move or close positions first. The
  Organization service itself enforces only unit-tree rules and never calls
  Workforce.
- Hard deletion is not exposed. Soft-removed organizations keep their units for
  history; the organization lifecycle purge behavior remains in the security
  module until a later design covers organization-owned data removal.

#### `organization_unit_closure`

Transitive closure for efficient hierarchy and descendant queries.

| Column | Type | Rules |
| --- | --- | --- |
| `organization_id` | string | required FK -> `organizations` |
| `ancestor_unit_id` | string | required; composite FK `(organization_id, ancestor_unit_id)` -> units |
| `descendant_unit_id` | string | required; composite FK `(organization_id, descendant_unit_id)` -> units |
| `depth` | integer | required; CHECK `depth >= 0` |

PK `(ancestor_unit_id, descendant_unit_id)`; CHECK self row depth = 0; index
`(organization_id, descendant_unit_id)` for ancestor-path queries and
`(organization_id, ancestor_unit_id, depth)` for subtree queries. Rows are
maintained only by the unit repository methods; all closure rows for a unit
subtree are added or removed in the same transaction as a move. Depth limit:
20 levels per path (CHECK on insert in service).

#### `organization_unit_history`

Effective-dated snapshots of unit state and parentage for reorganization
history.

| Column | Type | Rules |
| --- | --- | --- |
| `history_id` | string | PK |
| `organization_id` | string | required |
| `unit_id` | string | required; composite FK -> units |
| `valid_from` | date | required |
| `valid_to` | date | nullable |
| `parent_unit_id` | string | optional |
| `unit_type` | string(40) | required |
| `name` | string(200) | required |
| `code` | string(40) | optional |
| `status` | string(20) | required |
| `change_reason` | string(500) | optional |
| `changed_by_principal_id` | string | required; security principal ID (logical) |
| `recorded_at` | timestamp | required |

Indexes `(organization_id, unit_id, valid_from)`, `(organization_id,
parent_unit_id)`; CHECK `valid_to IS NULL OR valid_to > valid_from`. Exactly one
open row per unit is maintained transactionally (partial unique index on
`(unit_id) WHERE valid_to IS NULL`). History rows are append-only: normal
operations never rewrite a closed row or delete history; a change closes the
open row by setting `valid_to` and inserts a new row. Database triggers reject
deletes and reject updates other than closing an open row. Only the explicit
owner reset purge removes all organization data, including history.

#### Governance tables

**`responsibility_definitions`** — what the business holds someone accountable for.
Columns: `responsibility_id` PK, `organization_id` FK, `code` (unique per org),
`title`, `description`, `category` (`operational`, `managerial`,
`financial`, `compliance`, `people`, `technical`, `other`), `status`
(`active`, `archived`), timestamps, `row_version`. Unique
`(organization_id, code)`; index `(organization_id, status)`.

**`organizational_roles`** — a named organizational role (for example "Branch
Manager" or "Safety Officer"), scoped to an organization; it carries no
CronusFlow permission. `scope_kind` is the widest permitted assignment scope.
Columns: `org_role_id` PK, `organization_id` FK,
`code`, `name`, `description`, `scope_kind` CHECK (`organization`, `unit`),
`status` (`active`, `archived`), `source_template_version_id`,
`source_template_element_key`, timestamps, `row_version`. Unique
`(organization_id, code)`.

**`approval_authorities`** — permission to approve a business action type.
Columns: `authority_id` PK, `organization_id` FK, `authority_code` (for example
`purchase.approve`, `leave.approve`, `position.create`), `title`,
`description`, `action_scope` (resource kind), `requires_human` boolean default
false, `status`, timestamps. Unique `(organization_id, authority_code)`.
`requires_human = true` means even an explicitly assigned agent cannot exercise
it (AI authority boundary, section 9.4).

**`organizational_role_authorities`** — maps an organizational role to approval
authorities. Columns: `org_role_id` FK, `authority_id` FK, `organization_id`,
`constraint_json` nullable (bounded limits such as amount thresholds; metadata
only, never permission semantics), `created_at`. PK
`(org_role_id, authority_id)`; composite same-organization FKs.

**`organizational_role_responsibilities`** — maps a role to responsibilities.
PK `(org_role_id, responsibility_id)`; composite same-organization FKs.

**`organizational_role_assignments`** — who holds an organizational role.

| Column | Type | Rules |
| --- | --- | --- |
| `assignment_id` | string | PK |
| `organization_id` | string | required FK |
| `org_role_id` | string | required; composite FK -> `organizational_roles(organization_id, org_role_id)` |
| `holder_kind` | string(10) | required; CHECK `human`, `agent` |
| `human_member_id` | string | optional logical ID (`workforce.db`) |
| `agent_id` | string | optional logical ID (`workforce.db`) |
| `scope_kind` | string(20) | required; `organization` or `unit` |
| `scope_unit_id` | string | optional; composite FK -> units when `scope_kind = 'unit'` |
| `effective_from` | date | required |
| `effective_to` | date | optional |
| `status` | string(20) | `active`, `ended`, `superseded` |
| `assigned_by_principal_id` | string | required |
| `notes` | string(500) | optional |
| `created_at`, `updated_at` | timestamp | required |
| `row_version` | integer | required |

CHECK holder exclusivity: `(holder_kind = 'human' AND human_member_id IS NOT
NULL AND agent_id IS NULL) OR (holder_kind = 'agent' AND agent_id IS NOT NULL
AND human_member_id IS NULL)`. CHECK scope consistency: `(scope_kind =
'organization' AND scope_unit_id IS NULL) OR (scope_kind = 'unit' AND
scope_unit_id IS NOT NULL)`. Indexes `(organization_id, org_role_id)`,
`(organization_id, scope_unit_id)`, `(human_member_id)`, `(agent_id)`, and
`(organization_id, status)`. The service enforces that the assignment scope is allowed by the role's
`scope_kind`: an `organization`-scope role may be assigned at organization scope
or to one unit; a `unit`-scope role may only be assigned at unit scope and must
name a unit. Overlapping active assignments are allowed (multiple concurrent
roles), but a partial unique index prevents duplicate identical active
assignments on the same holder, role and scope. Cross-module
holder and scope validity (member exists in same organization, unit exists and
is active) is checked by the application service inside the command using
query contracts; referential integrity across databases is reconciled by a
verification command (section 15.4).

**`responsibility_assignments`** — direct responsibility assignment beyond
roles (to a position, unit, member or agent). Columns: `assignment_id` PK,
`organization_id`, `responsibility_id` FK, `target_kind` CHECK (`org_role`,
`unit`, `position`, `human_member`, `agent`), `org_role_id` / `scope_unit_id` /
`position_id` / `human_member_id` / `agent_id` optional (exactly one non-null
matching `target_kind`), `effective_from`, `effective_to`, `status`,
`source` CHECK (`direct`, `template`), timestamps, `row_version`. Composite FKs
for same-database targets (`org_role`, `unit`); logical IDs for Workforce
targets. Indexes on `(organization_id, responsibility_id)` and each target column.

### 6.3 Workforce database (`workforce.db`)

Workforce tables reference `organization_units`, `responsibility_definitions`
and `organizations` from `organization.db` by logical ID only (no cross-database
FK), and reference security principals (`users`, `service_identities`) in
`app.db` by logical ID. Every row carries `organization_id`.

#### `human_members`

A person participating in one organization, independent of login.

| Column | Type | Rules |
| --- | --- | --- |
| `member_id` | string | PK |
| `organization_id` | string | required |
| `user_id` | string | optional logical link to `app.db.users`; no login requirement |
| `given_name`, `family_name`, `preferred_name` | string(120) | given/family required; preferred optional |
| `status` | string(20) | `pending`, `active`, `on_leave`, `ended` |
| `primary_engagement_type` | string(30) | optional denormalized current value; source of truth is `member_engagements` |
| `employment_start_date`, `employment_end_date` | date | optional; overall affiliation window, per-engagement dates in `member_engagements` |
| `created_at`, `updated_at` | timestamp | required |
| `row_version` | integer | required |

Indexes: `(organization_id, status)`, `(organization_id, user_id)`; unique
partial index on `(user_id, organization_id) WHERE status <> 'ended'` so one
login maps to at most one active member per organization. `user_id` is a link,
not ownership: authentication, login state and credentials stay in the security
store, and granting a user a login never creates a workforce member silently
(the link is an explicit, audited action).

Multiple affiliations: each organization self-contains its member rows. One
person with roles in two organizations has two `human_members` rows (possibly
both linked to the same `user_id`), and each tenant sees only its row. A global
cross-tenant person registry is **deferred** (privacy and tenant-isolation
cost outweighs value). Within one organization, multiple affiliations
(concurrent engagements, contractor plus advisory) are modeled through
`member_engagements`.

#### `member_engagements`

Employment or engagement history within the organization.

| Column | Type | Rules |
| --- | --- | --- |
| `engagement_id` | string | PK |
| `organization_id` | string | required |
| `member_id` | string | required FK -> `human_members` |
| `engagement_type` | string(30) | `employee`, `contractor`, `intern`, `volunteer`, `consultant`, `other` |
| `status` | string(20) | `future`, `active`, `ended`, `cancelled` |
| `start_date` | date | required |
| `end_date` | date | optional; CHECK end >= start |
| `job_title_text` | string(200) | optional free-text label from external HR or offer; **not** the position title |
| `reason_for_ending` | string(500) | optional |
| `created_at`, `updated_at` | timestamp | required |
| `row_version` | integer | required |

Indexes `(organization_id, member_id, start_date)`, `(organization_id, status)`;
CHECK `end_date IS NULL OR end_date >= start_date`. Overlapping active
engagements of the same member are rejected by the service (a person may have
one active employment engagement plus a separate advisory engagement only if a
non-primary type is chosen explicitly).

#### `member_contact_points`

| Column | Type | Rules |
| --- | --- | --- |
| `contact_point_id` | string | PK |
| `organization_id` | string | required |
| `member_id` | string | required FK |
| `kind` | string(20) | `work_email`, `work_phone`, `mobile`, `address`, `other` |
| `value` | string(320) | required |
| `is_primary` | boolean | default false |
| `created_at`, `updated_at` | timestamp | required |

Index `(organization_id, member_id, kind)`; unique partial primary per member
and kind. Contact data is workforce profile data, not authentication data;
primary work email is never automatically a login identity.

#### AI workforce tables

**`agent_definitions`** — the agent *type* (template of behavior), owned by an
organization or platform-seeded.

| Column | Type | Rules |
| --- | --- | --- |
| `agent_definition_id` | string | PK |
| `organization_id` | string | required; owning organization (all definitions are tenant-owned in this design; platform catalog is deferred) |
| `key` | string(80) | required stable key |
| `name` | string(200) | required |
| `purpose` | string(1000) | required |
| `definition_version` | string(40) | required semantic version of the definition |
| `status` | string(20) | `draft`, `published`, `deprecated` |
| `created_at`, `updated_at` | timestamp | required |
| `row_version` | integer | required |

Unique `(organization_id, key, definition_version)`; index
`(organization_id, status)`.

**`workforce_agents`** — the agent *instance* that works for the organization.

| Column | Type | Rules |
| --- | --- | --- |
| `agent_id` | string | PK |
| `organization_id` | string | required |
| `agent_definition_id` | string | required FK -> `agent_definitions` |
| `display_name` | string(200) | required |
| `lifecycle_status` | string(20) | `provisioned`, `active`, `suspended`, `retired` |
| `configuration_revision` | string(80) | optional pointer to the security store's agent instruction revision (logical); instructions stay owned by the security store |
| `operational_status` | string(20) | `available`, `busy`, `degraded`, `offline`, `disabled` |
| `suspended_reason` | string(500) | optional |
| `effective_from` | date | required |
| `retired_at` | timestamp | optional |
| `superseded_by_agent_id` | string | optional self-FK; set when replaced |
| `created_at`, `updated_at` | timestamp | required |
| `row_version` | integer | required |

CHECK `superseded_by_agent_id IS NULL OR superseded_by_agent_id <> agent_id`;
indexes `(organization_id, lifecycle_status)`, `(organization_id,
operational_status)`, `(organization_id, agent_definition_id)`. Legacy
`app.db.organization_agents` rows are migrated into `workforce_agents` keeping
`agent_id` values through the bridge in section 15.

**`agent_capabilities`** — declarative capabilities for planning and matching
(never authorization). Columns: `capability_id` PK, `organization_id`,
`agent_id` FK, `capability_code` (for example `data.analysis`,
`document.drafting`, `workflow.execute`), `level` optional, `notes` optional,
`created_at`. Unique `(agent_id, capability_code)`; index
`(organization_id, capability_code)`.

**`agent_service_bindings`** — links an agent instance to an authentication or
execution principal in `app.db.service_identities`. A principal is not an
agent; an agent may have one active primary execution identity and rotate it.

| Column | Type | Rules |
| --- | --- | --- |
| `binding_id` | string | PK |
| `organization_id` | string | required |
| `agent_id` | string | required FK |
| `service_identity_id` | string | required logical ID (`app.db.service_identities`) |
| `binding_role` | string(20) | `execution`, `reporting`, `other` |
| `bound_at` | timestamp | required |
| `unbound_at` | timestamp | optional |
| `bound_by_principal_id` | string | required |

Unique partial index on `(service_identity_id) WHERE unbound_at IS NULL` so one
active service identity binds to at most one agent; index `(organization_id,
agent_id)` and partial unique active binding per `binding_role`. A binding
grants no organizational or application authority; permissions come only from
the security store's grant tables.

**`agent_lifecycle_events`** — append-only event history. Columns:
`event_id` PK, `organization_id`, `agent_id` FK, `event_type` CHECK
(`provisioned`, `activated`, `suspended`, `resumed`, `retired`, `replaced`,
`configuration_changed`, `capability_changed`), `reason` optional,
`actor_principal_id` required, `occurred_at` timestamp. Index
`(organization_id, agent_id, occurred_at)`.

**`agent_assignments`** — assignment of an agent to organizational work.
Columns: `agent_assignment_id` PK, `organization_id`, `agent_id` FK,
`target_kind` CHECK (`position`, `unit`, `project`, `workflow`), optional
`position_id` / `unit_id` / `project_id` / `workflow_key`, `effective_from`,
`effective_to`, `status`, `assigned_by_principal_id`, timestamps. Exactly one
target ID matches `target_kind`; index `(organization_id, agent_id, status)` and
`(organization_id, target_kind, target_id)`. Position occupancy goes through
`position_assignments` (which permits agent holders); `agent_assignments` is
for project/workflow/unit participation that is not a position.

#### Job definitions and positions

**`job_definitions`** — the type of work. Columns: `job_definition_id` PK,
`organization_id`, `code`, `job_family` optional, `status` (`active`,
`archived`), `created_at`, `updated_at`, `row_version`. Unique
`(organization_id, code)`.

**`job_definition_versions`** — effective-dated content of a job definition.
Columns: `job_definition_version_id` PK, `organization_id`, `job_definition_id`
FK, `version_no` integer, `title`, `level` optional, `summary`, `qualifications`
optional, `effective_from`, `effective_to`, `status` (`draft`, `active`,
`retired`), timestamps. Unique `(job_definition_id, version_no)`; partial unique
open active version per definition. Published versions are immutable; changes
create a new version. `job_definition_duties`: `duty_id` PK,
`job_definition_version_id` FK, `description`, `sort_order`. A job title or
level lives only on job definition versions and position display; it never
grants a role or permission.

**`positions`** — an authorized place in the organization.

| Column | Type | Rules |
| --- | --- | --- |
| `position_id` | string | PK |
| `organization_id` | string | required |
| `unit_id` | string | required logical ID (`organization.db.organization_units`) |
| `job_definition_id` | string | required FK |
| `job_definition_version_id` | string | required FK; composite same-organization FK |
| `code` | string(40) | required |
| `title_override` | string(200) | optional; defaults to job definition version title |
| `level_override` | string(40) | optional |
| `headcount` | integer | required; CHECK >= 1; default 1 |
| `engagement_types_allowed` | string(200) | optional bounded catalog list |
| `status` | string(20) | `approved`, `active`, `frozen`, `closed` |
| `effective_from` | date | required |
| `effective_to` | date | optional |
| `closed_at` | timestamp | optional |
| `supersedes_position_id` | string | optional self-FK; prior version row when a position is closed and reopened for a unit or job-definition change |
| `source_template_version_id`, `source_template_element_key` | string | optional provenance |
| `created_at`, `updated_at` | timestamp | required |
| `row_version` | integer | required |

Unique partial `(organization_id, code) WHERE status IN ('approved','active',
'frozen')`; indexes `(organization_id, unit_id)`, `(organization_id, status)`,
`(organization_id, supersedes_position_id)`; CHECK `supersedes_position_id IS
NULL OR supersedes_position_id <> position_id`; CHECK headcount >= 1. Unit ID is validated in the application service (unit
exists in the same organization and is active); a period integrity command
rechecks it. **Vacant** is not a stored flag: a position is vacant when the count
of active `position_assignments` with `assignment_type` in (`primary`, `acting`,
`temporary`) covering today is zero.

**`position_reporting_relationships`** — effective-dated structural reporting
lines between positions (not people).

| Column | Type | Rules |
| --- | --- | --- |
| `position_reporting_id` | string | PK |
| `organization_id` | string | required |
| `position_id` | string | required; composite FK `(organization_id, position_id)` -> positions |
| `reports_to_position_id` | string | required; composite FK -> positions |
| `relationship_type` | string(20) | `administrative`, `functional`, `dotted` |
| `effective_from`, `effective_to` | date | required / nullable |
| `created_at` | timestamp | required |
| `row_version` | integer | required |

CHECK `position_id <> reports_to_position_id`; CHECK dates; unique partial on
`(position_id, relationship_type) WHERE effective_to IS NULL` (one current
administrative manager per position; functional and dotted may be multiple).
Cycle checks across effective dates run in the service when creating or ending
a line (a position cannot report to itself directly or through the chain of
administrative lines effective on the same date).

**`position_responsibilities`** — responsibilities for a position. Columns:
`position_responsibility_id` PK, `organization_id`, `position_id` FK,
`responsibility_id` logical ID (`organization.db.responsibility_definitions`),
`weight` optional, `effective_from`, `effective_to`, `created_at`. Unique
partial `(position_id, responsibility_id) WHERE effective_to IS NULL`; index
`(organization_id, responsibility_id)`.

**`position_assignments`** — who occupies a position, for a period.

| Column | Type | Rules |
| --- | --- | --- |
| `assignment_id` | string | PK |
| `organization_id` | string | required |
| `position_id` | string | required; composite FK `(organization_id, position_id)` -> positions |
| `holder_kind` | string(10) | `human`, `agent` |
| `human_member_id` | string | optional FK -> `human_members` |
| `agent_id` | string | optional FK -> `workforce_agents` |
| `assignment_type` | string(20) | `primary`, `temporary`, `acting`, `concurrent`, `deputy` |
| `start_date` | date | required |
| `end_date` | date | nullable; CHECK end >= start |
| `status` | string(20) | `planned`, `active`, `ended`, `cancelled` |
| `source` | string(20) | `direct`, `template` |
| `assigned_by_principal_id` | string | required |
| `notes` | string(500) | optional |
| `created_at`, `updated_at` | timestamp | required |
| `row_version` | integer | required |

Holder exclusivity CHECK as for organizational role assignments. Indexes
`(organization_id, position_id, status)`, `(organization_id, human_member_id)`,
`(organization_id, agent_id)`, `(organization_id, assignment_type, status)`.
Rules enforced in the service: no overlapping `primary` assignments on one
position beyond its `headcount`; temporary/acting/concurrent/deputy allowed
concurrently and counted for vacancy; ending an assignment sets `end_date` and
`status = 'ended'` (history rows are never deleted); assignment history is the
table itself. Cross-module validity (member or agent exists in same
organization, position not closed) checked in the command.

**`member_reporting_lines`** — optional explicit reporting relationship for a
person or agent that overrides or supplements position-derived reporting (for
example a lead without a manager position, or a dual-reporting arrangement).

| Column | Type | Rules |
| --- | --- | --- |
| `reporting_line_id` | string | PK |
| `organization_id` | string | required |
| `reports_kind` | string(10) | `human`, `agent` |
| `reports_human_member_id` / `reports_agent_id` | string | one required matching `reports_kind` |
| `manager_kind` | string(20) | `human`, `agent`, `position` |
| `manager_human_member_id` / `manager_agent_id` / `manager_position_id` | string | one required matching `manager_kind` |
| `relationship_type` | string(20) | `administrative`, `functional`, `dotted` |
| `effective_from`, `effective_to` | date | required / nullable |
| `notes` | string(500) | optional |
| `created_at`, `updated_at` | timestamp | required |
| `row_version` | integer | required |

Only explicit lines are stored; position-derived lines are never persisted and
are computed by the reporting read model. CHECK holder exclusivity on both
sides; self-reporting rejected in service; unique partial active administrative
line per reporting holder. The effective
reporting line for a given date is resolved by a read model: explicit line if
present for that date, otherwise the manager derived from the holder's primary
position assignment and that position's administrative `position_reporting_relationships`
at that date. This resolution is what future performance reviews snapshot.

### 6.4 Organization template tables (`organization.db`)

Template definitions are separate from instantiated records. All content is
relational, keyed to an immutable version.

**`organization_templates`** — Columns: `template_id` PK, `owner_organization_id`
nullable logical (platform templates have none; future marketplace sellers have
an organization), `key` (unique with `owner_organization_id`),
`name`, `description`, `visibility` (`private`, `platform`, `shared_future`),
`status` (`active`, `deprecated`), `latest_published_version_no` integer,
`created_at`, `updated_at`, `row_version`. Unique `(owner_organization_id,
key)` (NULLS NOT DISTINCT handling on SQLite via a computed owner key column).

**`organization_template_versions`** — Columns: `template_version_id` PK,
`template_id` FK, `version_no` integer, `status` (`draft`, `published`,
`deprecated`), `changelog` optional, `content_hash` (checksum of canonical
content), `published_at`, `published_by_principal_id`, `created_at`,
`row_version`. Unique `(template_id, version_no)`; published versions are
immutable (repository rejects updates to content rows once published and checks
`content_hash`).

Content tables (each has `template_version_id` FK with composite
same-version constraints where rows reference other rows in the same version):

| Table | Key columns | Rules |
| --- | --- | --- |
| `template_unit_definitions` | `template_unit_def_id` PK, `template_version_id`, `parent_template_unit_def_id` optional self-FK, `element_key`, `name`, `unit_type`, `sort_order`, `is_required` | unique `(template_version_id, element_key)`; same-version parent FK; cycle and depth checks at validation |
| `template_job_definitions` | `template_job_def_id` PK, `template_version_id`, `element_key`, `title`, `level`, `summary`, `qualifications` | unique `(template_version_id, element_key)`; duties are rows in `template_job_definition_duties` (`sort_order`, `description`), not JSON |
| `template_position_definitions` | `template_position_def_id` PK, `template_version_id`, `template_unit_def_id` FK, `template_job_def_id` FK, `element_key`, `title_override`, `headcount`, `reports_to_template_position_def_id` optional self-FK, `is_required` | unique `(template_version_id, element_key)`; same-version FKs; reporting cycle checks |
| `template_role_definitions` | `template_role_def_id` PK, `template_version_id`, `element_key`, `name`, `scope_kind`, `description` | unique `(template_version_id, element_key)` |
| `template_role_authorities` | `template_role_def_id` FK, `authority_code`, constraint metadata optional | PK `(template_role_def_id, authority_code)`; `authority_code` must resolve in the target organization's catalog at instantiation, else instantiation reports an error before applying |
| `template_responsibility_definitions` | `template_responsibility_def_id` PK, `template_version_id`, `element_key`, `title`, `description`, `category` | unique `(template_version_id, element_key)` |
| `template_unit_responsibilities`, `template_position_responsibilities`, `template_role_responsibilities` | composite PK pairs of same-version definition FKs | same-version FKs |
| `template_workforce_requirements` | `requirement_id` PK, `template_version_id`, `target_template_position_def_id` FK, `holder_kind` (`human`, `agent`), `min_count`, `max_count` optional, `capability_or_qualification` optional | CHECK counts; index on `template_version_id` |
| `template_policy_associations` | `association_id` PK, `template_version_id`, `policy_key`, `target_template_unit_def_id` optional, `target_template_role_def_id` optional | bounded link to policy concepts by key; no policy body duplication |
| `template_workflow_associations` | `association_id` PK, `template_version_id`, `workflow_package_key`, `target_template_unit_def_id` optional, `target_template_position_def_id` optional, `target_template_role_def_id` optional | bounded link to workflow package keys; no workflow package mutation |
| `template_schedule_expectations` | `expectation_id` PK, `template_version_id`, target FK optional, `schedule_kind`, `cadence`, `description`, `reporting_expectation` optional | bounded fields; rich scheduling remains in workflow/calendar domains |

**`organization_template_adoptions`** — Columns: `adoption_id` PK,
`organization_id` FK, `template_version_id` FK (pinned exact version),
`adopted_at`, `adopted_by_principal_id`, `status` (`active`, `superseded`,
`withdrawn`), `row_version`. Partial unique index on active adoptions per
organization and template (via a `template_id` column copied from the pinned
version) so duplicate concurrent adoption of the same template is blocked;
different templates may be adopted. Adoption alone creates no structural rows.

**`template_instantiations`** — audit of an instantiation or update run.
Columns: `instantiation_id` PK, `organization_id`, `adoption_id`,
`template_version_id`, `mode` (`initial`, `update_proposal`), `started_at`,
`completed_at`, `status` (`previewed`, `applied`, `failed`, `rejected`),
`summary_json` (bounded counts and messages; not domain data),
`actor_principal_id`. Created rows carry `source_template_version_id` and
`source_template_element_key` so provenance is queryable without a live link.

**`template_update_proposals`** — Columns: `proposal_id` PK,
`organization_id`, `adoption_id` FK, `from_version_id` FK, `to_version_id` FK,
`status` (`draft`, `previewed`, `approved`, `applied`, `rejected`, `stale`),
`diff_summary_json` optional (preview cache), `created_by_principal_id`,
`approved_by_principal_id`, `created_at`, `decided_at`, `row_version`. Only
`approved` proposals can be applied, through the normal domain services, never
by direct table writes; existing rows change only through explicit controlled
operations and never silently when the template changes.

## 7. Entity relationship diagram

Organization database (illustrative; section 6.2 lists every table):

```mermaid
erDiagram
  organizations ||--o{ organization_units : "contains"
  organizations ||--o{ organization_relationships : "source"
  organizations ||--o{ organizational_roles : "defines"
  organizations ||--o{ responsibility_definitions : "defines"
  organizations ||--o{ approval_authorities : "defines"
  organizations ||--o{ organization_templates : "owns"
  organizations ||--o{ organization_template_adoptions : "adopts"
  organizations ||--o{ organizational_role_assignments : "scopes"
  organizations ||--o{ responsibility_assignments : "scopes"
  organization_units ||--o{ organization_units : "parent"
  organization_units ||--o{ organization_unit_closure : "ancestor"
  organization_units ||--o{ organization_unit_history : "history"
  organization_units ||--o{ organizational_role_assignments : "unit scope"
  organization_units ||--o{ responsibility_assignments : "unit target"
  organizational_roles ||--o{ organizational_role_authorities : "has"
  approval_authorities ||--o{ organizational_role_authorities : "granted to"
  organizational_roles ||--o{ organizational_role_responsibilities : "has"
  responsibility_definitions ||--o{ organizational_role_responsibilities : "used by"
  organizational_roles ||--o{ organizational_role_assignments : "held as"
  responsibility_definitions ||--o{ responsibility_assignments : "assigned as"
  organization_templates ||--o{ organization_template_versions : "versions"
  organization_template_versions ||--o{ template_unit_definitions : "units"
  organization_template_versions ||--o{ template_position_definitions : "positions"
  organization_template_versions ||--o{ template_role_definitions : "roles"
  organization_template_versions ||--o{ template_responsibility_definitions : "responsibilities"
  organization_template_versions ||--o{ template_workforce_requirements : "requirements"
  template_unit_definitions ||--o{ template_unit_definitions : "parent"
  template_unit_definitions ||--o{ template_position_definitions : "hosts"
  template_position_definitions ||--o{ template_position_definitions : "reports to"
  organization_template_versions ||--o{ organization_template_adoptions : "adopted as"
  organization_template_adoptions ||--o{ template_update_proposals : "proposals"
  organization_template_adoptions ||--o{ template_instantiations : "runs"
```

Workforce database (illustrative; section 6.3 lists every table; Organization
and security references are logical IDs, shown dotted):

```mermaid
erDiagram
  human_members ||--o{ member_engagements : "has"
  human_members ||--o{ member_contact_points : "has"
  human_members ||--o{ position_assignments : "holds"
  human_members ||--o{ member_reporting_lines : "reports"
  agent_definitions ||--o{ workforce_agents : "instantiates"
  workforce_agents ||--o{ agent_capabilities : "declares"
  workforce_agents ||--o{ agent_service_bindings : "bound via"
  workforce_agents ||--o{ agent_lifecycle_events : "history"
  workforce_agents ||--o{ agent_assignments : "assigned"
  workforce_agents ||--o{ position_assignments : "holds"
  workforce_agents ||--o{ workforce_agents : "superseded by"
  job_definitions ||--o{ job_definition_versions : "versions"
  job_definition_versions ||--o{ job_definition_duties : "duties"
  job_definitions ||--o{ positions : "typed by"
  job_definition_versions ||--o{ positions : "content for"
  positions ||--o{ position_reporting_relationships : "reports via"
  positions ||--o{ position_responsibilities : "has"
  positions ||--o{ position_assignments : "occupied by"
  positions ||--o{ member_reporting_lines : "manager position"
```

Cross-database logical references: `organization_units`: `positions.unit_id`,
`agent_assignments.unit_id`, `responsibility_assignments.scope_unit_id`;
`responsibility_definitions`: `position_responsibilities.responsibility_id`;
`human_members` / `workforce_agents`: organizational role assignments;
`app.db.users`: `human_members.user_id`; `app.db.service_identities`:
`agent_service_bindings.service_identity_id`.

## 8. Workforce identity and assignment model

### 8.1 Identity layers

Every actor is modeled in separate layers, so one layer never silently implies
another:

| Layer | Entity | Answers | Owned by |
| --- | --- | --- | --- |
| Authentication principal | `users`, `user_logins`, `service_identities`, tokens | Can this actor authenticate? | Security store (`app.db`) |
| Workforce identity | `human_members` / `workforce_agents` (+ `member_engagements`, `agent_lifecycle_events`) | Does this person or agent participate in this organization, in what capacity and status? | Workforce (`workforce.db`) |
| Organizational structure | `organization_units`, `positions`, `position_assignments` | Where in the organization is the work authorized, and who occupies it? | Organization / Workforce |
| Governance | `organizational_roles`, `responsibility_assignments`, `organizational_role_authorities`, `member_reporting_lines` | What accountabilities, approval authority and reporting apply to that holder? | Organization / Workforce |
| Application authorization | RBAC `role_assignments` + `RbacCatalog` permissions | What may this principal do in CronusFlow? | Security store (`app.db`) |
| HR records (future) | `CronusFlow.HR` entities | Recruitment, goals, reviews, training, offboarding history | HR (`hr.db`) |

Rules:

1. A `human_member` may exist with no `user_id`. Employment lifecycle changes do
   not automatically disable a login; deactivating an organization member and
   disabling a login are separate actions. Where a linked member ends
   employment, an explicit workflow may propose revoking the principal's
   organization grants, but nothing is silent.
2. A `user_id` is unique among active members per organization (partial unique
   index), so one login is not double-counted as two active people in the same
   tenant. A login may link to members in several organizations.
3. An agent definition (type), a `workforce_agents` instance and a
   `service_identity` are three different things. Rotating or replacing the
   service identity changes `agent_service_bindings`, not the agent's identity.
   Retiring an agent is a Workforce lifecycle action and does not by itself
   delete the historical security principal.
4. Existing `organization_agents` rows keep their `agent_id` as the
   `workforce_agents.agent_id`; the existing 1:1 service binding becomes an
   `agent_service_bindings` row. Instruction revisions stay in `app.db` and are
   referenced by `configuration_revision`.

### 8.2 Position and assignment lifecycle

| Concept | Entity | Notes |
| --- | --- | --- |
| Type of work | `job_definitions` + `job_definition_versions` + duties | Versioned content: title, level, summary, qualifications, duties. Immutable once active. |
| Authorized place | `positions` | Belongs to one organization and one unit; references a job definition version; has code, headcount, status and optional template provenance. Approving a position does not require filling it. |
| Structural reporting | `position_reporting_relationships` | Effective-dated lines between positions (administrative, functional, dotted). |
| Occupancy | `position_assignments` | Effective-dated occupant (human member or agent), assignment type (`primary`, `temporary`, `acting`, `concurrent`, `deputy`), status, source. Never deleted; ended by `end_date`/`status`. |
| Person reporting | `member_reporting_lines` | Explicit member/agent reporting overrides; otherwise derived from the current primary position's administrative reporting at the queried date. |

Rules:

- Vacant position = no active primary/acting/temporary assignment covering the
  date. Concurrent and deputy assignments do not fill a vacancy.
- A temporary or acting assignment may overlap a primary assignment only if it
  is on a different position or explicitly flagged; a position never has more
  active primary occupants than its `headcount`.
- Moving a position to another unit or changing its job definition version is a
  new effective-dated position version: the service closes the current
  position row (`effective_to`) and opens a successor row with the same code,
  linked by `supersedes_position_id`, preserving assignment history. Existing
  assignments remain attached to the historical row until explicitly
  reassigned, so history at any date is exact. A simpler in-place edit is
  allowed only for non-historical cosmetic fields (for example a description);
  title, level, unit and reporting changes always version.
- Reconstructing "the organization on date D": active units from
  `organization_unit_history` at D, positions effective at D, their primary
  assignments effective at D, and reporting lines effective at D. This is a
  read model query, exposed through a module query contract (used later by HR
  review snapshots).

### 8.3 Human and AI lifecycle comparison

| Aspect | Human member | AI agent instance |
| --- | --- | --- |
| Identity | `human_members` (linked optionally to `users`) | `workforce_agents` (typed by `agent_definitions`) |
| Engagement record | `member_engagements` with employment/engagement type and dates | `effective_from`, `agent_lifecycle_events`, `retired_at` |
| Status | `pending`, `active`, `on_leave`, `ended` | `provisioned`, `active`, `suspended`, `retired`; plus operational status |
| Can hold a position | Yes, via `position_assignments` | Yes, via `position_assignments` (explicit, never automatic) |
| Can hold an organizational role | Yes, subject to authority `requires_human` | Yes, unless the authority requires a human |
| Capabilities | Qualifications/training (future HR) | `agent_capabilities` (declarative, not permissions) |
| Execution identity | Login (`users`) | `agent_service_bindings` -> `service_identities` |
| Replacement | New engagement/position move; history rows remain | `superseded_by_agent_id` plus `replaced` lifecycle event; history remains |
| Suspension | `on_leave` status or assignment end; login handled separately | `suspended` lifecycle status, reason recorded; bound principal can be disabled in security store as an explicit linked action |

## 9. Role, responsibility and authorization model

### 9.1 Concepts are distinct

| Concept | Entity | Grants CronusFlow permissions? |
| --- | --- | --- |
| Authorization role | `app.db` RBAC role (`owner`, `administrator`, `manager`, `contributor`, `viewer`) + `role_assignments` | **Yes — the only source of application permissions.** |
| Organizational role | `organizational_roles` + `organizational_role_assignments` | No. Conveys business accountability and, through mapped authorities, business approval authority. |
| Position | `positions` + `position_assignments` | No. Authorized place in the structure. |
| Job title / level | `job_definition_versions.title`, `positions.title_override`, `level` | No. Descriptive. |
| Responsibility | `responsibility_definitions` + role/position/direct assignments | No. Accountability text. |
| Reporting relationship | `position_reporting_relationships`, `member_reporting_lines` | No. Does not grant access to the report's data or to their CronusFlow resources. |
| Approval authority | `approval_authorities` + `organizational_role_authorities` | No application permission. Authorizes approving a **business action** through a governance check. |
| Application permission | `RbacCatalog` permission + route/scope mapping | Yes. |

### 9.2 Organizational roles and assignments

- Roles are organization-owned definitions. `scope_kind` is the widest scope
  the role may be assigned at: an `organization` role may be assigned at
  organization scope or to a single unit ("holds this role for this unit
  only"); a `unit` role may only be assigned to one unit and names it. The
  service enforces this rule; a violation returns a validation error.
- Holders are `human` or `agent`. Multiple concurrent assignments are allowed
  (for example one organization role plus several unit roles).
- Every assignment has `effective_from`/`effective_to` and a status; history
  rows remain after ending (`status = 'ended'`) and are never deleted.
- Project-scoped roles (section 4 of the request) are **not** organizational
  roles. Project participation uses project/application authorization and
  future project staffing via workforce assignments. A project-scoped
  organizational role would blur tenant and project boundaries and is deferred.
- **No implicit inheritance:** a role held at organization scope does not grant
  authority at unit scope, and a role held at a parent unit does not grant
  authority at child units. Inheritance is an explicit, optional model flag on
  the authorization check (`include_ancestor_unit_scopes`), disabled by default
  and only enabled for specific authorities by explicit configuration on the
  authority definition. Even then, it inherits only that authority, never an
  application permission.

### 9.3 Responsibilities

Responsibilities are organization-owned definitions with category. They can be
attached to roles (`organizational_role_responsibilities`), positions
(`position_responsibilities`), or directly to a unit, member or agent
(`responsibility_assignments`). They describe accountability; enforcement is
absent by design and none of them imply permissions.

### 9.4 Approval authority and AI boundary

- `approval_authorities` are organization-scoped codes for business actions.
  A workflow or business operation that asks "may this actor approve X?" calls
  the governance query contract with the actor's workforce ID (human or agent),
  the authority code, the target scope and optional constraint values.
- Resolution: active organizational role assignments for the actor with a
  scope containing the target (organization, exact unit, or optionally ancestor
  units per the authority's inheritance flag), mapped to the authority, and
  satisfying the bounded constraint. If the actor holds an authority through
  an agent holder and the authority has `requires_human = true`, the check
  denies.
- **AI boundary:** an agent holding a position equivalent to a human's, or
  holding the same organizational role, gets its own assignment row only
  through an explicit action. It never inherits authority from the human's
  assignment, from the position type, or from the service identity's token
  scope. A service identity token being able to call an endpoint is an
  authentication fact, not business approval authority.
- Application permission and approval authority are both required where an
  action needs both: for example, changing a unit requires the `organization.structure.manage`
  application permission **and** any business approval configured for the
  organization. The existing `humanOnly` route flag remains an authorization
  guard for security-sensitive operations and is not replaced by governance.

### 9.5 New application permissions (proposed)

Existing built-in roles and permissions remain unchanged. New permissions are
introduced with the modules and granted to built-in roles conservatively:

| Permission | Suggested default holders | Notes |
| --- | --- | --- |
| `organization.structure.read` | all five built-in roles | View units, hierarchy, organizational roles and positions |
| `organization.structure.manage` | Owner, Administrator | Human-only; create/move/archive units, manage organizational roles and authorities |
| `workforce.read` | Owner, Administrator, Manager | View human members and agents, positions and assignments |
| `workforce.manage` | Owner, Administrator | Human-only; manage members, engagements, agent instances, positions and assignments |
| `governance.manage` | Owner, Administrator | Human-only; manage approval authorities, role assignments, template adoption and updates |
| `organization.template.read` | all five built-in roles | View templates and adoptions |
| `organization.template.manage` | Owner, Administrator | Human-only; create and publish template versions, deprecate templates, adopt templates, approve and apply update proposals |

Custom roles are **not** introduced by this design. Future custom authorization
roles belong to the security module and require their own design. Agent service
principals never receive `humanOnly` permissions, and no organizational role or
position maps automatically to these permissions.

## 10. Organization template model

### 10.1 Definition and versioning

- A template is a reusable operating structure owned by an organization
  (initially private) or by the platform. Content is stored only in
  `organization_template_versions` and its relational content tables.
- Versions are immutable once `published`. Draft versions are editable and may
  be hard-deleted while unpublished. Publishing computes `content_hash` over
  canonical content and stores publisher and timestamp.
- Validation at publish and at preview: unit parent references resolve within
  the same version and are acyclic; reporting references resolve and are
  acyclic; every required template job definition is referenced by positions
  that name a unit; authority codes exist in the platform catalog and are
  resolvable in the adopting organization; workflow package keys exist; counts
  are valid.

### 10.2 Instantiation

Instantiating a template creates **real rows** in `organization.db` and
`workforce.db` through the modules' own application services, in this order,
with compensation on failure (no cross-database transaction; saga steps are
recorded in `template_instantiations`):

1. Units in depth order (`organization_units`), stamped with
   `source_template_version_id` and `source_template_element_key`.
2. Organizational roles and responsibilities; approval authorities are
   resolved or reported as missing before any write.
3. Job definitions and versions, then positions in unit/reporting order
   (reports-to positions first), stamped with provenance.
4. Workforce requirements produce **open position requirements and staffing
   needs**, never people or agents. Instantiation creates no `human_members`, no
   `workforce_agents`, no `position_assignments` and no service identities.
5. Policy, workflow and schedule associations are created as bounded link rows
   or surfaced as configuration recommendations; they do not mutate workflow
   packages, calendars or policies owned by other modules.

Existing organizations can instantiate a template too. If an existing unit,
role or code collides (same organization + code/element mapping), the preview
reports the conflict and the apply step rejects that element; nothing is
overwritten. The operator chooses a target unit or skips the element.

### 10.3 Adoption and controlled updates

- Adopting a template pins one exact `template_version_id` in
  `organization_template_adoptions`. Publishing a new template version changes
  nothing in any organization.
- To move to a newer version, the operator creates a `template_update_proposal`.
  Preview computes a structured diff against the organization's current rows
  linked by provenance keys: new units/positions/roles, changed definitions,
  items removed from the template (reported, never auto-archived).
- Applying an approved proposal runs the same domain services element by
  element. It never renames, moves or archives a referenced row in place;
  changes follow the normal versioned/history-preserving operations (close and
  open unit history, supersede position versions, end role assignments and
  create new ones as proposed). Proposal apply is transactional per module and
  resumable, with `template_instantiations` recording the result. A stale
  proposal (organization rows changed since preview) is set to `stale` and must
  be re-previewed.
- Future distribution and marketplace: `visibility = 'shared_future'` and
  `owner_organization_id` exist as columns so export/import of a selected
  template version (`content_hash` verified) can be added later. No marketplace
  backend, entitlement, billing or remote catalog is in scope.

## 11. Future HR integration architecture

### 11.1 Boundary

`CronusFlow.HR` is a future module with its own contracts and `hr.db`. It owns
HR process records and sensitive HR data; it does not own workforce identity or
organizational structure. It references:

- `workforce.db` `human_members` (always required for a subject),
  `workforce_agents` where an HR process is agent-related (for example
  training), positions, assignments and job definitions (logical IDs);
- `organization.db` units, organizational roles, responsibilities and
  `approval_authorities` for approvals (logical IDs);
- security principals only where a login is needed, through the workforce link.

No new HR entity lives in `app.db`, `runs.db`, `organization.db` or
`workforce.db`. Employment lifecycle (status, dates, engagement) stays in
Workforce; HR processes read it and propose changes to Workforce, which applies
its own lifecycle rules.

### 11.2 Expected HR entities (indicative, not a delivery plan)

| Capability | Candidate `hr.db` entities |
| --- | --- |
| Recruitment and hiring | `requisitions` (references `position_id`, unit), `candidates` (person data separate from member), `applications`, `interviews`, `offers` |
| Onboarding | `onboarding_plans`, `onboarding_tasks` (linked to member, position, role and template-derived checklist) |
| Job changes, promotions, transfers | `role_change_records` (from/to position, unit, job definition version; effective date; approved by) |
| Performance objectives and goals | `goals` (member or unit, period, measure), `goal_progress` |
| Performance reviews, feedback, evaluations | `review_cycles`, `performance_reviews`, `review_context_snapshots`, `feedback_entries`, `review_participants` |
| Training and qualifications | `training_requirements`, `training_records`, `qualifications`, `member_qualifications` |
| Compensation-related | `compensation_records` (effective-dated, restricted access; no payroll computation) |
| Disciplinary and corrective | `disciplinary_cases`, `corrective_actions` (strictly restricted) |
| Offboarding and termination | `offboarding_plans`, `offboarding_tasks`, `termination_records` |

### 11.3 Performance review context snapshot

A review must preserve the context that applied during the review period, even
after later reorganizations. On review creation or lock, HR stores an immutable
snapshot row plus related rows:

- `review_context_snapshots`: `snapshot_id`, `organization_id`, `review_id`,
  `member_id`, `period_start`, `period_end`, `position_id` and position title
  at period end, `job_definition_version_id`, `unit_id` and unit path at period
  end, `manager_human_member_id` / `manager_agent_id` / `manager_position_id`
  for the resolved reporting line, `captured_at`.
- `review_context_segments` (optional): one row per change during the period
  (member changed unit or manager), with effective dates and unit/position/
  manager IDs, so mid-period transfers are represented.
- `review_participants`: reviewer, manager, approve, peer with relationship
  type and effective dates.

Snapshots store resolved IDs and minimal display labels copied at capture time
(label columns are historical denormalization, not the source of truth).
Snapshots never update when structure changes.

### 11.4 Sensitivity, access, audit and retention

- HR data is in its own database (`hr.db`) with its own backup/purge/reset
  registration. Organization administrators do **not** automatically get HR
  access. Future HR permissions are distinct and default to no one except
  explicit grants such as an HR administrator role and self-access.
- Access to another member's review, compensation, disciplinary or health
  data requires an explicit permission and, where configured, a stated reason
  recorded in audit metadata. Self-access reads only the caller's own records.
- All HR writes and sensitive reads write audit events with `organization_id`,
  actor, subject member, event type and outcome. Audit failure rolls back
  sensitive writes, matching the parent-link precedent and the security audit
  design.
- Retention: HR tables carry `retention_until` or derive from policy at purge
  time; purge respects legal-hold flags. Soft delete and end-dating keep
  historical records. Backup archives include `hr.db`; restore validates its
  integrity like other module databases.
- AI agents do not receive HR permissions; any agent support in HR is limited
  to non-sensitive workflow assistance explicitly scoped by a future design.

### 11.5 Why a separate module rather than extending Workforce

Workforce is stable identity and assignment context. HR is process-heavy,
privacy-sensitive and policy-variable. Keeping them separate lets Workforce
ship without HR and lets HR evolve (retention, legal access, review cycles)
without coupling to authentication or organizational administration. The
`review_context_snapshots` contract is the main coupling point and depends only
on Workforce/Organization query contracts.

## 12. Persistence and repository strategy

### 12.1 Module persistence shape

Each new module follows the approved `CronusFlow.Data` pattern:

- `dotnet/src/CronusFlow.Organization/` — EF-free contracts, entities (plain
  records/classes with behavior where useful), value types, domain services,
  repository and query interfaces, module application services. No EF Core,
  `DbContext`, provider or SQL references.
- `dotnet/src/CronusFlow.Organization.Data/` — EF Core `OrganizationDbContext`,
  entity configurations owned by the module (`IEntityTypeConfiguration`),
  repositories, read models, migrations under `Migrations/`, outbox/inbox, DI
  extension. Same shape for `CronusFlow.Workforce` and
  `CronusFlow.Workforce.Data`; future `CronusFlow.HR` follows it.
- Host `CronusFlow.App` composes modules, maps endpoints to module application
  services, and owns DI registration wiring. Endpoints hold no business rules.
- Shared infrastructure from `CronusFlow.Data`: `DataScope` and fail-closed
  guards, conventions (UTC timestamps, naming, concurrency tokens), migration
  coordination, backup/restore/purge/reset hooks, verification gates.

### 12.2 Repositories, transactions and queries

- **No generic `IRepository<T>`.** Each aggregate has a focused repository
  interface with intention-revealing methods (`GetUnitForUpdateAsync`,
  `ListSubtreeAsync`, `AddUnitWithClosureAsync`, `ResolveEffectiveReportingAsync`)
  so complex relational operations remain explicit queries, not generic
  predicates.
- **Unit of work = one module database transaction per command.** Application
  services open a transaction on the module's `DbContext`, load the aggregate,
  call domain methods, persist, write outbox messages and commit. Read models
  use no-tracking, projection queries directly in a query service/repository
  method. No global unit of work spans modules.
- **Multi-module operations** (template instantiation, cross-module validation,
  organization rename sync) are orchestrated by application services/sagas in
  the host or a module orchestrator using outbox messages, idempotency keys and
  compensation steps; no distributed transactions. Cross-module validity checks
  run before write through query contracts and are rechecked by verification
  jobs.
- **Read models:** separate query interfaces for hierarchy tree, descendant/
  ancestor lookup, effective organizational chart at a date, vacancy list,
  agent directory and governance authority resolution. They may use raw SQL
  projection methods inside the owning `.Data` project (for recursive CTE or
  closure joins) while domain commands stay through aggregates. Raw SQL in a
  module `.Data` project is allowed only for read projections; write path uses
  EF Core and is covered by architecture boundary tests (mirroring Operations
  conventions).
- **Async and cancellation:** all repository, query and application service
  methods are async with `CancellationToken`; endpoints pass `HttpContext`
  cancellation; background reconciliation jobs use host shutdown tokens.
- **Concurrency:** optimistic concurrency with `row_version` on aggregates;
  unique partial indexes and effective-date checks protect invariants against
  races; on conflict the service returns a 409-style conflict error. Critical
  tree moves lock the organization's units through a short transaction and
  re-validate the closure.
- **EF configuration:** configurations live in each module's `.Data` project;
  entities do not reference EF attributes. SQLite is the default provider;
  PostgreSQL compatibility is covered by the provider verification issue
  sequence (indexes, partial indexes, composite FKs, UTC types).
- **Schema ownership and initialization:** each module owns its EF Core model,
  migrations-free schema configuration and a module schema descriptor with the
  host schema coordinator; `operations.db` is the model-based reference
  implementation. There are no EF Core migration files, `__EFMigrationsHistory`
  or `schema_migrations` tables. New module databases are initialized before any
  bridge backfill runs; backup/restore/purge/reset include `organization.db` and
  `workforce.db` from the first release, with an archive format version bump and
  restore validation (references within each database, cross-database logical
  references checked by post-restore verification, not by rejecting old
  archives). Old archives without the new databases restore with empty module
  databases.

## 13. Security, privacy, audit and tenant isolation

### 13.1 Tenant isolation

- Every organization-owned row carries `organization_id`; same-database
  relationships use composite FKs on `(organization_id, id)` where feasible
  (units, closure, unit history, governance, positions and assignments).
- Every repository and query method requires a validated `DataScope` with an
  organization ID; the persistence guard fails closed when the organization is
  absent or mismatched. Tests assert that a scope for organization A cannot read
  or write any organization B row, including through closure/hierarchy queries.
- Cross-module logical references are validated inside the command against the
  same organization (for example a position cannot reference a unit from another
  organization) through query contracts; a periodic cross-database integrity
  command reports orphans.
- Organizational role assignments, position assignments and template
  instantiations operate within one organization only. Template definitions
  with platform visibility are readable but never writable by tenants.
- No new endpoint or service accepts an organization ID from request body or
  query without comparing it to the authorized route/scope organization.

### 13.2 Authentication and authorization separation

- New permissions and human-only guards are added to `RbacCatalog` and route
  mapping; the security store remains the single enforcement point for
  application permissions. Governance authority checks are an additional
  business check, never a substitute for application authorization.
- Agent principals are distinct from user principals (`principal_type =
  'service'` in the security store, with agent linkage recorded in Workforce).
  An agent cannot hold a human-only permission; an agent's organizational role
  assignments are explicit and blocked from `requires_human` authorities.
- Workforce identity never implies authentication: a human member with no
  `user_id` cannot log in, and creating a member does not create a user, login,
  token or organization grant. Linking a user to a member is an explicit, audited
  action performed with the appropriate security permission.
- Organization lifecycle changes (disable, remove) continue to be enforced by
  the security store. The Organization module mirrors status for business
  reads through outbox events and does not independently disable access.
  Future removal of organization-owned module data is deferred until its own
  design; until then existing purge behavior for other modules is unchanged.

### 13.3 Privacy and sensitive data

- Workforce contact data is personal data scoped to the tenant; API responses
  expose contact fields only to callers with `workforce.read`. No contact data
  is copied into audit metadata by default (IDs only).
- Future HR data lives in `hr.db` with separate permissions, optional
  reason-for-access capture, self-access limits and retention metadata (section
  11.4). Nothing in this design puts sensitive HR data in metadata JSON or in
  the security store.
- Backup archives, restore and diagnostics treat module databases as tenant
  data; export/diagnostics redact contact and future HR values. Existing
  backup/restore security model (owner-controlled local instance) is unchanged.

### 13.4 Audit

- New module domain events write audit records with `organization_id`, actor
  principal ID and type (`user`, `service`, `agent`), target entity ID and type,
  outcome, and safe metadata (IDs and changed field names, not personal data).
- Audit records gain a queryable `organization_id` column (or an indexed
  projection table owned by the audit module) so organization-scoped and
  HR-sensitive filtering is possible without JSON scans. This projection is
  delivered in M13 with O8 (decision R4). Existing audit events with metadata
  organization context stay readable; backfill is optional and derived, not a
  rewrite.
- Mandatory audit events roll back the originating change when audit write
  fails (matching `organization.parent.changed`). Events: unit created/moved/
  archived, organization relationship added/ended, organizational role or
  authority changed, role assignment granted/ended, member created/ended or
  user-linked, engagement changed, agent provisioned/suspended/retired/replaced/
  rebound, position created/moved/versioned/closed, position assignment created/
  ended, template published, instantiated, adoption created, proposal approved/
  applied, and future HR sensitive reads/writes.
- Audit retention and immutability follow the existing security audit design.

## 14. API and UI impact

### 14.1 API

Existing routes keep their paths, payloads and semantics: organization CRUD and
lifecycle, parent/children hierarchy routes, members, invitations, service
identities, agents/instructions, active organization, `/api/auth/me` organization
selector fields, and project/operations routes. New routes are additive under
the organization scope and require the new permissions:

| Area | Proposed routes (shape only; finalized in contract issue) |
| --- | --- |
| Units | `GET/POST /api/organizations/{organizationId}/units`, `GET/PATCH /api/organizations/{organizationId}/units/{unitId}`, `POST .../units/{unitId}/move`, `POST .../units/{unitId}/archive`, `GET .../units/{unitId}/history`, `GET .../units/tree` |
| Relationships | `GET/POST/DELETE /api/organizations/{organizationId}/relationships` |
| Organizational roles | `GET/POST .../organizational-roles`, `GET/PUT/DELETE .../organizational-roles/{roleId}/authorities`, `GET/POST .../organizational-roles/assignments`, `POST .../assignments/{id}/end` |
| Responsibilities | `GET/POST .../responsibilities`, `GET/POST .../responsibility-assignments` |
| Human workforce | `GET/POST .../workforce/members`, `GET/PATCH .../workforce/members/{memberId}`, engagement and contact subroutes, `POST .../members/{memberId}/link-user` |
| AI workforce | `GET/POST .../workforce/agents`, `GET/PATCH .../workforce/agents/{agentId}`, `POST .../agents/{agentId}/suspend|resume|retire|replace`, capability and service-binding subroutes, lifecycle events |
| Job definitions and positions | `GET/POST .../workforce/job-definitions`, versions, `GET/POST .../workforce/positions`, move/close/version, reporting lines, `GET/POST .../positions/{positionId}/assignments`, `POST .../assignments/{id}/end|activate|cancel`, `GET/POST .../workforce/reporting-lines` |
| Governance checks | `GET /api/organizations/{organizationId}/governance/authorities`, `POST .../governance/authority-check` (internal consumers use the query contract) |
| Templates | `GET/POST /api/organizations/{organizationId}/templates` (owner scope), versions, publish, instantiate preview/apply, adoptions, update proposals preview/approve/apply; platform template read routes |

Contract rules: all DTOs carry IDs and safe display fields only; snapshot/
history endpoints are read-only; OpenAPI `openapi.app.json` is regenerated and
checked; new routes default to fail-closed organization scope and human-only
for manage actions; agent tokens cannot call human-only routes. No breaking
change is planned for existing DTOs; anything that becomes breaking later
requires a new API version or documented deprecation window under
`docs/compatibility.md`.

### 14.2 UI

- Existing Organizations page and its hierarchy section stay intact. Add
  navigation from an organization to new views: **Structure** (unit tree/org
  chart with move and archive), **Workforce** (human directory and member
  profile with engagements, contacts, optional login link), **AI workforce**
  (agent instances, definitions, capabilities, service binding, lifecycle
  actions), **Positions** (job definitions, positions, reporting lines,
  assignments, vacancy), **Governance** (organizational roles, responsibilities,
  approval authorities, role assignments), **Templates** (browse, adopt,
  preview and apply updates).
- UI never presents an organizational role or position as a permission grant;
  permission editing remains in the existing member/role administration, and
  agent views clearly distinguish service identity from workforce status.
- Accessibility and presentation follow existing Patterns (accessible tree
  lists, status badges, confirmation dialogs for move/archive/retire and
  proposal apply, effective-date pickers); no new design system is introduced.

## 15. Migration and compatibility strategy

### 15.1 Principles

1. No silent change to tenant boundaries, permission grants, ownership or the
   meaning of existing relations.
2. Existing IDs are kept (`organization_id`, `agent_id`, `user_id`,
   `service_identity_id`); bridges add new rows, they do not replace or delete
   old ones.
3. Migration runs in explicit, idempotent, observable steps with preview,
   verification and rollback; old schemas remain readable until a later
   deprecation decision. The single automatic step is the P1 1:1 copy of
   existing security-owned organization rows into `organization.db`; it invents
   no user data and is logged and verified by reconciliation.
4. No automatic conversion of `organizations.parent_organization_id` into
   `organization_units` or `organization_relationships`, and no automatic
   creation of workforce members, positions or organizational roles from
   existing application roles.

### 15.2 Phased migration

| Phase | Work | Trigger |
| --- | --- | --- |
| P0 (this record) | Approve design, create backlog issues; no data change | — |
| P1 module foundation | Add modules/databases; backfill `organization.db.organizations` rows 1:1 from `app.db.organizations` (same ID, `name` -> `display_name`, description, status, timestamps); add security projection sync and reconciliation | Release of M13 first increment; automatic idempotent parity copy at startup/migration plus verification (the documented exception in 15.1 principle 3) |
| P2 units | Units are created by users (or later templates); no legacy data converts. Structural data is additive | No automatic backfill |
| P3 relationship | Separate-organization `organization_relationships` start empty; operators may record corporate links explicitly; legacy `parent_organization_id` stays untouched | Optional explicit admin action |
| P4 workforce | Create `human_members` etc. tables; **explicit** migration command can create member rows for existing organization users seen in active assignments, with `user_id` linked, `status = active`, minimal names, marked in audit; preview lists every row; default is no automatic member creation. Operators can also create members manually | Optional explicit command |
| P5 agents | Bridge existing `organization_agents` to `workforce_agents` + `agent_service_bindings` keeping `agent_id`; generate/select an `agent_definitions` row per organization (`key = 'legacy-agent'` or named) so each existing agent has a type; instruction revisions remain in `app.db`; existing token scopes unchanged | Idempotent explicit command (or startup migration with dry-run report), audited |
| P6 governance | Organizational roles and authorities start empty; existing `role_assignments` remain application authorization grants only and are **not** mapped to organizational roles. Optional convenience starter roles can be seeded only by explicit admin action | — |
| P7 templates | Templates authored/adopted explicitly | — |
| P8 future HR | Separate module and database when approved | — |

### 15.3 API and data compatibility

- Existing organization, hierarchy, member, invitation, RBAC, service identity,
  agent, project and operations contracts keep working. The security store
  remains the authority for authentication, authorization and credential
  binding; `organization.db` status mirrors but does not override the security
  lifecycle.
- Organization rename/description/lifecycle updates in the security store
  propagate to `organization.db` through outbox events; if the new module is
  unavailable, the security store still succeeds (no regression) and the
  reconciliation command reports the divergence. **Decision:** two-way profile
  editing is limited to `display_name` and `description` in M13: a new profile
  API updates `organization.db` and emits an event that the security store
  applies to its display projection, with the same reconciliation guarantee.
  Ownership, status, lifecycle and permissions stay security-owned and are not
  writable through the new module profile API.
- Agent token scopes and human-only route behavior are unchanged. New agent
  workforce status (for example `suspended`) does not automatically revoke a
  token; a coupled suspension action that disables the bound service identity
  is explicit and audited (future integration, not silent).
- Breaking changes: none planned for existing routes or stored data. If a
  future issue needs to change an existing response (for example adding nested
  unit fields), it is additive only; removals require deprecation under
  `docs/compatibility.md`.

### 15.4 Integrity verification and reconciliation

- Per-database verification: same-organization composite FKs, unit closure
  consistency (no missing/extra closure rows, max depth), no cycles in unit or
  position administrative reporting, one open history row per unit, no overlap
  of primary assignments beyond headcount, role/position assignment constraint
  checks.
- Cross-database verification command (`cronusflow verify organization`):
  organizations present in `organization.db` match `app.db` IDs; units
  referenced by positions/agent assignments exist in the same organization;
  responsibility IDs resolve; members/agents referenced by role or position
  assignments exist in the same organization; `agent_service_bindings` point
  at service identities in the same organization; legacy `organization_agents`
  bridged rows are consistent. Each check reports counts and IDs, exits
  non-zero on failure and is included in upgrade/backup verification gates.
- Startup/release check compares row counts and hashes for the organization
  projection and reports drift without blocking unrelated startup, unless a
  module database is missing or fails schema migration.

### 15.5 Rollback and recovery

- Every phase ships with a migration backup taken by the existing migration
  coordinator; new module databases are additive so rollback to the previous
  application version leaves old databases untouched and ignores the new files.
- Rollback of a phase restores the backup or drops only the new module
  databases after confirming they contain no manually created user data
  (verification command reports row counts; operator confirmation required).
- Bridge rows created by a migration command are reversible by an explicit
  command that removes only rows tagged with the migration source and only if
  not referenced by user-created records; otherwise it reports references and
  keeps history.
- Module rollback never modifies `app.db` RBAC rows except reverting the
  additive projection columns/tables introduced for the bridge (if any);
  existing security data is unchanged by design.

## 16. Dependency-ordered implementation roadmap

Milestones group the backlog. Each milestone is independently shippable and
behind existing compatibility guarantees.

| Milestone | Outcome | Key dependencies |
| --- | --- | --- |
| **M13: Organization structure foundation** | Organization registry and profile in `organization.db`, organization units with hierarchy, closure, history and archive, separate-organization relationships, permissions/scope guards, API, UI, security tests | Architecture approval first |
| **M14: Workforce and governance** | Human workforce members and engagements, AI workforce definitions/instances/service bindings/lifecycle, job definitions, positions, reporting, assignments, organizational roles, responsibilities, approval authorities, governance evaluation and AI boundary, API/UI/tests | M13 module scaffold, unit tree, permissions, organization registry |
| **M15: Organization templates** | Versioned templates, immutable publish, instantiation with provenance, adoption, controlled update proposals, API/UI, export-ready format | M13 units, M14 positions/roles/responsibilities |
| **M16: HR domain (future)** | Approved HR boundary, sensitivity/isolation model, review context snapshot contract, HR capability breakdown into child issues. No HR implementation | M14 positions/assignments/reporting/governance |

Dependency order inside milestones:

```mermaid
graph LR
  O1["O1 design approval"] --> O2["O2 Organization scaffold"]
  O2 --> O3["O3 security bridge"]
  O2 --> O4["O4 structure permissions"]
  O2 --> O5["O5 unit schema"]
  O5 --> O6["O6 unit services"]
  O2 --> O7["O7 org relationships"]
  O3 --> O8["O8 structure API"]
  O4 --> O8
  O6 --> O8
  O7 --> O8
  O8 --> O9["O9 structure UI"]
  O6 --> O10["O10 structure tests"]
  O4 --> O11["O11 workforce permissions"]
  O5 --> O16["O16 positions and reporting"]
  O15["O15 job definitions"] --> O16
  O12["O12 human workforce"] --> O15
  O12 --> O17["O17 assignments and reporting lines"]
  O13["O13 AI workforce"] --> O17
  O16 --> O17
  O12 --> O14["O14 workforce bridge"]
  O13 --> O14
  O5 --> O18["O18 org roles and authorities"]
  O13 --> O19["O19 governance evaluation"]
  O18 --> O19
  O11 --> O20["O20 workforce API"]
  O17 --> O20
  O19 --> O20
  O20 --> O21["O21 workforce UI"]
  O20 --> O22["O22 workforce tests"]
  O5 --> O23["O23 template schema"]
  O15 --> O23
  O18 --> O23
  O23 --> O24["O24 template authoring"]
  O24 --> O25["O25 template instantiation"]
  O25 --> O26["O26 adoption and updates"]
  O26 --> O27["O27 template API and UI"]
  O17 --> O28["O28 HR boundary"]
  O19 --> O28
  O28 --> O29["O29 review snapshot"]
  O28 --> O30["O30 HR slices"]
  O2 --> O12
  O2 --> O13
```

The full dependency list is in each issue entry in section 17.

## 17. Backlog issue plan

Milestones created at #1218: `M13: Organization structure foundation`,
`M14: Workforce and governance`, `M15: Organization templates`,
`M16: HR domain (future)`.

Labels created at #1218: `area:organization`, `area:workforce`,
`area:governance`, `area:hr`, `area:data`, `area:security`; existing
`enhancement`, `spike`, `documentation`, `priority:medium`, `priority:later`,
`system:host`, `system:ui`, `system:docs` are used where they fit.

Each issue below is scoped to one shippable slice and lists dependencies by
issue key. No issue includes implementation of future HR capabilities beyond
design documentation.

### M13: Organization structure foundation

**O1 — [spike] Approve Organization, Workforce and Governance architecture and module contracts**
- Labels: `spike`, `documentation`, `area:organization`, `system:docs`; deps: none.
- Scope: review this design record; decide open points in section 18; record
  approved decisions and module contract boundaries; close or link #1208.
- Acceptance: design record reviewed by independent auditor with findings
  resolved; approvals or changes recorded; follow-up issue keys mapped to
  milestones; no code changes.
- Resolution: approved at #1218; decisions recorded in sections 18.2 and 19;
  issues filed as #1219-#1247; #1208 superseded and closed with this approval.

**O2 — Add CronusFlow.Organization module scaffold, organization.db and organization registry**
- Labels: `enhancement`, `area:organization`, `area:data`, `system:host`; deps: O1.
- Scope: EF-free `CronusFlow.Organization` project and `CronusFlow.Organization.Data`
  with `OrganizationDbContext`, baseline migration, DI registration in the host,
  `organizations` table and repository, backup/restore/purge/reset and migration
  coordinator registration, verification gate entry.
- Acceptance: build and migration tests pass on SQLite (PostgreSQL check per
  provider procedure); empty database creates schema and rolls back cleanly;
  architecture tests confirm contracts project has no EF/Core provider
  references; backup archive includes and restores the new database; old
  archives restore with an empty module database.

**O3 — Migrate canonical organization records from app.db to organization.db with security projection and reconciliation**
- Labels: `enhancement`, `area:organization`, `area:data`, `area:security`; deps: O2.
- Scope: idempotent backfill of organization rows with existing IDs and
  fields; security-store business-profile projection handling; outbox sync of
  profile/status changes; `cronusflow verify organization` reconciliation;
  no change to RBAC, ownership, lifecycle or tenant boundaries.
- Acceptance: after upgrade every existing organization has one matching
  `organization.db` row with identical ID/name/description/status; rename and
  disable/remove in the security store propagate and reconcile; drift is
  reported non-zero; rollback leaves `app.db` behavior unchanged; tests cover
  fresh install, upgrade from previous schema and restored old archive.

**O4 — Add organization structure permissions and fail-closed scoping**
- Labels: `enhancement`, `area:organization`, `area:security`, `system:host`; deps: O2.
- Scope: `organization.structure.read` and human-only
  `organization.structure.manage` in the RBAC catalog and route map; module
  repositories/queries require organization-scoped `DataScope` with fail-closed
  guard; no existing role grant changes.
- Acceptance: all five built-in roles read structure per catalog; only Owner
  and Administrator manage; service/agent principals denied human-only routes;
  tests prove a scope for organization A cannot read/write organization B rows
  and missing scope throws; existing RBAC tests unchanged and passing.

**O5 — Add OrganizationUnit schema, closure table and unit history**
- Labels: `enhancement`, `area:organization`, `area:data`; deps: O2.
- Scope: `organization_units`, `organization_unit_closure`,
  `organization_unit_history` tables, EF configurations, constraints
  (same-organization composite parent FK, self-parent CHECK, enums, effective
  dates), indexes and unique partial rules; closure and history maintenance
  primitives in the repository.
- Acceptance: schema tests cover cross-organization parent rejection,
  self-parent rejection, duplicate active sibling name and code rejection,
  depth limit and archived state; migration applies and rolls back; closure rows
  and history rows are created only transactionally with unit changes.

**O6 — Implement OrganizationUnit domain services and hierarchy read models**
- Labels: `enhancement`, `area:organization`, `system:host`; deps: O5.
- Scope: create, rename, move, archive; cycle guard; closure update in one
  transaction; effective-dated history rows; archive blocked while active
  children exist; define the unit archive pre-check port (no-op/allow when no
  Workforce adapter is registered) and its conflict path; optimistic concurrency
  (409); query contracts for subtree, ancestor path, tree and "unit at date";
  domain events.
- Acceptance: move into own descendant returns conflict; archive with active
  children returns conflict; a pre-check port that reports open positions
  returns conflict and blocks archival; descendant queries via closure return
  exact sets; history reconstructs previous parent and names for any date;
  concurrent move conflict yields 409 without partial closure; tests cover depth
  limit.

**O7 — Add separate-organization relationships**
- Labels: `enhancement`, `area:organization`, `area:data`; deps: O2.
- Scope: `organization_relationships` table, service and validation; no
  permission effect; legacy `parent_organization_id` untouched and documented as
  distinct.
- Acceptance: self-relationship and duplicate active relationship rejected;
  effective dates enforced; creating a relationship makes no cross-organization
  resource visible; tests prove #1210 hierarchy APIs are unchanged.

**O8 — Expose OrganizationUnit and relationship API with OpenAPI update**
- Labels: `enhancement`, `area:organization`, `area:security`, `system:host`; deps: O3, O4, O6, O7.
- Scope: additive organization-scoped routes from section 14.1; DTOs; audit
  events with `organization_id` and mandatory-on-failure for unit mutations and
  relationship changes; queryable organization-ID audit projection for module
  events (decision R4); regenerate `openapi.app.json`.
- Acceptance: OpenAPI drift check passes; routes enforce organization scope and
  new permissions; audit events written for create/move/archive/relationship
  with actor, target and outcome and are queryable by organization ID without
  JSON scans; audit failure rolls back unit mutation; existing organization
  routes and payload snapshots unchanged.

**O9 — Add organization structure UI: unit tree, unit actions and relationships**
- Labels: `enhancement`, `area:organization`, `system:ui`; deps: O8.
- Scope: Structure view with accessible unit tree, create/edit/move/archive
  dialogs with effective dates and conflict messages, history view, and
  relationship list/editor on the organization page; navigation from existing
  Organizations page.
- Acceptance: UI tests cover tree rendering, move/archive confirmations and
  error states; accessibility checks pass; existing Organizations page,
  hierarchy section and organization switcher behavior unchanged; no permission
  controls displayed for organizational concepts.

**O10 — Add organization structure tenant-isolation, security and backup tests**
- Labels: `enhancement`, `area:organization`, `area:security`; deps: O6, O8.
- Scope: focused test suite for cross-organization rejection across API and
  stores, closure/cycle property tests, role permission matrix, audit
  mandatory-write checks, upgrade/backup/restore verification for the new
  database.
- Acceptance: suite passes in CI; property tests generate random unit trees and
  moves without invariant violations; every new route has positive and negative
  authorization tests; restore verification detects tampered closure rows.

### M14: Workforce and governance

**O11 — Add workforce and governance application permissions**
- Labels: `enhancement`, `area:workforce`, `area:governance`, `area:security`; deps: O4.
- Scope: add `workforce.read`, human-only `workforce.manage`, human-only
  `governance.manage`, `organization.template.read` and human-only
  `organization.template.manage` to `RbacCatalog` and route
  mappings per section 9.5; no change to existing role grants beyond the stated
  defaults.
- Acceptance: permission matrix tests match section 9.5; agent/service
  principals denied human-only permissions; no organizational role or position
  is consulted by route authorization; existing permission tests pass.

**O12 — Add human workforce member schema and services**
- Labels: `enhancement`, `area:workforce`, `area:data`; deps: O2.
- Scope: create the `CronusFlow.Workforce` (EF-free contracts) and
  `CronusFlow.Workforce.Data` projects and `workforce.db` scaffold per section
  12, then `human_members`, `member_engagements`,
  `member_contact_points`; create/update/end member, engagement history,
  contact management, explicit link/unlink to `users`, multiple affiliations
  across organizations via separate member rows.
- Acceptance: member can be created with no login; linking an existing user is
  audited and enforces one active link per user and organization; ending
  employment records dates and status without touching the security store;
  engagement overlap and date rules enforced; tenant isolation tests pass.

**O13 — Add AI agent workforce model: definitions, instances, capabilities, service bindings and lifecycle**
- Labels: `enhancement`, `area:workforce`, `area:data`; deps: O2.
- Scope: `agent_definitions`, `workforce_agents`, `agent_capabilities`,
  `agent_service_bindings`, `agent_lifecycle_events`, `agent_assignments`,
  agent successor link; services for provision, activate, suspend/resume,
  retire, replace, capability and binding management; instruction revisions
  remain in security store.
- Acceptance: one service identity binds to at most one active agent; rebinding
  keeps agent identity and history; retired agent cannot be assigned or bound;
  capability rows never produce permissions; suspend/retire are audited events;
  replacement links successor and preserves old record.

**O14 — Add explicit workforce bridge for existing organization users, agents and service identities**
- Labels: `enhancement`, `area:workforce`, `area:data`; deps: O12, O13.
- Scope: previewable, idempotent CLI command converting selected existing
  organization users to human members and existing `organization_agents` to
  workforce agents with service bindings, keeping IDs and provenance; no
  product UI in M14; no automatic run; reversal command respecting references.
- Acceptance: dry-run lists every proposed row; running twice creates no
  duplicates; existing agents keep `agent_id` and service binding mapping;
  no token scope, permission or membership changes; reversal removes only
  unreferenced bridged rows; audit records each run.

**O15 — Add job definitions, versions and duties**
- Labels: `enhancement`, `area:workforce`, `area:data`; deps: O12.
- Scope: `job_definitions`, `job_definition_versions`, `job_definition_duties`;
  create, publish version, retire, list; immutable published versions.
- Acceptance: published version content cannot be updated; revision creates a
  new version with effective dates; open active version uniqueness holds;
  duties stored as rows; tests cover version selection by date.

**O16 — Add positions, position responsibilities and position reporting relationships**
- Labels: `enhancement`, `area:workforce`, `area:governance`, `area:data`; deps: O15, O5.
- Scope: `positions`, `position_responsibilities`,
  `position_reporting_relationships`; create/version (move unit or change job
  definition version by close-and-open), close, responsibilities, reporting
  lines with effective dates; unit/version validity through Organization and
  Workforce query contracts; implement the Workforce adapter for the unit
  archive pre-check over the positions query (R3).
- Acceptance: position with a unit from another organization is rejected;
  cross-organization unit IDs rejected before write; self-reporting and
  reporting cycles rejected; moving a unit versions the position and preserves
  previous row and assignments; headcount and code constraints enforced; the
  adapter rejects unit archival while open positions exist in the unit.

**O17 — Add position assignments, vacancy/overlap rules and member reporting lines**
- Labels: `enhancement`, `area:workforce`, `area:data`; deps: O12, O13, O16.
- Scope: `position_assignments` (human and agent holders, all assignment types,
  effective dates, concurrency 409), vacancy read model, overlap/headcount
  rules, `member_reporting_lines`, and effective reporting resolution read
  model (explicit line overrides position-derived line; supports date queries).
- Acceptance: primary assignments beyond headcount rejected; temporary, acting,
  concurrent and deputy behave per section 8.2; vacant flag is correct for
  date queries; ended assignment retains history; cross-organization holders
  rejected; reporting resolution returns correct manager for a historical date
  including after reorganization.

**O18 — Add organizational roles, responsibilities, approval authorities and role assignments**
- Labels: `enhancement`, `area:governance`, `area:data`; deps: O5.
- Scope: `responsibility_definitions`, `organizational_roles`,
  `approval_authorities`, `organizational_role_authorities`,
  `organizational_role_responsibilities`, `organizational_role_assignments`,
  `responsibility_assignments`; services for definitions, unit/organization
  scoped role assignments to human or agent holders, effective dates, ending.
- Acceptance: role assignment never changes application permissions (test
  asserts RBAC tables unchanged); cross-organization unit scope and holders
  rejected; multiple concurrent roles allowed; ending assignment preserves
  history; scope consistency and holder exclusivity constraints tested.

**O19 — Implement governance authority evaluation and AI authority boundaries**
- Labels: `enhancement`, `area:governance`, `area:security`; deps: O13, O18.
- Scope: authority check query contract resolving actor (human/agent), authority
  code, target unit/organization and bounded constraints; deliberate optional
  ancestor-unit inheritance flag on authority definitions; `requires_human`
  denial for agent holders; audit or decision trace for governance checks;
  integration example in an existing approval path documented (no workflow
  behavior change unless separately approved).
- Acceptance: unit-scoped role does not grant organization-scoped authority;
  inheritance applies only when authority explicitly enables it; agent with
  same organizational role as a human is denied when `requires_human` is true
  and otherwise only allowed with its own explicit assignment; application
  permission possession alone does not satisfy authority check.

**O20 — Expose workforce and governance API with OpenAPI update**
- Labels: `enhancement`, `area:workforce`, `area:governance`, `area:security`, `system:host`; deps: O11, O12, O13, O16, O17, O18, O19.
- Scope: additive routes from section 14.1 covering members, engagements,
  agents, positions, assignments, reporting, organizational roles,
  responsibilities, authorities and governance check; DTOs with safe fields;
  audit events; regenerate `openapi.app.json`.
- Acceptance: OpenAPI drift check passes; every write route requires the new
  permissions and human-only where stated; agent tokens denied human-only
  routes; audit events emitted with organization and actor context; existing
  agent and membership route snapshots unchanged.

**O21 — Add workforce, positions and governance UI**
- Labels: `enhancement`, `area:workforce`, `area:governance`, `system:ui`; deps: O20.
- Scope: Workforce directory and member profile (engagements, contacts,
  login link), AI workforce list and detail (definition, status, capabilities,
  service binding, lifecycle actions), Positions and reporting chart,
  assignments and vacancy, Governance view for organizational roles,
  responsibilities, authorities and assignments, with effective-date controls
  and clear distinction from application permission management.
- Acceptance: UI tests and accessibility checks pass; organizational role
  screens show no permission toggles; agent screens separate workforce status
  from service identity; conflict and validation errors displayed; existing
  Organizations pages unchanged.

**O22 — Add workforce and governance history, tenant-isolation and authority-separation tests**
- Labels: `enhancement`, `area:workforce`, `area:governance`, `area:security`; deps: O17, O19, O20.
- Scope: focused suite for effective-dated reconstruction at arbitrary dates,
  cross-organization rejection in commands and queries, authority/AI boundary
  matrix, permission matrix, audit mandatory-write behavior, migration/backup/
  restore of `workforce.db`.
- Acceptance: suite passes in CI; at-date reconstruction tests include
  transfers and manager changes mid-period; negative authorization tests exist
  for every new route; random-command property tests keep assignment and
  closure invariants; restore verification detects injected orphan logical IDs.

### M15: Organization templates

**O23 — Add versioned OrganizationTemplate schema and content entities**
- Labels: `enhancement`, `area:organization`, `area:data`; deps: O5, O15, O18.
- Scope: template header, versions, all content tables from section 6.4,
  adoption, instantiation and proposal tables; constraints, same-version FKs,
  indexes, immutable published version enforcement in persistence.
- Acceptance: schema tests cover same-version FK rejection, immutable published
  version rejection and unique keys; unpublishing/deleting draft content works;
  published version content hash verifies; no live reference from instantiated
  rows to template tables.

**O24 — Add template authoring, validation and immutable publish services**
- Labels: `enhancement`, `area:organization`, `system:host`; deps: O23.
- Scope: create template/version, edit draft content through relational
  commands, validate (acyclic units and reporting, authority code resolution,
  workflow keys, counts), publish with content hash; platform template read
  scope.
- Acceptance: publish rejects cycles, missing references and invalid counts
  with field-level errors; published version cannot be edited; new draft
  starts from a published version with version number increment; validation
  errors never partially write; all authoring/publish commands require
  `organization.template.manage`.

**O25 — Implement template instantiation with provenance and compensation**
- Labels: `enhancement`, `area:organization`, `area:workforce`, `system:host`; deps: O24 (and O16/O18 for target services).
- Scope: preview and apply; create units in depth order, responsibilities,
  organizational roles, job definitions/versions and positions with source
  provenance; no people, agents, assignments or service identities created;
  conflicts reported before apply; per-step saga record with compensation.
- Acceptance: instantiation of a template with units/positions/roles creates
  real rows with provenance and exact structure; rerun is rejected/idempotent
  per issue policy and creates no duplicates; failure mid-way compensates or
  records resumable state without partial silent success; workforce requirements
  create staffing needs only; preview lists every planned and conflicting row.

**O26 — Add template adoption, update proposals and controlled apply**
- Labels: `enhancement`, `area:organization`, `area:governance`, `system:host`; deps: O25.
- Scope: adopt pinned version, create proposal from adopted version to newer
  version, preview structured diff (added/changed/removed elements), approve and
  apply through domain services; stale detection; no automatic mutation of
  existing rows on template publish.
- Acceptance: publishing a new version changes zero organization rows; proposal
  preview reports exact diff; apply updates only through versioned/history
  operations and adds history rows; removing an element from the template never
  auto-archives existing organization data; stale proposal requires
  re-preview; approved proposal apply is audited and resumable.

**O27 — Expose template API, UI and export-ready version format**
- Labels: `enhancement`, `area:organization`, `system:host`, `system:ui`; deps: O26.
- Scope: additive template routes from section 14.1, Templates UI (browse,
  author basics, adopt, preview/apply update), and canonical export/import JSON
  document for a pinned version verified by `content_hash` (no marketplace
  backend).
- Acceptance: OpenAPI drift check passes; permission checks and org scoping
  tested; UI preview shows diff before apply with confirmation; exported
  version re-imports to an identical validation result and hash; existing
  workflow package behavior unchanged.

### M16: HR domain (future)

**O28 — [spike] Design CronusFlow.HR module boundary, sensitivity model and retention**
- Labels: `spike`, `documentation`, `area:hr`, `priority:later`, `system:docs`; deps: O17, O19.
- Scope: refine section 11 into an approved HR module design: module/solution
  boundary, separate `hr.db`, permission model distinct from organization admin,
  self-access, reason-for-access, audit requirements with organization-scoped
  indexing, retention/legal hold, backup/purge/reset behavior, AI exclusion.
- Acceptance: design record with independent review; explicit list of sensitive
  entities and access rules; open privacy questions recorded; no implementation.

**O29 — [spike] Design performance review context snapshot contract**
- Labels: `spike`, `documentation`, `area:hr`, `priority:later`, `system:docs`; deps: O28.
- Scope: specify `review_context_snapshots`, `review_context_segments` and
  `review_participants` records, the Workforce/Organization query contracts they
  depend on, capture/immutability rules, and how mid-period transfers,
  manager changes and agent managers are represented.
- Acceptance: design record maps every snapshot field to an existing source
  entity or query contract; scenario walkthroughs (promotion, transfer, manager
  change, vacancy) show exact captured context; reviewer and reviewee access
  paths reviewed; no implementation.

**O30 — [future] Define HR capability data-model slices after boundary approval**
- Labels: `spike`, `documentation`, `area:hr`, `priority:later`, `system:docs`; deps: O28.
- Scope: break the remaining HR capabilities (recruitment, onboarding, job
  changes/promotions/transfers, goals and reviews, feedback, training and
  qualifications, compensation-related records, disciplinary, offboarding) into
  separate, right-sized implementation issues with dependencies, each in its
  own `hr.db` slice; prioritize none automatically.
- Acceptance: one issue per capability slice with scope, dependencies and
  acceptance criteria; no enormous single implementation issue; issues remain
  unactivated; privacy/access rules from O28 referenced by every slice.

## 18. Review checklist and approval decisions

### 18.1 Independent review checklist (completed; reviewed at #1217 and confirmed at #1218)

- Relational normalization: every domain concept in explicit tables; JSON only
  where bounded and non-domain-critical.
- Domain boundaries: no circular module dependencies; EF-free contracts;
  host holds no business rules; cross-module logical references validated.
- Maintainability: consistent repository and read-model pattern; migrations per
  module; verification gates.
- Security and tenant isolation: organization-scoped `DataScope`, composite
  FKs, fail-closed guards, audit with organization ID, permissions unchanged
  except additive catalog entries.
- Workforce identity separation: authentication, workforce identity, structure,
  governance and HR distinct; no login required for members; agent definition,
  instance and service identity distinct.
- Historical data: effective dating on units, assignments, roles, reporting;
  history preserved on archival/end; review snapshots by contract.
- Future HR extensibility: separate module/database/permissions; stable
  Workforce/Organization contracts; snapshot context.
- Compatibility with `CronusFlow.Data`: module-owned DbContext and migrations,
  no generic repository, no cross-database transactions, backup/restore
  registration, provider-compatible schema.

### 18.2 Decisions resolved at #1218

All design decisions D-OWG-1 to D-OWG-14 and the review checklist in 18.1 were
accepted at #1218. The open points left for approval are resolved:

| Id | Decision | Outcome |
| --- | --- | --- |
| R1 | Legacy-user-to-member backfill entry point | CLI command only, with preview and explicit confirmation; no product UI in M14 (O14). |
| R2 | Template adoption multiplicity | One active adoption per organization and template; multiple different templates may be adopted (O26). |
| R3 | Unit archival with open positions | No implicit reassignment. Positions must be moved or closed first; the host pre-check rejects archival with a conflict (O6). |
| R4 | Audit organization-ID projection | Delivered in M13 with O8, before M14 workforce and governance audit events; existing audit metadata keys stay compatible. |
| R5 | Milestone and label names | Approved as created: milestones M13-M16 and labels `area:organization`, `area:workforce`, `area:governance`, `area:hr`, `area:data`, `area:security` (section 17). |

## 19. Approval record (#1218)

- **Approved:** 2026-12-29 at issue #1218, against `main` at `19c4d415`.
  The design record was written at `230d1e8a`.
- **Design accepted:** the architecture record
  `docs/design/organization-workforce-governance.md`, with decisions D-OWG-1 to
  D-OWG-14 and resolved decisions R1-R5 above.
- **Independent review:** completed at #1217 in two passes. First-pass findings
  were fixed and the second pass reported "No blocking finding remains in the
  design itself"; the last archival-bullet wording was corrected before merge.
  The review verified repository facts against `SecurityStore.Rbac*.cs`,
  `AgentTokenRules`, `AuditStore.cs` and `ProjectStore.cs`, and confirmed the
  docs checks (`scripts/check_docs_links.py`, 14 docs unit tests) passed.
- **Module boundaries confirmed:**
  - `CronusFlow.Organization` owns organization records, units, organizational
    roles, responsibilities, approval authorities, role assignments and
    templates; persistence in `organization.db` through
    `CronusFlow.Organization.Data`.
  - `CronusFlow.Workforce` owns human workforce members, AI agent workforce
    records, job definitions, positions, assignments and reporting;
    persistence in `workforce.db` through `CronusFlow.Workforce.Data`.
  - Future `CronusFlow.HR` owns HR process records in `hr.db` and depends on
    Organization and Workforce contracts; it is not implemented by M13-M15.
  - The existing security store and RBAC catalog stay the only owners of
    authentication and application permissions; `app.db` and `runs.db` keep
    their current schema ownership. Cross-module references are logical IDs;
    the host orchestrates cross-module checks through ports and services.
- **Backlog:** follow-up issues O2-O30 are filed as #1219-#1247 and mapped to
  milestones M13-M16 in section 17. Issues remain unactivated; implementation
  starts separately per issue. Issue #1208 is superseded by this approved
  design and backlog and is closed with this approval record.
- **Not implemented:** no schema, code, API, UI or migration work is included in
  this approval.
