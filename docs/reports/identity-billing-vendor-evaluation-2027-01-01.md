# Customer identity, billing vendor and initial residency evaluation

Status: Phase 0 planning evaluation recorded 2027-01-01 for issues #1300 and
#1329. This is a selection direction, not a signed contract or legal
clearance. No vendor account, data-processing agreement, dependency or
production configuration was created. Vendor terms, prices and subprocessor
locations must be rechecked before contracting.

Related records: [SaaS Phase 0 decision log](../design/saas-phase0-decision-log.md)
`P0-ID-1`, `P0-BILL-1` and `P0-REG-1`,
[SaaS architecture](../design/saas-architecture.md) §5.3.1 and §8,
[SaaS commercial model](../design/saas-commercial-model.md) §6 and §9.3,
[SaaS security model](../design/saas-security-model.md) §4 and §7.3 and
[hosted cost model](hosted-cost-model-2027-01-01.md).

## 1. Recommendation

| Area | Recommended direction | Alternative considered | Limits and conditions |
|---|---|---|---|
| Customer identity | **WorkOS AuthKit** for hosted customer sign-in: OIDC Authorization Code + PKCE, MFA/passkeys, enterprise SSO and directory provisioning as later options. | Auth0 is the fallback if contracting, support or feature terms are unacceptable. | WorkOS is not yet contracted. Required features, MFA enforcement, org/account mapping, DPA, subprocessor locations and pricing must be confirmed in a trial and contract review. |
| Platform operator identity | Separate workforce OIDC identity provider with mandatory MFA. Customer sessions never authenticate platform routes. | Existing local operator login is not suitable for hosted production. | Platform roles stay in the control plane; operators have no implicit customer data access. No operator IdP is selected or purchased by this decision. |
| Billing | **Paddle** as merchant of record (MoR) behind a provider-neutral adapter. | Stripe Managed Payments with Metronome is the fallback; standard Stripe Billing is not a MoR and would leave tax/seller obligations with StoryForge. Lemon Squeezy is not suitable because of its announced shutdown. | No vendor account or checkout integration is added now. MoR fees, target-country tax coverage, payout terms, refund/credit handling, webhook/reconciliation behavior and DPA must be confirmed before pricing or implementation. |
| Initial data region | Single-region customer data plane in AWS `us-east-1` for the initial pooled pilot and launch scope. | A regional pool or dedicated region later. | No EU, UK or other regional data-residency promise at launch. Identity and billing vendor metadata, support tooling and encrypted backups may be processed or stored outside `us-east-1` as disclosed in the DPA and subprocessor list. A new region needs a separate decision and proof. |
| Account billing unit and roles | Account-level subscription; organizations remain separate tenant boundaries; account roles are separate from organization RBAC. | Organization-level subscriptions. | See `P0-ACCT-1` in the decision log and [domain model](../design/saas-domain-model.md) §3.2 and §9. |

## 2. Evaluation criteria and findings

### 2.1 Customer identity providers

Criteria: OIDC Authorization Code + PKCE; MFA/passkeys and recovery;
enterprise SAML SSO and inbound SCIM for later phases; account/organization
mapping and admin APIs; regional data-residency options and disclosed
subprocessors; DPA and security evidence; session revocation and audit
support; pricing at pilot and early growth; vendor viability.

- **WorkOS AuthKit — preferred.** Strong fit for an application that needs
  OIDC sign-in now, with a credible path to per-account enterprise SSO and
  directory provisioning later. It keeps customer identity separate from
  organization RBAC and supports a self-service signup flow. Confirm exact
  MAU pricing, MFA behavior, webhook signing/retries, admin API limits,
  session lifetimes, data locations and DPA before contracting.
- **Auth0 — alternative.** Broad identity feature set and mature tenant
  configuration. Choose only if WorkOS terms or required controls fail the
  contract review; costs at scale and configuration complexity must be
  compared with the pilot and launch scenarios.
- **Clerk — not selected for launch.** The evaluation found no adequate
  regional residency option for the required hosted model. Revisit only if
  residency terms change and counsel accepts them.
- **Microsoft Entra External ID — not selected for launch.** It is viable for
  Microsoft-centric customers, but the evaluated inbound SCIM provisioning
  path was not sufficient for the planned Phase 7 enterprise option. Revisit
  if Microsoft-heavy demand and the SCIM gap is closed.

Identity decisions that apply to every provider:

- Customer sign-in uses OIDC Authorization Code + PKCE, verified email and
  short-lived hosted sessions. Hosted primary sign-in avoids storing customer
  passwords.
- MFA is enforced by the identity provider and checked at admission for
  platform operators and account owners; other privileged account roles use
  policy enforcement. Break-glass recovery is documented and audited.
- SAML 2.0 SSO and SCIM 2.0 provisioning remain Phase 7 options after MVSR.
  SCIM group mapping never grants permissions beyond the built-in model.
- Identity provider claims are only an authentication input. Tenant and
  organization access still requires a recorded membership/role in
  StoryForge.

### 2.2 Billing providers

Criteria: merchant-of-record role and tax handling for target countries;
subscription plans, trials, monthly/annual intervals, upgrades, downgrades
and cancellation; customer portal; invoices and receipts; SCA/3DS; refunds,
credits and disputes; webhooks, replay protection and reconciliation API;
usage-metered invoicing support if overages are enabled later; card data
stays with the provider; DPA/subprocessors and data export; pricing and
payout terms.

- **Paddle — preferred.** It acts as merchant of record, so it can handle
  tax collection/remittance and seller-of-record obligations for the hosted
  subscription. It fits the approved provider-hosted checkout model and the
  provider-neutral adapter boundary. Exact fee schedule by country/payment
  method, target-market coverage, payout currency, invoice data export,
  customer portal capabilities, webhook behavior and transaction-level VAT
  handling still need written confirmation.
- **Stripe Managed Payments + Metronome — alternative.** Managed Payments
  can provide a MoR-like arrangement, and Metronome can cover complex usage
  metering. Use only if the combined contract covers tax/MoR obligations and
  the added integration cost is justified. **Standard Stripe Billing is not a
  merchant of record** and is not selected for that reason.
- **Lemon Squeezy — rejected.** Its announced shutdown makes it unsuitable
  for a new paid launch.
- The StoryForge adapter keeps subscription references and provider event ids
  opaque, verifies raw-body webhook signatures, deduplicates events and
  reconciles local entitlements against provider state. StoryForge remains
  the source of truth for entitlements and never stores card data.
- No self-service refunds at launch. Sales-assisted credits/refunds use an
  audited exception; final refund/credit terms remain subject to `P0-LEGAL-1`
  counsel review and numeric values remain `P0-COM-2`.

## 3. Initial region, residency and legal implications

- **Customer data plane:** AWS `us-east-1`, matching the approved pilot target
  in `P0-RAW-5`. RDS SQL Server, S3 objects, KMS keys and Secrets Manager
  secrets stay in the region; provider backups/PITR stay in the region under
  the approved pilot assumptions. `data_region` is immutable after
  provisioning unless a separate migration decision is approved.
- **Vendor metadata outside the region:** WorkOS/identity records (for
  example email, login and MFA events) and Paddle billing records (billing
  contact, tax identifiers, invoices and payment metadata) are processed by
  those vendors and may be stored or accessed outside `us-east-1`. Vendor
  backups, support access and logs may also be outside the region. These
  categories must be listed in the DPA and subprocessor list and explained
  in the customer privacy notice.
- **No broad residency promise:** Launch materials must not claim EU, UK,
  Canadian or other regional data residency. Say that customer business data
  is stored in the selected AWS region, while vendor metadata and backups may
  be processed outside it under the DPA. Future regional pools or dedicated
  regions need a separate decision, cost model, proof and contract.
- **Support access:** Platform support access is time-bound, consented where
  required and audited (`saas-security-model.md` §5.1). Cross-border support
  access must follow the DPA and access-review policy; break-glass is limited
  to imminent outage or data loss and requires dual approval.
- **Legal follow-up:** Counsel must review the terms, privacy notice, DPA,
  subprocessor list, data-residency wording, refund/credit policy, retention
  and deletion schedule, liability/indemnity, acceptable use and security
  disclosure terms. `LICENSE` is proprietary/all-rights-reserved today; final
  wording and contracting entity name remain open. No compliance
  certification is claimed.

## 4. Vendor follow-up and owners

Interim owner for vendor follow-up: `schbubba` (interim product/commercial
owner), with security architecture and legal/privacy review required before
any contract. No account, trial or data transfer is approved by this record.

Before contracting, request and record for both vendors:

1. Current pricing and fee schedule for the pilot and 100/500/2,000-account
   scenarios, including MFA, SSO, SCIM, metered usage and MoR/payment fees.
2. DPA, subprocessor list, data-processing locations, backup locations,
   retention/deletion behavior, export format, incident notification and
   security evidence (for example audit reports if available).
3. Identity: OIDC/MFA session controls, logout/revocation, organization
   mapping, webhook signing/retry/replay behavior, admin API limits and
   recovery/break-glass handling.
4. Billing: target-country tax/payment coverage, MoR responsibility, refunds,
   credits, disputes, payouts, customer portal, invoice export, webhook
   verification, reconciliation API and usage-metered invoicing support.
5. Contracting entity, liability, termination/exit assistance, data return
   and deletion, and any residency or support commitments. Obtain counsel
   review before signature.

Follow-up belongs to the implementation phases only after these records and
the required approvals exist. This report creates no vendor dependency and
authorizes no spend.

## 5. Sources reviewed (accessed 2026-12-31 to 2027-01-01)

- WorkOS AuthKit and pricing: <https://workos.com/authkit> and
  <https://workos.com/pricing>
- Auth0 pricing and docs: <https://auth0.com/pricing> and
  <https://auth0.com/docs>
- Clerk pricing and docs: <https://clerk.com/pricing> and
  <https://clerk.com/docs>
- Microsoft Entra External ID: <https://www.microsoft.com/en-us/security/business/external-id>
- Paddle pricing and MoR terms: <https://www.paddle.com/pricing> and
  <https://www.paddle.com/legal>
- Stripe Billing and Managed Payments: <https://stripe.com/billing> and
  <https://stripe.com/payments>
- Metronome: <https://www.metronome.com/>
- Lemon Squeezy shutdown notice: <https://www.lemonsqueezy.com/>
- AWS region/pricing context from the [hosted cost model](hosted-cost-model-2027-01-01.md)
