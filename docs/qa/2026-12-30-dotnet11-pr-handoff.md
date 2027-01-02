# .NET 11 branch review and handoff

PR [#623](https://github.com/kaizendevsio/XFramework/pull/623) targets `develop` and is ready for review (not draft), as requested by the owner. At creation GitHub reported no merge conflicts; CI was pending. Recheck both before merging.

## Source of truth

Continue from branch `codex/dotnet11-spending-tenant`, based on develop commit `31951d870123a63660dd53654077b839ef9ca3e1`.
The local source workspace is `C:\Users\Xeon\.codex\worktrees\dotnet11-spending\XFramework`.
Do not deploy from the older `d2ca` login worktree or overwrite this branch with its .NET 10 files.
Read `AGENTS.md`, `CLAUDE.md`, and their canonical architecture links first.

This branch preserves the previously uncommitted framework upgrade and Spending implementation together. It is not a two-project-only change. Review its framework, Spending, storage authorization, and database migration changes separately before merging.

POS and Inventario API, contracts, integration libraries, tests, and Portal feature projects already target `net11.0` in this source. Shared dependencies, SDK configuration, CI setup, and Docker bases are upgraded as well. SDK is 11.0.100; EF Core remains 10.0.15 with Npgsql 10.0.3 intentionally. The source generator retains netstandard2.0.

## Current verification

Rechecked on 2026-12-30 using the side-by-side .NET 11 SDK:

| Check | Result |
| --- | --- |
| POS API Release build | Passed, zero errors; warnings remain |
| Inventario API Release build | Passed, zero errors; warnings remain |
| POS API tests, Release/net11.0 | 155 passed, zero failed/skipped |
| Inventario API tests, Release/net11.0 | 132 passed, zero failed/skipped |
| Spending tests, Release/net11.0 | 22 passed, zero failed/skipped |

Commands used existing restored assets (`--no-restore`). This does not establish a clean Linux image build or deployed runtime verification. The historical [upgrade report](../solutions/developer-experience/dotnet11-upgrade-validation.md) records broader tests, including baseline failures; it is not a current all-green result. Full regression, native device tests, production readiness, and browser checkout/refund flows were not rerun for this PR preparation.

```powershell
$env:DOTNET_ROOT = "$env:LOCALAPPDATA/Microsoft/dotnet-11"
$env:PATH = "$env:DOTNET_ROOT;$env:PATH"
dotnet --version
```

## Deployment provenance and precautions

Read-only Dev inspection found Portal, Wallets, and Storage running .NET 11 previews, while POS and Inventario still run .NET 10.0.9. Source targeting .NET 11 does not upgrade these containers by itself.

- Portal image: `xframework-spending-portal:20261115`.
- Wallets image: `xframework-spending-wallets:20261116-photo-auth`.
- Storage image: `xframework-spending-storage:20261116-photos`.
- Finance Tracker thread `01a1d993-01f7-7d91-b1c0-429e72d5456f` records Portal being built from this workspace and deployed. This is source provenance, not a byte-identical reconstruction of the currently running image.
- Existing Compose base: `/home/github-runner/xframework-deploy/releases/43573355919-2/compose.json`. Portal's labelled temporary override `/tmp/spending-development-images-20261115.json` is missing. Inspect live images/configuration instead of assuming that override is recoverable.
- Other services have newer independent previews. Inventory them before any full-stack rollout. Do not replace them with older images inadvertently.

No merge or deployment is authorized by this PR-preparation task. A merge to develop can trigger the standard full-stack deployment; coordinate preview preservation before merging. Do not use an administrator merge override for this review-only request.

## Preserving the Dev call and chat preview

Use the develop deployment workflow for both full and Yap-only releases. It builds Bolt, Communications and the gateway from source. Deploy Communications before the gateway when rolling out the appended `AcceptedPeerId` field. A standalone Compose build still publishes the legacy web client.

The workflow stages the complete active YapNext webroot in the isolated Yap build context. It verifies the file set before the build, inside the image build and after startup, then checks the served service-worker manifest. For an authorized empty-host bootstrap, supply the reviewed webroot as `yapnext.tar` at the deployment root with `index.html` at the archive root. Keep a copy outside the container.

For a new client, verify the release and worker assets before updating the `WEBROOT` digest in `scripts/preserve-yapnext.py` and the served manifest checksum in the workflow. The digest is computed from the webroot with `find . -type f -exec sha256sum {} + | LC_ALL=C sort | sha256sum`. Reconcile unexpected changes before retrying. The first rollback snapshot binds the verified preview files read-only over their original images. Keep that snapshot while rollback is needed. Container rollback does not reverse database migrations.

## Access references

- Portal: `http://xeon-dev:5000`.
- Dev shell: `ssh -o BatchMode=yes xeon@xeon-dev`.
- Docker: explicitly use `docker --context xeon-dev`; inspect before modifying.
- Build host: `xeon@xeon-buildserver01`.
- Registry host: `root@xeon-server-containers01`; registry name `xsystems-registry-dev.tailed40e.ts.net`.
- Existing SSH key reference: `C:/Users/Xeon/.ssh/codex_proxmox_ed25519`. Use existing host trust and secret configuration; never copy key material into source or chat.

These are environment references, not permission to change infrastructure. Verify reachability and current configuration before use.

## Next agent prompt

Continue XFramework from `codex/dotnet11-spending-tenant`, not an older .NET 10 worktree. First fetch origin, inspect status, compare PR #623's head with develop, and preserve all newer local or remote work. Review this document, the upgrade validation snapshot, and `src/Presentation/XFramework.Spending.Shared/UI-HANDOFF.md` (later Spending implementation details supersede the original plan). POS and Inventario source builds and API tests pass on .NET 11, but their Dev containers have not yet been upgraded. Review the PR and CI before requesting a merge; check live deployment provenance before any rollout. Dev/staging releases require builds, health checks, and focused smoke tests, not a broad production suite gate. Full production verification is still required before production. Do not weaken branch protection or treat Dev checks as production sign-off.
