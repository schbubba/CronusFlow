# SaaS Phase 2 hosted auth hardening and acceptance evidence (2027-01-02)

Status: **implementation evidence for `P2ID-03`–`P2ID-12` (#1370–#1379) and
Phase 2 tracker [#1381](https://github.com/schbubba/CronusFlow/issues/1381).**
This record covers hosted audit events, hosted auth rate limits and lockout,
fail-closed identity-provider outage handling, Network-mode host route
composition, minimal auth/support UI wiring, and the Phase 2 acceptance and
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

## 2. Host/UI integration completion (2027-01-02)

| Planned ID | Issue | Host/UI integration evidence |
|---|---|---|
| `P2ID-03` | [#1370](https://github.com/schbubba/CronusFlow/issues/1370) | `HostedIdentityHost.cs` composes `GET /api/auth/hosted/config`, customer login/callback/logout routes, and hosted `/api/auth/me`; `HostedAuthRoute.tsx` wires the sign-in, consent, signed-out, expired, denied and error states with safe `returnTo` handling. Hosted cookies `sf_hosted_session` and `sf_hosted_csrf` stay separate from self-hosted `sf_session`. |
| `P2ID-04` | [#1371](https://github.com/schbubba/CronusFlow/issues/1371) | Operator login/callback/logout routes use the separate operator trust path and cookie pair `sf_hosted_operator_session` / `sf_hosted_operator_csrf`; `HostedOperatorAuthService` adds `BuildMeAsync` and `SignOutAsync`, and operator `/api/auth/me?plane=operator` returns validated `platformRoles` after MFA and active platform-role checks. |
| `P2ID-05` | [#1372](https://github.com/schbubba/CronusFlow/issues/1372) | Hosted sign-in and `/api/auth/me` enforce the existing hosted MFA policy; callback failures map to the denied state with a safe code. |
| `P2ID-06` | [#1373](https://github.com/schbubba/CronusFlow/issues/1373) | `GET|POST /api/auth/hosted/invitations`, `POST /api/auth/hosted/invitations/{token}/accept` and `DELETE /api/auth/hosted/invitations/{invitationId}` compose the membership/invitation service with hosted session and CSRF checks. |
| `P2ID-07` | [#1374](https://github.com/schbubba/CronusFlow/issues/1374) | `POST /api/auth/hosted/tenant/resolve` validates session, CSRF, membership and organization link, authorizes tenant resolution and returns the immutable `TenantContext`. |
| `P2ID-08` | [#1375](https://github.com/schbubba/CronusFlow/issues/1375) | Hosted routes use a bypass marker so local Network RBAC does not authorize hosted requests; each hosted handler performs its own session, CSRF, account/platform-role and hosted authorization checks. |
| `P2ID-09` | [#1376](https://github.com/schbubba/CronusFlow/issues/1376) | `POST /api/auth/hosted/credentials`, `/validate`, `/{credentialId}/rotate` and `/{credentialId}/revoke` compose the hosted credential service; bearer validation rejects platform control-plane routes and cross-tenant access. `IHostedOrganizationRoleResolver` projects organization RBAC roles for hosted users. Host composition defaults to `SecurityStoreOrganizationRoles`, which materializes an active local user row for the hosted user without a local login and reads organization roles with `RbacPrincipal.UserType`; existing organization member management can then assign organization roles to that hosted user. |
| `P2ID-10` | [#1377](https://github.com/schbubba/CronusFlow/issues/1377) | `GET /api/auth/hosted/support-consent/{grantId}`, `POST /api/auth/hosted/support-consent/{grantId}/decision`, `POST /api/auth/hosted/support/sessions/issue` and `/revoke` compose support consent and support sessions with owner/operator checks and audit events; `SupportConsentRoute.tsx` wires load, approve, deny, unauthenticated and error states. |

Hosted routes are composed only when `CronusFlow:HostedIdentity:Enabled` is
true and the host runs in Network mode. The default is disabled, so a
self-hosted host does not create hosted storage or require an identity
provider. `HostedRouteIntegrationTests.cs` covers the full customer and
operator OIDC route flows with an in-process test IdP, separate hosted cookie
pairs, CSRF denial, strict cross-plane `/api/auth/me`, local bearer
compatibility, host-level denial audit, general host rate limiting, support
consent approval/denial, operator support session issue/revoke, invitation
create/accept, tenant resolve, credential create/validate/rotate/revoke
through the real host organization-role fallback, logout and invalid callback
state. `HostedAuthRoute.test.tsx` and `SupportConsentRoute.test.tsx` cover the
UI route state transitions, including failed sign-out, forced deep-link
`returnTo`, terminal general consent with an explicit acknowledge action and
the support-consent continuation. General hosted consent does not navigate into
local-only business routes while hosted business routes remain disabled.

## 3. Local verification performed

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
- Host/UI integration and regression suite: **104 passed, 0 failed** across
  `HostedRouteIntegrationTests`, `HostedPhase2AcceptanceTests`,
  `HostedMembershipTests`, `HostedAuthServiceTests`, `PlatformBoundaryTests`,
  `ArchitectureBoundaryTests`, `WorkflowApiTests.OpenApi` and
  `NetworkSecurityTests`.
- UI route and page tests: **23 passed, 0 failed** across
  `HostedAuthRoute.test.tsx`, `SupportConsentRoute.test.tsx`,
  `HostedAuthPage.test.tsx` and `SupportConsentPage.test.tsx`.
- OpenAPI and generated UI types: `openapi.app.json` parses as valid JSON,
  `npm run generate` regenerated `ui/src/api/generated/schema.d.ts`, and
  `npx tsc --noEmit` passed.
- Python OpenAPI drift check: `python scripts/export_openapi.py` and
  `git diff --exit-code -- openapi.json` passed; the Python service contract
  did not change.
- Documentation links: `python scripts/check_docs_links.py` passed.

## 4. Limits and follow-ups

- Remote GitHub Actions workflows are disabled for this repository, so remote
  `Python tests`, `OpenAPI drift` and `C# client` checks are not available and
  were not claimed. Local checks are the evidence for this change.
- No live identity provider, vendor account or external security/legal review
  was used or claimed. The in-process test IdP is test-only evidence;
  production identity-provider configuration and live acceptance remain
  external deployment work. Hosted traffic, billing and pooled routes remain
  disabled.
- Hosted routes are disabled by default and require explicit configuration in
  Network mode. No hosted customer traffic route beyond the hosted identity
  routes is enabled by this work.
- Hosted sessions and CSRF tokens use the shared SQLite session store. Pending
  OIDC transactions, invitations, hosted credentials and support sessions are
  still process-local in this composition; multi-host deployment needs shared
  persistent adapters or sticky routing for those flows before replicas are
  enabled. The hosted auth rate limiter is also process-local and needs a
  shared durable store for multi-host hosted routes.
- Hosted credential management routes require organization roles from
  `IHostedOrganizationRoleResolver`. The host fallback materializes the hosted
  user in the existing organization RBAC user store and reads roles keyed by
  the hosted user id. Organization roles are still assigned by existing
  organization member administration; no new hosted UI for role assignment is
  added, and a hosted user with no organization role stays default-deny. Host
  route lifecycle tests use the real host fallback after assigning an
  organization role through the local organization member API.
- Self-hosted authentication, setup, login, pairing and Network mode are
  unchanged and require no identity provider.
- Enterprise SAML/SCIM stays deferred to Phase 7.
