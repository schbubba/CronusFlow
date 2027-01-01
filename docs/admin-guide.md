# Administrator guide: organizations, members and roles

This guide is for organization Owners and Administrators who manage people,
projects and workflow access. It covers the current organization and project
features. Installation-level settings (host, TLS, backups, audit, API tokens,
devices) belong to the installation owner; see the
[operator guide](operator-guide.md).

Status: current flows checked against the source tree, API contract and UI
routes on 2026-12-29. Features that are API-only or not yet built are marked.

## Roles and permissions

CronusFlow has five built-in roles at both organization and project scope. An
organization role applies to every project in that organization; a project
role adds permissions on one project. Grants are additive and there are no
explicit deny grants. The host enforces permissions, not role names.

| Role | Main abilities |
|---|---|
| **Owner** | Every organization and project permission, including organization removal and ownership transfer. Each organization and each project keeps at least one Owner. |
| **Administrator** | Every organization and project permission except `organization.ownership.transfer` and `organization.remove`. |
| **Manager** | Organization read and member read; create and manage projects, archive/restore, project members, export, connection management; workflow read/write/execute; artifact read/write; approval review. |
| **Contributor** | Organization read; project read/export; connection read; workflow read/execute; artifact read/write; manage own connection. |
| **Viewer** | Organization read and member read; project read and member read; workflow read; artifact read; connection read. |

Installation permissions (`installation.read`, `installation.manage`,
`auth.manage`, `audit.read`, `audit.export`, `audit.manage`) belong only to the
installation owner. No organization or project role grants them.

Credentials narrow what a role allows: a service identity or API token can
only do what its role allows and what its token scopes allow. The full matrix is
in [Organization-aware roles and RBAC](design/organization-rbac.md).

## Organizations

Open **Organizations** in the navigation.

- **Create:** any active human user with an unbound session can create an
  organization in **Create organization** and becomes its first Owner. The new
  organization becomes the active organization. Service identities and
  organization-bound tokens cannot create organizations.
- **Switch:** use the **Organization** selector in the header, or the
  organizations page. Switching to a disabled organization returns 409; a
  removed organization is not visible.
- **Profile:** Owners and Administrators can update the name and description.
- **Structure permissions:** the built-in roles all receive
  `organization.structure.read`. Only Owners and Administrators receive the
  human-only `organization.structure.manage` permission. Route policies for the
  planned organization unit and relationship routes are registered now; the
  handlers arrive in a later slice. Service identities and agents are denied on
  human-only routes. Organization module repository calls require an active
  organization-scoped data scope that matches the requested organization, and
  missing or mismatched scopes fail closed.
- **Hierarchy:** an organization can have one optional parent
  organization. Every organization starts as a root. Members with
  `organization.read` in any built-in role see only the direct parent and
  direct child `organizationId`, `name` and `status` summaries; the link grants
  no roles, membership or data access. Owners and Administrators with
  `organization.update` on both active organizations can set or move a parent
  with `PUT /api/organizations/{organizationId}/parent` using an unbound human
  session. Clearing a parent with
  `DELETE /api/organizations/{organizationId}/parent` needs
  `organization.update` on the child and works while the parent is disabled or
  removed. `org_local` cannot have a parent, self-parent and cycles are refused,
  and a root-to-leaf path can contain at most 8 organizations. Service
  identities and agents cannot change the hierarchy. Setting or moving a parent
  also refuses organization-bound credentials because they cannot satisfy the
  two-organization check; clearing a parent allows a human credential bound to
  the child with `organization.update`. Clearing a root is an idempotent 200 and
  does not write an audit event. The **Hierarchy** section on the Organizations
  page shows the direct parent summary and direct child rows with only name,
  status and organization ID. Members with `organization.update` can set,
  change or clear a parent from visible organizations; unavailable choices
  are disabled with a reason, and a disabled organization can still clear its
  parent. A child row has a **Manage** action only when the child is in your
  visible organization list. The organizations list and the header
  organization selector group visible organizations by parent link without
  adding hidden organizations or changing active-organization switching.
- **Registry and reconciliation:** `organization.db` holds the canonical
  organization profile with the same IDs as the security store. Display name
  and description   can be edited in the registry and sync back to the security
  store; ownership, status, lifecycle and permissions stay security-owned.
  When both stores change the same profile before sync completes, the newer
  timestamp wins and a stale pending edit cannot revert a newer rename; status
  changes always follow the security store. Creating, renaming, disabling,
  enabling, removing or rolling back an organization queues a sync outbox
  notification and dispatches it asynchronously on the host loop. Processed
  outbox rows prune after seven days in bounded batches. Run
  `CronusFlow.App verify organization --data <data> [--json]` to report missing
  or extra rows, field mismatch and pending sync items with attempt and
  last-error details; the command exits non-zero on drift. Startup logs drift
  without blocking, preserves a newer registry profile when a pending profile
  item cannot be dispatched, and a missing or unavailable `organization.db`
  does not fail security operations.
- **Lifecycle states:** `active`, `disabled` and `removed`.
  - Disabling blocks access to the organization's projects and work resources,
    fails authentication for credentials bound to it and revokes its service
    tokens. Members with read or management permissions can still read the
    organization and re-enable it. Disabling does not disable children, but a
    disabled parent cannot receive a new or moved child until re-enabled.
  - Removing is a soft removal. Projects, runs, artifacts, memberships and role
    assignments stay stored for recovery and audit, but the organization is
    hidden (404 by direct ID) and cannot change state. Removal revokes pending
    invitations, service identities and service tokens and purges the
    organization's business operations rows in one transaction. Only an Owner
    can remove an organization; `org_local` cannot be removed. Removal returns
    409 while any direct child with status other than `removed` exists; move or
    remove the children first. The refusal changes nothing. Hierarchy changes
    write an `organization.parent.changed` audit event and roll back if the
    audit write fails.

## Onboarding checklist and recovery

When the selected organization is active, the **Organizations** page shows an
**Organization setup** checklist. Each step uses live data and links to the
related section, Settings or Workflows. The checklist tracks the profile
description, another member or pending invitation, member or service identity
roles, host readiness, and whether a project or workflow run exists. Dismissal
is stored in the browser for that organization only. A disabled organization
hides the checklist.

Destructive lifecycle actions (disable, enable, remove) and ownership transfer
show a confirmation dialog with the consequences and a cancel action. Leave
organization also requires confirmation. Error notices give a recovery hint
to check the current state and retry. Failed form saves keep your entries and
failed organization switches keep the previous active organization.

## Members, users and invitations

The **Organizations** page manages membership for the active organization.

- **Create a user:** Owners and Administrators can create an additional local
  user with a login name and password of 12 or more characters. A user account
  is installation-wide but gains access through organization membership.
- **Invite:** invite an existing local user by login name or user id and choose
  one or more organization roles. The invited user sees pending invitations in
  the organizations page and can accept or reject them; the organization can
  revoke a pending invitation. Accepting grants the roles at once.
- **Change roles or remove a member:** Owners and Administrators manage member
  roles and removal. The host refuses a change that would leave an organization
  without an Owner.
- **Transfer organization ownership:** only an Owner can transfer ownership to
  another active member. The transfer is audited.
- **Leave an organization:** a non-owner member can leave from the profile card
  after confirmation. The member must transfer owned projects first, and the
  organization Owner must transfer organization ownership before leaving. The
  route is `POST /api/organizations/{organizationId}/leave`; it returns `409`
  while ownership transfer is needed and `204` after the member leaves. Leaving
  revokes the member's roles in that organization only and writes a member
  removal audit event. An administrator must invite the user again to return.
- **Pending invitations:** an invitation stays pending until accepted,
  rejected, revoked by the organization, or the organization is removed.
  Pending invitations for a disabled organization stay hidden until it is
  enabled again.

A credential bound to one organization sees and responds to invitations only
for that organization; it cannot switch organizations or create organizations.

## Projects and project access

Open **Projects** to create and manage projects. Every project belongs to one
organization.

- Owners, Administrators and Managers can create projects. Any project member
  can open it.
- The project page has an overview, files/uploads, runs, approval queue,
  milestones, deliverables with target dates, artifact versions and export.
- Manage **project members and roles** on the project (Owners, Administrators
  and Managers can manage project members). Project roles add permissions on
  that one project on top of organization roles.
- Owners and Administrators can transfer project ownership to another member.
  A project keeps at least one Owner.
- **Archive and restore** a project. An archived project cannot start runs until
  it is restored. There is no hard-delete route.
- **Uploads** attach files as artifact references for run inputs. Uploads are
  limited to 25 MiB with an extension allowlist and content check.
- **Project connection grants and defaults:** grant a user's connection to the
  project and choose a default provider for a service kind. Project grants are
  managed by project members with the right permission; secrets stay in the
  runtime vault.
- **Project milestones and deliverable targets:** the project page owns
  minimal milestone records and deliverable target dates in `runs.db`. Both are
  optional date-only (`YYYY-MM-DD`) all-day records with an explicit IANA time
  zone; a missing zone stores the organization default at write time (or UTC
  when none exists), and the stored zone does not move when that default later
  changes. Real dates must be between 1900-01-01 and 2100-12-31. Each project
  holds at most 500 milestones and 500 deliverable targets. Milestones are open,
  completed or cancelled; completed and cancelled are terminal. A deliverable
  target attaches to one declared final output of an exact visible published
  workflow version and can be set before the first run; no artifact is needed
  and one target exists per output. The derived deliverables view still shows
  what artifact exists, if any. Writes need `project.update`, an
  `Idempotency-Key` and `If-Match`; archived projects stay readable with writes
  refused. Writes record safe project audit metadata without milestone titles or
  descriptions. Calendar overlay use is read-only and added separately; these
  dates are not stored in `calendar.db`, and no reminder or notification is
  sent.
- **Project backup and restore** are CLI operators' tools, not a UI action:
  `CronusFlow.App project backup` and `project restore`. Backups include project
  milestones and deliverable targets; operational idempotency rows are excluded
  and cleared on overwrite restore. See the
  [operator guide](operator-guide.md#backups-and-restore).

## Workflow builder and organization packages

Open **Workflow builder** from **Workflows > New workflow**, or copy a visible
package into a draft.

- Drafts and published packages belong to the active organization. The builder
  lists only the active organization's drafts; another organization's draft or
  package returns 404.
- Owners, Administrators and Managers can create, save, delete, import and
  publish drafts (`workflow.write`). A read-only session can browse, validate
  and export saved drafts and can start a draft test run when it has project
  workflow execute permission.
- A published organization package is immutable at
  `<data>/workflows/<organizationId>/<id>-v<version>/`. Publishing an existing
  id@version, an existing package directory or an installation package id
  returns 409 Conflict. Change the version and publish again.
- Installation packages under the host `--workflows` directory are shared with
  every active organization and are read-only in the catalog. To make a legacy
  builder-published package organization-owned, stop the host, move its package
  directory into `<data>/workflows/<organizationId>/` and start the host.
- Existing runs and projects keep their package snapshots. New runs can select
  any published version visible in the active organization.

The full authoring guide is in [Workflow builder](workflow-builder.md); package
format is in [Declarative workflow packages](design/declarative-workflows.md).

## Agents

Owners and Administrators manage organization agents in the **Organizations**
page **Agents** section (`organization.agents.read` and
`organization.agents.manage`). An agent links one to one to a service identity
and stores a declarative profile with immutable Markdown instruction revisions
and SHA-256 hashes.

- Create, update, rotate token, disable, enable and revoke agents. There is no
  hard delete.
- Agent tokens carry only `read` and `agent` scopes and act only in the bound
  organization. Project roles decide what the agent may read or execute.
- Agents can read project data and artifacts and execute workflows when they
  have `workflow.execute`; they can start runs, create and cancel batches and
  start draft tests. They cannot approve, export, create or change projects or
  uploads, manage the installation or directly write artifacts.
- Approval decisions are human-only. The host does not run an autonomous agent
  loop; agent instructions are stored text and are never executed or added to
  step prompts.
- Run detail records the agent id, display-name snapshot, instruction revision
  and instruction SHA-256 when an agent token starts the run. A historical
  instruction revision is available from the run detail, with an unavailable
  state after an owner reset.

See [Declarative agents](design/declarative-agents.md).

## Service identities

Organization-owned service identities are non-human principals with a token
prefixed `sf_svc_...`. Owners and Administrators manage them in the
**Organizations** page or through the host API.

- **Create** with `POST /api/organizations/{organizationId}/service-identities`
  and a body such as `{"name":"workflow-runner","roles":["manager"],"scopes":["read","run"],"expiresInDays":90}`.
- **Organizations page:** Owners and Administrators manage service identities in
  the **Service identities** section (`organization.service_identities.read` and
  `organization.service_identities.manage`). The card lists identities, creates
  one with organization roles, token scopes and expiry, edits name and
  description, updates organization roles, assigns or removes project roles,
  rotates a token and revokes the identity after confirmation. A new or rotated
  token is shown once; **Dismiss token** removes it from the page. Agent-linked
  identities are read-only here and link to the Agents section.
- **Scopes:** service identities support only `read`, `run` and `approve` (default
  `read run`). They cannot receive `admin` or audit scopes and cannot use
  human-only routes such as token management, pairing, preferences,
  organization lifecycle, invitations, membership management, ownership
  transfer or service-identity management.
- **Roles:** assign organization roles and project roles. Use `manager` when the
  identity must create projects and run workflows; use `viewer` plus a project
  role for existing projects only.
- **Rotate** with `POST /api/organizations/{organizationId}/service-identities/{serviceIdentityId}/rotate`.
  The response returns the new token once and revokes the previous token.
- **Revoke** with `DELETE /api/organizations/{organizationId}/service-identities/{serviceIdentityId}`
  or from the Organizations page; authentication fails on the next host request.
  Revoked identities cannot be changed or re-enabled. Tokens expire (default 90
  days).
- A run started by a service token records the delegating human separately from
  the service identity. Agents link to a service identity for their tokens.

The [MCP gateway setup](install-and-upgrade.md#optional-mcp-gateway) has a
worked service-identity example for automation.

## Operations and business data

Open **Operations** for the active organization to work with:

- operations and their versioned definitions, typed records, links and timeline;
- work items, queues, assignments, dependencies and decisions;
- commitments, risk and breach views, calendars, resources and reservations;
- rules and triggers with retries and visible failures;
- integration connections, inbound endpoints, action outbox and exceptions;
- saved views, bounded JSON/CSV exports and summary reports.

Organization time zone and calendars affect rules and commitments. Organization
removal purges its operations rows; `--reset-owner` clears all operations data
and keeps project and run data. See the
[Business operations layer design](design/business-operations-layer.md).

## Document reports

Document reports are versioned XLSX, DOCX and PDF outputs generated from
published definitions and templates. They are separate from the existing
project Markdown export and Operations JSON/CSV exports, which keep their
current behavior.

- **Permissions:** `reporting.read` lets a member view definitions, templates,
generation history, lineage and downloads. `reporting.generate` lets a human
member preview and generate reports in the scope they can access.
`reporting.manage` lets Owners and Administrators publish/archive templates and
definitions and manage organization branding. Agent tokens and service
identities cannot manage or generate reports; agents with the `read` scope can
read reporting data only where their role allows. Cross-organization and
cross-project resources return 404.
- **Organization reports:** open **Reports** (`/reporting`) to manage
  organization-scoped definitions, templates, branding and generation history.
  **Operations > Reports** links to this page when the member can read reports.
  Organization report outputs are organization-owned documents, not project
  artifacts, and stay protected by reporting permissions.
- **Project reports:** a project's **Reports** section
  (`/projects/{projectId}#project-reports`) lists published project definitions
  and lets members preview and generate reports. A project can pin an allowed
  published organization template; otherwise it uses the published default
  template. Project deliverables link to the same section.
- **Publish a template or definition:** in **Reports**, create a template draft
  (page settings, typography, header/footer, allowed blocks and optional
  validated logo asset), save it and **Publish** it. Then create a report
  definition draft with a scope (organization or project), formats, bindings to
  allowlisted data providers and sections, pin a published template version and
  **Publish** the definition. Published versions are immutable and archived
  instead of edited in place; create a new version for changes. Existing
  generations keep reporting the old versions.
- **Generate and download:** preview evaluates a definition against current
  data with bounded rows and redacted sensitive columns. Generate creates a
  durable job; generation history shows state, trigger source, recorded human
  reporting authority, renderer version, output version, lineage, snapshot
  retention and safe errors, and a completed version can be downloaded. Refresh
  captures current data as a new version linked to the previous generated
  document; Regenerate uses the stored snapshot and reuses a matching output
  version. Report-generated project artifacts remain subject to optional
  artifact review; existing QA/export gates exclude report-generated rows.
- **Trigger history and local delivery:** **Reports** has a Trigger history view
  (organization scope) and each project Reports section has its own trigger
  history. It lists Operations-rule and workflow-step report triggers with their
  source link, pinned report/template/format, recorded human authority, trigger
  time, generation state, attempts, safe error codes, snapshot retention and
  local authenticated download link when the output is ready. Trigger JSON and
  UI views never include request parameters, rows, secrets or document bytes.
  Trigger configuration stays in the Operations rule editor or workflow
  package; Reporting is read-only for trigger configuration.
- **Cancellation:** an active human with `reporting.generate` on the relevant
  organization, project or report scope can cancel a queued or running report,
  including a triggered report created under another human authority. Choose a
  bounded cancellation reason; the audit event records the actor and reason.
  Completed, failed and cancelled jobs are terminal and are returned unchanged,
  so completed reports and retention rules are preserved. If the original
  reporting authority loses access, another authorized human can still view and
  manage the job.
- **Limits and retention:** report tables are capped at 1,000 rows per binding
  by default (5,000 maximum) with a visible truncation note and warning code.
  Input snapshots are bounded, stored in `reporting.db` and expire after 30
  days. PDF rendering uses the bundled Chromium headless shell and a 768 MB
  worker cap. Trigger history shows local delivery only; external email,
  webhook, chat or signed-URL delivery is not added in this release. There is
  no tenant cleanup or purge control in Reporting; global snapshot cleanup is
  host-operator-only background work and CLI.
- **Backup and restore:** Reporting data is part of the encrypted full-instance
  backup: `reporting.db` and the organization document tree (`organizations/`)
  are included along with project artifacts under `projects/`. The partial
  Settings host backup does not cover Reporting data. Snapshot cleanup is
  host-operator-only: the host reporting loop runs bounded automatic cleanup
  once per 24 hours, and the operator CLI remains available. No tenant cleanup
  or global purge is exposed in organization APIs or UI until
  organization-specific deletion is separately designed; see
  the
  [operator guide](operator-guide.md#document-reporting-backup-restore-and-cleanup).

## Read-only database connections and saved queries

- **Supported engines:** `databases.db` stores organization-scoped connection
  metadata, saved-query identities and immutable saved-query versions with
  versioned constraints/triggers. Passwords live only in the runtime vault; API
  responses and the `/api/organizations/{organizationId}/databases` routes expose
  only set/missing/unavailable state. The SQLite adapter opens sources with
  `Mode=ReadOnly`, `query_only=ON` and a mandatory authorizer that enforces the
  relation and function allowlist on every prepared statement. The PostgreSQL
  and SQL Server adapters are optional read-only network adapters that fail
  closed until the host operator configures an approved target and the user
  stores a vault password. Saved queries run only through the host query runner
  from immutable published versions. Verify, schema discovery and the
  human-only test preview are available for SQLite, PostgreSQL and SQL Server.
  There is no `/databases` UI and no generic SQL execution route.
- **Limits:** test previews return at most 100 rows and 256 KiB, workflow
  output is capped at 1,000 rows and 1 MiB, and a query version's timeout is at
  most 30 seconds. Text cells longer than 20,000 characters, byte or row cap
  overflow, cancellation and timeouts fail with safe error codes. Schema
  discovery returns only allowlisted relation metadata, bounded to 100
  relations, 500 columns and 100 KiB. Test previews store no result rows and
  audit records only safe counts, ids, version, use, duration and error codes —
  never SQL text, parameter values, row values or source paths.
- **Operator policy:** the host operator selects approved targets and egress
  rules with `CRONUSFLOW_DATABASE_POLICY` JSON (`sqliteTargets`: `targetId`,
  `organizationId`, `rootPath`; `networkTargets`: `engine`, `host`, `port`,
  `allowedAddresses`, optional `allowPrivateNetwork` and
  `allowedPrivateCidrs`). Organization users can choose only approved targets,
  and path/egress policy rejects traversal, symlinks, internal databases and
  blocked or mapped addresses. SQL policy rejects multi-statement SQL, DML/DDL
  and function/relation/parameter-shape violations before any adapter call.
  For SQLite, give the host a stable readable database file inside the
  approved target root (or a quiescent copy when a live source uses WAL mode);
  set root and file permissions so the host process can read but not write
  them. CronusFlow never creates a SQLite file, WAL or SHM file. For network
  engines, the target entry selects `postgresql` or `sqlserver`, the host and
  port, `allowedAddresses`, and optional documented private-network settings.
  Each connection resolves, validates and pins one approved destination address
  onto every new connection while TLS certificate validation still uses
  `tlsServerName` or `host`; DNS is revalidated before each verify, discover and
  execute. Loopback, link-local, metadata, multicast, reserved and mapped
  addresses are rejected; private ranges require explicit operator policy.
  TLS is mandatory for both network engines with no plaintext or
  trust-all-certificates fallback. SQL Server is TCP only; integrated
  authentication, named pipes, shared memory, LocalDB and arbitrary connection
  strings are not supported.
- **PostgreSQL setup:** Use a server certificate trusted by the host OS and
  valid for the configured `tlsServerName` (or `host`). Give the login only
  `CONNECT`, schema `USAGE` and `SELECT` on allowlisted ordinary tables, and
  make the role read-only, for example:

  ```sql
  CREATE ROLE cronusflow_reader LOGIN PASSWORD '...';
  GRANT CONNECT ON DATABASE analytics TO cronusflow_reader;
  GRANT USAGE ON SCHEMA public TO cronusflow_reader;
  GRANT SELECT ON TABLE public.items TO cronusflow_reader;
  ALTER ROLE cronusflow_reader SET default_transaction_read_only = on;
  ```

  The adapter also sets `default_transaction_read_only=on` and
  `search_path=pg_catalog`, starts a read-only transaction, validates SQL with
  PgSqlParser 2.1.0 (libpg_query) and rewrites
  canonical `:name` placeholders to bound native parameters. Only ordinary and
  partitioned tables (`pg_class.relkind` `r` or `p`) in allowlisted schemas and
  relations execute; views, materialized views and other relation kinds are
  rejected fail-closed at execution by a catalog check. Configure the target
  with engine `postgresql` and the saved-query connection with schema-qualified
  allowed schemas/relations such as `public` and `public.items`.
- **SQL Server setup:** Use a server certificate trusted by the host OS and
  valid for the configured `tlsServerName` (or `host`); the adapter requires
  encryption, validates the certificate and never sets
  `TrustServerCertificate=true`. Give the login only `SELECT` on allowlisted
  ordinary tables and no write, DDL or `EXECUTE` grants, for example:

  ```sql
  CREATE LOGIN cronusflow_reader WITH PASSWORD = '...';
  USE [analytics];
  CREATE USER cronusflow_reader FOR LOGIN cronusflow_reader;
  GRANT SELECT ON OBJECT::dbo.items TO cronusflow_reader;
  ```

  The adapter sets `ApplicationIntent=ReadOnly`, but that setting is advisory:
  the login itself must be read-only. Only ordinary user tables
  (`sys.objects.type = 'U'`) in allowlisted schemas and relations execute; views
  are rejected fail-closed at execution by a catalog check even when allowlisted.
  Use the real schema name such as `dbo` in configuration and saved queries.
  Configure the target with engine `sqlserver`; no Windows integrated auth,
  named pipes, shared memory, LocalDB or instance-name syntax is supported.
  Production SQL Server licensing is a customer cost; Express and Developer
  editions are not production-equivalent. Local integration tests passed on
  2026-12-28 against PostgreSQL 16.16 and SQL Server 2022 containers with
  trusted TLS; live external SQL Server and PostgreSQL verification is external
  evidence and is not claimed.
- **Workflow step:** packages can use `database.query@1.0.0` with literal
  `connectionId`, `queryId`, optional `queryVersion` (1 to 1,000,000) and
  optional `rowLimit` (1 to 1,000), plus a `parameters` object of scalar
  values. Packages cannot supply SQL, hosts, connection strings or secrets;
  unknown config or input names fail validation. Example:

  ```yaml
  - id: saved-query
    uses: database.query@1.0.0
    description: Read approved workflow data.
    config:
      connectionId: dbc_items
      queryId: dbq_items
      queryVersion: "1"
      rowLimit: "100"
    inputs:
      - name: parameters
        model: models/query-parameters.yaml
        from: inputs.parameters
    outputs:
      - name: result
        model: models/query-result.yaml
  ```

- **Reporting providers:** active saved queries with published versions and
  `allowedUses` including `reporting`, on an active connection, appear in the
  organization or project reporting catalog as `database.<queryId>` only when
  the caller has the existing reporting checks plus organization
  `databases.execute` and matching organization/project scope. Catalog metadata
  exposes declared labels, field types and sensitivities, parameter metadata,
  query version and descriptor hash; it never exposes SQL, connection hosts or
  paths, raw schema or secrets. Report definitions bind the provider id and
  declared fields/parameters, and publication pins `queryVersion` and
  `descriptorHash`. Published queries cannot change descriptors in place; a new
  query version requires a compatible definition version. Preview and
  generation resolve the pinned provider with the active human initiating
  identity, recheck permissions, run through the bounded database query runner
  with reporting limits/caps, exclude restricted and ungranted confidential
  fields, and record safe audit and source references without row values,
  parameters, SQL or credentials. Database-backed previews are bounded and
  redact sensitive columns like other report providers; a query or connection
  disabled, archived or moved to a different project fails closed.

  The step runs only through the host query runner with `workflow` use; the
  saved query must be published, allow `workflow` use and declare only
  `public` or `internal` columns. A service identity run uses only that
  service identity's `databases.execute` organization permission and project
  `workflow.execute` permission; a human initiator is provenance only and is
  not a fallback. Human runs require an active human with the same permissions.
  Agent-initiated runs are denied. Permissions and scope are rechecked on every
  attempt, and a retry re-executes the pinned version and parameters with its
  own audit record. Results in the `result` output contain query id, version,
  connection id, descriptor hash, declared column metadata, bounded typed rows,
  row count, truncation, byte count and safe duration. Truncation is reported
  and never silent; workflow results are capped at 1,000 rows and 1 MiB, and
  confidential or restricted columns fail closed. Step outputs are stored in
  `runs.db` and visible to run readers, so expose only approved public/internal
  data; `databases.db` stores no result rows. Audit records only safe ids,
  counts, actor class, outcome, duration and error code — never SQL text,
  parameter values or row values. PostgreSQL and SQL Server saved queries use
  the same runner and policy through their network adapters.
- **Permissions and lifecycle:** all database routes are human-only and
  organization-scoped. Owners and administrators have `databases.read`,
  `databases.manage` and   `databases.execute`; managers and contributors have
  read and execute; viewers have no database permission. `databases.execute`
  remains an internal
  check with no public execution route. Writes require `Idempotency-Key` and
  versioned edits require `If-Match`; published versions cannot be edited,
  deleted or retargeted (database triggers and `412` conflicts). Organization
  removal deletes vault entries before rows; `--reset-owner` clears all database
  metadata. Full-instance backup includes `databases.db`; restore validates
  organization references and disables/unverifies restored connections, and
  older archives without `databases.db` restore with an empty store. Full-instance
  backups also include `organization.db` for the organization registry; older
  archives without it restore an empty current schema. Network
  adapter pools are keyed by organization, connection, config version, pinned
  target and secret fingerprint, capped at 5 connections per source with idle
  expiry; verify, schema discovery and execution share per-connection,
  per-organization network (4 concurrent) and host-wide (16 active) gates.
  Connection disable, delete or retarget cancel active gates and dispose pooled
  connections. Secret set, rotation or removal retire pool entries without
  cancelling in-flight queries: in-flight work keeps its current connection
  until completion or timeout, new queries use the new secret, and retired
  sources are disposed after their last active lease ends. Organization removal
  cancels the organization's gates and disposes all of its network adapter
  pools (including `SqlConnection.ClearPool` for the old connection string on
  SQL Server). Audit events use the `databases` category with ids, statuses and
  safe codes only.

## Email connections and credentials

- **Connections foundation:** organization email connection metadata, explicit
  per-project operation grants (`draft`, `send`, `inbound`) and durable
  idempotency records live in `email.db`. Connection secrets live only in the
  managed runtime vault; the API and `/email` page return only set/missing/
  unavailable state. Providers are disabled by default: local SMTP/IMAP needs an
  exact `CronusFlow:Email:LocalHosts` allowlist, and Gmail/Microsoft Graph need
  explicit enablement and client configuration. Inbound sender authentication
  also requires `CronusFlow:Email:TrustedRelayAuthServIds` and fails closed
  without trusted relay/From-domain-aligned evidence. Gmail send-only OAuth
  requires the connected `accountEmail` for a usable From identity.
- **Permissions:** all `/api/email` routes and the `/email` Connections page are
  human-only. Owners and administrators have `email.read`, `email.write`,
  `email.send` and `email.connections.manage`; managers have read, write and
  send; contributors have read and write; viewers have read. Service identities
  and agents cannot call these routes. Connection and secret management needs
  `email.connections.manage`, and writes require `Idempotency-Key` plus
  `If-Match` on versioned resources.
- **Lifecycle:** disabling keeps the connection metadata; revoking removes the
  vault secret before marking the row revoked. Removing an organization removes
  its email rows and vault entries. `--reset-owner` clears email data. Full
  instance backup includes `email.db`; restore validates organization and
  project references, disables and unverifies restored connections, and creates
  an empty store for older archives without `email.db`. Audit events use the
  `email` category and `credentials` category for secret changes, with ids,
  statuses and action codes only, never mailbox config, addresses or secrets.
  Drafts, approval, provider sends and inbound ingestion are not included in
  this foundation slice.

## Security and audit for administrators

- Every request acts for one human user or service identity. Host checks both
  role permissions and credential scopes. Resources outside the active
  organization return 404; a visible resource without permission returns 403.
- Security-relevant organization, membership and role changes write to the
  separate append-only audit trail (`audit.db`). The installation owner queries,
  exports, verifies and purges it; organization roles do not grant audit
  access.
- Service identity and agent tokens are secrets. Store them in a secret store,
  never in workflow packages, repositories or chat.
- There is no custom role editor, field-level permission or cross-organization
  sharing in this release.

## Not yet available in this release

The following planned work is not complete; do not rely on it yet:

- Full-instance backup scheduling and retention are configured through host
  configuration/environment variables, not the UI. Settings > Partial host
  backups remains a partial on-demand host backup. See
  [Full-instance backup and restore](install-and-upgrade.md#full-instance-backup-and-restore).
- Release signing hooks and a manual verified update-check CLI exist, but there
  is no production code-signing certificate, no background update check and no
  automatic install. A manual screen-reader accessibility walkthrough remains
  open.
- The optional PostgreSQL EF Core provider is an isolated provider assembly for
  host-owned configuration and portability verification, not a default host
  selection. SQLite remains the default; no hosted, multi-host, RLS or
  backup/restore support is claimed for PostgreSQL. Its opt-in tests require a
  local PostgreSQL server and were not run in the latest verification pass, so
  do not treat PostgreSQL persistence as verified yet.

For installation tasks, recovery and runbooks, see the
[operator guide](operator-guide.md). For support and severity definitions, see
[Support model](support.md).
