# Organization module SQL Server collation and case-rule audit

Status: audit and implementation record for issue
[#1315](https://github.com/schbubba/StoryForge/issues/1315), recorded
2027-01-01. This changes only the optional SQL Server Organization provider,
its schema validator and its SQL Server tests. The self-hosted SQLite model,
schema and data stay unchanged.

Related records:
[Organization SQL Server provider](organization-sqlserver-provider.md),
[SQL Server EF module viability proof](../reports/sql-server-ef-module-viability-2026-12-31.md)
§4.1/§4.4 and [SQL Server RLS stress proof](../reports/sql-server-rls-stress-proof-2027-01-01.md).

## 1. Rule summary

SQLite text columns use the default `BINARY` collation: equality, joins,
unique indexes and check constraints are case-sensitive and accent-sensitive.
The approved SQL Server database collation is
`Latin1_General_100_CI_AS_SC`, which is case-insensitive. To avoid accidental
case folding, the optional SQL Server provider applies an explicit column
collation in `OrganizationSqlServerModelCustomizer`:

- **`Latin1_General_100_BIN2`** for every persisted character column
  (`string`, `DateTimeOffset` and `DateOnly` storage columns), including the
  persisted computed columns `organization_templates.owner_key_scope`,
  `organizational_role_assignments.holder_key` and
  `organizational_role_assignments.scope_unit_key`.
- **`Latin1_General_100_CI_AS_SC`** remains the database default for the
  approved target and for any future unclassified metadata; no Organization
  module tenant column relies on that case-insensitive default after this
  change.
- The RLS predicate function uses explicit
  `COLLATE Latin1_General_100_BIN2` on its session/platform comparisons,
  because function variables and `SESSION_CONTEXT` are not column-collated.
- The database default is not changed by this audit. SQLite remains on its
  existing `BINARY` behavior and is not modified.

Why every character column uses `BIN2`: besides identifiers, hashes and
enumerations, SQL Server trigger comparisons enforce immutability of
published templates and unit history over free-text columns such as
`changelog`, `name`, `code` and `change_reason`. Leaving those columns
case-insensitive would allow a case-only update to bypass immutability. Using
`BIN2` on all character columns gives the closest equality semantics to
SQLite's `BINARY` default. No `COLLATE NOCASE` remains in the Organization
module schema or queries: equality, joins and lookups use the explicit
`BIN2` columns below, and the RLS predicate applies explicit `BIN2`
comparisons.

## 2. Identifier, key, hash and token comparisons

All columns in the following table are stored as `nvarchar` with
`Latin1_General_100_BIN2`. They are used in primary keys, alternate keys,
foreign keys, filtered/unique indexes, lookups or equality checks. No token
or secret column exists in the current Organization module schema.

| Table | Identifier, key, hash and principal columns (`BIN2`) |
|---|---|
| `approval_authorities` | `authority_id`, `organization_id`, `authority_code` |
| `organization_relationships` | `relationship_id`, `organization_id` (source), `target_organization_id` |
| `organization_sync_outbox` | `outbox_id`, `organization_id` |
| `organization_template_adoptions` | `adoption_id`, `organization_id`, `template_id`, `template_version_id`, `adopted_by_principal_id` |
| `organization_template_versions` | `template_version_id`, `organization_id`, `template_id`, `content_hash` (SHA-256 hex), `published_by_principal_id` |
| `organization_templates` | `template_id`, `organization_id`, `owner_organization_id`, `owner_key_scope` (computed), `key` |
| `organization_unit_closure` | `organization_id`, `ancestor_unit_id`, `descendant_unit_id` |
| `organization_unit_history` | `history_id`, `organization_id`, `unit_id`, `parent_unit_id`, `changed_by_principal_id` |
| `organization_units` | `unit_id`, `organization_id`, `parent_unit_id`, `code`, `name_normalized`, `source_template_version_id`, `source_template_element_key` |
| `organizational_role_assignments` | `assignment_id`, `organization_id`, `org_role_id`, `human_member_id`, `agent_id`, `scope_unit_id`, `assigned_by_principal_id`, `holder_key` (computed), `scope_unit_key` (computed) |
| `organizational_role_authorities` | `org_role_id`, `authority_id`, `organization_id` |
| `organizational_role_responsibilities` | `org_role_id`, `responsibility_id`, `organization_id` |
| `organizational_roles` | `org_role_id`, `organization_id`, `code`, `source_template_version_id`, `source_template_element_key` |
| `organizations` | `organization_id` |
| `responsibility_assignments` | `assignment_id`, `organization_id`, `responsibility_id`, `org_role_id`, `scope_unit_id`, `position_id`, `human_member_id`, `agent_id` |
| `responsibility_definitions` | `responsibility_id`, `organization_id`, `code`, `source_template_version_id`, `source_template_element_key` |
| `storyforge_schema` | `module_name`, `provider` (platform metadata, not customer data) |
| `template_instantiations` | `instantiation_id`, `organization_id`, `adoption_id`, `template_version_id`, `actor_principal_id` |
| `template_job_definition_duties` | `template_job_def_id`, `template_version_id`, `organization_id` |
| `template_job_definitions` | `template_job_def_id`, `template_version_id`, `organization_id`, `element_key` |
| `template_policy_associations` | `association_id`, `template_version_id`, `organization_id`, `policy_key`, `target_template_unit_def_id`, `target_template_role_def_id` |
| `template_position_definitions` | `template_position_def_id`, `template_version_id`, `organization_id`, `template_unit_def_id`, `template_job_def_id`, `element_key`, `reports_to_template_position_def_id` |
| `template_position_responsibilities` | `template_version_id`, `organization_id`, `template_position_def_id`, `template_responsibility_def_id` |
| `template_responsibility_definitions` | `template_responsibility_def_id`, `template_version_id`, `organization_id`, `element_key` |
| `template_role_authorities` | `template_role_def_id`, `template_version_id`, `organization_id`, `authority_code` |
| `template_role_definitions` | `template_role_def_id`, `template_version_id`, `organization_id`, `element_key` |
| `template_role_responsibilities` | `template_version_id`, `organization_id`, `template_role_def_id`, `template_responsibility_def_id` |
| `template_schedule_expectations` | `expectation_id`, `template_version_id`, `organization_id`, `target_template_unit_def_id`, `target_template_position_def_id`, `target_template_role_def_id` |
| `template_unit_definitions` | `template_unit_def_id`, `template_version_id`, `organization_id`, `parent_template_unit_def_id`, `element_key` |
| `template_unit_responsibilities` | `template_version_id`, `organization_id`, `template_unit_def_id`, `template_responsibility_def_id` |
| `template_update_proposals` | `proposal_id`, `organization_id`, `adoption_id`, `from_version_id`, `to_version_id`, `created_by_principal_id`, `approved_by_principal_id` |
| `template_workflow_associations` | `association_id`, `template_version_id`, `organization_id`, `workflow_package_key`, `target_template_unit_def_id`, `target_template_position_def_id`, `target_template_role_def_id` |
| `template_workforce_requirements` | `requirement_id`, `template_version_id`, `organization_id`, `target_template_position_def_id` |

**Hash rule:** `content_hash` is lowercase hex only. The check constraint uses
`content_hash COLLATE Latin1_General_100_BIN2 NOT LIKE '%[^0-9a-f]%'` and the
column itself is `BIN2`; uppercase hex is rejected. The length check uses the
trailing-space-preserving rule in §4.

**Token rule:** the Organization module has no API/session token columns.
Any future token, nonce or hash column must use `BIN2` and a lowercase or
otherwise fixed representation; do not inherit `CI_AS_SC`.

## 3. Enumerated CHECK comparisons

Every text enum column below uses `Latin1_General_100_BIN2` column collation,
so its CHECK constraint is case-sensitive like SQLite. Values must use the
exact lowercase spelling listed by the model. Integer booleans
(`requires_human`, `include_ancestor_unit_scopes`, `is_required`) use
`IN (0, 1)` and have no collation rule.

| Table.column | SQL Server rule | Allowed values |
|---|---|---|
| `approval_authorities.status` | `BIN2` via column collation | `active`, `archived` |
| `organization_relationships.relationship_type` | `BIN2` | `corporate_parent`, `affiliate`, `partner`, `supplier`, `customer`, `other` |
| `organization_relationships.status` | `BIN2` | `active`, `ended` |
| `organization_sync_outbox.direction` | `BIN2` | `security_to_organization`, `organization_to_security` |
| `organization_sync_outbox.event_type` | `BIN2` | `profile`, `status`, `deleted` (with direction rule) |
| `organization_sync_outbox.state` | `BIN2` | `pending`, `processed` |
| `organization_template_adoptions.status` | `BIN2` | `active`, `superseded`, `withdrawn` |
| `organization_template_versions.status` | `BIN2` | `draft`, `published`, `deprecated` |
| `organization_templates.visibility` | `BIN2` | `private`, `platform`, `shared_future` |
| `organization_templates.status` | `BIN2` | `active`, `deprecated` |
| `organization_unit_history.unit_type` | `BIN2` | `division`, `department`, `team`, `branch`, `business_unit`, `office`, `other` |
| `organization_unit_history.status` | `BIN2` | `active`, `archived` |
| `organization_units.unit_type` | `BIN2` | `division`, `department`, `team`, `branch`, `business_unit`, `office`, `other` |
| `organization_units.status` | `BIN2` | `active`, `archived` |
| `organizational_role_assignments.holder_kind` | `BIN2` | `human`, `agent` |
| `organizational_role_assignments.scope_kind` | `BIN2` | `organization`, `unit` |
| `organizational_role_assignments.status` | `BIN2` | `active`, `ended`, `superseded` |
| `organizational_roles.scope_kind` | `BIN2` | `organization`, `unit` |
| `organizational_roles.status` | `BIN2` | `active`, `archived` |
| `organizations.organization_kind` | `BIN2` | `company`, `department_of_group`, `nonprofit`, `sole_trader`, `other` |
| `organizations.status` | `BIN2` | `active`, `disabled`, `removed` |
| `responsibility_assignments.target_kind` | `BIN2` | `org_role`, `unit`, `position`, `human_member`, `agent` |
| `responsibility_assignments.status` | `BIN2` | `active`, `ended` |
| `responsibility_assignments.source` | `BIN2` | `direct`, `template` |
| `responsibility_definitions.category` | `BIN2` | `operational`, `managerial`, `financial`, `compliance`, `people`, `technical`, `other` |
| `responsibility_definitions.status` | `BIN2` | `active`, `archived` |
| `template_instantiations.mode` | `BIN2` | `initial`, `update_proposal` |
| `template_instantiations.status` | `BIN2` | `previewed`, `applied`, `failed`, `rejected` |
| `template_responsibility_definitions.category` | `BIN2` | `operational`, `managerial`, `financial`, `compliance`, `people`, `technical`, `other` |
| `template_role_definitions.scope_kind` | `BIN2` | `organization`, `unit` |
| `template_unit_definitions.unit_type` | `BIN2` | `division`, `department`, `team`, `branch`, `business_unit`, `office`, `other` |
| `template_update_proposals.status` | `BIN2` | `draft`, `previewed`, `approved`, `applied`, `rejected`, `stale` |
| `template_workforce_requirements.holder_kind` | `BIN2` | `human`, `agent` |

Status/ownership predicates in CHECK constraints (for example
`organization_templates` visibility/owner rule, published-version state rule,
direction/event_type rule and `status = 'active'` filtered indexes) use the
same `BIN2` column collation. Therefore `'ACTIVE'` or `'Published'` is
rejected, not silently folded.

## 4. `LEN`, `LTRIM`/`RTRIM` and trailing-space rules

`OrganizationSqlServerDialect.TranslateCheck` translates SQLite check
expressions as follows:

| SQLite expression | SQL Server expression | Trailing-space behavior |
|---|---|---|
| `length(trim(column))` | `LEN(LTRIM(RTRIM(column)))` | Removes leading/trailing ASCII spaces like SQLite `trim()`, then counts. Whitespace-only values fail a `BETWEEN 1 AND n` check. |
| `length(column)` | `(LEN(column + N'x') - 1)` | Counts trailing spaces. `LEN(column)` alone ignores trailing spaces; appending `N'x'` and subtracting 1 restores SQLite `length()` behavior. |
| `length(column) = 64` and hash check | `(LEN(content_hash + N'x') - 1) = 64` plus `content_hash COLLATE Latin1_General_100_BIN2 NOT LIKE` | Exact 64-character lowercase hex; uppercase and trailing-space variants fail. |

Notes and intentional bounded-column differences:

- SQL Server `nvarchar(n)` columns physically cap raw stored characters
  including leading/trailing spaces. SQLite `TEXT` with
  `length(trim(column)) BETWEEN 1 AND n` can store a value longer than `n` if
  the extra length is only padding; SQL Server rejects or truncates at the
  column bound. Application rules trim text before persistence, so this is a
  database-level difference only. Tests cover both whitespace-only values and
  at-bound/over-bound values.
- SQL Server may trim trailing spaces when assigning a value that exceeds the
  `nvarchar(n)` column bound only in trailing spaces; the test records the
  bounded result (300 stored characters for a 300-character limit). Non-space
  over-limit values fail.
- SQL Server `BIN2` equality and unique indexes use padded string comparison:
  `'Key'` and `'Key '` compare equal, while SQLite `BINARY` treats them as
  different. Application validation trims identifiers/keys and rejects
  whitespace in safe IDs; SQL Server's stricter unique-key behavior is
  intentional and must be kept in mind for direct SQL data loads.
- The schema validator's SQL expression parser now understands `+` and `-`
  arithmetic so it can compare SQL Server's rewritten check definitions (for
  example `(LEN([col]+N'x')-(1))`) with the model's translated checks.

## 5. Trigger, index and RLS comparisons

- **Published template immutability triggers** compare `status`,
  `template_id`, `content_hash`, `published_by_principal_id` and `changelog`
  using `BIN2` columns. A case-only change to `changelog` or other compared
  text is blocked, matching SQLite immutability.
- **Unit history close-only trigger** compares text columns including
  `name`, `code`, `unit_type`, `status` and `change_reason`. Those columns are
  `BIN2`, so case-only edits are blocked.
- **Template child draft triggers** compare version `status <> N'draft'`
  using the `BIN2` `status` column. Case variants cannot publish or mutate
  draft state unexpectedly.
- **Unique, alternate-key and filtered indexes** use `BIN2` columns,
  including `organization_templates_owner_key` on
  (`owner_key_scope`, `key`), `org_role_assignments_active_unique` on IDs,
  enum and computed key columns, `organization_relationships_active_unique`,
  `organization_template_adoptions_active`, `organization_unit_history_open`,
  `organization_units_active_code`, `organization_units_active_root_name` and
  `organization_units_active_sibling_name`. Filter predicates such as
  `status = 'active'` also compare under the `BIN2` status column.
- **RLS predicate** `dbo.fn_storyforge_tenant_predicate` explicitly applies
  `COLLATE Latin1_General_100_BIN2` to comparison with empty string,
  `SESSION_CONTEXT(N'organization_id')` and the reserved platform organization
  ID. Tenant IDs that differ only by case are distinct, and context `org_CASE`
  does not match `org_Case`.

## 6. Tests and evidence

New tests are in
`dotnet/tests/StoryForge.Tests/OrganizationSqlServerCollationTests.cs`
(class `OrganizationSqlServerTestsCollation`) and run in the existing
`Organization SQL Server schema` CI job because its filter is
`FullyQualifiedName~OrganizationSqlServerTests`.

- **Catalog test:** all character columns and persisted computed columns use
  `Latin1_General_100_BIN2`; the RLS predicate definition contains explicit
  `BIN2`.
- **Case-variant identifiers/RLS test:** `org_Case` and `org_case` coexist,
  each tenant sees only its own row, and context `org_CASE` sees zero rows.
- **Enum CHECK test:** uppercase variants of organization status, unit type,
  unit status, relationship type and relationship status are rejected with
  SQL error 547.
- **Key/filtered-index test:** template keys `CaseKey` and `casekey` coexist
  while an exact duplicate fails unique violation; accent-distinct keys `Cafe`
  and `Café` coexist under the same unique index, proving accent-sensitive
  comparison. Unit codes `CaseCode` and `codecase` coexist while an exact
  duplicate fails the filtered unique index.
- **Hash/trigger test:** uppercase SHA-256 hex is rejected; lowercase is
  accepted; a case-only `changelog` update on a published version is blocked
  by the immutability trigger; `status = 'Published'` is rejected.
- **Trailing-space test:** spaces-only `legal_name` satisfies bare
  `length()` (stored length 3), spaces-only `display_name` fails
  `length(trim())`, a 200-character value with trailing spaces is accepted and
  counted as 200, and over-limit display values fail.

Local verification on 2027-01-01 (Release build, .NET 8 on Windows):

- `dotnet test dotnet/tests/StoryForge.Tests/StoryForge.Tests.csproj` with
  `--filter FullyQualifiedName~OrganizationSqlServerTests` against disposable
  SQL Server 2022 container `sf-org-1315` on local port 14334:
  **28 passed, 0 failed, 0 skipped** (includes the 6 new collation tests).
- `--filter FullyQualifiedName~ArchitectureBoundaryTests`: **16 passed, 0
  failed, 0 skipped**.
- `--filter "FullyQualifiedName~Organization&FullyQualifiedName!~OrganizationSqlServerTests"`:
  **168 passed, 0 failed, 0 skipped**.

## 7. Acceptance mapping for #1315

- Written collation audit table: §2–§4 cover identifiers, keys, hashes,
  enum columns and trigger/index/RLS comparisons.
- `Latin1_General_100_BIN2` for case-sensitive values and tests: §2, §6.
- Enumerated CHECK and unique/filtered index case rules tested: §3, §5, §6.
- Trailing-space `length`/`trim` behavior documented and tested: §4, §6.
- Collation/case tests run in the dedicated SQL Server proof job: class name
  matches the existing CI filter; no CI workflow change needed.
- Self-hosted SQLite unchanged: provider-only model customization; no change
  in `StoryForge.Organization.Data` SQLite model or schema scripts.
