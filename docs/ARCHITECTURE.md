# Architecture and trust boundaries — development foundation

Account, administration and commercial-layer status updated 1 November 2026 through operator acceptance step 109. The remaining sections retain their scoped implementation description; no production-capacity acceptance is implied.

## Components

The WPF desktop signs in to Supabase Auth with email/password and fetches public configuration from the NCS API. It calls the API using that user's short-lived bearer token. Auth access/refresh tokens are held in memory; only backend URL and language are remembered locally. Closing/signing out requires another login. Durable desktop authentication is not implemented.

The ASP.NET Core API validates JWT signature, issuer, audience, lifetime and authenticated-user identity. User-data reads/RPCs are forwarded using the **user** token so Postgres RLS applies. Privileged Webhook/worker/registration RPCs use a server-only secret key. These functions additionally scope rows by owner/App/channel. A service key is not a substitute for careful authorization.

The worker and API run in one process for this pilot. Receipts and the outbox are persisted in Supabase before acknowledgement/dispatch. Lease and message-state changes are atomic database operations. Multi-worker stress, recovery at scale and a separately operated worker remain unverified.

## Inbound path

1. A per-App route resolves an encrypted App Secret and verify token from a private schema, cached briefly in memory.
2. GET challenge checks the verify token. POST verifies HMAC-SHA256 over exact raw bytes before accepting payload JSON.
3. A receipt keyed by App and payload hash is committed before a 200 acknowledgement. Database failure is not acknowledged as success.
4. Worker claims a lease, parses all messages/statuses and calls an App-scoped transaction. The phone must be registered under that App. Platform message ID prevents replay duplication, even if an outer payload hash changes.
5. Persisted changes trigger owner-specific SignalR notifications. The desktop re-reads server history; notifications themselves are not the durable record.

Receipt jobs have bounded attempts and a failure state. A dashboard/replay workflow and operational alerts are not implemented. Private raw payload retention/deletion policy must be added before public service.

## Outbound path

The desktop assigns one request UUID per content/conversation submission. A failed/ambiguous queue response keeps that UUID so retrying the queue operation cannot enqueue a duplicate. Database idempotency checks also reject reuse with different content.

Both queueing and worker dispatch check the last inbound timestamp and 24-hour response window. The worker atomically marks `sending` before the external request. Accepted sends require a platform message ID. Timeout, malformed success or an uncertain server response are marked `uncertain`; stale `sending` after a crash becomes uncertain too. They are never blindly sent again. This intentionally avoids promising exactly-once delivery to an external API.

Status events can arrive before the HTTP response with a message ID; they are retained/reconciled. Delivery/read evidence cannot be downgraded by a later out-of-order failure or sent event. UI/reporting is limited to the implemented states, not a complete financial reconciliation.

The current flow sends text replies to known conversations. It does **not** send approved templates outside the window, initiate bulk outreach, or upload media. Non-text inbound messages show a kind placeholder; their actual image/file bytes are not yet fetched or rendered.

## Customer-owned Meta App boundary

Each registered App is bound to one NCS owner in this MVP. The registering customer supplies its App Secret, so that customer is a signing authority for that App. Allowing another customer to register the same App would allow forged cross-customer Webhooks; the database explicitly refuses it. Same-owner reconnection can update credentials while preserving the existing verify token.

This differs from an approved NCS-owned platform App/Embedded Signup flow, in which NCS keeps the platform App Secret and verifies customer resource grants. Shared-provider onboarding needs its own reviewed trust model and is not implemented by disabling the App-owner constraint.

## Secrets

AES-GCM uses a server-side 256-bit key, random nonce and authenticated associated data bound to channel ID or App ID/purpose. App Secret and Webhook verify token have different encryption domains. Secrets live only in private tables and server memory; the master key is outside the DB and is never given to WPF.

Keys must be backed up separately from encrypted DB records. Automated key rotation/version management, secret-manager integration and recovery tooling remain future work. Records containing credentials have redacted `ToString`; do not enable HTTP body/header logging, dump configuration or attach real payloads to public issues.

## Commercial layer — development acceptance

Server-owned subscriptions, trusted platform-admin roles, prepaid activation keys and manual full-payment orders are implemented with guided Windows/hosted acceptance through steps 68 and 87. API/RPC checks enforce paid entitlements and worker dispatch checks them again; privileged administration additionally requires AAL2. UUID receipt ledgers and Windows DPAPI pending journals support controlled retry without duplicate grants. Never trust WPF expiry checks, client-supplied plan fields or editable Auth user metadata for admin status.

Email-code password recovery with the existing authenticator is accepted through step 107 and integrated into main through 109. Recovery uses a separate in-memory client/session and returns to normal sign-in. Closing clears its private state. Self-registration is implemented on feature/account-registration; the operator accepted the Windows build and guided hosted signup, confirmation, sign-in, A/D read isolation and duplicate-signup password controls through 129. PR #3 merged into main 475d5a06eec18684a5c59963710074ff96989093; operator Windows sync/clean-tree checks are accepted through 131. Its isolated client requires email confirmation, verifies a signup-specific code, checks the resulting user through Auth, attempts local-scope sign-out and returns to password sign-in. It never calls entitlement/admin APIs. Unknown signup or verification results are not blindly replayed. Lost-authenticator recovery and verified-factor removal remain pending. Operator email-delivery samples to B/Yahoo and C/Gmail (SPF/DKIM/DMARC PASS) are accepted through 121, without establishing email capacity or overall commercial readiness.

Only labelled TEST-order/payment scenarios have operator acceptance; this is not real-money reconciliation, refund/invoice/gateway acceptance or overall commercial readiness. See PROJECT_STATE.md and docs/REQUIREMENTS.md for scoped evidence.

The current data boundary is owner ID, not a workforce collaboration model. No employee seats, assignment or shared inbox permissions are being added without a request. CRM contacts are a separate future feature from NCS paying-customer management.

## Remaining scaling work

User-facing reads use pagination; conversations currently use offset pagination, while messages use sequence cursors. Before large histories/concurrency, benchmark query plans, switch deep conversation pagination if necessary, measure Supabase limits, realtime reconnects, queue age and media costs. Registered-user count alone cannot size the system. No load capacity claim is supported by this source checkpoint.
