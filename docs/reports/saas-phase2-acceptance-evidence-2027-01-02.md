# SaaS Phase 2 hosted auth hardening and acceptance evidence (2027-01-02)

Status: **implementation evidence for `P2ID-11` (#1378) and `P2ID-12` (#1379),
tracker [#1381](https://github.com/schbubba/CronusFlow/issues/1381).** This
record covers hosted audit events, hosted auth rate limits and lockout,
fail-closed identity-provider outage handling, and the Phase 2 acceptance and
self-hosted regression checks. It does not enable hosted traffic, billing or
pooled routes. Self-hosted authentication, setup, login, pairing and Network
mode stay unchanged.

Related records:
[Phase 1 and Phase 2 issue map](../design/saas-phase1-phase2-issue-map.md),
[hosted identity foundation evidence](saas-phase2-identity-evidence-2027-01-01.md),
[SaaS security model](../design/saas-security-model.md),
[SaaS implementation roadmap](../design/saas-implementation-roadmap.md).

## 1. Scope and implementation map

| Planned ID | Issue | Implementation evidence |
|---|---|---|
| `P2ID-11` | [#1378](https://github.com/schbubba/CronusFlow/issues/1378) | `HostedAuthProtection.cs` adds `IHostedAuditSink`, `PlatformHostedAuditSink` over the mandatory platform audit store, `HostedAuditEvents` with safe tenant ids and outcomes, and `HostedAuthRateLimiter` / `HostedAuthProtectionOptions` with admission windows, failed-attempt lockout and success reset. `HostedCustomerAuthService` and `HostedOperatorAuthService` add client-key overloads, rate-limit/lockout enforcement, and audit of sign-in success, sign-in denial, rate-limit denial and customer sign-out. `HostedMembershipService` audits provisioning, invitation creation/acceptance and invitation revocation with account/organization ids. `TenantResolutionService`, `HostedCredentialService` and `HostedSupportSessionService` audit cross-tenant and forbidden-route denials with account/organization ids and outcomes, including credential-administration denials. The rate limiter bounds tracked client keys, prunes expired state and does not count IdP outages as failed authentication attempts. `HostedOidc.cs` adds a bounded metadata cache TTL (default five minutes), clears cached metadata on outage, and maps discovery, JWKS and token endpoint 5xx responses, network errors and request timeouts to `idp_unavailable` (503); no stale metadata or fallback sign-in is used. `HostedIdentityModels.cs` adds `rate_limited` and `idp_unavailable` error codes. `HttpClientOidcTransport` adds a bounded request timeout. |
| `P2ID-12` | [#1379](https://github.com/schbubba/CronusFlow/issues/1379) | `HostedPhase2AcceptanceTests.cs` adds acceptance coverage for the full test-IdP customer and operator sign-in flows with audit success/denial/sign-out events, hosted rate limits and lockouts for both planes (including no lockout from IdP outages), discovery/JWKS/token outages, network errors, timeouts and stale-metadata denial, membership/invitation/role/provisioning audit events, cross-tenant audit for tenant resolution, credentials, credential administration and support sessions, authorization-matrix/tenant-resolution/credential-lifecycle boundaries, and an optionality check showing hosted auth protection does not add a self-hosted IdP requirement. Existing self-hosted regression tests cover setup, login/logout, pairing, lockout and authentication event logging. |

## 2. Local verification performed

- `dotnet build dotnet/tests/CronusFlow.Tests/CronusFlow.Tests.csproj --nologo -v:minimal` passed with
  0 warnings and 0 errors.
- Targeted hosted identity suite passed: **71 passed, 0 failed** across
  `HostedOidcTests`, `HostedAuthServiceTests`, `HostedSessionStoreTests`,
  `HostedMembershipTests`, `TenantResolutionTests`, `HostedAuthorizationTests`,
  `HostedCredentialTests`, `HostedSupportSessionTests` and the new
  `HostedPhase2AcceptanceTests` (8 new tests), including direct
  `HttpClientOidcTransport` timeout mapping.
- Targeted self-hosted/Network mode regression passed: **5 passed, 0 failed**
  in `NetworkSecurityTests` covering one-time setup, login/logout, pairing,
  login lockout and authentication event logging.
- OpenAPI drift check: `python scripts/export_openapi.py` and
  `git diff --exit-code -- openapi.json` passed with no contract changes.
- UI generated-type drift check: `npm run generate` in `ui/` and
  `git diff --exit-code -- ui/src/api/generated/schema.d.ts` passed with no
  generated-type changes; `npx tsc --noEmit` passed.
- Documentation links: `python scripts/check_docs_links.py` passed.

## 3. Limits and follow-ups

- Remote GitHub Actions workflows are disabled for this repository, so remote
  `Python tests`, `OpenAPI drift` and `C# client` checks are not available and
  were not claimed. Local checks are the evidence for this change.
- No live identity provider, vendor account or external security/legal review
  was used or claimed. The in-process test IdP is test-only evidence.
- Host HTTP route composition, browser routing for the hosted UI skeletons and
  production identity-provider configuration remain open integration work in
  `P2ID-03`–`P2ID-10` (#1370–#1377). Hosted traffic, billing and pooled routes
  remain disabled.
- The hosted auth rate limiter is process-local state in this foundation. It
  does not replace a shared durable hosted rate-limit store and must be
  composed with one when multi-host hosted routes are enabled.
- Hosted audit coverage uses `PlatformHostedAuditSink` over the existing
  platform audit store. Host composition must inject the sink and rate limiter
  when it wires the hosted identity services; the self-hosted host path does
  not use these services.
- Self-hosted authentication, setup, login, pairing and Network mode are
  unchanged and require no identity provider.
- Enterprise SAML/SCIM stays deferred to Phase 7.
