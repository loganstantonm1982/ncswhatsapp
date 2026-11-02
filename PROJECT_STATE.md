# NCS Connect — PROJECT_STATE

Updated 2 November 2026. Active project: NCS Connect, C#14/.NET10 WPF WhatsApp service, continuing the original 0.1.0 development foundation. NCS C# Learning Studio is paused and separate. This is not a commercial launch acceptance.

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

## Accepted administrator MFA through step 87

- 80–81: User confirms checkout 4503b0f, Windows solution build successful, Security 30/0 and Core 26/0.
- 82–83: User confirms local API running, A TOTP setup/verification and Administration opens. This is operator-reported Windows and hosted Auth evidence.
- 84–85: User confirms SQL006 applied with admin-mfa-v1/mfa_gate_ready=true. After a fresh password login, the MFA prompt is required; closing it without a code does not open Administration; valid TOTP permits reading A/B. These are readiness/UI results; the separate direct API/RPC acceptance was subsequently confirmed at step 87.

SQL006 requires trusted platform role plus verified JWT AAL2 for every privileged subscription/key/order RPC, including lookup/replay. Role discovery remains available at AAL1. Customer ownership isolation and restricted service RPCs stay in place; the API maps ADMIN_MFA_REQUIRED to 403. Lost-authenticator recovery and verified-factor removal remain unimplemented.

Historical local MFA implementation evidence remains in validation/account-security-20261031: C# 30/0, SQL 26/0, actual ASP.NET/JWT/TLS fixture 49/0 and its recorded regressions. Subsequent Windows/operator evidence is listed above, not inferred from Linux tests.

## Accepted direct MFA API checks — steps 86–87

New --live-mfa mode in tools/Ncs.Connect.Checks creates fresh A/B sessions, confirms the existing role assignments and a verified A TOTP, checks six password-only read denials (API and direct Supabase RPC), then asks for exactly one current code. The same resources must read successfully at AAL2; the old password token, customer B and anonymous access remain denied. All 22 probes and controls must complete. No business writes or Meta calls. Only the two tool-created sessions are signed out with scope=local. Reports omit credentials, OTPs, identities and response bodies; live reports are Git-ignored. --show-password is retained as the user's explicit console preference.

Local checker evidence: self-tests 43/0, original isolation checker self-tests 14/0, CLI redirected-input/invalid-option checks pass. Console compilation on Linux succeeds. The user subsequently confirmed steps 86–87 passed: Windows scoped build/self-tests 43/0 and live 22/0 with COMPLETE=True / MFA API CHECK PASSED. This is operator-reported acceptance, not an assistant rerun. The raw live report remains local and Git-ignored; no credentials, OTPs or tokens are added to this record.

86 accepted: user confirms the new checker downloaded, built on Windows and self-tests 43/0 passed.
87 accepted: user confirms live MFA read checks 22/0 passed. Password-only A was denied at API and direct RPC; AAL2 A read the same resources; the old password token, B and anonymous access stayed denied. These checks did not grant periods, create keys/orders, record payments or call Meta.
See docs/MFA_API_CHECK_20261101.vi.md for the recorded procedure and docs/MFA_ACCEPTANCE_20261101.vi.md for the milestone and source-control closure.

## Accepted integration and recovery email — steps 88–97

- 88–89 accepted: the operator merged PR #1 and confirmed a clean, synchronized main. The connector independently verified merge commit 3f67db43979d3e23e052ad83f302d9ee080868ba.
- 90 accepted: the operator created and pushed feature/account-recovery from that main commit; independently verified remotely. This slice changes only that feature branch.
- 91: SMTP was not configured. 92–93 accepted: Resend account and Supabase custom SMTP saved. The current development sender is onboarding@resend.dev; its permitted test recipient is the operator's Resend account email. A verified production sending domain and commercial delivery acceptance remain pending.
- 94 accepted: confirmed test account C exists, slashxmr1@gmail.com. C was not granted administration or a subscription in this slice.
- 95 accepted: a recovery email arrived. Its old link redirected to the default localhost:3000 where no reset page existed. Delivery succeeded; a password change was not accepted. Never reuse or record the shared recovery URL, access token or refresh token.
- 96–97 accepted: Reset password email template saved using {{ .Token }} and a new email received. The screenshot shows an eight-digit code. The code itself is deliberately omitted. This milestone established email delivery; the later password-change acceptance is recorded below.

## Password-reset implementation and accepted checks — steps 98–107

Implementation on feature/account-recovery adds Forgot password? to WPF sign-in, an isolated in-memory recovery client and a dedicated dialog. It requests a code once, verifies type=recovery with 6–10 ASCII digits, checks the returned user/session consistency and permits a password update for ten minutes. Existing MFA remains required when a verified factor exists; recovery cannot enroll or remove factors. Successful reset returns to normal sign-in rather than opening the inbox automatically.

Email requests have a 60-second minimum resend cooldown and honor longer provider Retry-After. Password writes and email-code verification are never automatically retried. An uncertain password response ends the flow and asks the operator to try normal sign-in with the new password. Closing cancels outstanding work and clears the private session; late responses cannot reopen it. Confirmed password change attempts global sign-out, reports a separate warning if that cannot be confirmed, and always clears the local recovery session. Already-issued access JWTs may remain valid until their expiration.

Local synthetic evidence is recorded under validation/account-recovery-20261101. The following Windows/hosted results are operator-reported, not assistant-run live checks; their credential-free acceptance record is separate from the original Linux reports. No SQL migration, API route or Meta configuration changes in this slice. The manual scenarios changed only C's password and authenticator state, not business entitlements.

- 98–99 accepted: operator confirms checkout 60b33ed, Windows solution build, Recovery 56/0, Security 30/0 and Core 26/0.
- 100–101 accepted: C received a fresh email code, reset its password through WPF, old password was rejected and new password signed in successfully.
- 102–103 accepted: a deliberately incorrect email code was rejected, password controls stayed disabled; a valid code enabled the controls. Closing/reopening recovery reset the private flow and cleared the code/password fields; the existing password still worked.
- 104–105 accepted: C enrolled and verified its own TOTP factor. After email recovery, cancelling the required MFA dialog did not change the password; the proposed password failed and the existing password still signed in.
- 106–107 accepted: existing TOTP verification allowed C's password reset. The prior password failed, the new password signed in, the verified factor remained and a fresh TOTP again reached AAL2. C still had no Administration.

C's current password is the one chosen privately at step 106. Its authenticator remains configured; do not recreate either account or factor or request its setup key. Reports contain no password, OTP, recovery URL, setup key or token. See docs/ACCOUNT_RECOVERY_ACCEPTANCE_20261101.vi.md.

## Accepted password-recovery integration — steps 108–109

The operator confirms PR #2 merged and the Windows main checkout synchronized with matching local/remote hashes and a clean working tree. The connector independently verified merged PR #2 and main commit 7c1372d5d47a6ae73fa96cb61f68d04fd357d6d1. Implementation 60b33ed and acceptance documentation 9d2e21a are included. No new migration or deployment was performed in these integration steps.

## Accepted customer registration and email readiness

Customer signup implementation 9f5773c and the operator acceptance through 129 were integrated by PR #3 into main 475d5a06eec18684a5c59963710074ff96989093. Windows main sync/ancestry/clean-tree checks are accepted through 131. Password recovery and administrator MFA remain integrated. The verified sender auth.neasrforname.site and From noreply@auth.neasrforname.site have sampled delivery/authentication acceptance through 121. Existing root DNS/MX are preserved. These are scoped development milestones, not commercial-release or server-deployment acceptance.

110 accepted: the operator confirms the preparation branch checkout passed (implementation-free preparation commit 6ad524a).
111 inventory received: the operator reported an empty Resend Domains list before domain setup. No DNS/SMTP change was accepted at that point.
112 accepted on 2 November: operator confirms the Confirm sign up token template was saved. This is template readiness, not hosted signup acceptance.
113 accepted on 2 November: operator supplied neasrforname.site / Namecheap / Namecheap BasicDNS. Do not ask again whether a domain exists, change its spelling or request registrar credentials.
114–115 accepted from operator screenshots on 2 November: Resend has auth.neasrforname.site and generated one TXT DKIM row plus two sending CNAME rows, Host rsend.auth and send.auth. Sending is enabled; Receiving is disabled. The full DKIM Host/key and CNAME targets are visually abbreviated, so copy full values from Resend rather than reconstructing them.
Namecheap Advanced DNS is accessible. Existing Host Records shown: www CNAME -> parkingpage.namecheap.com and @ URL Redirect -> http://www.neasrforname.site/. Mail Settings is already Custom MX, with @ -> mail.unlimitmail.com, priority 10. Preserve these rows and Mail Settings; Resend's current setup does not require another MX.
116–117 accepted on 2 November: operator confirms the three records were saved; the attached Resend screenshot independently shows all three Verified. TXT Host is resend._domainkey.auth (key remains abbreviated); CNAME rsend.auth -> rsend-apne1.forge.rmta.net and send.auth -> send.forge.rmta.net. Sending is enabled. Root MX preservation is part of the operator's accepted step 116; the Resend screenshot itself proves the three sending records only.
118–119 accepted: operator confirms the saved Supabase sender noreply@auth.neasrforname.site / NCS Connect, delivery of the recovery-code message to B/Yahoo and matching Delivered status in Resend. These are operator confirmations, not assistant-run mail tests. B's password remains unchanged. Retain the working SMTP host/port/user/password and do not request, print or rotate the existing API key.
120–121 accepted on 2 November: the operator confirms TXT _dmarc.auth -> v=DMARC1; p=none; resolves and a NEW recovery email to C/Gmail passes SPF, DKIM and DMARC with the custom sending domain. C's password and MFA remain unchanged. This is operator evidence, not an assistant-run mail test. The initial DMARC policy is permissive and has no aggregate-report endpoint.

Registration implementation on this branch: Sign-in now opens Create account; a separate Core client checks Auth settings (email enabled, signup enabled, email confirmation required), submits email/password once, supports manual signup-code resend with a minimum 60-second cooldown and longer Retry-After, and verifies 6–10 ASCII digits. Verification uses the signup-specific OTP type so recovery/magic-link codes cannot authorize this step. The temporary response is checked against Auth /user, then local-scope sign-out is attempted and the UI returns to normal password sign-in. No temporary session is passed to the inbox, persisted or exposed. No subscription, trial or platform role is granted. Unknown mutation outcomes are not automatically replayed; close cancels and clears dialog state. EN / Simplified Chinese resources are included.

Local validation on .NET 10.0.403 / Linux: registration 50/0; recovery 56/0; MFA 30/0; Core 26/0. C#14 syntax, XAML XML and scoped localization checks pass; this does not compile/run WPF. See validation/customer-registration-20261102 and docs/CUSTOMER_REGISTRATION_20261102.vi.md. No hosted signup, outbound email or account change was performed by these fixtures. No SQL migration, API route, new NuGet dependency or deployment was added. SourceCheck preflight passed with zero findings before pushing.

122–123 accepted on 2 November: the operator reports the Windows pull/build and four suites completed successfully (acceptance targets registration 50/0, recovery 56/0, MFA 30/0, Core 26/0), and confirms Allow new users to sign up, Enable Email provider and Confirm Email are ON after saving/reloading. This is operator confirmation, not an assistant-run Windows/hosted test; full console output was not supplied in this reply. WPF build is accepted; subsequent guided signup UI/hosted results are recorded through 129 below. Registration has not been merged into main.

124–125 accepted on 2 November: the operator reports API/Desktop startup and the first hosted signup request for a new controlled D succeeded, D received the signup-code email, and the original signup dialog remains open before verification. D's actual email/ID/password/code were not provided or requested. No hosted Auth action was performed by the assistant.

126–127 accepted on 2 November: the operator reports D's normal password sign-in was rejected before confirmation, the signup code verified in the retained original dialog, and the same D email/password signed in afterwards. D's UI shows no WhatsApp connections, Subscription = Not activated and no Administration button. This is operator confirmation of the stated criteria; no screenshot/full log or D identity/credentials were supplied. No hosted Auth write was made by the assistant. A/B/C remain unchanged.

128–129 accepted on 2 November: the operator reports all nine read-isolation controls passed with A as owner and self-registered D in the tool's second-user/B input, COMPLETE=True. A duplicate signup using confirmed D's email and a different private password did not replace D's password: the proposed password failed, the original password signed in and Subscription remained Not activated. These are operator confirmations of the instructed criteria; full live JSON/console output and D identity/credentials were not provided. The guided signup slice through 129 is accepted on the feature branch. See docs/CUSTOMER_REGISTRATION_ACCEPTANCE_20261102.vi.md.

130–131 accepted on 2 November: the operator confirms PR #3 merged and the Windows main checkout synchronized, ancestry checks passed, the working tree is clean and local/remote main hashes match. The connector independently verified PR #3 merged with merge commit 475d5a06eec18684a5c59963710074ff96989093; main points to that commit, whose parents preserve baseline 7c1372d and feature head c28b702. No deployment, migration or new runtime change occurred in these integration steps.

Use the exact record types/names/values supplied by the current Resend dashboard; new domains can use CNAME-based sending records rather than the older TXT/MX combination. Never invent a DKIM key or hardcode a regional mail host. See docs/SENDING_DOMAIN_SETUP_20261102.vi.md.

See docs/REGISTRATION_READINESS_20261101.vi.md for preparation history and docs/CUSTOMER_REGISTRATION_20261102.vi.md for the implementation and next acceptance steps. New registration code justifies the current scoped regression run.

## Current slice — Ubuntu deployment readiness

Branch feature/deployment-readiness starts exactly from accepted main 475d5a06eec18684a5c59963710074ff96989093. No application has been deployed to the user's Ubuntu server. Prior user-supplied hardware/OS context exists, but the current SSH target/user/port, Docker daemon access, occupied TCP ports and host runtime compatibility have not been verified; do not invent them. The next commands prompt for SSH user@IP and port locally on Windows, never for credentials in chat.

132–133 pending: fetch/switch the prepared branch, verify Windows SSH client availability and set NCS_SSH_TARGET / NCS_SSH_PORT in the same CMD window; pipe the checked-in LF shell inventory script to ssh bash -s. The script reads OS/CPU/memory/root filesystem/ports and Docker/.NET versions, including Docker daemon access. It prints no configuration/env/credential dump and installs/starts/stops nothing. Missing Docker or .NET is an inventory result, not successful deployment. Shell syntax passes bash -n locally; no user-host inventory, SSH login or runtime test has been performed by the assistant. Keep SSH host verification enabled. See docs/DEPLOYMENT_READINESS_20261102.vi.md.

After the inventory, choose the deployment and isolated backup/restore approach from actual host capability and port ownership, then prepare secrets outside Git, public HTTPS and operational acceptance. Existing DNS/MX and any services on 80/443 must be accounted for before changes. No commercial-ready claim, no Meta configuration change and no new account grant.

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

Source control/MFA integration is accepted through 89 and the password-reset Windows/hosted scenarios on C through 107. Integration into main is accepted through 109. The guided self-registration slice is accepted through 129 and integrated into main through 131. Continue Ubuntu readiness on feature/deployment-readiness. Lost-authenticator recovery, verified-factor removal and production recovery/email operations remain pending. Remaining work includes operating backup/restore and encryption-key recovery, deployment/public HTTPS on Ubuntu, monitoring/retention/support, approved plan/price and payment reconciliation policies, refunds/invoices/gateway if selected, signing/update/rollback and capacity benchmark. CRM/media/automation/translation/AI and further platforms remain unfinished. Source versioning is not a database/secrets backup. No commercial-ready claim.

## Recovery

Original project + preserved DesktopClient network patch + fixed 26-case Core Program.cs + API isolation checker -> subscriptions patch/SQL002 -> admin patch/SQL003 -> keys patch/SQL004 -> orders patch/SQL005 -> source-prep tool/docs. Never apply a lower migration alone over later upgrades. Do not replace these files with Learning Studio source. User confirmations above take precedence over older packaged state that stopped at step 56.
Accepted 2026-10-31: steps 71-74 passed; Windows SourceCheck tests and preflight passed; repository read access confirmed. 
