---
title: Spending app and .NET 11 upgrade
type: feat
status: active
date: 2026-11-14
---

# Spending app and .NET 11 upgrade

Build Spending as a personal money management app on XFramework. Use .NET 11, MAUI Blazor Hybrid for installed applications, and standalone Blazor WebAssembly for the web. Reuse the existing identity, wallet ledger, transaction, storage, and notification capabilities. Add backend features only where the personal finance requirements are missing.

## Platform and architecture decisions

| Area | Decision |
| --- | --- |
| Android, iOS, Windows, macOS | .NET MAUI Blazor Hybrid; macOS through Mac Catalyst |
| Web and Linux | Responsive standalone Blazor WebAssembly application; PWA installation is follow-up work. MAUI does not provide an official Linux desktop target. |
| Shared UI | Razor Class Library containing pages, forms, layouts, and client validation; reuse suitable XFramework Blazor components |
| Client logic | C# and .NET libraries, with thin platform implementations for secure storage, file selection, and notifications |
| Backend | Existing XFramework modules, VSA endpoints, Result contracts, trusted tenant context, and established service wrappers |
| Persistence | Existing PostgreSQL and schema-per-module architecture; EF Core migrations through the existing migration runner |
| Authentication | IdentityServer user sessions; bind Spending branding and app configuration to its tenant. Never embed service credentials in native or browser clients. |
| Runtime | .NET SDK 11.0.100, runtime 11.0.0, C# 15, ASP.NET Core and Extensions 11.0.0 |

The new application uses the .NET stack. HTML/CSS inside Razor and platform webviews are part of Blazor Hybrid. Existing infrastructure and native helpers in other XFramework modules are retained; this upgrade does not rewrite those modules in another language or introduce a second backend.

EF Core remains on stable 10.0.15 with Npgsql EF Core 10.0.3 until the provider's stable 11 release is available. This does not prevent application services from running on .NET 11. The Roslyn source generator retains `netstandard2.0` for compiler-host compatibility.

## Development tenant

Spending was created through the development Portal's tenant administration workflow and verified as active and enabled, with no expiration.

- Tenant ID: `6f5517d5-b920-432e-a46f-5fb1dd1a978c`
- Environment: `xeon-dev`
- Portal: `http://xeon-dev:5000/identity/tenants/6f5517d5-b920-432e-a46f-5fb1dd1a978c`
- Description: Development tenant for the Spending personal money management app.

This is the app's tenant, not a tenant per wallet or household. Before the first app integration, review its module defaults, enable only the required features and dependencies, and configure scoped user roles. Tenant filtering alone does not establish ownership: wallet access must also enforce user and household membership.

## Reuse and gap assessment

| Capability | Implementation direction |
| --- | --- |
| Accounts, sign-in, sessions, roles | Reuse IdentityServer and current tenant-bound branding |
| Wallets, balances, transfers, reversals | Reuse Wallets and its authoritative `WalletLedgerService`; do not write balances or compatibility `WalletTransaction` rows directly |
| Transaction history and statements | Reuse Wallets operations and reporting, adding personal-finance projections only where needed |
| Categories, notes, merchant labels, splits | Inspect existing transaction metadata first. Extend the owning module if sufficient; otherwise place personal-finance metadata in a small Spending module referencing wallet/operation IDs. |
| Budgets, recurring entries, savings goals | Confirm gaps before implementation. A Spending module is justified if these form a distinct personal-finance domain; it must not own a duplicate ledger. |
| Receipt attachments | Reuse Storage, with owner-scoped access and retention |
| Reminders and budget alerts | Reuse Notifications and existing job/event mechanisms |
| Shared wallets and households | Reuse identity and wallet permissions where possible; add explicit membership and owner/editor/viewer rules where missing |
| Import/export | Implement CSV validation, preview, duplicate detection, and idempotent posting through Wallets |
| Bank feeds and exchange rates | Later integrations behind .NET adapters; select providers after confirming supported countries and currencies |

For manual income/expense tracking, verify that existing Wallets operations can represent bookkeeping entries without invoking real deposit, withdrawal, or payment-provider settlement flows. Extend Wallets with a narrow operation if required. Transfers must not count as income or expense, corrections must preserve the ledger audit trail, and monetary calculations must use decimal with explicit currency precision.

## Delivery sequence

1. **Framework foundation.** Upgrade every application, service, test, tool, CI SDK, and container runtime; resolve actual compatibility changes; build all projects and run unit plus PostgreSQL integration tests. Keep the current development deployment intact until rollout validation is complete.
2. **Contract mapping.** Map onboarding, wallet CRUD, manual entries, transfers, statements, and ownership to actual APIs and permissions. Record gaps before creating a new module. Verify tenant isolation and membership enforcement with two users and two tenants.
3. **Shared app shell.** Create `Spending.Shared` Razor components, a `Spending.Maui` host, and a `Spending.Web` host. Follow current repository conventions for names and locations. Connect identity, tenant branding, navigation, secure token storage, and authorized API access.
4. **First vertical slice.** Sign in, create a wallet, record an expense and income, view history and balances, transfer between wallets, and correct an entry. Include loading, empty, validation, expired-session, and connection-loss states. Keep initial writes online and idempotent.
5. **Personal finance features.** Add categories, search/filtering, monthly summaries, budgets, recurring entries, receipt attachment, and CSV import/export in that order, reusing modules wherever possible.
6. **Sharing and synchronization.** Add household invitations and scoped shared-wallet access. Introduce offline queued writes only after defining idempotency, conflicts, and recovery; local cached views can precede offline edits.
7. **Release across platforms.** Validate Windows and Android builds, then iOS and Mac Catalyst on a supported Mac with signing. Test responsive web and PWA behavior on Linux and major browsers. Exercise upgrades, accessibility, account deletion/export, and recovery before store submission.

The MVP is complete when the same authorized user sees consistent wallet history and balances across web and installed clients, transfers do not inflate spending, repeated requests cannot double-post, and another user or tenant cannot access their data.

## Spending implementation — 2026-11-15

- `XFramework.Spending.Core` supplies typed user-authenticated REST calls and money/summary contracts. Browser sessions remain in memory; MAUI sessions use platform SecureStorage. No service secrets are embedded.
- `XFramework.Spending.Shared` is the shared Razor UI, implemented with the user's existing Claude Desktop agent, “Codex-controlled agent.” Codex owns Core, the two hosts, backend integration and verification. UI integration details are in that project's `UI-HANDOFF.md`.
- `XFramework.Spending.Web` is standalone Blazor WebAssembly, not the existing server-rendered Portal. `XFramework.Spending.Maui` hosts the same root component in a native BlazorWebView. `Spending.slnx` includes native targets; the main solution includes the portable projects without requiring MAUI workloads.
- Initial scope: sign-in, owner wallets and wallet creation, current-time manual income/expense with categories/notes, same-currency transfers, monthly history/search, and per-currency dashboard summaries. Corrections/reversals, budgets, recurring items, receipts, import/export, household sharing and bank feeds remain unfinished roadmap work.
- Writes reuse CreateWallet, IncrementWallet, DecrementWallet and ConvertWallet. These post through Wallets' ledger; the client does not invoke payment providers. Existing policy and fee checks still apply. Conversion is exposed only between wallets with the same currency.
- New owner-only `WalletSpendingActivityRequest` exposes available-balance ledger postings plus operation remarks. Both REST and Bolt require `wallets:view`, actor-tenant context and the Wallets feature. Even administrators cannot select another owner through this endpoint. No migration or new backend module is needed for this slice.
- The explicit demo is in-memory and separate from live data. It is useful for local UI review and resets on reload. Live tenant roles/users and wallet/currency catalogs must be configured, and the new activity endpoint must be deployed before live acceptance. A working demo is not the cross-platform live acceptance criterion above.

## Revised acceptance: manual Spendee parity — 2026-11-15

The user rejected visual polish plus basic tracking as sufficient. The target is
functional parity for manual personal finance, including customization. **Bank
connections are explicitly excluded for now.** No bank provider, consent flow,
bank credentials, bank sync or bank-import categorization is part of this delivery.
The previous minimum slice is a foundation, not a parity-complete app.

Keep .NET 11 MAUI Blazor Hybrid and standalone Blazor WebAssembly, with C# app
and backend logic. The user's later approved Framework7 styling supersedes the
initial Blueprint consumer shell: use its vendored CSS, not its JavaScript app
framework/router. Small browser/platform interop remains separate from business
logic. Preserve the existing XFramework modules and the Spending dev tenant.

### Verified product gaps and delivery order

Status below distinguishes source/demo behavior from live acceptance. None of
the planned rows is complete merely because a page or button exists.

| Order | Capability and acceptance | Current status / implementation |
| --- | --- | --- |
| 0 | Visible page, sheet, tab and amount motion; System/Full/Reduced choices persist; Reduced has no decorative movement or invisible content | Round 8 implemented and verified in actual .NET 11 WASM: Full overrides an emulated reduced-motion request; Material tab transition 300ms, both themes' page pushes 400ms, iOS sheet 300ms. Reduced has no running decorative animations after settling. Preference survives reload. Web and Windows MAUI build clean; physical device motion remains unverified. |
| 1 | Custom expense/income categories: names, colors, icons, order, rename/archive and stable history | Implemented UI and persisted owner-scoped contracts with stable IDs and legacy mapping. Demo verified; live account acceptance pending. Bulk merge/reassign and inline creation remain unfinished. |
| 1 | Multiple labels, label management/filtering, entry metadata edits and bulk recategorization | Label CRUD/archive, entry label selection/editing and Activity label filters implemented. Bulk recategorization remains unfinished. |
| 1 | Personal wallet names, colors/icons, ordering, hide/exclude/default and multiple wallets per currency | Owner presentation settings implemented. Everyday and Savings USD types provisioned. General multi-wallet creation independent of finite tenant types remains unfinished. |
| 1 | Preferences, reporting-period start, language and persistent appearance/motion | Main currency, number format, default wallet and hide amounts persist in owner profile. Device theme/motion persists locally. Reporting start and localization remain unfinished. |
| 2 | Backdated entries, entry metadata edits, duplication, financial correction/deletion and rich filtering | Backdated posting and category/label/note/date annotation edits implemented without reposting money. Activity supports search/type/label filters. Financial correction/reversal, duplicate and bulk operations remain unfinished. |
| 2 | Total/category/custom budgets, periods, filters, remaining/daily figures, repeats, history and alerts | Explicit UTC periods with wallet/category/label filters, actuals/meters, editing, archive/restore and manual repeat implemented. Server scheduling, notifications and reversal-adjusted reporting remain unfinished. |
| 3 | Recurring and one-time future entries; schedule list/calendar; edit/pause/skip/delete, reminders and predictable month-end behavior | Missing. Scheduling is server-side, with timezone and a unique occurrence key. Restarts/retries must post each occurrence at most once; a closed app must not stop scheduling. |
| 3 | CSV/Excel import preview, mapping, duplicate detection and filtered export | CSV export of the current Activity rows, including label/type/search filters, implemented with formula escaping. Excel export, imports, preview/mapping and duplicate detection remain unfinished. |
| 3 | Receipts attached to entries; camera/file capture and optional scan-to-draft | Missing. Reuse Storage and owner access checks. OCR is a separate adapter; scanned data must be reviewed before posting. No claim of OCR parity without a verified provider or local engine. |
| 4 | Shared manual wallets, invitations, accepted membership, owner management, member transaction attribution and immediate revocation | Missing: current spending activity intentionally returns only the authenticated owner's wallets. Add explicit membership authorization before exposing shared data. Budgets remain personal. |
| 4 | Multi-currency entries and transfers with explicit rate; main-currency overview, original and converted amounts retained | Current separate-currency totals and same-currency transfers only. Reuse currency/conversion services; persist rate/source/time, retain original amount, never silently sum unrelated currencies. Rate-provider choice is separate from bank connections. |
| 5 | Live multi-device sync, offline recovery, native privacy/biometrics/widgets, accessibility and localization | API endpoints, schema, development role and wallet catalog deployed. Demo account credential creation and live two-client acceptance pending. Hide amounts implemented; native device validation/offline/platform features remain unfinished. |

### Backend reuse and the smallest justified extension

- Keep Wallets as the only ledger and balance authority. `WalletLedgerService`
  and `WalletOperationsService` already own posting and reversal. Validate their
  ownership, fee and approval behavior for personal accounts rather than bypassing it.
- The audited Wallets contracts have no personal category/label/budget/schedule
  domain; Identity settings found are tenant finance/POS settings, not a generic
  per-user personal-finance store. Do not put personal settings into tenant settings.
- Introduce a small **Spending module** for personal-finance metadata and policy,
  using the existing single PostgreSQL database with its own schema, VSA endpoints,
  tenant context, Result, validation, generated contracts and existing service hosting.
  Start only with preferences, category/label definitions, wallet presentation and
  operation annotations. Add budget/schedule entities in their delivery slices.
  This module references wallet/operation IDs and never maintains a second balance.
- Enforce `(TenantId, authenticated owner)` on all personal rows. A submitted owner
  ID is not authority. Shared-wallet membership is a later explicit authorization
  path, not a relaxation of tenant filtering. Audit edits and use concurrency checks.
- Stable category IDs preserve history through renames. Support existing
  `Spending | category | note` entries during migration. Do not rewrite money or
  create duplicate operations when changing personal metadata.
- Reuse IdentityServer for accounts and sessions, Notifications for budget/due
  alerts, Storage for files, and existing background jobs for schedules/imports.
  Do not add another identity system or backend from scratch.

### Next implementation slice: customization end to end

1. Add owner-scoped preference/category/label/wallet-presentation contracts and
   persistence with migration; expose matching REST/Bolt endpoints following the
   module conventions. Extend Core and the live/demo backend interface together.
2. Ask Claude to implement category/label management and wallet detail editing
   against these concrete contracts, using existing sheets/navigation and validation.
3. Wire create-category-in-entry and label selection; show stored names/icons/colors
   consistently in Home, wallet detail, activity, entry detail and reports.
4. Verify reload, a second browser/native session and tenant/user isolation. Confirm
   rename/archive/reassign leaves monetary totals unchanged. Test invalid duplicate
   names, references to another user's IDs, stale edits and persistence failures.
5. Then deliver transaction management and budgets. Continue through the remaining
   rows; no placeholders or demo-only features count toward live parity.

### Release evidence required

Each feature needs a working UI, persisted API behavior, focused meaningful tests,
and host/browser verification. Maintain a per-platform checklist for web, Windows,
Android, iOS and Mac Catalyst; compilation is not device validation. A live user
must see the same data on two clients. Include failure/retry and expiry behavior,
and preserve the existing wallet audit trail. Record outstanding scope honestly.

### Research baseline

Checked official Spendee documentation on 2026-11-15. Prefer its current main-site
help over older help-center pages when behavior differs:

- [Feature inventory](https://www.spendee.com/features/)
- [Custom categories](https://www.spendee.com/help/create-custom-category/) and [labels](https://www.spendee.com/help/labels/)
- [Budgets](https://www.spendee.com/help/budgets/)
- [Scheduled transactions](https://www.spendee.com/help/scheduled-transactions/)
- [Shared wallets](https://www.spendee.com/help/shared-wallets/)
- [Import](https://www.spendee.com/help/import-transactions/) and [export](https://www.spendee.com/help/export-data/)
- [Currencies and rates](https://www.spendee.com/help/currency-exchange-rate/)
- [Help index, including privacy and platform capabilities](https://www.spendee.com/help/)

## Customization and graphs implementation — 2026-11-15

The first customization slice reuses the existing Wallets module instead of
introducing another backend service. A lightweight `Spending.Contracts` project
shares browser/native contracts. `Wallets.SpendingProfile` stores per-owner
categories, labels, wallet presentation, preferences and budgets;
`Wallets.SpendingAnnotation` stores versioned entry metadata. Neither table stores
a competing balance. Existing idempotent wallet operations remain authoritative.

Implemented REST/Bolt endpoints cover profile get/save, manual entry recording
and annotation editing. They enforce trusted tenant/owner scope, bounded input,
archive-not-delete semantics and optimistic versions. Effective dates are applied
before activity pagination; original ledger timestamps remain available for audit.

Claude's Round 9 Shared UI includes SVG category donuts and income/expense trends
with drill-down, keyboard readouts and list alternatives; category/label and wallet
customization; preferences; explicit-period budgets and repeat; entry metadata
editing/backdating; and CSV export. Bank connections remain excluded.

Verified: 21 Spending client/reporting tests and 11 focused PostgreSQL Wallets tests pass.
The WebAssembly server host and Windows MAUI build with zero warnings/errors.
The rebuilt localhost:5207 chart renders and changes its readout using arrow keys.
The development migration `20261115010000_AddSpendingCustomization` applied
successfully with audit coverage on both tables; the updated Wallets service is
healthy on .NET 11.0.0. Portal validation diagnostics are deployed and healthy;
use a fresh browser tab after the service replacement if an old circuit ignores
clicks. Account creation and live two-client checks remain in progress: the identity
exists, but the previous Portal hid credential failures. A fresh form is prepared
for the user to submit their password; do not read or store it in source/logs.

Round 10 adds Activity label filters (including CSV filtering), an income/spending
donut toggle and date validation back to 1900. The latest web host is rebuilt at
localhost:5207; Windows Debug now reuses its same-origin API proxy. Both hosts
build cleanly. Development IDs: tenant `6f5517d5-b920-432e-a46f-5fb1dd1a978c`,
ordinary role `f28bea84-bad5-4a47-a41c-ad7ebca9247a`, identity
`7240732e-4a57-4803-be20-d7ac7315c013`, requested username `spending.demo`.
The role is not assigned until the credential exists. Everyday and Savings USD
wallet types are created; no real-user wallet funding has been performed.

Remaining parity includes ledger-safe amount correction/reversal, recurrence,
imports, receipts, shared-wallet membership, FX, reporting-period customization,
offline/native export and device validation. Do not describe demo checks or this
slice as complete Spendee parity.

## Framework upgrade implementation

- Branch: `codex/dotnet11-spending-tenant`, based on current `origin/develop` commit `31951d870`.
- All 101 application/test/tool projects target `net11.0`; the one source-generator project retains `netstandard2.0`.
- Updated `global.json`, centrally managed runtime packages, CI SDK setup, hardcoded test output paths, and Docker SDK/runtime images with verified immutable manifests.
- API-only test hosts disable static web asset processing because the .NET 11 SDK otherwise imports conflicting browser hot-reload initializers from referenced web services. UI projects retain their assets.
- Decimal query filters keep the legacy eight-byte double payload and its 15-significant-digit read behavior. This avoids .NET 11 conversion changes altering existing queries. This representation still has its historical precision limit; a future exact-decimal protocol requires an explicitly versioned migration.
- Tax test data uses decimal strings instead of binary floating-point attribute arguments.

## Rollout and validation

Build and test evidence is recorded in [the upgrade validation report](../solutions/developer-experience/dotnet11-upgrade-validation.md). Source changes and tenant provisioning are separate: creating the tenant does not upgrade running containers.

After validation, build the existing service images, run the migration runner, and deploy through the normal development workflow. Check each service's runtime, readiness, authentication, Bolt connectivity, wallet writes/reversals, and Portal rendering. Preserve all data volumes. Rollback uses the preceding application images; this runtime upgrade introduces no schema migration.

## References

- [MAUI supported platforms](https://learn.microsoft.com/en-us/dotnet/maui/supported-platforms)
- [Shared MAUI Blazor Hybrid and Blazor web UI](https://learn.microsoft.com/en-us/aspnet/core/blazor/hybrid/tutorials/maui-blazor-web-app)
- [.NET 11 release](https://devblogs.microsoft.com/dotnet/announcing-dotnet-11/)
- [.NET 11 decimal conversion compatibility](https://learn.microsoft.com/en-us/dotnet/core/compatibility/core-libraries/11/decimal-biginteger-floating-point-conversions)
- [Npgsql EF Core 11 release status](https://www.npgsql.org/efcore/release-notes/11.0.html)
