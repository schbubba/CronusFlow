# Webhook operations

This guide covers the platform webhook outbound delivery feature added by
#1142 and #1143. It is for the operator who configures webhook subscriptions,
sets signing secrets, checks delivery history and works with an external
receiver.

Status: current implementation for outbound subscriptions, secret rotation,
signed delivery, bounded retries, delivery history and retention cleanup. The
`/webhooks` UI is tracked by #1145. The public inbound receiver and workflow
trigger mapping are tracked by #1144 and are not part of this guide. Design
details are in [platform webhooks](design/platform-webhooks.md).

## Scope and safety limits

- Destinations must be absolute `https` URLs with a public host and no
  credentials or fragment. Loopback, link-local, private, metadata, reserved
  and non-public IPv6 destinations are refused. Redirects are refused.
- Each attempt re-resolves the destination, pins the connected public address
  and validates TLS. The response body is never stored or logged; only the HTTP
  status code is kept.
- Secrets live only in the managed runtime vault. The host stores only a
  `vault://webhooks/subscriptions/{organizationId}/{subscriptionId}` reference.
  Secret values never enter `webhooks.db`, API responses, logs or audit events.
- Webhook capture and delivery failures do not fail the domain operation that
  produced the event. Events are stored in `webhooks.db`; delivery uses its own
  durable queue and does not write Operations tables.
- The closed v1 event catalogue is available at `GET /api/webhooks/event-catalogue`.
  Subscriptions select explicit event types from that catalogue. There is no
  wildcard. Workflow run events and the allowlisted Operations business events
  are the two v1 sources.

## Permissions and authentication

All management routes require the human-only `webhooks.manage` permission and
the active organization of the signed-in human caller. Agent and service
tokens cannot manage webhooks. Cross-organization subscription, delivery and
exception ids return `404`.

Use the same host authentication as other management API calls. In Network
mode, send the session and CSRF header for write routes. Every write requires
an `Idempotency-Key` header.

## Set up an outbound subscription

1. Confirm the runtime vault is available. Subscription creation stores only a
   vault reference; delivery fails visibly when the vault cannot be reached.
2. Create the subscription with `POST /api/webhooks/subscriptions` and an
   `Idempotency-Key` header:

   ```json
   {
     "name": "Orders receiver",
     "projectId": null,
     "targetUrl": "https://receiver.example.com/storyforge/events",
     "eventTypes": ["run.succeeded", "operation.created"],
     "schemaVersion": 1
   }
   ```

   `projectId` is optional and immutable after creation. A project subscription
   receives only events that carry that project id. `schemaVersion` must be
   `1`.
3. Set the signing secret with `PUT /api/webhooks/subscriptions/{subscriptionId}/secret`,
   an `Idempotency-Key` header and an optional `If-Match` header with the
   current ETag (validated when present):

   ```json
   { "secret": "replace-with-a-long-random-secret" }
   ```

   The status response reports `kind`, `webhookId`, `secretSet`,
   `restartRequired`, `warning` and `secretUpdatedAt` only. No route returns the
   stored value. Until a secret is set, outbound attempts retry with
   `secret.unavailable` while attempts remain, then fail visibly.

The receiver must trust the secret immediately. There is no dual-secret
overlap in v1.

## Signing and receiver verification

Each signed `POST` carries these headers:

| Header | Meaning |
| --- | --- |
| `X-StoryForge-Delivery-Id` | Stable delivery id for one subscription and event across retries. |
| `X-StoryForge-Event-Id` | Envelope `id`. |
| `X-StoryForge-Event-Type` | Envelope `type`. |
| `X-StoryForge-Timestamp` | Current attempt time in Unix seconds. |
| `X-StoryForge-Signature` | `sha256=<hex lowercase HMAC-SHA256(secret, "<timestamp>.<raw UTF-8 body>")>`. |
| `Idempotency-Key` | Stable delivery key derived from subscription id and event id. It does not change across retries or secret rotation. |

The body is one UTF-8 JSON object built once and stored in
`webhook_events.payload_json`. Retries send the exact same bytes. Verify the
signature with the raw request body bytes and a constant-time comparison.
Reject a stale timestamp using your receiver replay window. Deduplicate using
`X-StoryForge-Event-Id` and `Idempotency-Key`; delivery is at least once, so a
retry or a recovered lease can repeat the same delivery id and key.

Return any `2xx` status after recording the event. The host stores only the
status. `408`, `429` and `5xx` responses retry. Other `3xx` and `4xx` responses
are final failures. A redirect is never followed.

## Rotation, disable, delete and retry rules

- **Rotation:** Setting a new secret replaces the vault value and updates
  `secretUpdatedAt`. The next attempt resolves the current secret and signs
  with it. The delivery id and idempotency key do not change.
- **Disable or delete:** Disabling or deleting a subscription stops new
  fan-out. The dispatcher re-checks the subscription before sending. Pending
  deliveries fail visibly with `subscription.disabled` or
  `subscription.deleted`. Deletion also removes the vault secret.
- **Retry policy:** Attempt timeout is 10 seconds. A delivery gets at most five
  attempts with exponential backoff starting at 30 seconds, doubling and capped
  at 15 minutes. Retryable failures are `408`, `429`, `5xx`, a request that was
  not sent (except a blocked or invalid destination), and an unavailable
  secret while attempts remain.
- **Final failures:** Blocked destination, invalid configuration, redirect,
  other non-2xx responses, and disabled or deleted subscriptions mark the
  delivery `failed` with a safe error code. History keeps the row for manual
  retry after correcting the cause.
- **Manual retry:** `POST /api/webhooks/deliveries/{deliveryId}/retry` accepts
  only a `failed` delivery and requires `Idempotency-Key`. It resets the attempt
  cycle, keeps the same delivery id and idempotency key, and schedules an
  immediate attempt. A pending, dispatching, succeeded or unknown delivery
  returns `409`.
- **Unknown outcome:** A timeout or transport error after the request was sent,
  or a `2xx` response that cannot be recorded, marks the delivery `unknown`.
  The host creates one open delivery exception and never retries the delivery
  automatically or by manual retry. Resolve it with
  `POST /api/webhooks/delivery-exceptions/{exceptionId}/resolve` and a bounded
  `note` (`1-500` printable characters). Resolution closes the exception and
  never replays the delivery.

Safe error codes are `response.retryable`, `response.failed`,
`redirect.refused`, `destination.blocked`, `configuration.invalid`,
`event.missing`, `secret.unavailable`, `subscription.disabled`,
`subscription.deleted`, `delivery.timeout`, `delivery.transport_failed`,
`delivery.unknown`, `delivery.cancelled` and `audit.unavailable`.

## Delivery history API

| Route | Use |
| --- | --- |
| `GET /api/webhooks/deliveries` | Bounded history page. Filters: `subscriptionId`, `status` (`pending`, `dispatching`, `succeeded`, `failed`, `unknown`), `createdAfter`, `createdBefore`, `cursor`, `limit` (1-200, default 50). |
| `GET /api/webhooks/deliveries/{deliveryId}` | One delivery plus its exception, when present. |
| `POST /api/webhooks/deliveries/{deliveryId}/retry` | Manual retry of a failed delivery. Requires `Idempotency-Key`. |
| `POST /api/webhooks/delivery-exceptions/{exceptionId}/resolve` | Resolve an open unknown-outcome exception with `note`. Requires `Idempotency-Key`. |

List responses contain safe status, attempt count, response status, safe error
code and safe error text, timestamps and ids. They do not contain secrets,
payloads or response bodies. Use the returned `nextCursor` as `cursor` for the
next page.

## Audit and troubleshooting

Webhook management and history mutations write mandatory audit under the
`webhooks` category; secret changes write under `credentials`. Background
delivery writes `webhook.delivery.succeeded`, `.failed`, `.unknown` and
`webhook.event.dropped` with safe ids, counts, status and reason codes only.
Manual retry writes `webhook.delivery.retried`; resolving an exception writes
`webhook.delivery_exception.resolved`. The resolution note is kept in the
exception record and API response only, not in audit metadata.

If the audit store is unavailable, management mutations fail closed with a
`503` and roll back. Background delivery writes its audit record with the
state change and returns a success, retry or terminal-failure delivery to
`pending` when the audit write fails, so an audit outage leaves those rows
pending and visible for a later attempt. An unknown outcome persists the
`unknown` delivery and its open exception first, then writes audit best effort;
an audit outage does not revert an unknown outcome. A crash or storage failure
in the short window between the state write and its inverse is a residual
operational risk; check the audit log after a hard stop. Audit metadata never
contains secret values, payloads, signatures, response bodies, resolution
notes or raw error text. A dropped-event audit uses the durable audit outbox
when the store is unavailable; if both the store and outbox fail, the drop
still proceeds so the source cursor or replay is not blocked, and that drop
audit is lost. Treat that fallback as an operational incident.

Useful checks:

1. `GET /api/webhooks/deliveries?subscriptionId=...` shows recent state and
   safe error codes.
2. `GET /api/webhooks/subscriptions/{subscriptionId}/secret` shows `kind`,
   `webhookId`, `secretSet`, `restartRequired`, `warning` and `secretUpdatedAt`,
   or a vault-unavailable error. It never shows the secret.
3. `GET /api/webhooks/deliveries/{deliveryId}` shows an open unknown-outcome
   exception and its safe reason. Resolve it only after checking the receiver
   for the delivery id and idempotency key.

## Retention and cleanup

`STORYFORGE_WEBHOOK_RETENTION_DAYS` sets webhook history retention from `1` to
`365` days. Unset or invalid values use the default `30`. Cleanup runs in
bounded batches at host startup and periodically. It removes expired terminal
deliveries (`succeeded`, `failed`, and `unknown` deliveries whose exception is
resolved), resolved exceptions after their own retention once any linked
delivery is gone (so lowering retention never removes the exception before its
delivery), soft-deleted subscriptions and endpoints no longer referenced by
history, and expired events that no retained delivery still needs. Pending or
dispatching deliveries, open exceptions and their events stay visible until
resolved or completed.

Organization removal purges all webhook rows for that organization and removes
its webhook vault entries; `--reset-owner` clears all webhook data. Full-instance
backups include `webhooks.db`, including events, deliveries, exceptions and
cursors. Restore validates webhook organization references against `app.db`.

## External receiver verification and limits

Repository tests use deterministic fake HTTP handlers and a local fake vault.
They do not prove an external receiver, DNS, TLS or a public reverse proxy.
Before relying on a receiver, verify on the real deployment:

1. Create a test subscription to a receiver that verifies the HMAC signature,
   timestamp freshness and event id, and logs `X-StoryForge-Delivery-Id` and
   `Idempotency-Key`.
2. Produce an approved event (for example a run transition or Operations
   business event) and confirm the receiver accepts the first attempt and
   returns `2xx`.
3. Make the receiver return `503` once, then `2xx`, and confirm the retry uses
   the same body, delivery id and idempotency key with a new timestamp and
   signature.
4. Rotate the secret, trigger another event or queued retry, and confirm the
   next attempt signs with the new secret and fails verification with the old
   secret.
5. Make the receiver return `302` or a `4xx` response and confirm the delivery
   is `failed` and can be retried manually after correction.
6. Simulate a timeout after the receiver accepted the body and confirm the
   delivery becomes `unknown` with an open exception that is not replayed.
7. Delete the test subscription and check the operator cleanup procedure.

These live checks remain operator or external evidence. They are not claimed
by the deterministic test suite.
