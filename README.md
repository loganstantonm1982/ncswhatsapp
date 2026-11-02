# NCS Connect — development source

C#14/.NET10 WPF (English/简体中文), ASP.NET Core API and Supabase Auth/PostgreSQL. Development and operator acceptance are in progress; this is **not a commercial release**. Start with [current project state](PROJECT_STATE.md) and the [Vietnamese setup guide](docs/SETUP.vi.md).

## Current capabilities

- Supabase email/password sign-in, asymmetric JWT validation, in-memory desktop sessions and bounded network recovery.
- Owner-isolated WhatsApp connections/history, RLS and restricted RPCs; encrypted server-side Meta credentials.
- Signed raw-byte webhook verification, durable receipts/outbox, deduplication and last-dispatch subscription/window checks. Ambiguous external sends are not automatically repeated.
- Server-authoritative subscriptions, administrative grants and suspension, prepaid activation keys and manual full-payment orders. UUID-based receipts and Windows DPAPI pending journals protect retries from duplicate grants. TEST orders are labelled separately from real transactions.
- A/B live read isolation and Windows subscription/admin/key/order flows have operator acceptance through step 68. Source control and the accepted baseline are confirmed through step 79.
- TOTP setup/verification UI and a SQL006 gate for privileged administration. **The operator accepted Windows build, TOTP setup, SQL006 and direct API/RPC MFA read checks through step 87.** The checker passed 43 self-tests on Windows and 22 live controls. Steps 88–89 integrated this into main. See [the MFA acceptance milestone](docs/MFA_ACCEPTANCE_20261101.vi.md).
- Integrated through PR #2 at steps 108–109: an email-code password-reset dialog from sign-in, including eight-digit code support, a private recovery session, existing MFA verification and no automatic password-write retries. The operator accepted Windows build/tests and hosted password resets on C, wrong-code rejection, session clearing, MFA cancellation and successful MFA recovery through step 107. See [the recovery acceptance milestone](docs/ACCOUNT_RECOVERY_ACCEPTANCE_20261101.vi.md). Main integration and a clean synchronized Windows checkout are accepted through step 109.

The existing Meta App cannot currently be administered by the user and Graph checks returned `API access blocked`. Live authorized WhatsApp send/receive and public webhook acceptance remain unresolved. Saved connections and passing local tests do not prove that integration works.

## Current milestone and next slice

Customer signup implementation `9f5773c` is integrated into main by PR #3 at `475d5a06eec18684a5c59963710074ff96989093`. The operator accepted the Windows build and guided hosted signup checks through 129, then merged/synchronized main with clean-tree and ancestry/hash checks through 131. The sign-in dialog offers Create account, email-code verification and return to normal sign-in; signup grants no subscription or administrator role. Local synthetic checks: registration 50/0, recovery 56/0, MFA 30/0 and Core 26/0, also accepted on Windows at step 122. Hosted D checks cover pre-confirmation login rejection, signup verification, normal sign-in, no automatic entitlement/admin access, nine A/D read-isolation controls and duplicate-signup password preservation. See [the acceptance milestone](docs/CUSTOMER_REGISTRATION_ACCEPTANCE_20261102.vi.md) and [the operator guide](docs/CUSTOMER_REGISTRATION_20261102.vi.md).

Deployment readiness continues on `feature/deployment-readiness`. The next operator check is Windows-to-Ubuntu SSH and a read-only host inventory, before installation, service/port changes or public deployment. See [Ubuntu readiness](docs/DEPLOYMENT_READINESS_20261102.vi.md).

## Local development on Windows

Use .NET SDK pinned by `global.json`. Keep the five API User Secrets already configured on the development PC; none belong in this repository. From the actual checkout, start the API in CMD using one line:

```cmd
set "ASPNETCORE_ENVIRONMENT=Development" && set "DOTNET_ENVIRONMENT=Development" && dotnet run --project "src\Ncs.Connect.Api\Ncs.Connect.Api.csproj" --no-launch-profile -- --urls "https://localhost:5081"
```

Keep that window running. Open `NCS.Connect.sln` in Visual Studio and start `Ncs.Connect.Desktop`; server URL is `https://localhost:5081`. Alternatively, use another CMD window:

```cmd
dotnet run --project "src\Ncs.Connect.Desktop\Ncs.Connect.Desktop.csproj"
```

The operator accepted migrations 001–006, A's TOTP setup and the direct API/RPC MFA checks through step 87, then integrated the source at steps 88–89. The password-recovery feature requires no new migration. The operator has verified the sending domain auth.neasrforname.site, changed the Supabase sender to noreply@auth.neasrforname.site and accepted delivery to B/Yahoo and SPF/DKIM/DMARC PASS on a new C/Gmail message through step 121. These samples are scoped delivery evidence; capacity and commercial operations remain pending. Signup also requires no new migration.

## Validation

Console projects under `tests/` are executable test harnesses, run with `dotnet run`. [Account-security validation](docs/ACCOUNT_SECURITY_20261031.vi.md) distinguishes local fixtures, Linux checks, Windows checks and pending hosted acceptance. Historical reports under `validation/` describe their own environments; they do not certify commercial readiness.

[Source-control checks](docs/SOURCE_CONTROL_20261031.vi.md) scan prospective Git files without committing them. Ignore build output, extracted patches, local runtime data and secrets. The repository is not a backup of Supabase data or encryption keys.

## Remaining commercial work

Broader signup fault/abuse acceptance, lost-authenticator recovery, verified-factor removal, email capacity/abuse handling, deployment and public HTTPS, tested backup/restore including encryption-key recovery, monitoring and incident/support procedures, approved pricing and reconciliation rules, signing/update/rollback, capacity tests and a permitted Meta onboarding/send/receive path remain. The guided registration flows through step 129 are accepted; this does not certify all fault, capacity, localization or session scenarios. Media, templates/campaigns, full CRM, automation, translation and AI are not implemented. No application has been deployed to the user's Ubuntu server in this workflow.
