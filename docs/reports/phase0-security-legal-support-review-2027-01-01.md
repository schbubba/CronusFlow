# Phase 0 security, legal and support review

Status: Phase 0 planning review recorded 2027-01-01 for issue #1302. It
updates the threat model and records legal/licence scope and support/SLA
staffing assumptions. It is **not** legal advice, legal clearance, a
compliance certification, an independent security assessment or an approved
SLA. No production code, schema or vendor account was created.

Related records: [SaaS security model](../design/saas-security-model.md) §6–§8,
[Phase 0 decision log](../design/saas-phase0-decision-log.md) `P0-SEC-1`,
`P0-LEGAL-1` and `P0-SUPPORT-1`, [SaaS support model currently in force](../support.md),
[identity and billing evaluation](identity-billing-vendor-evaluation-2027-01-01.md)
and [raw-store isolation decision](../design/saas-raw-store-isolation.md).

## 1. Threat model update

The canonical threat table is in
[saas-security-model.md](../design/saas-security-model.md) §6. It keeps T1–T16
and adds **T17–T22**: identity-provider/OIDC compromise; billing/MoR tampering
or data handling; residency/subprocessor/backup exposure; account ownership
transfer/privilege escalation; support/SLA staffing/key-person gap; and
legal/licence/terms failure. Each canonical row names the boundary, Proposed
controls and required verification. All new controls remain Proposed until
implemented and verified; existence of a row is not evidence that the control
passes. The pooled no-go criteria below are the Phase 0 gate record.

## 2. Pooled no-go criteria

The service is not offered in pooled hosted mode while any of these is true.
These criteria supplement the launch gates in
[saas-security-model.md](../design/saas-security-model.md) §7.3.

1. Tenant isolation fails in the managed RDS proof, including cross-tenant
   read, write, insert, update, delete, missing/wrong tenant context or
   context surviving pooled connection reuse (#1323, #1298).
2. Pooled SQL Server proof has an unresolved isolation/role/context-reset or
   schema-initialization blocker, or the managed target has not confirmed the
   approved build, collation and provider limits. PostgreSQL pooled mode
   stays disabled until its own live forced-RLS proof passes (`P0-PG-1`).
3. A hosted module area lacks its own proof, RLS/role coverage, security
   review and required approvals (`P0-LAUNCH-1`); another area's proof is
   never sufficient.
4. Backup/restore, export or deletion validation shows another tenant's data
   can be restored or exposed, or deletion leaves tenant data, files, secrets
   or verification gaps (T13; #1305/#1298).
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

## 3. Legal, licence and terms scope

Current facts: `LICENSE` is proprietary/all-rights-reserved; final wording
and contracting entity name are not settled. Third-party dependencies and
assets have existing provenance/supply-chain records
([docs/provenance.md](../provenance.md) and
[docs/supply-chain/README.md](../supply-chain/README.md)). Nothing in this
review changes the licence or claims legal clearance.

Counsel review is required before paid hosted launch for:

- terms of service, acceptable use, account/organization responsibilities and
  suspension/termination rights;
- privacy notice, DPA, subprocessor list, data-processing locations,
  cross-border support access, retention/deletion schedule, export format and
  deletion certificate wording;
- licence wording, contracting entity name, IP ownership, feedback/licence
  grants and third-party notice obligations;
- refund, credit, cancellation, grace, dunning and failed-payment terms,
  including interplay with the merchant-of-record;
- data-residency statements (single-region customer data in `us-east-1` with
  vendor metadata/backups disclosed outside the region), security disclosure
  and safe-harbour wording;
- liability, indemnity, warranty disclaimers, insurance and enterprise
  order-form/DPA terms;
- tax/invoicing responsibility split with the MoR and any customer tax
  identifiers or exemption handling;
- support/SLA disclaimers and any future contractual SLA.

Compliance scope: SOC 2, ISO 27001/27701, HIPAA or PCI DSS certification is
not claimed. PCI payment data remains with the billing provider; StoryForge
stores no card data. Any future certification needs separate scope, evidence,
budget and audit. Public security/trust claims must match verified evidence
only. This review does not replace counsel, a DPA, or an independent security
assessment.

## 4. Support and SLA planning assumptions

Current model in [docs/support.md](../support.md) remains in force:
best-effort GitHub issues only, internal response targets, no contractual SLA,
no 24x7 coverage, no monitored email/phone/chat channel, self-hosted scope
only. Hosted cloud support is out of scope today and must not be advertised.

Planning assumptions for a paid hosted service (not an offer or commitment):

- **Pilot:** business-hours, maintainer-led support through a documented
  channel (to be created and published before any paid hosted customer),
  triage against the existing severity definitions, security reports through
  the documented private path, and best-effort escalation outside business
  hours. No 24x7 or contractual SLA claim.
- **Before GA:** name a support lead, at least one backup maintainer and an
  on-call/escalation rotation with contact details and response expectations;
  publish hosted support channel, hours, severity/first-response targets,
  incident/status communication, maintenance notice and security reporting
  path; implement consented support access and dual-approved break-glass;
  staff and fund the plan (`P0-SUPPORT-1`).
- **Critical/security incidents:** initial triage as Critical or High until
  assessed; escalate to the platform owner and security owner immediately;
  never post exploit details or customer personal data in public issues.
- **SLA:** no contractual SLA, uptime guarantee, credit or remedy is approved
  here. Any paid SLA needs a named owner, measured SLOs, staffing/cost model,
  legal review and a decision-log entry. Support staffing cost is included
  as a placeholder in the [hosted cost model](hosted-cost-model-2027-01-01.md)
  §4.
- **Owner:** `schbubba` is the interim owner for support process and
  staffing prerequisites; the support lead/on-call roles remain unstaffed
  until named and recorded in `docs/handover.md` or a later decision.

## 5. Follow-ups and launch gates

- Phase 1/2: implement and test identity mapping, account roles/MFA,
  support-access consent and transfer runbooks (with ownership transfer
  follow-ups under `P0-ACCT-1`).
- Phase 5: billing webhook/reconciliation tests, MoR contract/DPA and refund/
  tax terms.
- Phase 8 / launch: complete T17–T22 evidence, counsel review, funded support
  staffing and no-go checklist sign-off; link the evidence in the Phase 0
  decision log and security model §7.3.
- Keep #1323 honestly blocked: no managed RDS proof exists yet, and this
  review does not change the no-go status of pooled hosted mode.
