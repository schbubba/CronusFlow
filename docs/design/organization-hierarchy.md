# Organization hierarchy

Status: **approved design record (#1209); host slice implemented in #1210
(2026-12-29); UI slice implemented in #1211 (2026-12-29).** Written on
2026-12-29 against `main` at `e7a64c3` as the result of the #1209 research
spike. Issue #1210 implements the `organizations.parent_organization_id`
schema, index, store, API, RBAC, audit, rollback and restore validation
described here. Issue #1211 adds the Organizations page hierarchy section,
parent controls, visible-only organization grouping and accessibility coverage.

Research result at #1209: **organization hierarchy was not implemented on
`main`.** Unmerged local and remote branches named
`feature/project-hierarchy-*` and `feature/schema-v2-hierarchy` are project
series/season/episode work, not organization hierarchy.

Labels used below:

- **Existing**: present in the repository now, with the source named.
- **Proposed**: part of this design. Implemented in #1210 (host) and #1211 (UI).
- **Decision**: the recommended design choice for review. Approval and
  implementation still require explicit action.

Related documents: [target architecture](architecture.md),
[organization and RBAC](organization-rbac.md),
[workflow organization scoping](workflow-organization-scoping.md),
[StoryForge.Data shared database boundaries](storyforge-data-shared-databases.md),
[security audit](security-audit.md),
[administrator guide](../admin-guide.md),
[compatibility policy](../compatibility.md), and
[documentation index](../README.md).

Related research: [#1208 organizational units](https://github.com/schbubba/StoryForge/issues/1208).

## 1. Summary

**Goal:** allow an optional, explicit hierarchy between independent
organizations for grouping and navigation, without weakening the organization
as the tenant and security boundary.

**Decision in one sentence:** add one nullable `parent_organization_id` pointer
on `organizations`; treat the relationship as metadata only; do not inherit
roles, membership, ownership, credentials or data access; and keep organizational
units inside one tenant as the separate #1208 design.

### 1.1 Decisions at a glance

| Id | Area | Decision |
| --- | --- | --- |
| D-H1 | Model | Organizations form a forest of single-parent trees through nullable `organizations.parent_organization_id`. Existing organizations become roots. A path may contain at most 8 organizations. |
| D-H2 | Isolation | The hierarchy is metadata only. A parent organization gets no implicit read, write, administration, membership, role, ownership, credential or billing access to a child or descendant, except the limited direct parent/child id/name/status summaries in D-H4. Each organization remains its own tenant boundary. |
| D-H3 | Scope boundary | Organization hierarchy is between independent organizations. Organizational units inside one organization are the separate #1208 research item. Do not merge the two concepts or share one table. |
| D-H4 | Permissions | Reading organization hierarchy metadata uses `organization.read`, held by all five built-in roles (Owner, Administrator, Manager, Contributor and Viewer). Setting or moving a parent requires human-only `organization.update` (Owner or Administrator), on both the child and the proposed parent. Clearing a parent requires human-only `organization.update` on the child. Direct parent and direct child summaries (`organizationId`, `name`, `status`) are intentionally visible to all roles with `organization.read`; this accepted limited cross-organization metadata exposure excludes all other fields and data. |
| D-H5 | Invariants | One parent at most, no self-parent, no cycles, no parent for `org_local`, active child and parent for setting or moving, maximum 8 organizations per root-to-leaf path, and no sibling name uniqueness rule. |
| D-H6 | Lifecycle | Create always starts as a root. Disable and enable do not cascade. Remove is blocked with 409 while any non-removed direct child exists. Soft-removed rows keep history; hierarchy listings hide removed rows. |
| D-H7 | Persistence | Keep raw SQLite `app.db` per #1198. Add one nullable column and index through the existing additive `SecurityStore` startup check. Do not add an EF Core context for `app.db`. |
| D-H8 | Backup and restore | Full-instance backup format version 1 stays unchanged. New restore validation runs independently of module reference checks and rejects missing, self, cyclic, over-depth or invalid removed-parent links. Old archives without the column restore as flat roots and add the column at startup. |
| D-H9 | Audit | Every successful set, move or clear that changes a parent link writes mandatory `organization.parent.changed` with child id, previous parent id, new parent id, outcome and safe actor/target metadata. Audit failure rolls back the parent change. Clearing an already-root organization is idempotent and writes no event. |
| D-H10 | API | Organization DTOs add `parentOrganizationId` and a safe `parent` summary. `/api/auth/me` organization entries add `parentOrganizationId` for selector grouping among visible organizations. Add `PUT/DELETE /api/organizations/{organizationId}/parent` and `GET /api/organizations/{organizationId}/children`. Active organization, membership and data routes stay unchanged. |
| D-H11 | UI | Organizations page shows direct parent, direct children and parent actions with accessible list/tree presentation. The active-organization selector may group visible organizations by hierarchy, but switching behavior stays unchanged. |
| D-H12 | Deferred | Cross-organization reporting rollups, shared billing, group administrators, inherited permissions and group-wide data views are not in this design. They need a separate permission and security design. |

**Non-goals:** no tenant merge; no nested tenant boundary; no role or permission
inheritance; no shared or inherited credentials; no group-wide project, calendar,
email, Operations, reporting, database, webhook or artifact access; no cascade
disable or remove; no moving projects between organizations; no organization
units implementation; and no change to workflow package behavior.

## 2. Existing evidence

The design reuses current organization, RBAC, lifecycle, backup and audit
patterns. Paths are relative to the repository root.

| Existing piece | What exists now | Use in this design |
| --- | --- | --- |
| Organization schema | At #1209 research time, `SecurityStore.Rbac.cs` created `organizations` with `organization_id`, `name`, `description`, `owner_user_id`, `status`, `created_at` and `updated_at`, and `EnsureOrganizationColumns` only added `description` to older databases. #1210 adds nullable `parent_organization_id` and the `organizations_parent` index through the same additive startup check. No hierarchy table is added. | Add one nullable `parent_organization_id` column and one index in the same additive startup check. Do not rebuild the table or add FKs. |
| Organization model and store | `OrganizationRecord` in `dotnet/src/StoryForge.App/Security/RbacModels.cs` has no parent field. `SecurityStore.Rbac.Organizations.cs` creates random-prefixed organizations through a locked immediate transaction, lists and updates them, and never reads a parent. | Add `ParentOrganizationId` to the record, explicit root insert, read/update mapping and transactional parent methods. |
| Organization lifecycle | `SecurityStore.Rbac.Lifecycle.cs` stores a status lifecycle snapshot, changes status, revokes tokens/invitations/service identities and supports rollback. `RbacEndpoints.Lifecycle.cs` disables, enables or soft-removes an organization and blocks removal of `org_local`; removal does not check children. Current removal removes vault entries and purges Operations, Calendar, Webhooks, Databases and Email data, clears email OAuth state, and deletes project milestones, deliverable targets and project subresource idempotency state. It does **not** purge Reporting data or delete projects, runs or artifacts. | Block removal while direct non-removed children exist, before status change or any purge. Keep disable/enable independent and preserve the current `org_local` and purge behavior unchanged. |
| Active organization and credentials | `RbacService.cs` resolves visibility through `CanSeeOrganization`, owner or active role checks. One `user_active_organizations` row stores a user's active organization. Sessions, API tokens and pairing codes can carry one optional organization binding. Service identities and agents belong to one organization. | Keep all existing visibility, active-organization and credential-binding rules unchanged. A bound credential cannot manage a cross-organization parent link, and hierarchy grants no access. |
| RBAC | `dotnet/src/StoryForge.App/Security/RbacCatalog.cs` grants `organization.read` to all five built-in roles (Owner, Administrator, Manager, Contributor and Viewer) and `organization.update` only to Owner and Administrator. `RbacAuthorization.cs` maps organization routes with `RbacScopeKind.Organization` and `humanOnly: true` where required. | Reuse `organization.read` and `organization.update`; do not add a permission or role. Check the second organization explicitly in the handler and test the accepted metadata exposure for all five roles. |
| Organization API | `RbacEndpoints.Organizations.cs` maps `GET/POST /api/organizations`, `GET/PATCH /api/organizations/{organizationId}` and active-organization routes. `RbacEndpoints.Shared.cs` returns `organizationId`, `name`, `description`, `ownerUserId`, `status`, `isActive`, roles, permissions, timestamps. `AuthEndpoints.cs` builds a separate organization list for `/api/auth/me` (consumed by `ui/src/lib/organizationContext.tsx`) without hierarchy fields. `openapi.app.json` has no parent or children route. | Add parent fields to organization DTOs and `/api/auth/me`, add three hierarchy routes, and preserve existing org CRUD, lifecycle, member, invitation, service-identity and agent semantics. |
| Organizations UI | `ui/src/components/organizations/OrganizationsCard.tsx` renders a flat list. `OrganizationsPage.tsx`, `OrganizationProfileCard.tsx` and the active-organization context have no hierarchy view or parent picker. | Add a hierarchy section, parent actions and grouping among visible organizations. Keep the existing Organizations page and active selector behavior. |
| `runs.db` and module scopes | `ProjectStore` stores `projects.organization_id`. Calendar, Email, Reporting, Operations, Webhooks and Databases tables carry an `organization_id` and enforce single-organization scoping. | No module schema changes. Hierarchy cannot read, move, query or aggregate another organization's rows. |
| Shared database decision | [StoryForge.Data shared database boundaries](storyforge-data-shared-databases.md) keeps `app.db` on raw SQLite, with current base-schema creation and validation and no runtime `ALTER TABLE` upgrades (D-SHARED-2) and uses constructor-time additive checks. | Keep `app.db` raw; the hierarchy is a small additive `SecurityStore` change, not an EF migration. |
| Full-instance backup and restore | `FullInstanceBackupService` snapshots `app.db` in format version 1. `Restore.References.cs` calls `VerifyOrganizationReferences`, which checks that referenced organization ids exist in restored `organizations`; it returns early when no module table references an organization and does not inspect parent links. | Add a separate hierarchy validation that runs whether or not modules reference organizations, when the restored `organizations` table has the new column; older archives without it remain valid. |
| Audit | `RbacEndpoints.Organizations.cs` and `RbacEndpoints.Lifecycle.cs` record `organization.created`, `organization.updated`, `organization.disabled`, `organization.enabled`, `organization.removed` and member/role events. [Security audit](security-audit.md) covers organization administration but has no parent event. | Add mandatory `organization.parent.changed` and update the security audit event table. |
| Existing tests | `OrganizationRbacTests.cs`, `FullInstanceBackupTests.cs` and module backup/scope tests cover flat organization isolation, lifecycle, credentials and restore organization checks. | Extend these suites for hierarchy migration, invariants, dual-organization permissions, lifecycle blocking, audit rollback and restore tamper cases. |

The unmerged `feature/project-hierarchy-*` and `feature/schema-v2-hierarchy`
branches are older project hierarchy work for series, season and episode
identifiers. They do not add a parent organization field or organization
hierarchy API.

## 3. Options compared

### Option A: Flat organizations plus organizational units (#1208)

| Advantages | Costs and limits |
| --- | --- |
| Reuses one tenant and security boundary. Best fit for departments, teams, locations or divisions inside one company. | Does not represent separate legal entities that need independent owners, members, credentials, backup validation, lifecycle and data isolation. |

**Use for:** grouping people, projects or resources inside one organization.
This is the separate #1208 research item. It does not answer the need for
relationships between independent organizations.

### Option B: Optional metadata-only parent/child organization hierarchy (chosen)

| Advantages | Costs and limits |
| --- | --- |
| Additive and small: one nullable column, index and a few routes. Preserves every current isolation, credential, lifecycle and backup rule. Supports grouping/navigation of separate organizations and a base for later approved features. | Does not provide inherited access, shared administration, shared billing or cross-organization reports. A parent link alone is not a group administrator feature. |

**Decision:** build this slice first. It satisfies a hierarchy between
organizations without opening a cross-tenant security path. Any later group
administration or rollup needs a separate design with explicit permissions,
audit and tests.

### Option C: Parent/child organizations with inherited access or administration

| Advantages | Costs and limits |
| --- | --- |
| A holding company or group administrator can manage children and run group views directly. | Weakens the tenant boundary, changes every RBAC and module scope check, risks hidden cross-organization reads, complicates backup/restore and service tokens, and needs a new group identity and audit model. |

**Rejected for this slice.** Do not infer permissions, membership, ownership or
data access from `parent_organization_id`. Keep this option for a separate
security design if a concrete group-administration requirement appears.

### Option D: Many-to-many organization groups or tags

| Advantages | Costs and limits |
| --- | --- |
| Flexible grouping; one organization can belong to several groups. | Does not define a single hierarchy, parent navigation or cycle/depth rules. Adds another resource and membership model now. |

**Rejected for this slice.** A single optional parent is smaller and matches the
requested hierarchy. Tags or many-to-many groups can be considered later
without changing this model if a real need appears.

## 4. Model and invariants

### 4.1 Storage model

**Proposed change to `organizations`:**

```sql
ALTER TABLE organizations ADD COLUMN parent_organization_id TEXT NULL;
CREATE INDEX IF NOT EXISTS organizations_parent
    ON organizations (parent_organization_id);
```

- `parent_organization_id` is nullable. `NULL` means the organization is a root.
- Existing rows stay `NULL` after migration. No backfill is required.
- Each organization has at most one parent. The model is a forest of trees, not
  a directed acyclic graph.
- Names are not unique today and sibling names stay non-unique.
- No SQLite foreign-key constraint is added: SQLite cannot add a table-level FK
  without rebuilding `organizations`, the existing table has no FK declarations,
  and organizations are soft-removed. All writes and restore validation enforce
  referential and cycle rules explicitly.
- `OrganizationRecord` adds `ParentOrganizationId`. Existing `OrganizationDto`
  adds `parentOrganizationId` and a safe `parent` summary
  (`organizationId`, `name`, `status`) when a parent exists.
- The `/api/auth/me` organization entry adds `parentOrganizationId` only, so the
  active-organization selector can group organizations the caller already sees.
- Hierarchical fields are limited to metadata. They are never read by
  `RbacService.CanSeeOrganization`, `IsProjectVisible`, module stores or
  credential authentication to grant access.

### 4.2 Invariants

| Invariant | Rule | Refusal |
| --- | --- | --- |
| Single parent | A child has zero or one `parent_organization_id`. | Model only stores one value. |
| No self-parent | `parent_organization_id != organization_id`. | `400` validation error. |
| No cycles | Walking ancestors from a proposed parent must not reach the child. | `409` conflict. |
| Maximum depth | A root-to-leaf path contains at most 8 organizations (root plus 7 descendants). Moving a subtree must also keep its deepest descendant within the limit. | `409` conflict. |
| Active endpoints for set/move | Setting or moving a parent requires both child and proposed parent to be `active` and not `removed`. | `409` conflict. |
| Local root refusal | `org_local` cannot be assigned a parent; other organizations may attach under it through the normal dual-permission rule. | `400` validation error. |
| No implicit authority | Parent link grants no role, membership, ownership, credential or data access, beyond the accepted id/name/status metadata summaries. | Tested as a security invariant. |

The store must check the child, proposed parent, existing ancestors and subtree
depth inside one locked immediate transaction. A check outside the transaction
or lock could allow two concurrent moves to create a cycle.

### 4.3 Lifecycle rules

| Action | Hierarchy behavior |
| --- | --- |
| Create | `POST /api/organizations` always creates a root (`parent_organization_id` is `NULL`). Parent selection is a separate follow-up action after creation, avoiding a new cross-organization permission path in the self-service create route. |
| Set or move parent | Requires human-only `organization.update` on both child and proposed parent. Both organizations must be active and not removed. Reject self, cycles, depth overflow and `org_local` as child. |
| Clear parent | Requires human-only `organization.update` on the child. Allowed while the child is not removed, including when the current parent is disabled or already removed, so a child can leave a group without parent cooperation. |
| Disable | No cascade. Existing parent/child links and child operations are unchanged. A disabled parent cannot accept a new or moved child until re-enabled. Existing children can still clear their parent link. |
| Enable | No cascade. The organization becomes eligible as a parent again. |
| Remove | Return `409` while any direct child with status other than `removed` exists. Move or remove children first. After all children are moved or removed, soft removal follows the existing purge and revocation flow. A removed child row may keep its parent id for audit history; hierarchy listings exclude removed rows. |
| Ownership transfer, leave, invitations | Unchanged. Hierarchy never transfers ownership or grants membership. |
| `--reset-owner` | Existing reset removes organizations, roles and related tables; the new column is removed with `organizations` and needs no separate purge. |
| Module data | Projects, runs, artifacts, calendar, email, Operations, reporting, databases and webhooks stay scoped to their single `organization_id`. Removal keeps the current purge behavior unchanged: it removes vault secrets and purges Operations, Calendar, Webhooks, Databases and Email rows, clears email OAuth state and deletes project milestones, deliverable targets and subresource idempotency state. It does not purge Reporting data or delete projects, runs or artifacts. |

A removal blocked by children returns a safe conflict message. The child check
runs before changing status, revoking credentials, removing vault entries or
purging data, so a failed removal leaves existing organization state unchanged.

## 5. RBAC, visibility and audit

### 5.1 Permissions

No new permission identifier is required for this slice.

| Operation | Required permission | Organization checks |
| --- | --- | --- |
| Read organization, including `parentOrganizationId` and `parent` summary | `organization.read` on the organization | Existing `CanSeeOrganization` and bound-credential hiding apply to the organization itself. All five built-in roles hold `organization.read`, so all organization members see the accepted direct parent summary. |
| List direct children | `organization.read` on the parent | All five built-in roles hold `organization.read`; returns only direct children with status other than `removed` as id/name/status summaries. |
| Set or move parent | `organization.update` on child and proposed parent, human-only | Route policy checks the child; the handler re-checks the proposed parent with `HasOrganizationPermission`. |
| Clear parent | `organization.update` on child, human-only | Route policy checks the child; allowed for a non-removed child. |

**Accepted metadata exposure:** because all five built-in roles (Owner,
Administrator, Manager, Contributor and Viewer) hold `organization.read`, any
organization member can read the direct parent summary and the direct children
summaries, including the `organizationId`, `name` and `status` of a linked
organization they are not a member of. This is an explicit, limited exception
to metadata isolation so hierarchy grouping is meaningful to members. It never
exposes description, owner, members, roles, permissions, credentials, projects,
runs, artifacts or module data. A user who is not a member of a child still
cannot manage or select that child; the summaries do not add hidden
organizations to `GET /api/organizations` or to the selector. Mutation routes
keep the existing `403`/`404` hiding behavior and must not reveal hidden
organizations through errors. #1210 must test all five roles and assert that
only these metadata fields are returned.

Because set/move requires permissions on two organizations, an
organization-bound credential cannot perform it: existing binding rules limit
that credential to one organization. Service identities and agents are denied
by the existing human-only organization update policy. Unbound human sessions
with the proper roles on both organizations can manage the link.

### 5.2 Audit events

Add mandatory `organization.parent.changed` to the `administration` category:

- Target: `organization`, target id is the child organization id.
- Metadata: child id, previous parent id, new parent id (null when clearing)
  and outcome `success`. Do not include user descriptions or module data.
- Rollback: the hierarchy write path captures the previous
  `parent_organization_id`; if the audit write fails, restore the previous value
  before returning an error. The parent change and audit record keep the
  existing endpoint audit pattern.
- Update [security audit](security-audit.md) to list the new event under
  organization administration. Keep the existing statement that there is no
  separate department/employee directory; organizational units remain #1208.

Write `organization.parent.changed` for successful set, move and clear actions
only. Business-rule refusals (400, 404, 409) return the normal error response
without a success event; route-policy denials stay on the existing authorization
denial audit path. Do not leave denial-event handling open in #1210.

## 6. API and UI

### 6.1 API (implemented in #1210)

| Method and route | Behavior |
| --- | --- |
| `GET /api/organizations`, `GET /api/organizations/active`, `GET /api/organizations/{organizationId}` | Add `parentOrganizationId` and `parent` summary to organization DTOs. Visibility and response permissions for the organization itself stay the same; the direct parent summary is metadata visible to all `organization.read` roles per D-H4. |
| `GET /api/auth/me` | Add `parentOrganizationId` to each entry in the `organizations` list. Keep the existing visibility list, active flag, roles and other fields unchanged; the selector groups only among organizations already in this list. |
| `POST /api/organizations` | Still creates a root organization with existing self-service rules. No parent field on create in this slice. |
| `PUT /api/organizations/{organizationId}/parent` | Body `{ "parentOrganizationId": "org_..." }`. Sets or moves the direct parent; returns the updated organization DTO. Requires dual permission, human-only, active endpoints and invariant checks. |
| `DELETE /api/organizations/{organizationId}/parent` | Clears the direct parent; returns the updated organization DTO. Requires child `organization.update` and a non-removed child. |
| `GET /api/organizations/{organizationId}/children` | Returns `{ "organizationId": "...", "children": [{ "organizationId", "name", "status" }] }` for direct non-removed children, sorted by name then id. Requires `organization.read` on the parent. |

Status behavior by route:

- `PUT /api/organizations/{organizationId}/parent`: `400` for malformed input,
  self-parent or fixed `org_local` child rule; `401` for missing authentication;
  `403` for missing `organization.update` on the child or proposed parent,
  non-human principal or organization-bound credential that cannot satisfy
  both-organization permission; `404` for an unknown or invisible child or
  proposed parent; `409` for a disabled child, a disabled or removed proposed
  parent, cycle or depth overflow. A removed child is hidden as `404` by the
  existing organization route policy; a removed proposed parent is checked
  after the child update permission and returns `409`.
- `DELETE /api/organizations/{organizationId}/parent`: `401` for missing
  authentication; `403` for missing child `organization.update` or non-human
  principal; `404` for an unknown, invisible or removed child; `409` is not
  used for the documented invariants. A disabled child and a disabled or
  already removed parent do not block clearing. Clearing a root is an
  idempotent `200` that returns the unchanged DTO without an audit event.
- `GET /api/organizations/{organizationId}/children`: `401` missing
  authentication; `403` missing parent `organization.read`; `404` unknown or
  invisible parent; `409` not used.
- Removal of an organization with non-removed direct children: `409` before any
  status change or purge.
- Existing `PATCH /api/organizations/{id}` behavior for name and description is
  unchanged; it does not accept a parent field. This avoids ambiguity with its
  existing null-description semantics and keeps hierarchy permission checks
  explicit.

The host OpenAPI app document (`openapi.app.json`), generated UI API types and
UI type drift check must include the new fields and routes, including the
`/api/auth/me` organization entry. Project and module routes require no API
changes.

### 6.2 UI (implemented in #1211)

- Add a **Hierarchy** section on the Organizations page for the selected or
  active organization. It shows the direct parent summary with a clear action
  and the direct children metadata list.
- Add a parent picker for setting or moving a parent. Show only organizations
  visible to the caller where `permissions` includes `organization.update` and
  the organization is active; disable or explain unavailable choices. A
  successful change refreshes the organization list and active-detail data.
- Group or indent visible organizations in the Organizations list and active
  organization selector using `parentOrganizationId` among the organizations the
  caller can already see. A visible child whose parent is not in the caller's
  visible list appears at root level in the selector. Do not show hidden child
  data in the selector, change the active organization, or add a second
  navigation destination.
- Use semantic nested lists/headings with visible text and accessible labels.
  Keyboard operation must cover edit, save, cancel and clear. Drag-and-drop is
  not required.
- Show clear messages for missing parent permission, cycle/depth conflict,
  disabled/removed organization, blocked removal and audit failure. Preserve the
  selected value on error and reload on success.
- Direct child rows link to management only when that child is present in the
  caller's visible organization list; otherwise show read-only metadata.

## 7. Persistence, migration, backup and rollback

### 7.1 `app.db` migration

- Keep `app.db` on raw SQLite per D-SHARED-2. Do not add an EF Core context,
  migration descriptor or repository slice for this feature.
- Extend `SecurityStore.EnsureOrganizationColumns` so it checks and adds
  `description` and `parent_organization_id` independently. The current method
  returns after checking `description`; update it before adding the parent
  column. Create the `organizations_parent` index after the column exists.
- New inserts write `parent_organization_id` explicitly as `NULL`. Reads treat a
  missing column in a legacy database as `NULL` before the startup check runs.
- Keep `OrganizationLifecycleSnapshot` scoped to status, invitations, service
  tokens and service identities. Do not use it as the rollback owner for parent
  changes. Add dedicated parent mutation and rollback methods (for example
  `SetOrganizationParent` and `RestoreOrganizationParent`) that capture and
  restore `parent_organization_id` when audit recording fails; the status
  lifecycle restore must not overwrite a parent link. `DeleteOrganizationForRollback`
  only removes a newly created organization, which starts as a root; keep it
  safe by checking no children exist before hard deletion.
- The existing `_gate` lock and immediate transactions serialize writers on the
  supported single-host SQLite deployment. Perform cycle, depth and permission
  checks in the same locked write path as the update.

### 7.2 Full-instance backup and restore

- Full-instance backup format version 1 still snapshots `app.db` at file level;
  hierarchy is included automatically. Partial project backups and project
  export/import do not carry organization hierarchy and stay unchanged.
- Add a separate `VerifyOrganizationHierarchy` restore validation called
  unconditionally from the same restore validation point as
  `VerifyOrganizationReferences`, so it still runs when
  `referencedOrganizationIds.Count == 0` and `VerifyOrganizationReferences`
  returns early. Validate parent links when `app.db` has an `organizations`
  table with `parent_organization_id`:
  - every non-null parent exists in restored `organizations`;
  - no self-parent;
  - no cycle;
  - every path has at most 8 organizations;
  - `org_local` has no parent;
  - an organization with status other than `removed` does not point to a
    `removed` parent.
- An older archive whose `organizations` table lacks the column remains valid:
  skip hierarchy checks, restore it, and let startup add the column as `NULL`
  roots. A tampered archive with a missing, cyclic, over-depth, self-parented or
  removed-parent link fails closed before restore completes and leaves the
  target untouched.
- Existing organization-id reference checks across `runs.db`, `calendar.db`,
  `email.db`, `webhooks.db`, `databases.db`, `operations.db` and `reporting.db`
  stay unchanged.

### 7.3 Rollback and compatibility

- The change is additive. Older builds can read `organizations` without using
  the new column and ignore its value.
- The documented rollback path stays: stop the host, restore the pre-upgrade
  backup and run the older build. Rolling back after hierarchy data exists loses
  hierarchy behavior; restore a pre-upgrade backup if that state must also be
  rolled back.
- Update [compatibility policy](../compatibility.md) and
  [install and upgrade](../install-and-upgrade.md) notes in the implementation
  issue.

## 8. Security and non-goals

- **Tenant boundary:** no organization hierarchy operation adds a parent member
  to a child, a child member to a parent, a project to another organization, or
  a cross-organization query path.
- **Metadata exposure:** direct parent and direct-child summaries expose only
  id, name and status to callers with `organization.read` on the organization.
  All five built-in roles hold that permission, so a member of one organization
  can see the id, name and status of a linked organization they are not a member
  of. This limited accepted exposure is part of the design, never includes data
  or credentials, and is tested in #1210.
- **Privilege escalation:** parent link is not a role grant. Owner,
  Administrator, Manager, Contributor, Viewer, service identity and agent
  permissions remain unchanged.
- **Cross-organization credentials:** bound sessions and tokens cannot satisfy a
  two-organization permission check for set/move. Clearing is child-scoped and
  keeps existing credential rules.
- **Purge and restore:** removal keeps the current purge scope only after
  hierarchy checks pass; it adds no Reporting purge and deletes no projects,
  runs or artifacts. Restore validates hierarchy for new archives before
  accepting the archive, independently of module reference counts.
- **No hidden behavior:** parent membership does not affect project visibility,
  workflow catalog visibility, reporting scope, calendar scope, email grants,
  Operations data, database connections or webhooks.

**Deferred:** group billing, shared subscriptions, group reports and rollups,
group-wide admin roles, delegated parent access to child data, cross-organization
workflow catalogs, organization merging and cross-tenant exports.

## 9. Relationship to organizational units (#1208)

| Concept | Owner and isolation | Typical use | Status |
| --- | --- | --- | --- |
| Organization hierarchy | Separate independent organizations; each keeps its own tenant boundary, owner, members, roles, credentials and module data. Parent link is grouping metadata only. | Holding/franchise/regional groups of legal or operational entities that need separate isolation but visible grouping. | Design record #1209; host slice implemented in #1210; UI implemented in #1211. |
| Organizational units | Inside one organization; one tenant boundary, one owner/member/RBAC model; units group people, projects or work. | Departments, teams, locations, divisions or cost centers inside one company. | Separate research #1208. |

If the real need is departments inside one company, #1208 is the correct
design and parent organizations would duplicate it. If separate legal entities
need independent ownership and isolation, use organization hierarchy. Do not
implement organizational units in #1210 or #1211, and do not treat organization
parents as organizational-unit parents.

## 10. Unresolved questions

| Id | Question | Decision point |
| --- | --- | --- |
| Q1 | Is the product need really separate legal/operational organizations, or departments inside one organization? | Product owner before activating #1210. If only departments, prioritize #1208 instead. |
| Q2 | Do parent organizations later need a real group-administrator role, group reporting rollups or shared billing? | Separate security and permissions design after this slice; not implied by the parent link. |
| Q3 | Should future navigation support a full recursive tree endpoint for large groups? | Revisit after UI usage; direct parent/children metadata is enough for the first slice. |

## 11. Follow-up issue map

Proposed by this spike and created as open, unscheduled follow-ups:

- **#1210** — Add organization hierarchy model, store, API, RBAC, audit and
  restore validation. Implemented in the host slice.
- **#1211** — Add organization hierarchy UI and accessibility coverage.
  Implemented in the UI slice.

The research issue #1209 closed when this design record landed. #1210 implements
the host slice and #1211 implements the UI and accessibility follow-up.

## 12. Acceptance criteria for follow-up work

The hierarchy is complete when all of these are true:

- A fresh install creates all existing organizations as roots; an existing
  `app.db` adds `parent_organization_id` and the index without losing data.
- A human with `organization.update` on both active organizations can set, move
  and clear a valid parent link; an invalid attempt leaves data unchanged.
- Self-parent, cycle, depth over 8, disabled/removed parent/child, `org_local`
  child and missing permission are refused with the documented per-route status;
  clearing a parent succeeds while the child is active and its parent is
  disabled or removed.
- An organization with non-removed children cannot be removed and is unchanged
  on refusal; disabled parents do not disable children; removal keeps the
  current purge scope (no Reporting purge; projects, runs and artifacts remain);
  no hierarchy operation grants cross-organization access or changes
  active-organization behavior.
- All five roles with `organization.read` receive only the documented direct
  parent/direct child id/name/status metadata; `/api/auth/me` includes
  `parentOrganizationId` and does not add hidden organizations.
- `organization.parent.changed` is audited for successful changes only and an
  audit failure restores the previous parent.
- Full-instance restore accepts valid old and new archives and rejects tampered
  missing, self, cyclic, over-depth and removed-parent links even when no module
  rows reference an organization; existing module organization reference checks
  and organization purge behavior still pass.
- The Organizations page shows and edits direct hierarchy with accessible
  controls, error recovery and visible-only grouping; the host OpenAPI app
  document and generated UI types match and the UI type drift check passes.

## 13. Estimate and risk

This is a small host persistence and RBAC slice plus a UI slice. Main risks are
accidental permission inheritance, cycle creation under concurrency, drift in
restore validation and confusing hierarchy with organizational units. The
metadata-only rule, single-parent transaction checks and explicit #1208 boundary
keep the first slice bounded.
