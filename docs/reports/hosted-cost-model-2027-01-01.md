# Hosted cost model (planning assumptions)

Status: Phase 0 planning model recorded 2027-01-01 for issue #1303. All
figures are estimates from public list prices and explicit usage assumptions,
not quotes, invoices, approved prices or a pricing commitment. Numeric plan
prices, trial length, included limits and overage rates remain deferred under
`P0-COM-2`. No cloud infrastructure was created.

Related records: [SaaS Phase 0 decision log](../design/saas-phase0-decision-log.md)
`P0-COST-1`, `P0-COM-1` and `P0-COM-2`,
[SaaS commercial model](../design/saas-commercial-model.md) §9.3,
[SaaS architecture](../design/saas-architecture.md) §5.3.1 and
[hosted database proof status](managed-rds-sql-server-proof-status-2027-01-01.md).

## 1. Price inputs

All AWS prices are `us-east-1` on-demand list prices gathered 2026-12-31 to
2027-01-01. Prices exclude discounts, credits, taxes, support plans, data
transfer, identity/billing vendor fees and support staffing unless stated.
Rates must be rechecked before purchase; the #1323 managed proof remains
blocked until an approved cloud account and budget exist.

| Item | Rate used | Notes |
|---|---|---|
| RDS SQL Server 2022 Standard, Multi-AZ, `db.m6i.xlarge` (license included) | $2.448/hour ≈ $1,787.04/month | Approved pilot default under `P0-RAW-5`; dominant fixed cost. |
| RDS SQL Server 2022 Standard, Multi-AZ, `db.m6i.large` | $1.954/hour ≈ $1,426.42/month | Smaller pilot alternative; capacity risk must be proven. |
| RDS SQL Server 2022 Standard, Multi-AZ, `db.m6i.2xlarge` | Rate not verified | Scale-up case; obtain a quote before relying on it. |
| RDS PostgreSQL, Multi-AZ, `db.m6i.xlarge` | $0.712/hour ≈ $519.76/month | Pooled option only; `P0-PG-1` keeps it unavailable until its live proof passes. |
| RDS PostgreSQL, Multi-AZ, `db.m6i.large` | $0.356/hour ≈ $259.88/month | Same proof gate applies. |
| RDS gp3 storage, Multi-AZ | $0.23/GiB-month | Baseline 100 GiB ≈ $23.00/month. |
| RDS backup beyond free allowance | $0.095/GB-month | Free allowance is 100% of provisioned storage in the region; baseline assumes 100 GiB or less. |
| S3 Standard storage | $0.023/GB-month | Baseline 100 GiB ≈ $2.30/month; requests/egress excluded. |
| KMS | $1/key-month | Baseline assumes 4 customer-managed keys. Request charges not verified; assume small at pilot. |
| Secrets Manager | $0.40/secret-month + $0.05/10,000 requests | Baseline assumes 20 secrets; request cost small at pilot. |
| ECS Fargate x86 | $0.04048/vCPU-hour + $0.004445/GiB-hour | Baseline 6 vCPU / 16 GiB across 6 tasks. |
| ECS Fargate ARM | $0.03238/vCPU-hour + $0.00356/GiB-hour | Lower-cost option for compatible images; not assumed in the baseline. |
| ALB | $0.0225/hour + $0.008/LCU-hour | $16.43/month fixed + LCU variable. |
| CloudWatch Logs | $0.50/GB ingest + $0.03/GB-month stored | Baseline 20 GB ingest/month. |
| AWS WAF | From 2027-02-01: $0.01/hour/resource + $0.60/million requests | Baseline 1 web ACL and 5 million requests/month. Recheck effective date/rates before billing. |
| AWS Shield Standard | No extra charge | Basic DDoS protection only. |

## 2. Fixed monthly cloud baseline assumptions

Shared baseline assumptions for the pooled pilot: one region (`us-east-1`),
one RDS Multi-AZ instance with 100 GiB gp3 storage, 6 ECS Fargate tasks
totaling 6 vCPU/16 GiB, 1 ALB with an estimated average of 5 LCU, 4 KMS keys,
20 secrets, 100 GiB S3 storage, 20 GB CloudWatch Logs ingest/month and 5
million WAF requests/month. No support-plan fee, data transfer, excess
backup, identity-vendor fee, billing-vendor fee or staff cost is included.

| Line item | SQL Server pooled baseline (USD/month) | PostgreSQL pooled option (USD/month) |
|---|---:|---:|
| RDS instance (Multi-AZ, `db.m6i.xlarge`) | 1,787.04 | 519.76 |
| RDS gp3 storage, 100 GiB Multi-AZ | 23.00 | 23.00 |
| ECS Fargate x86 (6 vCPU, 16 GiB, 730 h) | 229.22 | 229.22 |
| ALB fixed + 5 average LCU | 45.63 | 45.63 |
| KMS, 4 keys | 4.00 | 4.00 |
| Secrets Manager, 20 secrets | 8.00 | 8.00 |
| CloudWatch Logs, 20 GB/month | 10.60 | 10.60 |
| WAF, 1 web ACL + 5M requests | 10.30 | 10.30 |
| S3 Standard, 100 GiB | 2.30 | 2.30 |
| **Estimated cloud baseline** | **~2,120** | **~853** |

Using SQL Server `db.m6i.large` instead of `db.m6i.xlarge` lowers the cloud
baseline by about $361/month to ~$1,759/month, but it must pass the managed
proof and capacity tests before use. SQL Server accounts for roughly 84% of
the SQL Server cloud baseline, so RDS sizing and licensing are the main
fixed-cost risk.

Costs outside the cloud baseline:

- **Excess storage/backup:** $0.023/GB-month for S3 above 100 GiB (1 TiB
  total ≈ $23.55/month); $0.095/GB-month for RDS backup above the free
  allowance. Example: 400 GiB of backup on a 100 GiB instance is about
  $28.50/month.
- **Logs, WAF and LCU:** variable. Every additional 10 GB/month of log ingest
  adds about $5/month. LCU and request counts depend on traffic.
- **Scale-up:** an 8-vCPU SQL Server instance or a second DB instance for
  isolation must be quoted separately and added to fixed cost. `db.m6i.2xlarge`
  is not priced in this model.
- **Identity and billing vendors:** WorkOS/identity pricing and Paddle/MoR
  fees are not included. The MoR fee is expected to be a percentage plus a
  per-transaction component; obtain a written quote and include it before
  setting prices under `P0-COM-2`.
- **Support staffing:** see §4. Staffing is not a cloud bill but is part of
  the business break-even.

Self-hosted deployments cost StoryForge no hosting infrastructure; the
customer pays for its own machine and operations. Self-hosted support cost is
limited to the existing best-effort repository model and is not part of this
hosted model. A dedicated SQLite tenant is a single-tenant deployment with
its own compute/storage/backup per tenant; it does not benefit from pooled
database density.

**Dedicated SQLite cost scope:** out of scope for this pooled cost model until
`P0-PILOT-1` is revisited or a paid design partner commits. It is not priced
here; any future dedicated quote must collect per-tenant compute (one or more
dedicated API/runtime tasks using Fargate x86/ARM rates in §1 or an equivalent
VM), database file storage and encrypted snapshots/backups (EBS/gp3 and S3
snapshot rates not yet collected), per-tenant ingress/TLS, orchestration,
secrets/KMS overhead, restore drills and support/orchestration labor. A
dedicated SQLite tenant avoids pooled SQL Server/PostgreSQL license cost but
scales roughly linearly with tenants and needs its own per-contract break-even;
self-hosted remains customer-funded.

## 3. AI and variable usage scenarios

Pooled AI provider usage is the largest uncertain variable cost. Customer-
provided keys on paid Team/Business plans shift provider usage to the
customer and reduce StoryForge AI cost to $0, subject to the customer actually
using its own key. The planning scenarios below use per-account monthly
pooled AI cost figures of $5 (low), $25 (base) and $75 (heavy) for 100 active
accounts. They are assumptions, not measured provider prices; meter real
usage from the first hosted run and replace them with observed averages.

| Scenario | AI cost per active account/month | AI cost at 100 accounts | SQL Server cloud baseline + AI | + illustrative $2,500/month support reserve |
|---|---:|---:|---:|---:|
| Low pooled usage | $5 | $500 | ~$2,620 | ~$5,120 |
| Base pooled usage | $25 | $2,500 | ~$4,620 | ~$7,120 |
| Heavy pooled usage | $75 | $7,500 | ~$9,620 | ~$12,120 |
| Customer-provided keys | $0 to StoryForge | $0 | ~$2,120 | ~$4,620 |

Payment/MoR fees are excluded from the table and reduce contribution. AI
costs per active account must be tracked separately by organization and
model; overage billing stays disabled until measured cost and rates are
approved under `P0-COM-2`.

## 4. Support staffing assumption

No hosted support SLA or staffing exists today; `docs/support.md` records
best-effort GitHub-only support with no 24x7 coverage
([support model](../support.md)). For planning only, include a hosted support
reserve of $2,500/month at pilot (a fraction of a support/operations person
plus escalation time) and $10,000–$15,000/month at early GA for a named
support lead and on-call backup coverage. These are placeholder budget
assumptions, not payroll facts or an approved hire. Legal/security review,
on-call staffing and a funded support plan are launch gates under
`P0-SUPPORT-1` and `P0-LEGAL-1`.

## 5. Break-even density and pricing implications

Break-even density is:

```text
required active accounts =
  (fixed cloud cost + support staffing + other fixed costs)
  / (average revenue per account
     - AI variable cost per account
     - MoR/payment fee per account
     - storage/logs/other variable cost per account)
```

Illustrative contribution scenarios (no approved price is implied):

| Monthly contribution per account | Accounts to cover SQL Server cloud baseline (~$2,120) | Accounts to cover baseline + $2,500 support (~$4,620) | Accounts to cover PostgreSQL baseline (~$853) |
|---:|---:|---:|---:|
| $10 | ~212 | ~462 | ~85 |
| $25 | ~85 | ~185 | ~34 |
| $50 | ~42 | ~92 | ~17 |

The PostgreSQL column is a planning comparison only; `P0-PG-1` keeps pooled
PostgreSQL unavailable until its live proof passes, so the SQL Server column
is the current launch planning case. At pilot, a small number of accounts
cannot cover the SQL Server fixed cost plus support staffing. Prices and plan
limits must be set only after `P0-COM-2` approval using real support and
vendor quotes, measured AI usage and the selected identity/billing contracts.
This report records the cost model evidence required to unblock that pricing
work; it does not approve prices.

## 6. Risks and follow-ups

| Risk | Impact | Follow-up |
|---|---|---|
| RDS SQL Server list price or Standard Edition limits change | Largest fixed cost changes; margin or capacity fails. | Recheck the AWS price list before purchase; prove `db.m6i.xlarge`; quote scale-up separately; keep PostgreSQL and dedicated/SQLite options costed separately. |
| Multi-AZ SQL Server cannot be stopped and has no readable standby | Paying continuously, including idle pilot time; no read scaling. | Keep one pooled instance, schedule proof/demo windows, do not assume stop/start savings. |
| Backup/storage growth beyond free allowance | Variable cost rises with customer data. | Enforce plan storage limits, lifecycle rules and backup retention (`P0-RAW-4`); monitor per-org storage. |
| Uncapped pooled AI usage | Largest variable loss. | Meter from first run, set AI budgets/concurrency caps, keep overage disabled until `P0-COM-2`, allow customer keys on paid Team/Business. |
| Identity/billing vendor fees unknown | Unmodeled variable cost. | Obtain written quotes, include MoR percentage/per-transaction and identity MAU costs in the next cost refresh before prices are approved. |
| Support staffing unbudgeted or unavailable | Cannot meet paid launch support gate. | Approve funded staffing and on-call plan under `P0-SUPPORT-1`; keep support staffing in break-even. |
| Unverified rates: `db.m6i.2xlarge`, KMS request charges, Entra post-50k MAU rates | Estimates may be incomplete if those options are selected. | Verify from the provider price list before selection; do not rely on unverified figures. |

## 7. Sources reviewed (accessed 2026-12-31 to 2027-01-01)

- AWS RDS price list (US East, N. Virginia): <https://pricing.us-east-1.amazonaws.com/offers/v1.0/aws/AmazonRDS/current/us-east-1/index.json>
- AWS RDS for SQL Server pricing: <https://aws.amazon.com/rds/sqlserver/pricing/>
- AWS RDS for PostgreSQL pricing: <https://aws.amazon.com/rds/postgresql/pricing/>
- Amazon S3 pricing: <https://aws.amazon.com/s3/pricing/>
- AWS KMS pricing: <https://aws.amazon.com/kms/pricing/>
- AWS Secrets Manager pricing: <https://aws.amazon.com/secrets-manager/pricing/>
- AWS Fargate pricing: <https://aws.amazon.com/fargate/pricing/>
- Elastic Load Balancing pricing: <https://aws.amazon.com/elasticloadbalancing/pricing/>
- Amazon CloudWatch pricing: <https://aws.amazon.com/cloudwatch/pricing/>
- AWS WAF pricing: <https://aws.amazon.com/waf/pricing/>
