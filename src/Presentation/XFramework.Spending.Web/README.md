# Spending

Spending is a .NET 11 personal money management client for XFramework Wallets.
The web host runs **Blazor WebAssembly in the browser**. The MAUI host renders
the same `SpendingApp` Razor component in a native BlazorWebView.

## Run the web app

From the repository root with the SDK from `global.json` installed:

```powershell
dotnet run --project src/Presentation/XFramework.Spending.Server
```

Open <http://localhost:5207>. Choose **Explore demo** for an explicit in-memory
workspace. Demo changes reset when the app reloads and never reach the backend.

If the machine's default SDK is still .NET 10, the locally installed .NET 11 SDK
can be selected for the current PowerShell process:

```powershell
$env:DOTNET_ROOT = Join-Path $env:LOCALAPPDATA 'Microsoft/dotnet-11'
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"
```

The Server project serves the standalone WebAssembly client and forwards its
user-authenticated API calls on the same origin. It is not Blazor Server rendering.
For the development identity API, keep this loopback tunnel running separately:

```powershell
ssh -N -L 127.0.0.1:18261:127.0.0.1:8261 xeon-dev
```

## Connect the development tenant

The app is bound to the Spending development tenant
`6f5517d5-b920-432e-a46f-5fb1dd1a978c`. The checked-in configuration deliberately
contains no password, token, client secret or service credential. Development
configuration selects the ordinary Spending user role and same-origin API paths;
release configuration must supply its own role and HTTPS API addresses.

1. Apply `20261115010000_AddSpendingCustomization` and deploy the Wallets build
   containing the Spending activity, customization, record and annotation endpoints.
2. Configure a tenant user and role with `wallets:view`, `wallets:create` and `wallets:update`.
   Enable Wallets and transfers; retain the existing server policy/fee checks.
3. Configure enabled wallet types linked to valid currencies in that tenant.
4. Set the role ID and Identity/Wallets base URLs in `wwwroot/appsettings.json`.
   This file is public browser configuration and is also embedded in MAUI.
   Use HTTPS in deployed environments. For an explicitly trusted local
   development connection only, `AllowInsecureDevelopmentHttp` can be set to
   `true`; Android/iOS network policies may still require HTTPS.
5. Sign in using that user's credentials. The client never needs a service token.

Keep the browser's origin allowed by the backend CORS configuration. For HTTPS
web hosting, the API endpoints must also use HTTPS to avoid mixed-content blocks.
Browser sessions are in memory; native sessions use MAUI SecureStorage.

## Native hosts

`Spending.slnx` contains Core, Shared, Web, MAUI and focused tests. The main
`XFramework.slnx` includes the portable projects but deliberately excludes MAUI,
so backend-only builds do not require mobile workloads.

Windows build/run, after installing the .NET 11 `maui-windows` workload:

Windows Debug uses the development settings and the localhost:5207 server above;
keep that host and the identity SSH tunnel running. Release and other native
platforms use the main settings file and need reachable HTTPS API addresses.

```powershell
dotnet build src/Presentation/XFramework.Spending.Maui -p:SpendingTargetFrameworks=net11.0-windows10.0.19041.0
dotnet build src/Presentation/XFramework.Spending.Maui -t:Run -p:SpendingTargetFrameworks=net11.0-windows10.0.19041.0
```

Android needs its .NET 11 workload and Android SDK/JDK. iOS and Mac Catalyst need
a supported Mac/Xcode toolchain and signing. Linux uses the responsive web app.
Mobile/store builds, PWA installation and offline writes are not yet validated.

## Backend contract

The app calls existing IdentityServer authenticate/refresh/logout endpoints and
Wallets wallet creation, add-funds, withdraw-funds and convert endpoints. Entries
are bookkeeping ledger writes, not bank transactions. Existing backend fees and
approval policies still apply. Same-currency transfers use conversion between
the owner's wallet types; currency exchange is not implemented in this app.

The Wallets module stores owner-scoped categories, labels, wallet presentation,
preferences and budgets in `SpendingProfile`, plus versioned entry metadata in
`SpendingAnnotation`. Existing Wallets operations remain the only balance
authority. New entries retain their metadata intent in versioned remarks;
legacy `Spending | category | note` remarks remain readable. Activity filters
annotations by effective UTC date while preserving the original ledger timestamp.
Every read/write checks tenant and authenticated owner, including administrators.
Income/spending totals exclude transfers and adjustments and stay separate by
currency. The available-balance ledger amount can include server-calculated fees.

The app includes dashboards and interactive SVG graphs, wallets, manual
income/expense, transfers, searchable activity, CSV export, custom categories and
labels, wallet presentation, preferences, budgets and entry metadata editing.
Financial amount correction/reversal, recurrence, receipts, imports, FX and shared
wallets remain unfinished. Bank connections are excluded from the current scope.

## Motion and current feature scope

In **You → Appearance → Motion**, System follows the device's accessibility
setting, Full explicitly enables animations, and Reduced suppresses decorative
motion. The choice persists on this device. If System says the device requests
reduced motion, select Full to preview the transitions without changing OS settings.

The current consumer UI uses the approved Framework7 CSS with Blazor-owned
navigation and components. Both hosts load the Shared stylesheet; they no longer
load the superseded BlazorBlueprint component stylesheets.

Round 8 was checked in the actual .NET 11 WebAssembly host: running Material tab
and iOS/Material page animations, iOS sheet transition, persisted Full preference,
System reacting to reduced-motion emulation, and Reduced without decorative
animations. A demo expense updated its wallet correctly. Web and Windows MAUI
build with no warnings/errors, and the 17 existing Spending tests pass. These
checks do not establish motion behavior on physical mobile devices.

The app is not yet at Spendee feature parity. The revised delivery matrix in
`docs/plans/2026-11-14-001-feat-spending-dotnet11-plan.md` prioritizes persisted
category/label/wallet customization, transaction management and budgets. Bank
connections are explicitly excluded by the user for now.

## Verification commands

```powershell
dotnet test src/Tests/Spending.Tests
dotnet test src/Tests/Wallets.IntegrationTests --filter 'FullyQualifiedName~SpendingActivityTests|FullyQualifiedName~WrapperCoverageCompletenessTests'
dotnet publish src/Presentation/XFramework.Spending.Web -c Release
```

Wallets integration tests require the repository's Testcontainers Docker setup.
They exercise the real PostgreSQL query through REST and Bolt, including owner
isolation, pagination/notes, capabilities, tenant spoofing and bounded input.

### Local verification — 2026-11-15

The redesigned shared UI builds in both the .NET 11 WebAssembly host and the
Windows MAUI host with zero warnings or errors. All 17 Spending tests pass;
the seven focused Wallets PostgreSQL REST/Bolt checks passed during integration.
Browser checks covered desktop light and mobile dark (390 × 844), wallet
creation, activity search and a same-currency transfer. The transfer submits
on the first click and leaves combined balances and monthly totals unchanged.
The monthly ribbon legend uses one percentage basis for categories and savings.
No browser errors or horizontal page overflow were observed.

These browser checks use the explicit demo. Live tenant sign-in/deployment and
Android, iOS and Mac Catalyst builds remain unverified.
