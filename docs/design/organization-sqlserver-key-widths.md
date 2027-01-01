# Organization SQL Server key widths and string bounds

Issue #1314 bounds Organization module key, index, timestamp and check
columns on the optional SQL Server provider so schema creation emits zero
key-length warnings. The self-hosted SQLite model and layout are unchanged.

## Policy

- Explicit SQL Server mappings bound key and identity columns: identifier
  keys, foreign/tenant keys and principal/member identifiers use
  `nvarchar(128)`, `holder_kind` and `scope_kind` use `nvarchar(16)`,
  and computed key columns `organization_templates.owner_key_scope`,
  `organizational_role_assignments.holder_key` and
  `organizational_role_assignments.scope_unit_key` use `nvarchar(128)`.
  Existing explicit non-key lengths are retained; only the 450-character
  convention length on indexed strings is overridden.
- `storyforge_schema` metadata keeps its base-model explicit lengths
  (`module_name` 64, `provider` 32, `initialized_at` 64).
- Other `string` properties get an explicit maximum length derived from their
  existing check constraint: `length(...)` bounds and `length(trim(...))`
  bounds set the column maximum, and enumerated `IN` checks use the longest
  literal. There is no unbounded fallback: a model string column without an
  explicit length or a check/enum length policy fails model customization.
- `DateTimeOffset` columns keep their round-trip string converter and use
  provider-mapped `nvarchar(33)`. `DateOnly` columns use provider-mapped
  `nvarchar(10)`.
- Two large JSON payload columns remain `nvarchar(max)` because their
  existing check bound of 20,000 characters exceeds SQL Server's 4,000
  character `nvarchar` maximum. Both keep an explicit model maximum length
  of 20,000 and their original check constraint:
  `template_instantiations.summary_json` and
  `template_update_proposals.diff_summary_json`.
- Values at the maximum allowed length pass insert and update tests. Values
  over a bound fail through SQL Server truncation or the check constraint.
  Existing unique keys, filtered indexes, foreign keys and tenant-scoped
  integrity checks remain in place.

## Calculated key and index widths

Maximum clustered key width is **512 bytes** (limit 900).
Maximum nonclustered key width is **1088 bytes** (limit 1700).
Widths are the sum of SQL Server `max_length` bytes for the key columns
(excluding included columns), matching the values SQL Server uses for
key-length warnings.

| Table | Key or index | Kind | Limit (bytes) | Calculated max (bytes) | Key columns |
|---|---|---|---:|---:|---|
| `organizational_role_assignments` | `org_role_assignments_active_unique` | nonclustered unique index | 1700 | 1088 bytes | organization_id:nvarchar(128), org_role_id:nvarchar(128), holder_kind:nvarchar(16), holder_key:nvarchar(128), scope_kind:nvarchar(16), scope_unit_key:nvarchar(128) |
| `organization_units` | `organization_units_active_sibling_name` | nonclustered unique index | 1700 | 912 bytes | organization_id:nvarchar(128), parent_unit_id:nvarchar(128), name_normalized:nvarchar(200) |
| `organization_units` | `organization_units_active_root_name` | nonclustered unique index | 1700 | 656 bytes | organization_id:nvarchar(128), name_normalized:nvarchar(200) |
| `organization_relationships` | `organization_relationships_active_unique` | nonclustered unique index | 1700 | 544 bytes | organization_id:nvarchar(128), target_organization_id:nvarchar(128), relationship_type:nvarchar(16) |
| `organization_unit_history` | `organization_unit_history_unit_valid_from` | nonclustered index | 1700 | 532 bytes | organization_id:nvarchar(128), unit_id:nvarchar(128), valid_from:nvarchar(10) |
| `template_instantiations` | `template_instantiations_org_version` | nonclustered index | 1700 | 530 bytes | organization_id:nvarchar(128), template_version_id:nvarchar(128), status:nvarchar(9) |
| `organization_unit_closure` | `organization_unit_closure_ancestor_depth` | nonclustered index | 1700 | 516 bytes | organization_id:nvarchar(128), ancestor_unit_id:nvarchar(128), depth:int(4) |
| `approval_authorities` | `AK_approval_authorities_organization_id_authority_id` | nonclustered unique constraint | 1700 | 512 bytes | organization_id:nvarchar(128), authority_id:nvarchar(128) |
| `organization_template_adoptions` | `ak_organization_template_adoptions_org_adoption` | nonclustered unique constraint | 1700 | 512 bytes | organization_id:nvarchar(128), adoption_id:nvarchar(128) |
| `organization_template_adoptions` | `IX_organization_template_adoptions_organization_id_template_version_id` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), template_version_id:nvarchar(128) |
| `organization_template_adoptions` | `organization_template_adoptions_active` | nonclustered unique index | 1700 | 512 bytes | organization_id:nvarchar(128), template_id:nvarchar(128) |
| `organization_template_versions` | `ak_organization_template_versions_org_version` | nonclustered unique constraint | 1700 | 512 bytes | organization_id:nvarchar(128), template_version_id:nvarchar(128) |
| `organization_template_versions` | `IX_organization_template_versions_organization_id_template_id` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), template_id:nvarchar(128) |
| `organization_templates` | `ak_organization_templates_org_template` | nonclustered unique constraint | 1700 | 512 bytes | organization_id:nvarchar(128), template_id:nvarchar(128) |
| `organization_templates` | `organization_templates_owner_key` | nonclustered unique index | 1700 | 512 bytes | owner_key_scope:nvarchar(128), key:nvarchar(128) |
| `organization_unit_closure` | `organization_unit_closure_descendant` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), descendant_unit_id:nvarchar(128) |
| `organization_unit_closure` | `PK_organization_unit_closure` | clustered primary key | 900 | 512 bytes | ancestor_unit_id:nvarchar(128), descendant_unit_id:nvarchar(128) |
| `organization_unit_history` | `organization_unit_history_parent` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), parent_unit_id:nvarchar(128) |
| `organization_units` | `AK_organization_units_organization_id_unit_id` | nonclustered unique constraint | 1700 | 512 bytes | organization_id:nvarchar(128), unit_id:nvarchar(128) |
| `organization_units` | `organization_units_parent` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), parent_unit_id:nvarchar(128) |
| `organizational_role_assignments` | `AK_organizational_role_assignments_organization_id_assignment_id` | nonclustered unique constraint | 1700 | 512 bytes | organization_id:nvarchar(128), assignment_id:nvarchar(128) |
| `organizational_role_assignments` | `org_role_assignments_org_role` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), org_role_id:nvarchar(128) |
| `organizational_role_assignments` | `org_role_assignments_scope_unit` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), scope_unit_id:nvarchar(128) |
| `organizational_role_authorities` | `IX_organizational_role_authorities_organization_id_org_role_id` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), org_role_id:nvarchar(128) |
| `organizational_role_authorities` | `org_role_authorities_org` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), authority_id:nvarchar(128) |
| `organizational_role_authorities` | `PK_organizational_role_authorities` | clustered primary key | 900 | 512 bytes | org_role_id:nvarchar(128), authority_id:nvarchar(128) |
| `organizational_role_responsibilities` | `IX_organizational_role_responsibilities_organization_id_org_role_id` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), org_role_id:nvarchar(128) |
| `organizational_role_responsibilities` | `org_role_responsibilities_org` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), responsibility_id:nvarchar(128) |
| `organizational_role_responsibilities` | `PK_organizational_role_responsibilities` | clustered primary key | 900 | 512 bytes | org_role_id:nvarchar(128), responsibility_id:nvarchar(128) |
| `organizational_roles` | `AK_organizational_roles_organization_id_org_role_id` | nonclustered unique constraint | 1700 | 512 bytes | organization_id:nvarchar(128), org_role_id:nvarchar(128) |
| `responsibility_assignments` | `AK_responsibility_assignments_organization_id_assignment_id` | nonclustered unique constraint | 1700 | 512 bytes | organization_id:nvarchar(128), assignment_id:nvarchar(128) |
| `responsibility_assignments` | `responsibility_assignments_agent` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), agent_id:nvarchar(128) |
| `responsibility_assignments` | `responsibility_assignments_human` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), human_member_id:nvarchar(128) |
| `responsibility_assignments` | `responsibility_assignments_org_definition` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), responsibility_id:nvarchar(128) |
| `responsibility_assignments` | `responsibility_assignments_org_role` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), org_role_id:nvarchar(128) |
| `responsibility_assignments` | `responsibility_assignments_position` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), position_id:nvarchar(128) |
| `responsibility_assignments` | `responsibility_assignments_scope_unit` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), scope_unit_id:nvarchar(128) |
| `responsibility_definitions` | `AK_responsibility_definitions_organization_id_responsibility_id` | nonclustered unique constraint | 1700 | 512 bytes | organization_id:nvarchar(128), responsibility_id:nvarchar(128) |
| `template_instantiations` | `IX_template_instantiations_organization_id_adoption_id` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), adoption_id:nvarchar(128) |
| `template_job_definition_duties` | `IX_template_job_definition_duties_organization_id_template_version_id` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), template_version_id:nvarchar(128) |
| `template_job_definition_duties` | `IX_template_job_definition_duties_template_version_id_template_job_def_id` | nonclustered index | 1700 | 512 bytes | template_version_id:nvarchar(128), template_job_def_id:nvarchar(128) |
| `template_job_definitions` | `AK_template_job_definitions_template_version_id_template_job_def_id` | nonclustered unique constraint | 1700 | 512 bytes | template_version_id:nvarchar(128), template_job_def_id:nvarchar(128) |
| `template_job_definitions` | `IX_template_job_definitions_organization_id_template_version_id` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), template_version_id:nvarchar(128) |
| `template_policy_associations` | `IX_template_policy_associations_organization_id_template_version_id` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), template_version_id:nvarchar(128) |
| `template_policy_associations` | `IX_template_policy_associations_template_version_id_target_template_role_def_id` | nonclustered index | 1700 | 512 bytes | template_version_id:nvarchar(128), target_template_role_def_id:nvarchar(128) |
| `template_policy_associations` | `IX_template_policy_associations_template_version_id_target_template_unit_def_id` | nonclustered index | 1700 | 512 bytes | template_version_id:nvarchar(128), target_template_unit_def_id:nvarchar(128) |
| `template_position_definitions` | `AK_template_position_definitions_template_version_id_template_position_def_id` | nonclustered unique constraint | 1700 | 512 bytes | template_version_id:nvarchar(128), template_position_def_id:nvarchar(128) |
| `template_position_definitions` | `IX_template_position_definitions_organization_id_template_version_id` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), template_version_id:nvarchar(128) |
| `template_position_definitions` | `IX_template_position_definitions_template_version_id_reports_to_template_position_def_id` | nonclustered index | 1700 | 512 bytes | template_version_id:nvarchar(128), reports_to_template_position_def_id:nvarchar(128) |
| `template_position_definitions` | `IX_template_position_definitions_template_version_id_template_job_def_id` | nonclustered index | 1700 | 512 bytes | template_version_id:nvarchar(128), template_job_def_id:nvarchar(128) |
| `template_position_definitions` | `template_position_definitions_version_unit` | nonclustered index | 1700 | 512 bytes | template_version_id:nvarchar(128), template_unit_def_id:nvarchar(128) |
| `template_position_responsibilities` | `IX_template_position_responsibilities_organization_id_template_version_id` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), template_version_id:nvarchar(128) |
| `template_position_responsibilities` | `IX_template_position_responsibilities_template_version_id_template_position_def_id` | nonclustered index | 1700 | 512 bytes | template_version_id:nvarchar(128), template_position_def_id:nvarchar(128) |
| `template_position_responsibilities` | `IX_template_position_responsibilities_template_version_id_template_responsibility_def_id` | nonclustered index | 1700 | 512 bytes | template_version_id:nvarchar(128), template_responsibility_def_id:nvarchar(128) |
| `template_position_responsibilities` | `PK_template_position_responsibilities` | clustered primary key | 900 | 512 bytes | template_position_def_id:nvarchar(128), template_responsibility_def_id:nvarchar(128) |
| `template_responsibility_definitions` | `AK_template_responsibility_definitions_template_version_id_template_responsibility_def_id` | nonclustered unique constraint | 1700 | 512 bytes | template_version_id:nvarchar(128), template_responsibility_def_id:nvarchar(128) |
| `template_responsibility_definitions` | `IX_template_responsibility_definitions_organization_id_template_version_id` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), template_version_id:nvarchar(128) |
| `template_role_authorities` | `IX_template_role_authorities_organization_id_template_version_id` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), template_version_id:nvarchar(128) |
| `template_role_authorities` | `IX_template_role_authorities_template_version_id_template_role_def_id` | nonclustered index | 1700 | 512 bytes | template_version_id:nvarchar(128), template_role_def_id:nvarchar(128) |
| `template_role_definitions` | `AK_template_role_definitions_template_version_id_template_role_def_id` | nonclustered unique constraint | 1700 | 512 bytes | template_version_id:nvarchar(128), template_role_def_id:nvarchar(128) |
| `template_role_definitions` | `IX_template_role_definitions_organization_id_template_version_id` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), template_version_id:nvarchar(128) |
| `template_role_responsibilities` | `IX_template_role_responsibilities_organization_id_template_version_id` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), template_version_id:nvarchar(128) |
| `template_role_responsibilities` | `IX_template_role_responsibilities_template_version_id_template_responsibility_def_id` | nonclustered index | 1700 | 512 bytes | template_version_id:nvarchar(128), template_responsibility_def_id:nvarchar(128) |
| `template_role_responsibilities` | `IX_template_role_responsibilities_template_version_id_template_role_def_id` | nonclustered index | 1700 | 512 bytes | template_version_id:nvarchar(128), template_role_def_id:nvarchar(128) |
| `template_role_responsibilities` | `PK_template_role_responsibilities` | clustered primary key | 900 | 512 bytes | template_role_def_id:nvarchar(128), template_responsibility_def_id:nvarchar(128) |
| `template_schedule_expectations` | `IX_template_schedule_expectations_organization_id_template_version_id` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), template_version_id:nvarchar(128) |
| `template_schedule_expectations` | `IX_template_schedule_expectations_template_version_id_target_template_position_def_id` | nonclustered index | 1700 | 512 bytes | template_version_id:nvarchar(128), target_template_position_def_id:nvarchar(128) |
| `template_schedule_expectations` | `IX_template_schedule_expectations_template_version_id_target_template_role_def_id` | nonclustered index | 1700 | 512 bytes | template_version_id:nvarchar(128), target_template_role_def_id:nvarchar(128) |
| `template_schedule_expectations` | `IX_template_schedule_expectations_template_version_id_target_template_unit_def_id` | nonclustered index | 1700 | 512 bytes | template_version_id:nvarchar(128), target_template_unit_def_id:nvarchar(128) |
| `template_unit_definitions` | `AK_template_unit_definitions_template_version_id_template_unit_def_id` | nonclustered unique constraint | 1700 | 512 bytes | template_version_id:nvarchar(128), template_unit_def_id:nvarchar(128) |
| `template_unit_definitions` | `IX_template_unit_definitions_organization_id_template_version_id` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), template_version_id:nvarchar(128) |
| `template_unit_definitions` | `IX_template_unit_definitions_template_version_id_parent_template_unit_def_id` | nonclustered index | 1700 | 512 bytes | template_version_id:nvarchar(128), parent_template_unit_def_id:nvarchar(128) |
| `template_unit_responsibilities` | `IX_template_unit_responsibilities_organization_id_template_version_id` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), template_version_id:nvarchar(128) |
| `template_unit_responsibilities` | `IX_template_unit_responsibilities_template_version_id_template_responsibility_def_id` | nonclustered index | 1700 | 512 bytes | template_version_id:nvarchar(128), template_responsibility_def_id:nvarchar(128) |
| `template_unit_responsibilities` | `IX_template_unit_responsibilities_template_version_id_template_unit_def_id` | nonclustered index | 1700 | 512 bytes | template_version_id:nvarchar(128), template_unit_def_id:nvarchar(128) |
| `template_unit_responsibilities` | `PK_template_unit_responsibilities` | clustered primary key | 900 | 512 bytes | template_unit_def_id:nvarchar(128), template_responsibility_def_id:nvarchar(128) |
| `template_update_proposals` | `IX_template_update_proposals_organization_id_adoption_id` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), adoption_id:nvarchar(128) |
| `template_update_proposals` | `IX_template_update_proposals_organization_id_from_version_id` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), from_version_id:nvarchar(128) |
| `template_update_proposals` | `IX_template_update_proposals_organization_id_to_version_id` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), to_version_id:nvarchar(128) |
| `template_workflow_associations` | `IX_template_workflow_associations_organization_id_template_version_id` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), template_version_id:nvarchar(128) |
| `template_workflow_associations` | `IX_template_workflow_associations_template_version_id_target_template_position_def_id` | nonclustered index | 1700 | 512 bytes | template_version_id:nvarchar(128), target_template_position_def_id:nvarchar(128) |
| `template_workflow_associations` | `IX_template_workflow_associations_template_version_id_target_template_role_def_id` | nonclustered index | 1700 | 512 bytes | template_version_id:nvarchar(128), target_template_role_def_id:nvarchar(128) |
| `template_workflow_associations` | `IX_template_workflow_associations_template_version_id_target_template_unit_def_id` | nonclustered index | 1700 | 512 bytes | template_version_id:nvarchar(128), target_template_unit_def_id:nvarchar(128) |
| `template_workforce_requirements` | `IX_template_workforce_requirements_organization_id_template_version_id` | nonclustered index | 1700 | 512 bytes | organization_id:nvarchar(128), template_version_id:nvarchar(128) |
| `template_workforce_requirements` | `IX_template_workforce_requirements_template_version_id_target_template_position_def_id` | nonclustered index | 1700 | 512 bytes | template_version_id:nvarchar(128), target_template_position_def_id:nvarchar(128) |
| `template_workforce_requirements` | `PK_template_workforce_requirements` | clustered primary key | 900 | 512 bytes | template_version_id:nvarchar(128), requirement_id:nvarchar(128) |
| `approval_authorities` | `AK_approval_authorities_organization_id_authority_code` | nonclustered unique constraint | 1700 | 456 bytes | organization_id:nvarchar(128), authority_code:nvarchar(100) |
| `template_role_authorities` | `PK_template_role_authorities` | clustered primary key | 900 | 456 bytes | template_role_def_id:nvarchar(128), authority_code:nvarchar(100) |
| `organizational_roles` | `AK_organizational_roles_organization_id_code` | nonclustered unique constraint | 1700 | 384 bytes | organization_id:nvarchar(128), code:nvarchar(64) |
| `responsibility_definitions` | `AK_responsibility_definitions_organization_id_code` | nonclustered unique constraint | 1700 | 384 bytes | organization_id:nvarchar(128), code:nvarchar(64) |
| `template_job_definitions` | `AK_template_job_definitions_template_version_id_element_key` | nonclustered unique constraint | 1700 | 384 bytes | template_version_id:nvarchar(128), element_key:nvarchar(64) |
| `template_position_definitions` | `AK_template_position_definitions_template_version_id_element_key` | nonclustered unique constraint | 1700 | 384 bytes | template_version_id:nvarchar(128), element_key:nvarchar(64) |
| `template_responsibility_definitions` | `AK_template_responsibility_definitions_template_version_id_element_key` | nonclustered unique constraint | 1700 | 384 bytes | template_version_id:nvarchar(128), element_key:nvarchar(64) |
| `template_role_definitions` | `AK_template_role_definitions_template_version_id_element_key` | nonclustered unique constraint | 1700 | 384 bytes | template_version_id:nvarchar(128), element_key:nvarchar(64) |
| `template_unit_definitions` | `AK_template_unit_definitions_template_version_id_element_key` | nonclustered unique constraint | 1700 | 384 bytes | template_version_id:nvarchar(128), element_key:nvarchar(64) |
| `organization_units` | `organization_units_active_code` | nonclustered unique index | 1700 | 336 bytes | organization_id:nvarchar(128), code:nvarchar(40) |
| `organization_template_adoptions` | `organization_template_adoptions_org` | nonclustered index | 1700 | 276 bytes | organization_id:nvarchar(128), status:nvarchar(10) |
| `organization_template_versions` | `organization_template_versions_template_status` | nonclustered index | 1700 | 276 bytes | template_id:nvarchar(128), status:nvarchar(10) |
| `organizational_role_assignments` | `org_role_assignments_org_status` | nonclustered index | 1700 | 276 bytes | organization_id:nvarchar(128), status:nvarchar(10) |
| `organization_sync_outbox` | `organization_sync_outbox_org` | nonclustered index | 1700 | 274 bytes | organization_id:nvarchar(128), state:nvarchar(9) |
| `template_update_proposals` | `template_update_proposals_org_status` | nonclustered index | 1700 | 274 bytes | organization_id:nvarchar(128), status:nvarchar(9) |
| `approval_authorities` | `approval_authorities_org_status` | nonclustered index | 1700 | 272 bytes | organization_id:nvarchar(128), status:nvarchar(8) |
| `organizational_roles` | `organizational_roles_org_status` | nonclustered index | 1700 | 272 bytes | organization_id:nvarchar(128), status:nvarchar(8) |
| `responsibility_definitions` | `responsibility_definitions_org_status` | nonclustered index | 1700 | 272 bytes | organization_id:nvarchar(128), status:nvarchar(8) |
| `organization_relationships` | `organization_relationships_source` | nonclustered index | 1700 | 268 bytes | organization_id:nvarchar(128), status:nvarchar(6) |
| `organization_relationships` | `organization_relationships_target` | nonclustered index | 1700 | 268 bytes | target_organization_id:nvarchar(128), status:nvarchar(6) |
| `organization_template_versions` | `AK_organization_template_versions_template_id_version_no` | nonclustered unique constraint | 1700 | 260 bytes | template_id:nvarchar(128), version_no:int(4) |
| `template_job_definition_duties` | `PK_template_job_definition_duties` | clustered primary key | 900 | 260 bytes | template_job_def_id:nvarchar(128), sort_order:int(4) |
| `template_unit_definitions` | `template_unit_definitions_version_sort` | nonclustered index | 1700 | 260 bytes | template_version_id:nvarchar(128), sort_order:int(4) |
| `approval_authorities` | `PK_approval_authorities` | clustered primary key | 900 | 256 bytes | authority_id:nvarchar(128) |
| `organization_relationships` | `PK_organization_relationships` | clustered primary key | 900 | 256 bytes | relationship_id:nvarchar(128) |
| `organization_sync_outbox` | `AK_organization_sync_outbox_outbox_id` | nonclustered unique constraint | 1700 | 256 bytes | outbox_id:nvarchar(128) |
| `organization_sync_outbox` | `IX_organization_sync_outbox_outbox_id` | nonclustered unique index | 1700 | 256 bytes | outbox_id:nvarchar(128) |
| `organization_template_adoptions` | `PK_organization_template_adoptions` | clustered primary key | 900 | 256 bytes | adoption_id:nvarchar(128) |
| `organization_template_versions` | `PK_organization_template_versions` | clustered primary key | 900 | 256 bytes | template_version_id:nvarchar(128) |
| `organization_templates` | `IX_organization_templates_owner_organization_id` | nonclustered index | 1700 | 256 bytes | owner_organization_id:nvarchar(128) |
| `organization_templates` | `PK_organization_templates` | clustered primary key | 900 | 256 bytes | template_id:nvarchar(128) |
| `organization_unit_history` | `organization_unit_history_open` | nonclustered unique index | 1700 | 256 bytes | unit_id:nvarchar(128) |
| `organization_unit_history` | `PK_organization_unit_history` | clustered primary key | 900 | 256 bytes | history_id:nvarchar(128) |
| `organization_units` | `PK_organization_units` | clustered primary key | 900 | 256 bytes | unit_id:nvarchar(128) |
| `organizational_role_assignments` | `org_role_assignments_agent` | nonclustered index | 1700 | 256 bytes | agent_id:nvarchar(128) |
| `organizational_role_assignments` | `org_role_assignments_human` | nonclustered index | 1700 | 256 bytes | human_member_id:nvarchar(128) |
| `organizational_role_assignments` | `PK_organizational_role_assignments` | clustered primary key | 900 | 256 bytes | assignment_id:nvarchar(128) |
| `organizational_roles` | `PK_organizational_roles` | clustered primary key | 900 | 256 bytes | org_role_id:nvarchar(128) |
| `organizations` | `PK_organizations` | clustered primary key | 900 | 256 bytes | organization_id:nvarchar(128) |
| `responsibility_assignments` | `PK_responsibility_assignments` | clustered primary key | 900 | 256 bytes | assignment_id:nvarchar(128) |
| `responsibility_definitions` | `PK_responsibility_definitions` | clustered primary key | 900 | 256 bytes | responsibility_id:nvarchar(128) |
| `template_instantiations` | `PK_template_instantiations` | clustered primary key | 900 | 256 bytes | instantiation_id:nvarchar(128) |
| `template_job_definitions` | `PK_template_job_definitions` | clustered primary key | 900 | 256 bytes | template_job_def_id:nvarchar(128) |
| `template_job_definitions` | `template_job_definitions_version` | nonclustered index | 1700 | 256 bytes | template_version_id:nvarchar(128) |
| `template_policy_associations` | `PK_template_policy_associations` | clustered primary key | 900 | 256 bytes | association_id:nvarchar(128) |
| `template_position_definitions` | `PK_template_position_definitions` | clustered primary key | 900 | 256 bytes | template_position_def_id:nvarchar(128) |
| `template_responsibility_definitions` | `PK_template_responsibility_definitions` | clustered primary key | 900 | 256 bytes | template_responsibility_def_id:nvarchar(128) |
| `template_role_definitions` | `PK_template_role_definitions` | clustered primary key | 900 | 256 bytes | template_role_def_id:nvarchar(128) |
| `template_schedule_expectations` | `PK_template_schedule_expectations` | clustered primary key | 900 | 256 bytes | expectation_id:nvarchar(128) |
| `template_unit_definitions` | `PK_template_unit_definitions` | clustered primary key | 900 | 256 bytes | template_unit_def_id:nvarchar(128) |
| `template_update_proposals` | `PK_template_update_proposals` | clustered primary key | 900 | 256 bytes | proposal_id:nvarchar(128) |
| `template_workflow_associations` | `PK_template_workflow_associations` | clustered primary key | 900 | 256 bytes | association_id:nvarchar(128) |
| `template_workforce_requirements` | `template_workforce_requirements_version` | nonclustered index | 1700 | 256 bytes | template_version_id:nvarchar(128) |
| `storyforge_schema` | `PK_storyforge_schema` | clustered primary key | 900 | 128 bytes | module_name:nvarchar(64) |
| `organization_templates` | `organization_templates_visibility` | nonclustered index | 1700 | 46 bytes | visibility:nvarchar(13), status:nvarchar(10) |
| `organization_relationships` | `organization_relationships_type` | nonclustered index | 1700 | 32 bytes | relationship_type:nvarchar(16) |
| `organization_sync_outbox` | `organization_sync_outbox_pending` | nonclustered index | 1700 | 26 bytes | state:nvarchar(9), sequence:bigint(8) |
| `organizations` | `organizations_status` | nonclustered index | 1700 | 16 bytes | status:nvarchar(8) |
| `organization_sync_outbox` | `PK_organization_sync_outbox` | clustered primary key | 900 | 8 bytes | sequence:bigint(8) |

## Verification

- `OrganizationSqlServerTestsKeyLengths` captures SQL Server `InfoMessage`
  output while executing the provider create script and asserts zero
  key-length warnings.
- The same test queries `sys.indexes` and `sys.columns`, asserts every
  clustered key is at most 900 bytes and every nonclustered key at most
  1700 bytes, and asserts only the two large JSON columns remain
  `nvarchar(max)`.
- Maximum-length insert and update tests cover organization, template,
  draft version, both 20,000-character JSON payload columns (`summary_json`
  and `diff_summary_json`), unit, closure, role, authority, role authority and
  role-assignment rows, including the 1,088-byte
  `org_role_assignments_active_unique` index. Over-limit updates and
  duplicate keys fail as expected.
- Schema validation rejects any key whose actual catalog width exceeds the
  SQL Server clustered or nonclustered limit; a direct catalog test covers
  both over-limit branches.

See [Organization SQL Server EF provider path](organization-sqlserver-provider.md).
