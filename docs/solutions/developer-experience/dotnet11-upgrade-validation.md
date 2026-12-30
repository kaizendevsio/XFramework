# .NET 11 upgrade validation

Historical validation snapshot: the rollout and Spending implementation statements below describe 2026-11-14, not the current deployment. See [the current branch handoff](../../qa/2026-12-30-dotnet11-pr-handoff.md) before building or deploying.

Validated on Windows on 2026-11-14, against `origin/develop` commit `31951d870`, in branch `codex/dotnet11-spending-tenant`. The upgrade changes source and build configuration; running development application containers have not been redeployed.

## Build coverage

- `dotnet build XFramework.slnx --no-restore`: passed, zero errors.
- Separately built the four projects outside the solution: the Yap video benchmark, Coins.Web, BlueprintPoc, and Bolt.Rtc.CallClient. All passed.
- All 102 tracked C# projects build: 101 target .NET 11 and the compiler source generator retains netstandard2.0.
- `git diff --check`: passed.
- Release publication of Yap (including WebAssembly AOT) and Portal: both passed with exit code zero.

Use SDK 11.0.100 or a compatible stable feature band. The validation SDK and `wasm-tools` workload were installed side by side at `%LOCALAPPDATA%\Microsoft\dotnet-11`; the system .NET 10 installation was preserved. For this local installation:

```powershell
$env:DOTNET_ROOT = Join-Path $env:LOCALAPPDATA 'Microsoft/dotnet-11'
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"
dotnet build XFramework.slnx
```

CI selects .NET 11 through setup-dotnet. Dockerfiles select .NET 11 SDK and ASP.NET runtime images. The main Dockerfile uses immutable linux/amd64 manifests. Linux container builds and deployment smoke tests remain rollout checks.

## Test results

The following counts use the final Core and POS reruns after the decimal compatibility fix. They do not double-count targeted regression runs. PostgreSQL tests used disposable Testcontainers on `xeon-dev`, reached through a loopback SSH tunnel; application databases and volumes were not reset.

| Suite | Passed | Failed | Skipped |
| --- | ---: | ---: | ---: |
| XFramework.Core.Tests | 444 | 3 | 0 |
| IdentityServer.UnitTests | 161 | 0 | 0 |
| XFramework.SourceGenerators.Tests | 71 | 0 | 0 |
| Yap.Client.Tests | 319 | 0 | 0 |
| POS.Api.Tests | 155 | 0 | 0 |
| Inventario.Api.Tests | 132 | 0 | 0 |
| OperationsDashboard.Tests | 13 | 0 | 0 |
| Attendance.Tests | 37 | 0 | 0 |
| Notifications.Tests | 56 | 0 | 0 |
| Communications.Tests | 235 | 0 | 0 |
| Wallets.IntegrationTests | 207 | 1 | 0 |
| IdentityServer.IntegrationTests | 316 | 3 | 0 |
| Portal.E2ETests, Area:PortalContract filter | 464 | 0 | 1 |
| Bolt.Phase0Synthetics.Tests | 42 | 0 | 1 |
| Community.Tests | 8 | 0 | 0 |
| Coins.Tests | 6 | 0 | 0 |
| **Total** | **2666** | **7** | **2** |

Two identity health timing tests from the initial full-suite run passed on an isolated .NET 11 rerun (2/2). The first run measured 331 ms and 309 ms against a 250 ms threshold while other builds/tests were active. The same focused tests passed on .NET 10. These results do not establish production latency.

The other five failures were reproduced on an unchanged .NET 10 checkout of the same commit:

- `CrossTenantWriteScope_IsRestrictedToApprovedTenantAdministrationWorkflow`: existing IdentityAuthorizationService match.
- `ProductionEndpoints_CannotDisableTrustedRestAuthorization`: existing AdvancedWallets endpoint match.
- `ProductionServices_CannotRegisterServiceWrappersAsSingletons`: source scan also matches an existing Portal test file.
- `WalletsFinancePages_DoNotRenderRawDiagnosticMessages`: existing Portal finance contract violation.
- `Authenticate_DoesNotReloadCredentialRoleCollection`: six commands measured against a maximum of five on both runtimes.

These failures were not suppressed or changed. The full test suite is not green. The Core suite excluding the existing source-guard class passed 434/434; the final full Core run still reports the three baseline failures. Browser journeys, the complete repository test matrix, performance benchmarks, and native MAUI device tests were not run. There is no Spending MAUI project yet.

## Compatibility changes

ASP.NET Core and Microsoft.Extensions packages use 11.0.0. OpenAPI 3.11.0 satisfies ASP.NET Core 11's dependency. EF Core and EF-specific health checks/design tooling stay on 10.0.15 with stable Npgsql EF Core 10.0.3. SQLitePCLRaw.bundle_e_sqlite3 moves to 2.1.13 to satisfy EF Core Sqlite's dependency. This avoids adding a prerelease PostgreSQL provider to every service.

API-only test projects disable static web asset processing to avoid duplicate .NET 11 browser hot-reload initializers from referenced services. Actual UI projects retain normal static web asset processing.

.NET 11 changes double-to-decimal conversion. The existing QueryFilter protocol encodes decimals as doubles; its reader now explicitly retains the previous 15-significant-digit behavior without changing the wire format. Eight regression cases cover common amounts, signs, tiny values, existing payloads, and culture independence. Tax test attributes now use decimal strings. The protocol's historical precision limit remains; it is not a replacement for an exact decimal ledger representation.

Warnings remain for existing nullable/obsolete APIs, package pruning, MessagePack 3.1.8's reported advisory, and SQLite WebAssembly varargs bindings. Compilation alone does not validate those native WebAssembly entry points.

## Spending tenant and rollout state

Created and verified the active, enabled **Spending** tenant in the development Portal:

`6f5517d5-b920-432e-a46f-5fb1dd1a978c`

Tenant creation used the owning IdentityServer workflow through Portal. No direct database writes, real-money transactions, user invitations, or data copying were performed. The temporary browser authentication profile was removed after verification.

Docker operations targeted context `xeon-dev` for inspection and disposable tests. No Compose up/down/rebuild command was run, no running application service was upgraded, and data volumes were preserved. The existing remote loopback Docker proxy was reused; only the local SSH forwarding process created for this validation is cleaned up.

Before rollout, review the five baseline failures, run Linux image builds and targeted service smoke checks, then deploy through the existing development pipeline. The runtime upgrade adds no database migration. Keep previous service images available for rollback.

See [the Spending implementation plan](../../plans/2026-11-14-001-feat-spending-dotnet11-plan.md) for module reuse, tenant configuration, platform coverage, and delivery sequence.
