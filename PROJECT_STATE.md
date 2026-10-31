# NCS Connect — PROJECT_STATE

Updated 31 October 2026. Active project: NCS Connect, C#14/.NET10 WPF WhatsApp service, continuing the original 0.1.0 development foundation. NCS C# Learning Studio is paused and separate. This is not a commercial launch acceptance.

## Workflow

Exactly TWO actionable next steps per guidance reply, Vietnamese explanation, explicit completion criteria and wait for confirmation. Windows CMD only, each user command ONE physical line; never PowerShell. Slow down when requested and preserve the current step. Product UI English / Simplified Chinese. Do not repeat completed tests without a new reason. Do not print credentials or copy them into source.

Windows root: C:\Users\vdnyt\Downloads\NCS_Connect. Local API: https://localhost:5081. Supabase project WhatsApp, Tokyo; asymmetric ES256. User Secrets already stored in the actual API project. Do not reimport a deleted setup JSON or request previously configured secrets.

Development accounts A/B are already created: A is trusted NCS platform admin and owns Gabriela; B is an ordinary customer with no Administration. Use their existing identities from the operator, not a newly created account. B is Active. Operator screenshot after step 68 shows Valid until (local time) 11/03/2026 12:31:50 in US month/day/year: 3 November 2026, 12:31:50, operator local time. This is an observed development expiration, not a hardcoded entitlement.

## Accepted progress — user-reported Windows / hosted Supabase evidence

- 12–14: Gabriela connection saved/refreshed and local Webhook setup opens. No actual public webhook or live messaging acceptance.
- Core 26/0 on Windows after test fixture identity correction. Direct API/Supabase read isolation 9/0, with A/B positive and negative controls. Visible password entry explicitly requested; do not include those passwords in reports.
- 31–38: SQL002 subscriptions-v1 readiness true; Windows client tests 11/0; A development grant idempotent; suspend/resume preserves expiration.
- 39–48: SQL003 admin; trusted A role bootstrap; Windows build and admin tests 22/0; B grant persists, A can suspend/resume B, B cannot use administration.
- 49–56: SQL004 activation-keys-v1 readiness true; Windows key tests 34/0 including native DPAPI. Bound key recovers after dialog reopen, redemption grants exactly 24h once. A cannot consume B's bound key; second key revoked and cannot be consumed. First key remains consumed, second revoked.
- 57–60: Orders patch installed; SQL005 manual-orders-v1 RLS/admin/customer readiness all true. Windows solution build succeeds; order suite 35/0 including native DPAPI. Admin orders and customer My orders open correctly.
- 61–62: First B TEST order, development/1 day/USD1.00, description Development test order B - step 61. Creating quote grants no days; TEST_LEDGER with dev reference funds it, grants exactly 24h once; UI reopen/refresh preserves expiration; customer receives no private payment notes.
- 63–64: Second B TEST order USD2.00, description Development TEST cancellation B - step 63. Order cancelled, Not granted; history shows Cancel order, reason Cancel unpaid TEST order - step 63 and Applied. Existing paid order unchanged. B sees own rows; A's personal My orders does not show B rows, while A Administration can see them. Screenshot confirms the history in the right-hand Recent administrative history area.
- 65–66: Third B TEST order USD3.00, development/1 day, description Development TEST suspended B - step 65. B suspended; receipt saved while activation remains pending, expiration unchanged. The required internal reason was initially empty and validation correctly rejected the incomplete form. After filling it, user confirmed pass.
- 67–68: Resume alone did not fulfill the held order. Explicit Fulfil paid order once granted 24h, order became Payment recorded / Granted; B Active. User confirmed both steps and supplied expiration screenshot. End state: USD1 paid/granted; USD2 cancelled/not granted; USD3 paid/granted. No real money was transferred in these scenarios.
- 69–70: User confirms Git installed and Private repository created; actual provided URL is https://github.com/loganstantonm1982/ncswhatsapp.git (use this name, not the earlier suggested ncs-connect). At that stage the connector returned 404. Access was subsequently resolved at step 77; current verification is recorded below.

## Accepted source control through step 79

- 71–72: SourceCheck installed; user confirms Windows 26/0 and preflight PASS with zero findings.
- 73–74: Operator Git identity configured with the confirmed GitHub noreply address; repository read access succeeds. Cached authentication required no new login popup.
- 75–76: Extracted patch folders and accidental/backup files excluded from staging. Initial source committed/pushed; local and remote main both 6d95b0e43747c8317144a47b65db5cc63f36e88b. Working tree clean.
- 77: Official ChatGPT Codex Connector installed for ncswhatsapp. Assistant verified private repository metadata and all 155 baseline blob hashes through the connector.
- 78: User confirms local/remote feature/account-security branch created from that baseline; independently verified remotely.
- 79: User confirms annotated baseline-20261031 tag pushed. Assistant independently verified tag object 56b9a85de2ed07bfaaa00b41d3487bfc1dceed39 points to baseline commit 6d95b0e43747c8317144a47b65db5cc63f36e88b. User reports nothing to commit, working tree clean.

## Current slice — administrator TOTP, staged rollout

Source prepared for feature/account-security: authenticated factor listing, manual TOTP enrollment, challenge/verification, atomic replacement of access and refresh tokens, cleanup limited to unverified factors, Account security UI in English/Chinese and an AAL2 prompt before Administration. OTP mutations are never automatically replayed; late verification after local sign-out is discarded. Account recovery/verified-factor removal are not implemented.

SQL006 is included but NOT applied to hosted Supabase. It requires trusted platform role plus verified JWT AAL2 for every privileged subscription/key/order RPC, including lookup/replay; role discovery remains available at AAL1. Customer ownership isolation and restricted service RPCs stay in place. The API maps ADMIN_MFA_REQUIRED to 403. Merely pulling this commit does not apply the DB rule.

Local evidence: new C# 30/0; new SQL 26/0; actual ASP.NET Core/JWT/TLS fixture HTTP 49/0. Existing Core/Subscription/Admin/Key/Order C# suites pass (26/11/22/32/33); Key and Order each skip 2 native Windows DPAPI cases on Linux. Existing SQL001–005 suites pass (22/31/27/36/37). New WPF syntax/XML checked; full Windows build/UI and live TOTP are PENDING. See docs/ACCOUNT_SECURITY_20261031.vi.md and validation/account-security-20261031/ for exact scope. No new live API/Supabase or Meta mutations performed by assistant.

80 pending: stop WPF/API and fast-forward feature/account-security to the new commit.
81 pending: Windows solution Release build, then new Security suite 30/0 and existing Core suite 26/0. Wait for operator acceptance before continuing to TOTP setup and SQL006 enforcement. No instruction to apply SQL006 yet.

## Architecture preserved

- C#14/.NET10 WPF + ASP.NET Core Ubuntu + Supabase Auth/Postgres. One Auth user owns one dataset; no workforce/team module requested. 5,000–10,000 users is a target without load proof.
- User JWT + publishable key for customer and admin RPCs, DB checks platform role for every privileged action; no editable actor ID. Service secret only for restricted worker/server RPCs. Private RLS tables, no direct privileged data reads for customers.
- Desktop network recovery: bounded auth/read retries, serialized refresh, preserved credentials on transient failures, wrong-user refresh rejected, TLS validation enabled. Backend mutation/message POST is not automatically resent.
- Durable signed raw-byte webhook receipt/outbox and AES-GCM purpose/channel encryption. Last dispatch entitlement/window checks, ambiguous external sends not blindly replayed.
- Subscription time is server authoritative. Active extends prior expiration; expired starts from server now; 24h/day. Suspend does not freeze time. Role independent of subscription.
- Admin/key/order mutations use immutable UUID receipt ledgers, DB locks and local Windows DPAPI pending journals. Lookup first on reopen, manual retry original payload, durable cancel/rejection, no silent action after state changes.
- Keys: server hash only, optional user binding, one consumption/grant, revoke unused keys, suspend does not consume them. Last encrypted admin key may remain locally until operator explicitly clears; server state authoritative.
- Orders: immutable quote; exact bigint minor-unit currency amount with lexical precision checks. Manual full-payment receipt, duplicate source/reference prevention in TEST/real scopes; TEST explicitly labelled. Suspension preserves paid receipt with activation pending; explicit fulfill after resume. Only unpaid cancellation; no pretend refund.

## Meta constraint — unresolved, do not repeat unavailable requests

User has NO Facebook account with access to the current Meta App; asking an owner/provider to help or grant access is not available. Five actual Graph reads returned API access blocked / OAuthException 200; cause unproven. Do not claim expiration/App ban or a specific fix. Independent NCS development continues. Live authorized WhatsApp send/receive/public callback remains an unresolved commercial dependency. Existing callbacks were not modified. Never embed shared Meta tokens/App Secret, Gemini key, SSH password or Supabase secret in artifacts or commands.

## Remaining commercial work

Source control is accepted through 79. Next accept the new account-security build and Windows UI, complete live admin TOTP, then apply/test the prepared MFA gate and design account lifecycle/recovery. Remaining work includes operating backup/restore and encryption-key recovery, deployment/public HTTPS on Ubuntu, monitoring/retention/support, approved plan/price and payment reconciliation policies, refunds/invoices/gateway if selected, signing/update/rollback and capacity benchmark. CRM/media/automation/translation/AI and further platforms remain unfinished. Source versioning is not a database/secrets backup. No commercial-ready claim.

## Recovery

Original project + preserved DesktopClient network patch + fixed 26-case Core Program.cs + API isolation checker -> subscriptions patch/SQL002 -> admin patch/SQL003 -> keys patch/SQL004 -> orders patch/SQL005 -> source-prep tool/docs. Never apply a lower migration alone over later upgrades. Do not replace these files with Learning Studio source. User confirmations above take precedence over older packaged state that stopped at step 56.
Accepted 2026-10-31: steps 71-74 passed; Windows SourceCheck tests and preflight passed; repository read access confirmed. 
