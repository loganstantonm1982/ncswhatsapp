# NCS Connect — development source

C#14/.NET10 WPF (English/简体中文), ASP.NET Core API and Supabase Auth/PostgreSQL. Development and operator acceptance are in progress; this is **not a commercial release**. Start with [current project state](PROJECT_STATE.md) and the [Vietnamese setup guide](docs/SETUP.vi.md).

## Current capabilities

- Supabase email/password sign-in, asymmetric JWT validation, in-memory desktop sessions and bounded network recovery.
- Owner-isolated WhatsApp connections/history, RLS and restricted RPCs; encrypted server-side Meta credentials.
- Signed raw-byte webhook verification, durable receipts/outbox, deduplication and last-dispatch subscription/window checks. Ambiguous external sends are not automatically repeated.
- Server-authoritative subscriptions, administrative grants and suspension, prepaid activation keys and manual full-payment orders. UUID-based receipts and Windows DPAPI pending journals protect retries from duplicate grants. TEST orders are labelled separately from real transactions.
- A/B live read isolation and Windows subscription/admin/key/order flows have operator acceptance through step 68. Source control and the accepted baseline are confirmed through step 79.
- New on `feature/account-security`: TOTP setup/verification UI and a SQL006 gate for privileged administration. **The operator accepted Windows build, TOTP setup, SQL006 and direct API/RPC MFA read checks through step 87.** The checker passed 43 self-tests on Windows and 22 live controls. See [the MFA acceptance milestone](docs/MFA_ACCEPTANCE_20261101.vi.md); source integration into main is the next step.

The existing Meta App cannot currently be administered by the user and Graph checks returned `API access blocked`. Live authorized WhatsApp send/receive and public webhook acceptance remain unresolved. Saved connections and passing local tests do not prove that integration works.

## Local development on Windows

Use .NET SDK pinned by `global.json`. Keep the five API User Secrets already configured on the development PC; none belong in this repository. From the actual checkout, start the API in CMD using one line:

```cmd
set "ASPNETCORE_ENVIRONMENT=Development" && set "DOTNET_ENVIRONMENT=Development" && dotnet run --project "src\Ncs.Connect.Api\Ncs.Connect.Api.csproj" --no-launch-profile -- --urls "https://localhost:5081"
```

Keep that window running. Open `NCS.Connect.sln` in Visual Studio and start `Ncs.Connect.Desktop`; server URL is `https://localhost:5081`. Alternatively, use another CMD window:

```cmd
dotnet run --project "src\Ncs.Connect.Desktop\Ncs.Connect.Desktop.csproj"
```

The operator accepted migrations 001–006, A's TOTP setup and the direct API/RPC MFA checks through step 87. Integrate the accepted source into main at steps 88–89. These source-control steps require no further migration.

## Validation

Console projects under `tests/` are executable test harnesses, run with `dotnet run`. [Account-security validation](docs/ACCOUNT_SECURITY_20261031.vi.md) distinguishes local fixtures, Linux checks, Windows checks and pending hosted acceptance. Historical reports under `validation/` describe their own environments; they do not certify commercial readiness.

[Source-control checks](docs/SOURCE_CONTROL_20261031.vi.md) scan prospective Git files without committing them. Ignore build output, extracted patches, local runtime data and secrets. The repository is not a backup of Supabase data or encryption keys.

## Remaining commercial work

Account recovery, deployment and public HTTPS, tested backup/restore including encryption-key recovery, monitoring and incident/support procedures, approved pricing and reconciliation rules, signing/update/rollback, capacity tests and a permitted Meta onboarding/send/receive path remain. Self-registration/reset-password UI, media, templates/campaigns, full CRM, automation, translation and AI are not implemented. No application has been deployed to the user's Ubuntu server in this workflow.
