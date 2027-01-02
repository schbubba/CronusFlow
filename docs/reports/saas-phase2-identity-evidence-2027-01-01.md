# SaaS Phase 2 hosted identity evidence (2027-01-01)

Status: **implementation evidence for `P2ID-01` through `P2ID-10` (#1368–#1377).**
This record covers the hosted identity foundation in `CronusFlow.Identity`, the
additive `/api/auth/me` contract fields and the minimal hosted auth/support
consent UI skeletons. Host route composition and UI wiring completion on
2027-01-02 is recorded in the
[Phase 2 acceptance report](saas-phase2-acceptance-evidence-2027-01-02.md). It
does not enable hosted traffic, billing or pooled routes. Local self-hosted
authentication, setup, login, pairing and Network mode stay unchanged.

Related records:
[Phase 1 and Phase 2 issue map](../design/saas-phase1-phase2-issue-map.md),
[SaaS security model](../design/saas-security-model.md),
[SaaS implementation roadmap](../design/saas-implementation-roadmap.md),
[Phase 1 control-plane evidence](saas-phase1-control-plane-evidence-2027-01-01.md).

## 1. Scope and implementation map

| Planned ID | Issue | Implementation evidence |
|---|---|---|
| `P2ID-01` | [#1368](https://github.com/schbubba/CronusFlow/issues/1368) | `dotnet/src/CronusFlow.Identity/HostedOidc.cs` adds Authorization Code + PKCE S256, discovery/JWKS, issuer/audience/expiry/algorithm checks, single-use state/nonce, callback-origin allowlist, fail-closed errors and customer/operator trust-path separation. `HostedInMemoryTestIdP.cs` is an in-process RS256 test IdP. |
| `P2ID-02` | [#1369](https://github.com/schbubba/CronusFlow/issues/1369) | `HostedSessionStore.cs` adds the shared SQLite session store with schema validation, hashed session/CSRF tokens, rotation, expiry, logout/revocation and multi-host database sharing. |
| `P2ID-03` | [#1370](https://github.com/schbubba/CronusFlow/issues/1370) | `HostedCustomerAuthService` in `HostedAuthServices.cs` covers customer OIDC sign-in/out, verified-email denial and additive `BuildMeAsync` identity/memberships/permissions. `ui/src/pages/HostedAuthPage.tsx` is the minimal login/consent/logout UI skeleton. `openapi.app.json`, `ui/src/api/generated/schema.d.ts` and `ui/src/api/types.ts` add optional `hostedIdentity` and `accountMemberships` fields to `AuthMe`; the local host `/api/auth/me` response includes them as null. |
| `P2ID-04` | [#1371](https://github.com/schbubba/CronusFlow/issues/1371) | `HostedOperatorAuthService` in `HostedAuthServices.cs` uses the separate operator trust path, requires MFA, maps claims only to Phase 1 `PlatformRoles`, and audits operator sign-in and role changes. |
| `P2ID-05` | [#1372](https://github.com/schbubba/CronusFlow/issues/1372) | `HostedMfaPolicy` in `HostedAuthServices.cs` requires current verified MFA for platform operators and privileged customer roles, with protected-route coverage and denial tests for missing, expired and unverified MFA. |
| `P2ID-06` | [#1373](https://github.com/schbubba/CronusFlow/issues/1373) | `HostedMembershipService.cs` provisions account memberships, roles and optional organization links from verified IdP claims, enforces verified email, owner consent and last-owner rules, and implements idempotent invitations with expiry, revocation, replay and email-match checks. |
| `P2ID-07` | [#1374](https://github.com/schbubba/CronusFlow/issues/1374) | `TenantResolutionService.cs` resolves immutable `TenantContext` values from verified active membership and active account/organization links, with lifecycle 403/404 outcomes and the `TenantContextScope` set/clear contract for Phase 3/#1345. |
| `P2ID-08` | [#1375](https://github.com/schbubba/CronusFlow/issues/1375) | `HostedAuthorizationService.cs` adds the hosted authorization matrix with default-deny, platform-role route authorization, account/platform roles denied on organization data, parity with the existing five organization roles, human-only permissions and AI/approval restrictions. |
| `P2ID-09` | [#1376](https://github.com/schbubba/CronusFlow/issues/1376) | `HostedCredentialService.cs` adds hosted service-identity, API-token and agent credentials with organization binding, expiry, rotation, revocation, control-plane rejection, cross-organization denial and fixed agent scopes/no approval. |
| `P2ID-10` | [#1377](https://github.com/schbubba/CronusFlow/issues/1377) | `HostedSupportSessionService.cs` issues hashed support sessions bound to active, time-bounded `SupportAccessGrant` records with audit, immediate expiry/revocation checks, cross-tenant denial and `TenantContext` resolution without organization RBAC roles. `ui/src/pages/SupportConsentPage.tsx` is the consent page skeleton with pending/approved/denied/revoked/expired/error states. |

## 2. Local verification performed

- `dotnet build dotnet/tests/CronusFlow.Tests/CronusFlow.Tests.csproj` passed with
  0 warnings and 0 errors.
- Targeted new test classes passed: **63 passed, 0 failed** across
  `HostedOidcTests`, `HostedAuthServiceTests`, `HostedSessionStoreTests`,
  `HostedMembershipTests`, `TenantResolutionTests`, `HostedAuthorizationTests`,
  `HostedCredentialTests` and `HostedSupportSessionTests`.
- `npx vitest run src/pages/HostedAuthPage.test.tsx src/pages/SupportConsentPage.test.tsx`
  passed **14 tests**.
- UI TypeScript check (`npx tsc --noEmit`) passed.
- `openapi.app.json` parses as valid JSON.

## 3. Limits and follow-ups

- Remote GitHub Actions workflows are disabled for this repository, so remote
  `Python tests`, `OpenAPI drift` and `C# client` checks are not available and
  were not claimed. Local checks are the evidence for this change.
- No live identity provider, vendor account or external security/legal review
  was used or claimed. The in-process test IdP is test-only evidence.
- Hosted traffic, billing and pooled routes remain disabled. Host HTTP route
  composition and browser routing for the new UI skeletons were completed in
  PR #1406 and are recorded in the
  [Phase 2 acceptance report](saas-phase2-acceptance-evidence-2027-01-02.md);
  production identity-provider configuration and live acceptance remain
  external and unclaimed. This record supplies the earlier service layer,
  contracts, tests and UI state skeletons without changing self-hosted
  authentication.
- The shared SQLite store covers hosted sessions. Host route composition exists,
  but pending OIDC transactions, invitations, hosted credentials and support
  sessions still use process-local stores and need shared persistent adapters
  before multi-host deployment.
- Operator OIDC claims do not self-grant platform roles: sign-in intersects the
  validated platform-role claims with active Phase 1 platform-role assignments
  made through the platform-owner path.
- Owner consent references must be scoped to the account as
  `<accountId>:<reference>`; the reference remains an external consent record
  supplied by the verified caller and is not a cryptographic proof.
- Enterprise SAML/SCIM stays deferred to Phase 7.
