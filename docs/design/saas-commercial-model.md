# StoryForge SaaS commercial model

Status: **planning and design record for issue #1290, 2026-12-31.** Written
against `main` at `bad348b5`. Design only; no code, schema, dependency,
pricing commitment or issue is created.

Labels: **Existing** (present now, source named), **Proposed** (not built),
**Decision** (recommended), **Deferred** (outside the minimum SaaS release;
includes optional enterprise enhancements and future possibilities until
separately approved).

Related documents:
[SaaS architecture](saas-architecture.md) (executive summary),
[SaaS domain model](saas-domain-model.md),
[SaaS security model](saas-security-model.md),
[SaaS implementation roadmap](saas-implementation-roadmap.md),
[full-platform valuation, revision 7](../reports/storyforge-full-platform-valuation-2026-12-31.md),
[administrator guide](../admin-guide.md),
[operator guide](../operator-guide.md),
[support model](../support.md),
[compatibility policy](../compatibility.md), and
[provider credentials](provider-credentials.md).

## 1. Summary and decisions

StoryForge has no customers, no revenue and no validated pricing
([valuation report](../reports/storyforge-full-platform-valuation-2026-12-31.md)
§1). This record defines a provider-neutral commercial design, not a price
list. The external market reference in the valuation report is roughly
$9–$20 per user per month for work-management competitors and $12–$20 per
month for hosted automation entry tiers; those figures are research inputs,
not a recommended StoryForge price.

| Id | Decision |
|---|---|
| D-SaaS-COM-1 | StoryForge owns customer accounts, plan/entitlement decisions, usage accounting, access enforcement and lifecycle. An external billing provider owns payment methods, invoices, tax calculation/collection, receipts, dunning attempts and proration mechanics. |
| D-SaaS-COM-2 | Plans are versioned. A subscription references one immutable plan version; plan changes create new subscription state, not edits in place. |
| D-SaaS-COM-3 | Entitlements and limits are server-enforced at each admission point (API, run start, upload, runtime call, feature route). UI gating is presentation only. |
| D-SaaS-COM-4 | Usage is recorded in an append-only, idempotent ledger in `StoryForge.Commercial`, with provider-reported inference cost attributed to the organization and account. Usage records are the internal source for entitlement checks and provider reconciliation; the billing provider is the source for invoices. |
| D-SaaS-COM-5 | Billing-provider integration is webhook-driven and idempotent. StoryForge never stores card data. Provider availability failure never silently grants access or double-charges. |
| D-SaaS-COM-6 | Commercial rules apply to hosted accounts only. Self-hosted installations keep current behavior with no phone-home or remote license check. |
| D-SaaS-COM-7 | Start with a small plan catalog and manual sales-assisted exceptions; do not build a pricing engine, multi-currency tax engine or marketplace. |

## 2. Current commercial facts

- **No commercial system exists.** Searches across C#, Python and TypeScript
  found no billing, subscription, entitlement, quota, trial, price, invoice or
  payment code. `HostSettingsService.cs:23-30` returns four hardcoded feature
  flags (`projects`, `runs`, `artifacts`, `settings`), unrelated to billing.
- **Licence is proprietary/all-rights-reserved** with final wording and legal
  review still open (`LICENSE`; `docs/backlog/README.md`; valuation report
  §1.2).
- **Usage cost is computed but not stored.** The runtime can compute
  `usage.estimated_cost_usd` from optional operator-configured pricing
  (`src/inference/configuration/settings.py` `PricingSettings`;
  `src/inference/services/inference_service.py:464-470`; contract models
  `Inference.cs:238-240`). The host passes it through but does not persist,
  aggregate or enforce it.
- **No tenant quotas or billing-aware limits.** Existing limits are module
  or host constants: API limiter 600 ordinary / 60 expensive requests per
  60 s per principal and 4 event streams (`HostRateLimiting.cs`); JSON body
  1 MiB and upload 25 MiB by default (`HostSettingsService.cs:14,229`);
  runtime admission queue depth 2, artifact 64 MiB and artifact store 1 GiB
  (`src/inference/configuration/settings.py:623-626`); database query
  5000 rows / 16 MiB / 30 s (`DatabaseLimits`); webhook 60 inbound/min and
  5 attempts (`WebhookModels.cs`); reporting 5000 rows (`ReportingLimits.cs`);
  email retention and size (`EmailWorkflowModels.cs:83-93`).
- **Onboarding is local and manual.** Any active human user can create an
  organization inside one installation (`RbacEndpoints.Organizations.cs:102`;
  [organization-rbac.md](organization-rbac.md) §2). Additional users are
  created by an owner/admin with a local login and password; invitations
  target existing local users only (`docs/admin-guide.md`). There is no email
  invite, self-service signup or public registration.
- **Billing/ops support is absent.** `docs/support.md` is best-effort GitHub
  issues, no SLA, no 24×7 coverage and excludes SaaS hosting.
- **Provider credentials are installation-wide.** Provider/model/pricing
  settings live in runtime `inference.db`; provider administration requires
  host admin/installation-owner authority (`ProviderSettingsEndpoints.cs`;
  `RbacCatalog.cs`). Organization-scoped connections (email, calendar,
  Operations, webhooks, read-only databases) use vault references; user
  service connections in `app.db` have no `organization_id`
  (`ConnectionStore.cs`).

These gaps mean the commercial layer is new construction, but it can stay
small because the product already exposes clear admission points and
organization/usage boundaries.

## 3. Commercial object model

All commercial entities live in `StoryForge.Commercial` with an EF-free
contract and `StoryForge.Commercial.Data` persistence
([saas-domain-model.md](saas-domain-model.md) D-SaaS-DM-4). They reference
`account_id` logically; customer business content is never stored here.

### 3.1 Plans and plan versions

- **Plan**: stable `plan_id`, name, description, audience, status (`draft`,
  `active`, `retired`), `created_at`, `updated_at`. A plan groups versions.
- **PlanVersion**: `plan_version_id` PK, `plan_id` FK, `version_number`,
  status (`draft`, `published`, `retired`), `billing_interval` (`month`,
  `year`), `base_price` (minor units or provider price reference),
  `currency`, `provider_price_id`, included limits and feature entitlements,
  `published_at`, `effective_from`, `effective_to`, immutable after
  publishing. Changes create a new version.
- **PlanEntitlement**: one row per feature key with value type
  (`boolean`, `integer_limit`, `decimal_limit`, `string_allowlist`) and value.
  Examples: `max_organizations`, `max_seats`, `max_projects`,
  `storage_bytes`, `concurrent_runs`, `monthly_ai_budget_usd`, `sso_enabled`,
  `dedicated_environment`, `audit_export`, `support_tier`, `data_retention_days`.
  Unknown keys are rejected; limits use explicit units and reset periods.
- **PlanPrice**: optional add-on/overage price rows keyed to a plan version
  and metered dimension (for example extra AI usage). Keep the first catalog
  to base subscription plus a small set of metered overage dimensions.

### 3.2 Subscriptions and entitlements

- **Subscription**: `subscription_id` PK, `account_id`, `plan_version_id`,
  `status` (`trialing`, `active`, `past_due`, `grace`, `canceled`,
  `suspended`, `terminated`), `provider_subscription_id`,
  `provider_customer_id` (opaque reference, not a payment instrument),
  `trial_started_at`, `trial_ends_at`, `current_period_start`,
  `current_period_end`, `cancel_at_period_end`, `canceled_at`,
  `grace_ends_at`, `suspended_at`, `terminated_at`, `created_at`,
  `updated_at`, `row_version`. Unique active subscription per account.
- **SubscriptionItem**: optional line items for metered dimensions or
  add-ons, referencing plan version and provider item id.
- **EntitlementSnapshot**: derived, cached view of the active subscription's
  limits/features per account with `valid_until`. It is recomputed from
  subscription state and plan version; it is not the source of truth for
  billing.
- **CommercialException**: time-bound, audited override for a specific
  account (for example extended trial, raised limit, support credit), with
  approver, reason and expiry. Overrides never silently change plan price.

### 3.3 Usage ledger

**UsageRecord** (append-only, Proposed):

| Field | Rule |
|---|---|
| `usage_id` | Stable ID. |
| `account_id`, `organization_id`, `project_id`, `run_id` | Logical tenant references; `project_id`/`run_id` nullable for storage/seat usage. |
| `dimension` | `ai_input_tokens`, `ai_output_tokens`, `ai_estimated_cost_usd`, `media_seconds`, `run_seconds`, `storage_bytes`, `active_seats`, `email_sent`, `webhook_delivery`, or another approved name. |
| `quantity` | Decimal quantity with explicit unit from dimension. |
| `unit` | `token`, `USD`, `second`, `byte_month`, `seat_month`, `message`, `delivery`. |
| `occurred_at`, `recorded_at` | Timestamps; `occurred_at` is event time. |
| `source`, `source_reference` | Producer (host/run/runtime/reporting) and idempotency key. |
| `idempotency_key` | Unique per source+event; retries do not double-count. |
| `metadata_json` | Small non-secret context (provider id, step id, model id); never prompts, content or credentials. |

- Usage writes are transactional with the module operation where possible,
  or via an idempotent outbox for runtime-reported usage. Missing usage is
  logged and repaired/reconciled, never invented silently.
- Aggregations are materialized views/tables keyed by account, organization,
  dimension and period (hour/day/month) for dashboards and limit checks;
  raw records remain the evidence.
- Storage and seat quantities are snapshots measured periodically (daily for
  storage, per active period for seats), not inferred from API calls.
- Provider-side AI cost uses `usage.estimated_cost_usd` when configured.
  Operators must configure provider pricing or use a conservative fallback
  rate; the fallback and its uncertainty are documented. Actual provider
  invoices reconcile monthly; discrepancies are investigated and do not
  retroactively alter past customer entitlements without audit.

### 3.4 Billing integration state

- **BillingCustomer**: `account_id`, provider customer id, billing email,
  tax locale reference, status; no card/payment data.
- **BillingSyncEvent**: provider event id (unique), type, payload hash,
  received_at, processed_at, outcome, redacted error. Used for idempotent
  webhook processing and replay debugging.
- **InvoiceReference**: provider invoice id, account, period, amount, currency,
  status, hosted invoice URL (if provider offers), not a local invoice
  calculation source.
- **CreditNoteReference**: optional provider credit reference and reason.

## 4. Subscription lifecycle

Subscription states are billing inputs owned by `StoryForge.Commercial`.
Customer-account states are owned by `StoryForge.Platform`
(`TenantLifecycleService`), which consumes subscription events and policy
timers idempotently. Commercial never writes account or organization rows
directly. The authoritative mapping table is in
[saas-domain-model.md](saas-domain-model.md) §5.3; a security or policy hold
overrides subscription-derived account state until lifted.

| Subscription state | Trigger | Customer access | Entitlements | Exit |
|---|---|---|---|---|
| `trialing` | Signup with trial plan version. | Full plan features within trial limits. | Trial plan version limits; no unpaid overage beyond configured cap. | `active` on successful payment or conversion; `canceled` if trial ends without conversion; `suspended` if trial abuse. |
| `active` | Paid period starts or trial converts. | Full access within plan entitlements. | Published plan version limits. | `past_due` on failed renewal; `canceled` at period end or immediate customer request per policy; `suspended` on policy/abuse. |
| `past_due` | Provider reports payment failure; account stays `active` during initial dunning retries (domain §5.3). | Normal plan access during the initial retry window; payment UI prompted. | Same as active during the initial retry window, optionally with reduced expensive-run concurrency. | `active` on payment; `grace` after the retry window ends (account moves to `grace`); `suspended` if grace expires. |
| `grace` | Payment failure window after initial `past_due` retries; mapped to account `grace` by Platform. | Read/export and billing available; new expensive runs may be blocked based on policy. | Read/export retained; write/run limits may be reduced. | `active` on payment; `suspended` at end. |
| `canceled` | Customer cancels at period end or immediately by policy. | Access through end of paid period; then `terminating`/read-only export window. | Plan limits until period end. | `terminating` or `suspended`/`terminated` per lifecycle. |
| `suspended` | Grace expired, customer request, abuse, security hold or platform policy action. | Sign-in, billing and export may remain; organization APIs, runs, workers and integrations blocked; credentials bound to account fail authentication. | No new work; no new runs. | `active` on resolution; `terminating` on termination. |
| `terminated` | Subscription/service ended and retention/export window passed. | No normal service; data follows retention/deletion policy. | None. | Deleted after retention. |

Rules:

- Downgrade takes effect at period end unless an immediate downgrade is
  explicitly chosen; over-limit resources are read-only until the customer
  reduces usage or upgrades. Upgrades apply immediately after payment
  confirmation with provider proration.
- Cancellation does not delete data immediately; export window and retention
  are published in the terms and enforced by lifecycle jobs.
- Entitlement changes are server-applied and audited; provider webhook
  ordering is handled by event id, event timestamp/idempotency and a
  reconciliation pull.
- Suspension for non-payment is separate from security suspension; both block
  new work but security suspension may also restrict sign-in/export according
  to incident policy.
- Trial abuse controls: one trial per verified account/domain/identity as
  allowed by policy and law; no irreversible data loss at trial end.

## 5. Entitlement enforcement

### 5.1 Admission points

| Point | What is checked | Failure behavior |
|---|---|---|
| Account/tenant admission | Account/organization state, subscription state, trial/grace status. | Suspended/terminated tenants blocked except billing/export routes; clear error code; audited. |
| Feature route/service | Feature entitlement (`sso_enabled`, `audit_export`, `dedicated_environment`, etc.). | 403/402 with stable reason code; no partial side effect; audit event. |
| Seat/member invite | Active seat count vs plan limit. | Refuse invite/add with upgrade path; existing users not deleted. |
| Organization/project create | Count limits. | Refuse create with upgrade path. |
| Run start/step execution | Concurrent runs, monthly AI budget, workflow execution entitlement, media limits. | Refuse before side effects or pause/queue if policy allows; never start over limit silently. |
| Upload/artifact/report generation | Storage quota, per-file and total limits. | Refuse before writing new bytes; existing data remains readable. |
| Runtime call | Per-tenant concurrency/admission and provider budget. | Bounded 429/402 response; host translates to clear user error; no partial step result. |
| Integration send/delivery | Email/webhook/integration limits where plan-controlled. | Refuse or defer per existing durable outbox rules; audited. |
| API requests | Tenant-aware rate limits (plus per-principal limits). | 429 with `Retry-After`; independent of plan where safety requires. |

### 5.2 Enforcement rules

- Checks happen server-side after authentication/authorization, not in the UI.
- Limit counters use authoritative usage/aggregates, not client-declared values.
- Race safety: concurrent creates/run starts/uploads use atomic counters or
  serializable/transactional reservation so two requests cannot exceed a
  limit. Per-run/step usage reservations reconcile with final usage records.
- Existing data over a new lower limit remains readable and exportable; new
  writes are blocked until within limit.
- Soft vs hard limits: safety limits (abuse, security, infrastructure) can
  apply regardless of plan; commercial limits are plan-driven and audited.
- Every override is a `CommercialException` with expiry; no hidden hardcoded
  account ids in code.
- Self-hosted: the enforcement service is absent or no-op; no plan lookup,
  no remote call, no telemetry required.

## 6. Billing provider boundary

### 6.1 Responsibility split

| Capability | StoryForge | Billing provider |
|---|---|---|
| Customer account identity and tenant linkage | Source of truth for account, organizations, members. | Stores customer reference and billing contact. |
| Plan catalog and versioning | Source of truth for product plans/entitlements; provider holds matching price objects. | Stores prices/products for checkout/invoicing. |
| Checkout and payment method collection | Redirect/embed provider checkout; never receives card data. | Collects and stores payment methods, handles SCA/3DS. |
| Tax and invoice calculation | Supplies account location/tax identifiers; stores non-secret references. | Calculates/collects tax, issues invoices/receipts. |
| Proration and credit calculation | Consumes provider results; applies entitlement changes. | Calculates proration/credits for upgrades/downgrades. |
| Dunning attempts | Applies grace/suspension policy from provider states and configurable timers. | Retries payments and notifies failures. |
| Usage metering truth | Records authoritative product usage; aggregates for limits and reporting. | Optionally ingests metered usage for invoicing; invoice is provider record. |
| Entitlements and access | Source of truth and enforcement. | No access decisions. |
| Refunds/disputes | Policy and account notes; may grant temporary access exception. | Processes refunds/chargebacks and reports events. |
| Data export/deletion | Executes tenant export/deletion; retains billing references as required. | Retains financial records per its terms/law. |

### 6.2 Integration rules

- Checkout uses provider-hosted or embedded components; StoryForge stores
  only opaque customer/subscription/price references.
- Webhooks are signature-verified against the raw request body, reject
  stale/replayed events, deduplicate by provider event id and process
  idempotently. Unknown event types are recorded and ignored safely.
- Webhook handlers must not trust the payload as payment proof without
  cross-checking provider state through an API fetch or reconciliation job
  where required.
- Provider outage: existing entitlements continue to their recorded validity;
  failures are retried with backoff; no double-charge actions from StoryForge;
  manual invoice/offline payment can be recorded only by `platform_billing`
  with audit and reference.
- A scheduled reconciliation compares local subscription state and metered
  usage with provider state and reports mismatches.
- Plan/price changes in the provider are mapped to immutable local plan
  versions. Never edit a published plan version in place.
- Tax/legal invoicing details are out of application scope; provider and
  counsel confirm requirements per market.

### 6.3 Provider selection

**Phase 0 outcome (`P0-BILL-1`, 2027-01-01, #1300/#1329):** use Paddle as
the preferred merchant of record (MoR) behind the provider-neutral adapter:
provider-hosted checkout, provider tax/invoice/seller-of-record handling, no
card data in StoryForge, verified/idempotent webhooks and scheduled
reconciliation. Stripe Managed Payments with Metronome is the fallback if its
combined MoR/tax and metering terms pass review; standard Stripe Billing is
not a MoR and is not selected. Lemon Squeezy is rejected because of its
announced shutdown. See the
[identity, billing and residency evaluation](../reports/identity-billing-vendor-evaluation-2027-01-01.md)
for criteria and follow-ups. This remains a selection direction only: no
payment provider dependency, account, contract or production checkout is
added. Before contracting or implementation, confirm target-country tax
coverage, MoR fee schedule, payouts/currency, customer portal, invoice export,
webhook/reconciliation behavior, refund/dispute handling, DPA, subprocessors
and data locations; include those fees in the cost model before `P0-COM-2`
prices are approved. The adapter stays replaceable.

## 7. Customer lifecycle and commercial readiness

### 7.1 End-to-end customer journey

```text
Visit/pricing → signup → verify identity/email → create account + first org
  → choose plan / start trial / checkout → provision tenant
  → onboarding checklist → invite members → use workflows
  → usage/billing visibility → upgrade/downgrade/cancel
  → grace/suspension if unpaid → export window → termination/deletion
```

Requirements per stage:

- **Signup/onboarding:** self-service signup, clear terms/privacy consent,
  email verification, account and organization creation, initial owner
  assignment, guided setup (provider credentials, first workflow run),
  accessible errors and recovery. No silent org/account sharing.
- **Subscription administration:** view plan, usage, invoices and payment
  method; upgrade/downgrade; cancel with clear effective date and export
  warning; download invoices; retry payment. Account billing roles manage
  this; organization-only members see what policy allows.
- **Usage administration:** period-to-date usage by dimension, organization
  breakdown where applicable, AI/provider cost visibility, quota warnings,
  overage explanation, export. No raw prompts/content in billing views.
- **Support workflow:** support entry point, severity/target definitions,
  account/organization context, consented support access, status updates,
  incident communication. Existing `docs/support.md` must be extended for
  paid hosted service before launch.
- **Data export/termination:** self-service or support-assisted export of
  organization data in a documented format, confirmation and cooling-off,
  deletion certificate, retention periods documented.
- **Enterprise onboarding (later):** order form/contract, SSO/SAML and SCIM
  setup, dedicated environment or database-per-organization placement,
  security review answers, DPA and subprocessor list, named support contact.

Enterprise onboarding acceptance criteria before selling the enterprise tier:
1. Signed order/contract reference and billing/invoice terms recorded in
   commercial metadata (no card data required) and mapped to an audited
   commercial exception/subscription.
2. Identity setup runbook completed with the customer: IdP metadata
   exchanged, domain verified, test user sign-in and SCIM create/update/
   deactivate verified, SSO enforcement enabled with break-glass recovery
   plan.
3. Isolation placement record (region, database-per-organization or
   dedicated silo, keys) verified by an operator checklist and restore
   test; customer confirms data-residency needs.
4. DPA, subprocessor list, security evidence pack and support contacts
   delivered and acknowledged; remaining security questions tracked to
   closure.
5. Named support tier, escalation path and offboarding/export plan agreed
   and recorded before service activation.

### 7.2 Minimum commercially viable SaaS release (commercial scope)

Required in MVSR:

1. One account-level subscription with monthly and annual billing intervals;
   a small published plan catalog (for example entry/team/business) with
   feature entitlements and limits.
2. Self-service signup, OIDC identity, trial, checkout, upgrade/downgrade,
   cancel, invoice/payment-method portal via provider.
3. Server-side entitlement enforcement for seats, organizations/projects,
   storage, concurrent runs, AI budget/usage and feature flags.
4. Usage ledger and billing visibility for metered AI/provider cost and
   storage; basic admin/operator overrides with audit.
5. Grace/suspension/dunning behavior and read/export access during grace.
6. Terms/privacy acceptance, legal review of licence/terms, tax handled by
   provider.
7. Customer data export and termination/deletion flow.
8. Hosted support process and severity targets.

Recommended for MVSR if low cost: annual prepay discount handled by provider
prices, simple coupons/promotions through provider, usage alert emails.

Deferred or optional enterprise: SAML/SCIM self-service, custom contracts and
invoicing, purchase orders, multi-entity billing, committed-use discounts,
reseller/marketplace billing, multi-currency local invoicing, tax exemption
workflows beyond provider settings, customer-managed billing thresholds.

Future possibilities not to build now: usage-based marketplace, credit
wallet/points, in-app payment/tax engine, partner revenue share, custom price
negotiation workflows in-app, self-hosted license enforcement/phone-home.

## 8. Self-hosted and open-source boundary

- Self-hosted installations run without `StoryForge.Commercial`, without a
  billing provider and without network license checks. Their existing
  features remain available as today.
- The hosted plan catalog must not disable a capability in self-hosted code
  paths. Hosted-only features are added as separate hosted services/packages
  (for example self-service signup, billing portal, SSO configuration).
- A future paid self-hosted edition could use a signed offline license file
  and support subscription, but that is a separate business decision. It is
  not required for hosted SaaS and must not introduce mandatory phone-home or
  weaken local privacy.
- Licence wording and legal review remain prerequisites for selling hosted
  service (valuation report §1.2; `LICENSE`).

## 9. Risks, assumptions and open decisions

### 9.1 Risks

| Risk | Impact | Mitigation |
|---|---|---|
| Wrong pricing / unvalidated willingness to pay | Negative margin or low adoption. | Design partner interviews, small catalog, cost dashboards, easy price changes through new plan versions. |
| AI/provider cost overrun | Gross margin loss. | Metering from first hosted run, budgets/concurrency caps, pooled vs customer-provided keys, alerts, enable overage only after measured cost data. |
| Billing webhook bugs/replay | Wrong access or double charges. | Idempotent event table, signature verification, provider reconciliation, tests for replay/out-of-order, no card data. |
| Entitlement enforcement bypass | Unpaid usage or unfair limits. | Server-side checks at all admission points, tests for each limit, atomic counters, audit overrides. |
| Metering inaccuracy or lost events | Billing disputes, margin leakage. | Idempotent append-only ledger, outbox retry, reconciliation reports, explicit fallback rates, no silent invention. |
| Complexity creep in plan model | Delivery delay and bugs. | Fixed small feature/limit key set, no generic pricing engine, provider handles tax/proration. |
| Legal/terms gaps | Cannot sell or collect payment. | Complete licence, terms, privacy, DPA and refund policy before paid launch. |
| Hosting cost surprises | Unsustainable unit economics. | Model per-tenant cost (compute, DB, storage, AI, support), set storage/AI limits and alerts, revisit isolation tier pricing. |
| Database licensing and tier cost | SQL Server licensing or managed-service limits change unit economics. | Approved pilot target is Amazon RDS for SQL Server 2022 Standard Edition (`P0-RAW-5`). The hosted cost model is recorded under `P0-COST-1` (#1303); price PostgreSQL and SQLite options separately and keep plan pricing revisable. |

### 9.2 Assumptions to validate

- Target customers accept OIDC signup and hosted data processing.
- AI usage is the dominant variable cost; storage and DB cost are predictable
  at early scale.
- Database choices being priced: SQL Server 2022 Standard Edition on Amazon
  RDS is the approved pilot default (`P0-RAW-5`), PostgreSQL is the pooled
  alternative, and SQLite remains the self-hosted default and single-tenant
  or dedicated option. Exact pilot sizing and provider limits are in
  [SaaS architecture](saas-architecture.md) §5.3.1 and are modeled in the
  hosted cost model under `P0-COST-1` (#1303).
- Most early customers can start with one primary organization per account;
  the model and `P0-ACCT-1` support multiple organizations.
- Billing provider can cover target markets' tax and payment methods.
- A small plan catalog is enough for early sales; enterprise deals are
  sales-assisted with audited overrides.
- Support load is manageable with documented runbooks and severity targets.

### 9.3 Open decisions and Phase 0 outcomes

**Recorded 2027-01-01 in the [Phase 0 decision log](saas-phase0-decision-log.md):**
`P0-COM-1` (#1327) approves the packaging, provider-key, feature-gating and
interim grace/refund policy. `P0-COM-2` (#1327) defers numeric prices, trial
length, included limits, overage rates, annual discount and final refund/grace
values. `P0-DEL-1` (#1328) records the 30-day cooling-off/export and deletion
evidence policy. `P0-COST-1` (#1303) records the
[hosted cost model](../reports/hosted-cost-model-2027-01-01.md). `P0-BILL-1`,
`P0-REG-1` and `P0-ACCT-1` (#1300/#1329/#1330) record the billing vendor,
initial residency and account-role/transfer directions.

1. Actual plan names, prices, trial length, included limits and overage rates.
   **Deferred under `P0-COM-2`:** the #1303 cost model is now recorded under
   `P0-COST-1`, but numeric values need the named owner's approval using the
   model, vendor quotes and measured usage; `P0-COM-1` fixes the small
   entry/team/business catalog and monthly/annual intervals.
2. Whether customer-provided provider keys are allowed on all plans or only
   higher tiers; how pooled AI usage is priced. **Resolved under `P0-COM-1`:**
   customer keys are allowed only on paid Team/Business plans, not Entry or
   trial; pooled AI usage is recorded in the metered ledger, with overage
   billing disabled until rates are approved under `P0-COM-2`.
3. Whether annual billing is offered at launch and discount level. **Monthly
   and annual intervals approved under `P0-COM-1`;** annual discount remains
   with prices under `P0-COM-2`.
4. Billing provider selection and merchant-of-record role. **Resolved as
   selection direction under `P0-BILL-1` (#1300/#1329):** Paddle preferred as
   MoR, Stripe Managed Payments + Metronome fallback, standard Stripe Billing
   not MoR, Lemon Squeezy rejected; no account/contract/dependency, and
   quotes/DPA remain required.
5. Refund, credit and cancellation policy; grace period length. **Interim
   policy under `P0-COM-1`:** cancellation at period end, provider retry window
   then 7-day grace with read/export, no self-service refunds; sales-assisted
   credits need an audited exception. Final refund/credit terms remain subject
   to `P0-LEGAL-1` counsel review and `P0-COM-2` values.
6. Data retention and export window after cancellation. **Resolved under
   `P0-DEL-1`:** 30-day cooling-off and export window; diagnostic/operational
   retention is recorded under `P0-RAW-2` (#1306); backup expiry/validation
   is recorded under `P0-RAW-4` (#1305) with managed provider/PITR config
   still blocked by #1323.
7. Whether billing is strictly account-level in MVSR (design assumes yes).
   **Resolved under `P0-ACCT-1` (#1330):** account-level subscription in
   MVSR, one account may hold multiple organizations, optional per-
   organization usage breakdown, separate account roles, account-only metadata
   visibility and platform-assisted consented ownership transfer with audit.
8. Which hosted features are plan-gated vs available to all (do not gate core
   security controls such as audit or basic RBAC). **Resolved under
   `P0-COM-1`:** gate seats, organization/project count, storage, concurrency,
   AI budget/usage and advanced features; never gate audit, basic RBAC,
   human-only approvals, isolation, export or deletion.
9. Support SLA tiers and whether paid support is included or add-on.
   **Planning assumptions recorded under `P0-SUPPORT-1` (#1302):** current
   best-effort GitHub-only support remains; hosted pilot assumes business-hours
   support; no contractual SLA or add-on is approved; GA requires named
   support lead, backup/on-call, published channel and funded staffing.

### 9.4 Classification summary

The canonical cross-cutting table is in
[SaaS implementation roadmap](saas-implementation-roadmap.md) §12.3.
Commercial items:

- **Required for SaaS:** account-level subscription with versioned plans;
  billing-provider checkout/webhooks/reconciliation with no card data stored;
  usage ledger and metering for AI cost, storage, seats and concurrency;
  trial, grace, suspension, cancellation, export/deletion; billing/usage UI
  and support workflow; server-side entitlement enforcement.
- **Recommended for SaaS:** dedicated environment/database-per-organization
  as a paid option; annual billing and simple provider coupons.
- **Optional enterprise enhancements:** SAML/SCIM plan options, custom
  contracts, purchase orders, committed-use discounts.
- **Future; do not implement now:** in-app tax/payment engine, marketplace,
  credit wallet, self-hosted phone-home licensing.

Consistency notes: plan limits must match server-enforced admission points
and the lifecycle states in [saas-domain-model.md](saas-domain-model.md) §5.
Where an existing module has its own constant limit, a plan entitlement can
be lower or equal to the safety ceiling but never bypasses security limits.
This document defines no prices and makes no revenue claim.
