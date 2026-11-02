# Requirement status — 2 November 2026

`Local` means implementation/fixture evidence only. Operator-confirmed Windows or hosted results are labelled separately and recorded in PROJECT_STATE.md; they do not imply commercial completion. Updated authentication rows reflect operator acceptance through step 131 and distinguish local fixtures from Windows/hosted confirmations. Other rows retain their original scoped assessment; no Not Started/Partial item counts as delivered functionality.

| ID | Requirement | Status | Source / evidence | Acceptance still needed |
|---|---|---|---|---|
| NC-01 | WPF, English/Chinese, Windows x64 | Windows development build accepted through 122 and guided signup UI through 129; release acceptance partial | Desktop XAML/Locale; operator Windows confirmations | Full resizing/language/input matrix, installation, signing and portable release acceptance |
| NC-02 | Auth login/logout | Hosted guided sign-in/password/MFA/reset flows accepted through 107 | Core/DesktopClient, API JWT validation; operator checks and MFA live read 22/0 | Dedicated session expiry/revocation, reconnect and fault acceptance; production email delivery |
| NC-03 | Customer registration/recovery | Recovery accepted through 107 and integrated through 109; guided signup slice accepted through 129 and integrated into main through 131; lost-factor recovery pending | Registration 50/0, recovery 56/0, MFA 30/0, Core 26/0 on Windows; hosted D confirmation/sign-in, A/D read isolation 9/0, duplicate-signup password preservation; email samples through 121 | Broader signup fault/session/abuse acceptance and email capacity; trusted lost-factor recovery |
| NC-04 | Connect multiple owned WhatsApp Apps/phones, no product count cap | Local; live unverified | MetaGraphClient; API connections; SQL owner tests | Real token/resource grants, many-channel paging, reconnection |
| NC-05 | Incoming text/history | Local; live unverified | WebhookReader, InboxWorker, SQL apply; core/SQL tests | Real signed callback to public HTTPS, reopened WPF |
| NC-06 | Reply text / delivery state | Local; live unverified | Outbox, MetaGraphClient, SQL state tests | Consent-based real recipient send and receipts |
| NC-07 | Media send/receive/render | Partial metadata only | Non-text placeholder in WebhookReader | Bytes/storage/download/upload/render, ownership and retention |
| NC-08 | History search | Not Started | History pagination exists, search does not | Search UI/query indexes and owner filtering |
| NC-09 | Owner data isolation | Hosted read isolation accepted; broader acceptance partial | Original A/B read controls 9/0 and new self-registered D in the second-user slot 9/0 through 128; direct API/RPC MFA controls 22/0 | Write, realtime and concurrency isolation/fault tests; owner-controlled media/exports when implemented |
| NC-10 | Credential protection | Local | AES-GCM, AAD, private schema, redaction; core tests | Server secret configuration, rotation/recovery, Windows memory/log review |
| NC-11 | Durable processing / dedup / uncertain sends | Local | Worker + migration; core/SQL tests | Multi-worker fault injection and actual network failure tests |
| NC-12 | Customer/PlatformAdmin management | Development administration and MFA gate accepted | Admin Windows 22/0 and hosted A/B flows; SQL003/006; steps 43–48 and 82–87 | Full customer profile/support workflow and production operating procedures |
| NC-13 | Subscription/license/key redemption | Development subscriptions and prepaid keys accepted | Windows subscription 11/0, key 34/0; hosted grants, suspension and key flows through 56 | Approved production plans/trial terms and operating acceptance |
| NC-14 | Payments/renewal/refunds | Manual TEST-order/payment workflows accepted through 68; remainder partial | Windows order 35/0; hosted unpaid cancellation, verified TEST receipt and suspended fulfillment | Real-money reconciliation, refunds/adjustments, invoice policy and gateway if selected |
| NC-15 | Contact CRM/notes/labels | Not Started | Existing conversation identity is not full CRM | Editable owned contacts, notes and labels |
| NC-16 | Quick replies | Not Started | — | Saved snippets, ownership and compose insertion |
| NC-17 | Notifications/unread/follow-up filters | Partial | Realtime refresh only | Unread model, notification preferences, filters |
| NC-18 | Rule-based automation | Not Started | — | Rule editor, safe dispatch, opt-out and tests |
| NC-19 | Translation | Not Started | — | Provider, billing, privacy and UI |
| NC-20 | AI assistant | Not Started | — | Provider, retrieval/privacy, review and budget controls |
| NC-21 | Templates/list notifications/scheduling | Not Started | Free-form window guard only | Approved templates, opt-in, scheduling, per-recipient results |
| NC-22 | Employee assignment/multiple staff | Outside current MVP per user's clarification | Do not add team tables/screens by assumption | Scope change only if requested |
| NC-23 | Activity reports | Not Started | Per-message states only | Aggregations, business metrics and exports |
| NC-24 | Data import/export | Not Started | — | Formats, validation, access controls |
| NC-25 | Backup/restore | Not Started operationally | Key/DB/media boundaries documented | Automated jobs and successful restore drill |
| NC-26 | GitHub private repo / handover | Private repository and source integration accepted through 109 | Baseline tag; PR #1 and #2 merged; operator clean-main checks | Operational handover, secrets/key backup and restore procedures |
| NC-27 | Supabase deployment | Development hosted Auth and SQL001–006 accepted; production partial | Operator SQL readiness; A/B isolation/MFA and hosted C password recovery | Production project/configuration, migration/rollback process, backup and restore acceptance |
| NC-28 | Ubuntu hosting / HTTPS | Templates delivered, not deployed | deploy scripts; SETUP | Connectivity, OS/CPU, DNS, Docker/proxy and TLS verification |
| NC-29 | 5,000–10,000 registered users | Unverified target | Pagination and queue foundation only | Measured traffic model, load/failover test and capacity budget |
| NC-30 | Signed Windows release / updates | Not Started | Publish command documented only | Windows acceptance, signing, updater verification/rollback |
| NC-31 | Commercial Meta onboarding | Not Started | BYO-App pilot boundary documented | App rights, review/partner flow/Embedded Signup as applicable |
| NC-32 | Support/audit/monitoring | Administrative audit accepted in guided flows; support/monitoring partial | Admin/key/order histories; scoped safe worker logs | Tickets, operational alerts, readiness/runbook, retention and incident procedures |

The source is a foundation for the next pilot gate. It does not fulfill the complete feature list, nor does passing local tests authorize opening the service commercially.
