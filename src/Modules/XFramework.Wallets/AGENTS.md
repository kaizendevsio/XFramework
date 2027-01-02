# Wallets Module Agent Guide

This file applies to `src/Modules/XFramework.Wallets/**`. Start with the root
[`AGENTS.md`](../../../AGENTS.md) and [`CLAUDE.md`](../../../CLAUDE.md), then use
this file for Wallets-specific rules.

## Module Purpose

Wallets owns tenant-scoped wallet accounts, balances, deposits, withdrawals,
transfers, holds, ledger postings, policy and fee rules, maker-checker approvals,
refund/dispute cases, payment webhooks, outbox dispatch, reconciliation, and
reporting.

This is a money-moving module. Treat every balance mutation as financial state,
not ordinary CRUD.

## Project Map

- `Wallets.Domain.Shared` contains contracts, generated endpoint metadata,
  enums, EF configurations, request DTOs, and response DTOs.
- `Wallets.Api` contains service implementations, endpoint slices, validators,
  installers, hosted services, and generated endpoint registration.
- `Wallets.Integration` contains generated/custom Bolt service wrapper contracts
  used by other modules and Portal.
- `src/Tests/Wallets.IntegrationTests` contains integration and contract tests.
- Portal Wallets surfaces live under
  `src/Presentation/XFramework.Portal.Features.Finance/Pages`.

## Source Of Truth For Money

- `WalletLedgerService` is the financial write path. New money mutations must go
  through ledger execution so operations, postings, snapshots, transactions, and
  outbox messages stay consistent.
- `WalletOperation`, `WalletLedgerEntry`, and `WalletBalanceSnapshot` are the
  audit/reconciliation backbone. Do not introduce a second balance source of
  truth.
- Existing `WalletTransaction` rows are compatibility/read-model records. Do not
  build new financial behavior that treats mutable transaction rows as the
  authoritative ledger.
- Fees must be explicit calculated values/postings. Do not trust arbitrary
  client-supplied fee amounts unless the workflow explicitly allows and verifies
  the override.

## Integration Rules

- Spending activity (`/api/wallets/spending/activity`) is an owner-only ledger read
  requiring `wallets:view` and the root Wallets feature. It never accepts a target
  credential or delegates to another tenant, even for administrators. It projects
  available-balance postings and operation remarks over a bounded UTC period;
  it introduces no separate balance source or financial write path.
- Spending customization and entry annotations belong to the authenticated owner
  and tenant. Keep their optimistic versions and archive categories/labels rather
  than deleting referenced IDs. Metadata edits must never repost ledger money.
  `/api/wallets/spending/entries/record` delegates money to existing idempotent
  increment/decrement operations; retries finish annotations using the same key.
  Filter activity by annotated effective UTC date before paging, retaining the
  original ledger creation time for audit.

- Prefer generated `IWalletsServiceWrapper` methods from `IBoltRequest`
  contracts for cross-module and Portal calls.
- Pass `hostEnvironment` to `AddXFrameworkBoltClient` so non-Development
  startup validates secure `wss://` transport configuration. Do not bypass that
  validation with the environment-free overload or a plaintext client URL.
- Add new workflow actions as request/response DTOs under
  `Wallets.Domain.Shared.Contracts.Requests` and `Responses`, then expose them
  with `[BoltHandler]` and `[MapPost]`/`[MapGet]` endpoint slices.
- Keep public/manual endpoints DTO-backed. Avoid returning EF entities from new
  public endpoints because navigation cycles break OpenAPI and leak internal
  model shape.
- Use `Result<T>` consistently for service and endpoint outcomes.
- Keep tenant, actor, credential, correlation id, IP, and user-agent resolution
  server-side through `IWalletRequestContextResolver` and trusted metadata.
- Use IdentityServer's canonical capability format:
  `{module}[.{subfeature}]:{view|create|update|delete|manage}`. Reuse
  `WalletAuthorizationCapabilities`; do not invent capability suffixes that
  IdentityServer cannot issue.
- Generated entity authorization is one policy across REST, generated services,
  Bolt wrappers, and remote `IDataContext`. Declare `AuthorizationFeature` and
  operation capabilities on `[GenerateEndpoints]`; do not add route-only roles
  or one-off Bolt/query bypasses. Tenant-wide wallet/address reads require
  `wallets.reporting:view`; owner-facing reads use the custom ownership-aware
  endpoints.
- Managed-tenant operational reads and administrative commands use delegated
  tenant authorization. Retain the operation capability and require
  `identity.tenants:manage` for cross-tenant access on both Bolt and REST.
  Do not apply actor delegation to anonymous or service-only webhook ingestion.
- Do not trust `TenantId`, actor, credential, fee, status, or provider result
  values from request bodies when the server can resolve or verify them.
- Use the tenant feature taxonomy already wired in `Wallets.Api/Program.cs`:
  `wallets`, `wallets.transfers`, `wallets.deposits`, `wallets.withdrawals`,
  `wallets.batch`, `wallets.reconciliation`, `wallets.policy`,
  `wallets.webhooks`, and `wallets.reporting`.

## Workflow Rules

- Deposits and withdrawals are workflows: create, validate, approve/reject,
  settle/complete, fail, cancel, and expire. Do not mutate workflow status
  directly to bypass validation or ledger posting.
- Payment webhooks must be signature-validated, idempotent by provider event or
  external reference, raw-payload audited, and retry-safe.
- Public provider webhooks are tenantless until the signature identifies a
  configured gateway. Never use an unsigned payload tenant to select the audit
  partition. Internal Bolt webhook calls must use service-target tenant context
  and the Wallets admin service scope.
- Outbox publishing must be durable: poll pending messages, retry with backoff,
  capture errors, and move exhausted messages to failed/dead-letter states.
- Reconciliation must compare balances, snapshots, running ledger, transaction
  records, and provider status before marking drift as resolved.
- Maker-checker approvals are required for sensitive operations such as large
  transfers, withdrawals, manual adjustments, reversals, and freeze/unfreeze.
- Refunds, disputes, chargebacks, and reversals must link back to the original
  operation, transaction, external reference, or case when available.

## Database And Concurrency Rules

- Keep ledger execution inside one database transaction.
- Lock affected wallets in deterministic order before mutating balances.
- Validate cumulative refunds inside the ledger transaction after locking and
  reloading the case and original operation. Calculate prior refunds from
  completed ledger postings; a pre-ledger case/status sum is not authoritative.
- Preserve idempotency protections: same tenant + idempotency key should replay
  the same request, and the same key with a changed request hash should fail.
- Deposit and withdrawal request creation requires the same durable
  tenant-scoped idempotency and request-hash protection as ledger operations.
- Persist rejected ledger operations with their policy/risk decision so failed
  attempts remain auditable; never publish a financial outbox event for a
  rejected operation.
- Persist the original failure status for rejected ledger operations so an
  idempotent replay returns the same outcome. Do not infer replay status from
  mutable messages.
- Validate balance postings in order on detached projections before committing;
  a debit-hold release must fund its following capture without releasing other holds.
  The legacy approved withdrawal hold-capture rejection (400, `Insufficient funds`)
  has one narrowly scoped recovery under a deterministic retry key, only for the
  identical request hash and approval. Keep the rejection immutable, link the new
  operation through `OriginalOperationId`, and rerun all ledger/policy checks.
- Resolve and reject refund/dispute cases through row-safe transitions. A stale
  rejection must never overwrite a completed ledger settlement.
- Maintain constraints and indexes for account numbers, active wallet uniqueness,
  provider event/reference uniqueness, outbox polling, statements, operation
  history, and reconciliation.
- Never use ad hoc balance updates in batch or workflow code. Use ledger-backed
  service methods and verify snapshot/posting reconciliation.

## Portal Rules

- Gateway pickers use `WalletPaymentGatewayOptionsRequest` through the Wallets
  wrapper, not remote `IDataContext.Query<PaymentGateway>()`. This read-only,
  paginated lookup requires the root `wallets` feature and
  `wallets.reporting:view` (the existing Finance page read capability);
  delegated access also requires
  `identity.tenants:manage`. Return only enabled, non-deleted gateways for the
  trusted effective tenant, with display/category/fee fields, never provider
  endpoints or credentials. This does not enable gateway CRUD or provisioning.

- Reference Data catalog exception: `WalletType`, `CurrencyType`, and
  `ExchangeRate` explicitly allow remote DataContext mutations under the
  generated Wallets capability and delegated-tenant policies. This does not
  permit writes to balances, ledger entries, transactions, or workflows.
  Currency and exchange-rate writes are validated server-side; currency links
  must be tenant-owned or global. Global reference rows remain read-only here.
  Wallet-type currency links must be enabled and not deleted. Once a wallet type
  has wallet, ledger, deposit, or withdrawal history (including soft-deleted rows),
  its established currency cannot be changed or cleared through remote mutation.
  Initial assignment when the persisted currency is null remains a metadata
  repair, including for used types; it does not convert balances or ledger amounts.

- Portal mutations must call Wallets service wrappers or backend workflow
  APIs. Read-only `IDataContext` queries are acceptable for grids, details,
  pickers, and display labels only.
- Do not add direct `DataContext.Add`, `Update`, `Remove`, or
  `SaveChangesAsync` calls for Wallets financial entities in Portal.
- Use shared `XfEntityPicker<TItem>` with useful Wallets-specific Advanced
  Search columns and filters when admins select wallets, credentials, wallet
  types, currencies, gateways, operations, approvals, cases, or reconciliation
  items.
- Follow `rules/UiGuidelines.md`: `BbDataGrid` for data-heavy UI, filterable
  user-facing columns, empty states, safe toasts, confirmations for sensitive
  actions, typed money/numeric controls, and tabs for pages with multiple grids.
- Keep raw provider payloads, stack traces, full exception messages, and full
  GUIDs out of primary visible labels. Log details and show safe summaries.

## Do

- Read representative Wallets services and tests before editing.
- Add or update validators for new request DTOs.
- Add focused integration tests for new workflow behavior, idempotency, tenant
  spoofing, policy rejection, fee calculation, outbox retry, reconciliation, and
  concurrency risk.
- Add or update wrapper coverage tests when adding custom `IBoltRequest`
  methods.
- Keep OpenAPI inclusion safe by using DTOs for public/manual routes.
- Preserve existing source-compatible API contracts where practical.
- Update this `AGENTS.md` whenever Wallets feature behavior, integration rules,
  workflow invariants, security assumptions, or bug-fix learnings change.

## Do Not

- Do not introduce direct balance mutation outside `WalletLedgerService`.
- Do not expose generated create/update/delete CRUD as the mutation path for
  financial entities.
- Do not trust client-supplied tenant, actor, credential, fee, status, or
  provider outcome fields for money operations.
- Do not swallow ledger, webhook, outbox, or reconciliation failures without
  durable audit state.
- Do not add raw tables, native selects, custom table components, or direct
  financial `IDataContext` mutations in Portal.
- Do not leak sensitive financial diagnostics in UI errors, toast messages, or
  logs.

## Verification Commands

Run the narrowest relevant tests for your change, then expand by risk:

```powershell
dotnet build src/Modules/XFramework.Wallets/Wallets.Api/Wallets.Api.csproj -m:1 /nr:false -v:minimal
dotnet build src/Tests/Wallets.IntegrationTests/Wallets.IntegrationTests.csproj -m:1 /nr:false -v:minimal
dotnet test src/Tests/Wallets.IntegrationTests/Wallets.IntegrationTests.csproj -m:1 /nr:false --logger "console;verbosity=minimal"
```

For Portal-only Wallets changes, also run:

```powershell
dotnet build src/Presentation/XFramework.Portal/XFramework.Portal.csproj -m:1 /nr:false -v:minimal
dotnet test src/Tests/Wallets.IntegrationTests/Wallets.IntegrationTests.csproj --filter "TestCategory=Area:PortalContract" -m:1 /nr:false --logger "console;verbosity=minimal"
```
