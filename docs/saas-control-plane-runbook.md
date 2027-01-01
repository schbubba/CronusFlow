# SaaS control-plane operator runbook

Status: **Phase 1 foundation runbook, 2027-01-01.** It documents the local
operator CLI/API, platform-role bootstrap, account and organization
administration, provisioning jobs, lifecycle transitions, support access,
data export/deletion contracts, and the `P0-ACCT-1` ownership-transfer
runbook. It does not enable hosted traffic, customer billing, a public
customer UI, managed RDS, RLS or a live identity provider.

Related records:
[operator guide](operator-guide.md),
[SaaS domain model](design/saas-domain-model.md),
[module lifecycle and object-storage contracts](design/saas-platform-module-lifecycle-contracts.md),
[Phase 1 acceptance evidence](reports/saas-phase1-control-plane-evidence-2027-01-01.md)
and [documentation index](README.md).

## 1. Safety boundary

- Self-hosted SQLite and local authentication stay unchanged. The hosted
  control-plane directory must be separate and must not contain self-hosted
  `app.db`, `runs.db` or a shared `org_local` data area. The hosted startup
  guard refuses that directory and creates only `platform.db`.
- The control plane stores accounts, operators, roles, jobs, lifecycle events
  and audit records. It stores no customer project, workflow, run, artifact,
  organization-unit or raw business data.
- Platform operators have platform-role rows only. Organization and tenant
  roles are denied on control-plane routes and are never granted through the
  platform role table.
- Every platform and lifecycle action writes a platform audit event in the same
  transaction as the state change. Invalid transitions fail closed.

## 2. Operator bootstrap and platform roles

1. Choose an empty hosted data directory, for example `C:\cronusflow-hosted`.
2. Bootstrap the first platform operator locally (SSO-ready identity fields;
   MFA is required by the record and enforced in Phase 2):

   ```text
   CronusFlow.App platform bootstrap --id op_owner \
     --issuer <issuer> --subject <subject> --name "<display name>" \
     --email <email> --data <hosted-dir> --json
   ```

3. The first operator receives `platform_owner`. Later operators need
   `--requested-by <platform_owner_id>`.
4. Assign roles only from `platform_owner`, `platform_admin`,
   `platform_support`, `platform_billing` and `platform_readonly`. Account and
   organization role names are rejected as platform roles. Only
   `platform_owner` and `platform_admin` can mutate account or organization
   lifecycle state; `platform_support` is read-only for lifecycle changes.
5. Check health and confirm `sharedOrgLocalExposed=false`,
   `hostedTrafficEnabled=false` and `billingEnabled=false`:

   ```text
   CronusFlow.App platform status --data <hosted-dir> --json
   ```

## 3. Account and organization administration

All operator actions take `--operator <operator_id>` and `--data <hosted-dir>`.
Use `--json` for machine-readable output.

```text
platform account create --account <id> --name "<name>" --slug <slug> \
  --region us-east-1 --billing-email <email> --operator <op> --data <dir>
platform account list --operator <op> --data <dir>
platform account show --account <id> --operator <op> --data <dir>
platform account add-member --account <id> --member <id> --user <user-id> --operator <op> --data <dir>
platform account accept-member --account <id> --member <id> --operator <op> --data <dir>
platform account grant-role --account <id> --member <id> --role account_owner --operator <op> --data <dir>
platform account revoke-role --account <id> --assignment <id> --operator <op> --data <dir>
platform account link-organization --account <id> --organization <org-id> \
  --relationship primary --operator <op> --data <dir>
```

Rules enforced by the domain and schema:

- Account status is `pending`, `active`, `grace`, `suspended`, `terminating`,
  `terminated` or `deleted`. New accounts start `pending`; provisioning
  activates them.
- Slugs are unique and lower-case `a-z`, `0-9` and `-`. Data regions must exist
  in `data_regions` (`us-east-1` is the default; `eu-west-1` is also seeded).
- Account members are unique per account while not removed. Account roles are
  `account_owner`, `account_admin`, `account_billing` and `account_member`.
- Only an active member can receive a role. The last active `account_owner`
  role cannot be revoked; add a verified replacement first.
- An account has at most one active primary organization link. An organization
  can have at most one active account link.
- Account profile updates use `row_version`; a stale version returns
  `platform.row_version_conflict`.
- Roles, membership and organization links are audited and use partial unique
  indexes for active rows.

## 4. Provisioning jobs and lifecycle transitions

```text
platform job enqueue-account --idempotency <key> --account <id> \
  --organization <org-id> --organization-name "<name>" --name "<account name>" \
  --slug <slug> --region us-east-1 --billing-email <email> \
  --owner-user <user-id> --operator <op> --data <dir>
platform job list --operator <op> --data <dir>
platform job show --job <job-id> --operator <op> --data <dir>
platform job run --worker <worker-id> --operator <op> --data <dir>

platform lifecycle account --account <id> --action <action> --operator <op> --data <dir>
platform lifecycle organization --account <id> --organization <org-id> \
  --action <disable_organization|enable_organization> --operator <op> --data <dir>
platform audit list --operator <op> --data <dir>
```

Provisioning jobs use a durable lease (`lease_owner`, `lease_expires_at`),
`attempt` count, `available_at` retry time, idempotency key and step checkpoints
(`account_prepared`, `organization_provisioned`, `organization_linked`,
`account_activated`). Duplicate requests with the same idempotency key return
the existing job/account; reusing a key for a different request is rejected.
A worker that loses its lease cannot complete or fail the job. The runner
retries failed steps with bounded attempts and records terminal failure
evidence in the job and audit table.

The host composition supplies the organization provisioning adapter through
the `IOrganizationProvisioningPort` contract. The control-plane CLI
composition has no customer-module adapter and fails closed if an account or
organization provisioning step needs one; do not attach a raw `app.db` writer
to the control-plane module.

Lifecycle actions:

| Scope | Action | Allowed from → to |
|---|---|---|
| Account | `activate_account` | `pending` → `active` |
| Account | `start_grace` | `active` → `grace` |
| Account | `suspend_account` | `active`/`grace` → `suspended` |
| Account | `resume_account` | `suspended` → `active` |
| Account | `request_termination` | `active`/`grace`/`suspended` → `terminating` |
| Account | `complete_termination` | `terminating` → `terminated` |
| Account | `complete_deletion` | `terminated` → `deleted` |
| Organization link | `disable_organization` | `active` → `disabled` |
| Organization link | `enable_organization` | `disabled` → `active` |

Only `platform_owner` and `platform_admin` can call lifecycle transitions;
`platform_support` is denied and the denied attempt is audited. The same
transition repeated after success is idempotent (no second event or audit
row). Suspension changes only account status and preserves members, roles and
organization links. Organization actions update only the
`AccountOrganization` link and lifecycle/audit events; they do not rewrite
organization history. A failed transaction (for example an audit id conflict)
rolls back the state change, lifecycle event and audit row together.

## 5. Ownership transfer operator runbook (`P0-ACCT-1`)

Ownership transfer is platform-assisted and audited, not self-service.
Self-service transfer stays deferred until after MVSR. Break-glass is only for
imminent outage or data loss, requires two platform operator approvals, a
strict reason, automatic expiry, read-only default and post-incident review,
and is never used for routine transfer or to bypass consent.

### 5.1 Account owner transfer

1. Verify the current owner's identity and active `account_owner` role.
2. Verify the proposed new owner is an active member of the same account and
   has a matching user identity.
3. Record an `AccountOwnershipTransfer` with kind `account_owner`,
   `RequestedByActorType`/`RequestedByActorId`, `current_owner_member_id`,
   `proposed_new_owner_user_id`, `proposed_new_owner_member_id` and a reason.
   The current owner requests it, or a platform operator does so with a
   recorded reason under the documented exception policy when the owner is
   unavailable. Operator CLI:

   ```text
   platform ownership request --operator <platform_admin> --transfer <id> \
     --account <account_id> --kind account_owner --current-owner <owner_member_id> \
     --proposed-user <new_user_id> --proposed-member <new_member_id> \
     --reason "<verified reason>" --data <hosted-dir> --json
   ```

4. Record explicit consent from both the current owner and the proposed owner.
   The consent actor must be the exact active owner member recorded on the
   transfer; any other customer actor is denied (`platform.access_denied`).
   The transfer moves to `consented` only when required consents exist.

   ```text
   platform ownership consent --transfer <id> --kind current_owner \
     --customer <owner_member_id> --data <hosted-dir> --json
   platform ownership consent --transfer <id> --kind proposed_owner \
     --customer <new_member_id> --data <hosted-dir> --json
   ```

   The CLI records the customer's consent evidence in Phase 1. A hosted
   customer-facing consent route with authenticated customer identity is
   Phase 2 work; never record consent from any actor other than the named
   owner member.
5. Approve as a platform operator (`platform_owner` or `platform_admin`).
   Approval before all consents exist is rejected (`consent_required`).

   ```text
   platform ownership approve --operator <platform_admin> --transfer <id> \
     --note "<verification note>" --data <hosted-dir> --json
   ```

6. Complete as a platform operator or system actor. Completion grants the
   replacement owner role before revoking the current owner role, so the
   account never loses its last active owner. The transfer moves to
   `completed`, with lifecycle/audit evidence.

   ```text
   platform ownership complete --operator <platform_admin> --transfer <id> \
     --data <hosted-dir> --json
   ```

7. Cancel an open transfer with a reason if either owner withdraws or the
   replacement is no longer valid. Completed transfers cannot be cancelled.
   Only a platform owner/admin or a consenting owner on the transfer can
   cancel.

   ```text
   platform ownership cancel --operator <platform_admin> --transfer <id> \
     --reason "<reason>" --data <hosted-dir> --json
   ```

8. Inspect a transfer or list account transfers with `platform ownership show`
   or `platform ownership list` (both require `--operator`).

### 5.2 Organization move between accounts

1. Confirm the target account exists and is `active`, and that it has an
   active `account_owner` member who will consent.
2. Confirm there is no pending provisioning or deletion work for the
   organization; the request is refused with `pending_jobs` while work is open.
3. Request an `AccountOwnershipTransfer` with kind `organization_move`, the
   source account, `organization_id`, `target_account_id`, current owner
   member, organization owner member and reason. The current owner member must
   hold the active `account_owner` role in the source account; the
   organization owner member must be an active member of the source account.

   ```text
   platform ownership request --operator <platform_admin> --transfer <id> \
     --account <source_account_id> --kind organization_move \
     --organization <org_id> --target-account <target_account_id> \
     --current-owner <source_owner_member_id> --organization-owner <org_owner_member_id> \
     --reason "<verified reason>" --data <hosted-dir> --json
   ```

4. Record consent from the source account owner (`current_owner`), the
   organization owner (`organization_owner`, bound to the recorded active
   member) and the target account owner (`target_account_owner`, who must be
   an active member holding `account_owner` in the target account):

   ```text
   platform ownership consent --transfer <id> --kind current_owner \
     --customer <source_owner_member_id> --data <hosted-dir> --json
   platform ownership consent --transfer <id> --kind organization_owner \
     --customer <org_owner_member_id> --data <hosted-dir> --json
   platform ownership consent --transfer <id> --kind target_account_owner \
     --customer <target_owner_member_id> --data <hosted-dir> --json
   ```

5. Approve as a platform operator (`platform_owner` or `platform_admin`), then
   complete with the same `ownership approve` and `ownership complete`
   commands as 5.1.
6. Completion removes the source `AccountOrganization` link, creates an active
   link in the target account (primary if the target has no active primary,
   otherwise subordinate), and writes audit evidence. The organization ID,
   tenant data and project history do not change. The billing provider handles
   any account-level billing delta with an audited commercial exception where
   needed.

### 5.3 Last-owner guard

An account must always keep at least one active `account_owner`. Revoking the
only active owner role fails with `platform.last_owner`; add and accept a
verified replacement owner first. Ownership completion grants the new owner
before revoking the old owner, so it preserves this invariant.

## 6. Support access, export and deletion contracts

Phase 1 exposes the support-access, export and deletion state machines as
contracts/services on `PlatformControlPlane` (`Support`, `Exports`,
`Deletions`), not as operator CLI or HTTP routes. Their operator/customer HTTP
routes and full hosted lifecycle consumers are Phase 2/6 and #1355–#1358 work;
the contract rules below are enforced by the services and tests.

- `SupportAccessGrant` scopes are `account_metadata`, `organization_read`,
  `organization_write` and `diagnostic_bundle`. Account scopes have no
  organization. Organization scopes require a link to the account.
  `organization_write` requires customer consent user id and reference.
- A requester cannot approve the same grant. Grants are `requested` →
  `approved` → `active`, then `expired` or `revoked`, or `denied` from
  `requested`. Active duplicates for the same requester/account/organization/
  scope are rejected by a partial unique index. Support grants never grant
  platform roles.
- `DataExportJob` is queued → running → ready, or failed/cancelled/expired.
  It requires an active organization link. A support-grant export requires an
  active `organization_read`/`organization_write` grant for the same
  organization and a platform operator actor.
- `DeletionJob` is queued → running → verifying → succeeded, or failed with
  retry to queued. Success requires a certificate object key and SHA-256.
  Organization deletion requires an organization link; it fails closed while
  an ownership move has pending work.
- Evidence and counts are recorded per module by the module hook contracts.
  `PlatformModuleOperationReport.Complete` is true only when every reviewed
  module hook is registered and succeeded (`Succeeded` only says registered
  hooks did not fail, while `PendingModules` may still be non-empty). Hosted
  deletion must fail closed unless `Complete` is true and must not issue a
  deletion certificate while any module hook is pending or failed. The
  object-storage contract is consumed by the hosted lifecycle work in
  #1355–#1358; the full hosted storage adapter remains future work.

## 7. Audit and evidence checks

```text
platform audit list --operator <op> --data <dir> --json
```

Every operator bootstrap/role change, account/member/role/link change,
provisioning enqueue/run/failure, lifecycle transition, support grant, export,
deletion job and ownership transfer writes an audit row. Failed or denied
control-plane authorization attempts are recorded with outcome `denied`.
