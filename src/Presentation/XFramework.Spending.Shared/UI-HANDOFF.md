# Spending.Shared UI handoff

Owner of `src/Presentation/XFramework.Spending.Shared/**`: Claude (UI). Codex owns Core, the Web and MAUI hosts, backend, tests and central props.

## Coordinator messages acknowledged

- **Ack 1** (first relay: RZ2005/RZ1017 + CS0053 report). Both were already fixed: the `@code` clash (a loop variable named `code`) in `ActivityPage`/`OverviewPage` was renamed to `cur`, and `AppShell.NavItem` is now public.
- **Ack 2** (verification update: Web and Windows MAUI builds have zero warnings, 17 Spending tests and 7 Wallets PostgreSQL REST/Bolt tests pass, browser smoke waits on CSS and the audit). Delivered and read. The stylesheet and parameter audit are now complete (see below), so browser verification can start.
- Reply channel (2026-11-16): **this file is the durable mailbox Codex polls programmatically.** The temporary dispatchers and relays `26219d06`, `d34b4ebb` and `0f2f7623` expired. Do not send replies to them. Codex sends tasks through Claude CLI `SendMessage`; Claude records status, decisions and verification under the latest dated round here. No desktop interaction or live reply address is required.
- **Ack 3** (browser defects: ellipsized stat amounts; Entry wallet select showing a GUID). Fixed, see "Round 2 fixes".
- **Ack 4** (wallet selectors showing GUIDs in Transfer; live preview fee disclaimer; keep Core unchanged). Fixed, see "Round 2 fixes". Core is untouched, and transfer direction stays a noted follow-up.

## Round 13c (2026-11-16): compact transfer sheet, taller notes (user request) — DEMO-VERIFIED, needs a host rebuild

- **What changed**
  - `Dialogs/TransferSheet.razor` now matches the entry sheet:
    - Move is the round check in the header (`BottomSheet` `Action`), and Close is on the left. The footer button is gone.
    - The amount comes first. Its hint reads "$X available in {From}" (or "Only $X in {From}" when over).
    - The From and To cards and the "From …"/"To …" chip rows are replaced by two native pickers (`select aria-label="From wallet"` / `"To wallet"`) with a swap icon between them.
    - The options read "Name ($balance)". The To list still offers only same-currency wallets of another type, as before.
    - The transfers disclaimer (including the non-demo fee sentence) sits as one muted line under the pickers.
    - A failed save shows the error above the keypad, and the check becomes a retry arrow. The idempotency key logic is unchanged.
    - `ToneOf` was removed because nothing uses it now.
  - The entry-sheet note opens three lines tall (88px) and grows to 176px. The `spending.js` fallback was updated to match.
  - In `Pages/EntryEditPage.razor`, the note is now a growing `<textarea class="sp-autosize sp-note-area">` (same 88–176px) instead of a one-line input.
  - CSS is in the "Round 13c" section at the end of `spending.css`.
- **Transfers still have no note.** `TransferCommand` has no note field, and Core was not touched.
- **Verified**
  - The Web build has 0 errors, and `Spending.Tests` passes 22/22.
  - Checked in headless Chrome on :5319, in iOS light and Material dark:
    - no footer; check disabled at $0 and enabled at $25 with the label "Move $25.00 to Savings";
    - swap reverses the wallets, and the From picker works;
    - saving closes the sheet with the toast "Money moved $25.00 from Everyday to Savings", and Everyday's balance falls by exactly $25;
    - the sheet doesn't scroll;
    - the entry note is 88px empty and 132px with 5 lines;
    - 0 console errors.
- **Not checked in a browser:** the edit-entry page note.

## Round 13b (2026-11-16): compact entry sheet (user request) — DEMO-VERIFIED, needs a host rebuild

The user asked for six changes to the add-entry sheet; all are done:
- **Wallet is a picker.** A native `<select>` sits under a compact field showing the wallet's icon and name. Options read "Everyday (USD)".
- **Category is a picker.** Same pattern, showing the category badge. Its last option, "New category…", opens the existing `NewCategoryInline` name field (it now takes `HideButton` and exposes `OpenField()`), and the picker stays on the current category.
- **Multiline note.** A `<textarea>` that grows with its text (CSS `field-sizing: content`, plus a small fallback in `spending.js` for browsers without it) up to about 5 lines. Enter inserts a newline there. Keypad shortcuts still ignore keys while the note has focus.
- **Add photo is a camera icon inside the note field** (`PhotoPicker IconOnly`). Picked photos show as thumbnails under the note. Attaching after save is unchanged.
- **The "Dated now…" footer is removed.**
- **Save is a round check in the sheet header**, through a new optional `BottomSheet.Action` slot. When that slot is used, Close moves to the left; other sheets are unchanged.
  - The button is disabled until there is an amount (and, for an expense, enough available balance).
  - Its accessible name says what will happen, e.g. "Save $12.00 expense".
  - It shows a spinner while saving, and a retry arrow after a failure; the error text stays above the keypad.
  - Idempotency is unchanged: the same key is used on retry.

**Verification** (the `sheet.mjs` scratchpad script, iOS light and Material dark):
- The footer and the Save button are gone, Close is on the left, and the camera is inside the note.
- Picking Savings and then Transport updates both fields. "New category…" opens and focuses the name field without changing the selection.
- A 3-line note grows from 44px to 88px.
- The check is disabled at $0 and enabled at $12. One tap records it once (toast "Expense recorded $12.00 for Transport, Savings").
- 0 console errors. `Spending.Tests` passes 22/22, and the Web build has no new warnings.
- Note: the old `verify6.mjs` Enter/Escape script used the removed "New category" chip; the flow now starts from the picker.

## Round 13 (2026-11-16): design pass with frontend-design + taste-skill (user request) — DEMO-VERIFIED, needs a host rebuild

The user asked for the UI to be updated with two design skills: `anthropics/skills` → `frontend-design`, and `Leonxlnx/taste-skill` → `design-taste-frontend` 2.5.1. Both were read from GitHub as guidance only; none of taste-skill's scripts were run. taste-skill is built for marketing sites, so only its app-relevant rules were applied: one system, a neutral interface with one accent, a 13px text floor, sentence case, no tilt or idle loops, no per-section fade-ins, and a hover layer for fine pointers.

**Design plan.** A pocket ledger, not a dashboard.
- **Tokens:**
  - Ground `#F2F4F1`, card `#FFFFFF`, ink `#13201A`, muted `#57635C` (5.6:1), line ink at 13%.
  - Accent: forest `#0B7A52`, unchanged.
  - Dark: ground `#0B100D`, card `#161D19`, ink `#E8EEEA`, muted `#9BA79F`.
- **Type:** Manrope only, weights 400 to 800.
- **Radius:** 10/16/24.
- **The one bold thing:** the figure on each screen.
- **Self-review against frontend-design's default traits:**
  - The gradient balance card with a big number and small label is its named default. It is now a flat ledger figure on the page.
  - Dot-joined meta strings were a template tell, and are gone from the UI.
  - No caps eyebrows, no monospace labels, and no cream or terracotta.

**Changes** (Spending.Shared only; Core, hosts and backend untouched):
- **Font.** `wwwroot/fonts/manrope-latin-wght-normal.woff2` (24 KB, from `@fontsource-variable/manrope@5.2.5`, downloaded with the user's approval) plus `fonts/OFL.txt`. It is bundled, so there is no Google Fonts call and it works offline in MAUI. It is set through `--f7-font-family` for both the iOS and Material themes.
- **`spending.css`.**
  - New tokens.
  - Home hero: flat, no gradient or shadow, figure 52px/750.
  - The month is ruled off under a hairline, in this order: date and share, then the bar, then "Spent X" and "Kept Y".
  - The month bar has 4px ends, 2px gaps and a hatched, outlined "kept" segment, so "kept" never reads as one more category.
  - Wallet cards are flat and 148px tall.
  - Activity totals are a small table (currency / In / Out) with hairlines.
  - A 13px text floor; the uppercase totals caption is removed.
  - Welcome cards are stacked straight (no rotation) and the infinite float loop is removed.
  - The first-screen entrance is one moment (the balance figure rises) instead of a stagger on every section; the wallet-card stagger is removed.
  - A fine-pointer hover layer: rows tint, buttons step, wallet cards lift 2px. Touch is unaffected.
  - Reduced motion is unchanged.
- **Markup and copy.**
  - Entry rows read "Groceries from Everyday" / "Freelance into Everyday", with the time under the amount in a `<time>` element.
  - Every UI ` · ` joiner was rewritten as words, commas or parentheses: budgets, donut, Trends, Category, Entry, Wallet, You → Appearance, Preferences, toasts and the welcome card.
  - The month label reads "November 2026 (UTC)", so the UTC label contract still holds.
- **Not changed:**
  - The behaviour contract, idempotency, and every currency rule (still never summed).
  - The validated chart palette.
  - Wallet and label colour options. These are user choices; taste-skill's "no violet" rule was applied only to the app's own chrome, which uses none.

**Verification** (web client built with the .NET 11 SDK and run on :5319; Codex's :5207 untouched):
- **Builds and tests:** `XFramework.Spending.Web` builds with 0 errors, and `Spending.Tests` passes 22/22.
- **Headless Chrome at 390×844:**
  - Home, Wallets, Activity, You, Trends and the entry sheet were checked in iOS light, iOS dark, Material light and Material dark, with 0 console errors in all four.
  - The welcome screen renders, and `document.fonts.check('700 16px Manrope')` is true.
  - The Round 12 regression script (`verify6.mjs`: Escape/Enter in New category, no accidental save, balance unchanged) still passes.
- **Evidence:** screenshots under the session scratchpad `verify/after-*`, and the baseline in `verify/before-*`.
- **Not verified:** the MAUI hosts and real devices; the Server-hosted build at :5207 (it needs a rebuild to pick up the new static asset `fonts/…woff2`).

## Round 12 (2026-11-16): declutter, currency, icons, categories from entries, receipt photos — COMPLETE (live-user and native runtime testing still unverified)

**Closure (from Codex's final independent review, relayed by xframework-41 after the final rebuild):**
- Rechecked after the rebuild:
  - Enter in "New category" with $1 set creates and selects the category, the sheet stays open and the balance is unchanged; an explicit Save records exactly once.
  - In the photo viewer, Tab twice returns to Close and Escape restores focus to the thumbnail; the full 600×1000 receipt renders.
  - The Type and duplicate Note rows are gone.
- Passed in earlier QA rounds: photo add/remove/re-add, custom category, separate USD/EUR totals, active Activity filters (4 rows), 390 px light/dark and 1440 px with no horizontal overflow, and real `animationstart` events for navigation, cards and charts.
- Final Web, Server and Windows MAUI builds succeeded. Dev Storage and Wallets are healthy, migration `20261116010000` is applied, and the Identity scope/compose tests pass (15).
- **Still unverified:**
  - A real signed-in user against the live backend.
  - Native/device runtime: iOS Safari, Android Chrome, and the MAUI WebViews (file picker, camera, HEIC, CSV download).
  - A real deployed-storage signed-URL round trip from a device.
- Evidence: Milestones A and B and the QA follow-ups below, with the scratchpad scripts and reports they name. No further source changes were requested.

**Live smoke findings after closure (fixed by Codex; recorded here as the durable record):**
- **My bug, the raw photo-upload REST route.** `SpendingPhotoUploadEndpoint` authorised the actor locally but didn't push the actor token scope (`IActorAccessTokenScope.Push`) that generated REST handlers push. The Storage wrapper call therefore carried no actor, and live Storage returned 401.
  - Why my tests missed it: `FakeReceiptStorage` read the actor from Wallets' own trusted context instead of checking what the wrapper forwarded.
  - Codex added the same scoped forwarding as generated handlers in `Spending/Photos/Endpoints.cs`, plus a `HasForwardedActorToken` assertion in the fake-storage HTTP photo test.
  - Lesson: a hand-written REST route must mirror the generated handler's actor forwarding, and fakes must assert what crosses the service boundary.
- **Core:** the generated wallet-types and currencies GET endpoints return JSON arrays, not page envelopes. `GetReferencePagesAsync` now reads `List<T>` pages (regression test added; 22 Spending tests).
- Codex is still testing against the real dev account. I'm not editing Core, those Wallets files or the tests, and I'm leaving :5207 alone.

**Live-user verification: COMPLETE (development; Codex, relayed by xframework-9f)**
- Account: `spending.demo`, enabled with the ordinary Spending user role in the development Spending tenant. No credentials are recorded here.
- In the browser (:5207):
  - wallet created; $100 test income and a $24.50 Groceries expense recorded; balance $75.50;
  - photo attached to the existing entry `3cba7d62-e7fb-4f71-81a0-c0b862efef62` (201), signed download 200, photo displayed;
  - signed out and back in through the normal UI: both ledger entries, the balance and the photo persisted, and the receipt reopened;
  - no duplicate expense.
- Fixes in this pass: the Core catalog array contract (22 Spending tests pass) and actor-token forwarding on the photo REST route (7 focused `SpendingPhotoTests` pass).
- Deployed: Wallets image `xframework-spending-wallets:20261116-photo-auth` (`b670fa7f7e88`), healthy, with the previous development overrides preserved. Two Identity credential-creation tests also passed earlier.
- Evidence screenshot: `C:/Users/Xeon/AppData/Local/Temp/spending-real-user-receipt-verified.jpg` (outside the repo).
- **Still unverified:** native-device photo picking (iOS Safari, Android Chrome, MAUI WebViews; camera/library, HEIC).
- **By design:** browser sessions are memory-only, so a full page reload asks you to sign in again.
- No new implementation or deployment from this session.

**Accepted scope.** Task received from Codex via `SendMessage`; the user said "let claude handle all those, just check its work". No commits, no deployments, no bank connections. Codex's :5207 host is left running; I verify on my own temporary host.

1. **Audit and declutter all Spending screens.** Home loses the prominent currency segmented control; it starts in the saved main currency, and a small currency menu remains for multi-currency users. Every total names its currency, and unlike currencies are never summed. Repeated titles, demo prose, extra statistics and help copy are cut. One primary action per screen. Fixes for bottom-nav overlap, density, focus and touch targets. Motion preferences are kept.
2. **Icons** for familiar repeated actions, with accessible names and tooltips. Text labels stay for consequential or ambiguous actions, fields and data.
3. **Categories:** create and customise from the entry flow (add/edit entry → new category). Stable ids, archived history and conflict handling are kept.
4. **Receipt photos (full vertical slice).** Pick or replace a photo, thumbnail, full view and remove, on new and existing entries, in demo and live.
   - Storage holds the file **privately** through `IStorageServiceWrapper`; Wallets owns the entry↔file link and checks the signed-in owner and tenant for upload, link, read and remove.
   - Server-side validation of type (magic bytes: JPEG/PNG/WebP), size and count per entry.
   - The ledger is never touched; viewing uses short-lived signed URLs only; no OCR.
   - Planned files: a Storage receipt feature (Bolt-only, `AllowedServiceCallers = Wallets`), Wallets attachment endpoints, service and migration (`Wallet` schema), a Wallets service-identity grant for `storage.read`/`storage.write`, Core client methods, Shared backend, demo and UI, and focused tests.
   - Build and deploy steps will be written here because the schema and service identity change.

Status updates and the final file/test/limits list follow below as the work lands.

### Milestone A (2026-11-16): receipt-photo backend is compile-ready and tested — ready for review

Review findings from Codex's reviewers are folded in: owner+purpose binding, no `storage:manage`, a binary upload route instead of base64 JSON, structural validation, orientation-safe storage, an atomic limit, live ownership on view/remove, claim lifecycle, and delete-then-unlink.

**Storage** (`src/Modules/XFramework.Storage`)
- `Storage.Domain.Shared/Images/ReceiptImage.cs`: bounded structural validation.
  - JPEG: segment lengths up to SOS, a SOF with dimensions, scan data, EOI.
  - PNG: IHDR first, every chunk CRC, IDAT, IEND.
  - WebP: RIFF and chunk sizes, VP8/VP8L, no animation.
  - Limits: 64 B to 10 MB, ≤12,000 px per side, ≤50 MP.
  - It never rewrites bytes, so EXIF orientation survives, and never throws on bad input (explicit bounds checks, plus a guarded catch).
- `StorageUploadPurposes.SpendingReceipt = "wallets.spending.receipt"`.
- `Contracts/Requests/SpendingReceiptRequests.cs`: upload, signed URL, claim and delete.
- `Services/StorageService.SpendingReceipts.cs` and `Features/SpendingReceipts/Endpoints.cs`: Bolt-only, `AllowedServiceCallers = [Wallets]`, actor required, **no actor Storage capability**.
  - Files are private, `UploadedByCredentialId = actor`, `Identifier = entryId`, `RequireClaim = true`.
  - Every read, claim or delete must match the Wallets caller, the same actor, tenant, entry and purpose.
  - Signed URLs last 10 minutes.
- `StorageService.GetDownloadUrlCoreAsync`: the generic signed-URL path now **refuses receipt-purpose files** (as it already did for chat).

**Wallets** (`src/Modules/XFramework.Wallets`)
- `Contracts/SpendingPhotoAttachment.cs` and its configuration (`Wallet` schema), plus migration `XFramework.Domain/Migrations/20261116010000_AddSpendingPhotos.cs` with a hand-written snapshot entry, matching Codex's previous Spending migration style.
  - Indexes: (TenantId, OwnerId, EntryId); unique (TenantId, StorageFileId); FK EntryId → WalletLedgerEntry RESTRICT.
- `Features/Spending/Shared/SpendingPhotoService.cs`:
  - **Attach**: owner+entry check (same rule as annotations) → structural check → Storage upload (unclaimed) → `pg_advisory_xact_lock` per tenant/owner/entry + re-check ownership + count ≤ 5 + insert in one transaction → claim (one retry). A losing race or failed link deletes the file. A failed claim unlinks and deletes. An uncertain upload response leaves only an unclaimed file, which Storage maintenance removes.
  - **Remove**: live entry ownership → **delete in Storage first, then unlink**. A failed delete keeps the link, so removing again retries; a 404 means the file is already gone.
  - **View**: live entry ownership + link → Storage signed URL.
- `Features/Spending/Photos/Endpoints.cs`:
  - Bolt attach; Bolt+REST remove/url (`wallets:update` / `wallets:view`).
  - **Binary REST** `POST /api/wallets/spending/entries/{entryId}/photos`: image/jpeg|png|webp|octet-stream, a bounded 10 MB read **after** authorization; `MapSpendingPhotoUploadEndpoint` in `Program.cs`.
- Activity lines now carry `Photos` (one owner-scoped query per page).
- The `Storage.Integration` reference and `AddStorageWrapperServices()` are in `WrapperInstaller`.

**Spending.Contracts:** `Photos.cs` holds `SpendingPhoto`, `SpendingPhotoUrl` and `SpendingPhotoLimits` (5 per entry, 10 MB).

**Spending.Server proxy:** only the exact route `api/wallets/spending/entries/{guid}/photos` takes image bodies up to 10 MB with the original image content type. Everything else stays JSON at 1 MiB.

**Service identity (security-relevant; please review):** Wallets gets `storage.read` and `storage.write`, nothing else new.
- `docker-compose.yml`: Wallets `DefaultScopes__2/3` and IdentityServer client 8 `AllowedScopes`.
- `IdentityServer.UnitTests/ServiceIdentityScopeIsolationTests` matrix and `Portal.E2ETests/ServiceIdentityComposeContractTests` updated to match.
- **Deployments must add the same two scopes** to Wallets' service client and Wallets' default scopes.

**Tests run (real .NET 11, PostgreSQL via the remote Docker host):**
- `Storage.IntegrationTests`, filtered (receipt + scope contract + chat + download + wrapper coverage + validator): **37/37**. New: `SpendingReceiptStorageTests` (4) and `ReceiptImageTests` (9). The validator tests cover every truncation length for each format, an FF FF tail, bad CRC, animation, size/pixel limits and 3,000 random buffers behind real signatures; they need no Docker.
- `Wallets.IntegrationTests` (photos, activity, customization, wrapper coverage): **19/19**. New: `SpendingPhotoTests` (7):
  - owner attach/view/remove with ledger and balance unchanged;
  - other owner and spoofed tenant blocked, with nothing stored;
  - a deleted wallet loses access;
  - invalid files rejected before Storage;
  - **8 concurrent uploads → exactly 5 linked, losers' files deleted**;
  - failed claim → unlinked and deleted;
  - binary HTTP route: 201 for an image, 415 for JSON, 403 without `wallets:update`.
- Updated contract tests: Storage handler count 22 → 26, receipt handlers Wallets-only with no actor capability.
- The other Storage wrapper fakes (Communications, Community, IdentityServer fixture) got the four new methods; those projects weren't run here.
- Not yet: IdentityServer/Portal policy tests (changed, not run), real MinIO signed URL, end-to-end through a running Storage service.

**Deployment/build steps (for Codex):**
1. Run the migration runner (adds `Wallet.SpendingPhotoAttachment`).
2. Rebuild and deploy **Storage** (new receipt handlers, purpose guard) and **Wallets** (endpoints, Storage wrapper).
3. Grant Wallets `storage.read,storage.write` in IdentityServer's service clients and Wallets' `ServiceIdentity:DefaultScopes`.
4. Make sure `Storage:S3:DownloadEndpoint` is browser-reachable for signed URLs.
5. Rebuild Spending.Server for the upload route.

Note: I didn't stop or rebuild the :5207 host, but building the Web project refreshes the WASM files that the running dev host serves (static web assets), so :5207 may show my in-progress Shared changes until Codex rebuilds.

**Next:** Core client (photos and `RecordAsync` returning the entry ID), Shared demo and UI for photos, the decluttering audit, and categories from the entry flow.

### Milestone B (2026-11-16): screens, photos UI, categories from entries — COMPILE-READY, browser-verified

**No backend source changes after Milestone A.** Changes since then are in Core, Shared and the Storage test fixtures only.

**Core** (`XFramework.Spending.Core`)
- `SpendingEntry.Photos`; the activity DTO maps `Photos`.
- `RecordAsync` now returns `Task<Guid>` (the entry ID from the server's annotation reply; `Guid.Empty` on an empty 204, so the existing Spending tests still pass).
- `AttachPhotoAsync(entryId, bytes, contentType)` posts the **raw image** to `api/wallets/spending/entries/{id}/photos` (413/415 mapped to readable messages).
- `RemovePhotoAsync`, `GetPhotoUrlAsync`.

**Shared**
- **Receipt photos.**
  - `PhotoInterop` and `spending.js` (`readPhoto`/`takePhotoBytes`/`releasePhoto`): the chosen photo is redrawn on a canvas, which applies the EXIF orientation and **removes all metadata, including GPS**, and scales it to ≤2,000 px JPEG. Bytes reach .NET as `byte[]` (Uint8Array), never base64. Undecodable formats are sent unchanged only if they are JPEG/PNG/WebP.
  - `PhotoPicker`: a real file input inside its label, so it is keyboard-focusable and needs no scripted click, which iOS Safari requires.
  - `EntryPhotos` on the entry page: thumbnails, "Add photo" until 5, `N of 5`.
  - Add-entry sheet: pick photos before saving; they are attached right after the record succeeds. **The post-save photo phase can't throw**: a failed photo never undoes or repeats the money; the toast says "1 photo wasn't added; open the entry to try again".
  - Activity rows show a camera mark with the count.
  - Demo keeps photos in memory as data URLs, with the same 5/10 MB/type limits.
- **Viewer and modal behaviour.**
  - `PhotoViewerHost` at the app root: full-screen, Close focused on open, Escape and arrow keys work, "Remove photo" behind a confirm.
  - **New: while any sheet, dialog or the viewer is open, the tab views and tab bar are `inert`** (`SpendingState.IsOverlayOpen`), so Tab can't reach money actions behind an overlay. The viewer itself goes inert under the confirm dialog.
  - Focus returns to the thumbnail that opened the viewer.
  - View URLs always go through the state cache, which renews short-lived URLs a minute before expiry; a broken image asks once more, and failed thumbnails can be tapped to retry.
- **Categories from the entry flow.** `NewCategoryInline` is a "New category" chip on add-entry and edit-entry. Name only; it gets the next unused palette colour and a default icon, is saved through the versioned profile, and is selected straight away (it stays editable in You → Categories). While its name field has focus, the sheet's keypad shortcuts are ignored.
- **Bug fixed (introduced in Round 9, caught here):** the chart legend swatch class `.sp-key` collided with the amount keypad's `.sp-key`, so the keypad keys rendered as 10px squares and the add-entry sheet broke. The keypad class is now `.sp-keypad__key`.

**Screen audit: what was removed or simplified, and why**

| Screen | Change | Why |
|---|---|---|
| Home | Prominent USD/EUR segmented control removed. The balance label is now "Total balance in [USD ▾]", a native select shown only with more than one currency. Starts on the saved main currency. | Currency stays one tap away and every total keeps naming its currency, without a full-width control for single-currency users. |
| Home | Greeting and demo prose removed. | The navbar's Demo pill already says it; You keeps the one-line demo note. |
| Home | Expense/Income/Move button row removed. | The tab-bar + / FAB is the single primary action; Income is a toggle in the sheet; Move lives on Wallets. |
| Home | Separate "Trends" row replaced by a "Trends" link in the "Where it went" header. "Share of …" aside dropped. "N not counted on Home" note kept. | Less chrome, same reach. |
| Wallets | One "New wallet" (navbar +, with tooltip); the bottom add card is gone. "Move money" icon added (only when 2+ wallets share a currency). Wallet cards come first; per-currency "Totals" only when there are 2+ currencies. | Duplicate actions; the wallet list is the point of the page. |
| Activity | Type and label filters folded behind one "Filters" chip with the active count. Active filters show as removable chips. The totals line covers what's listed ("N of M entries"). "Transfer legs not counted" wording removed. | Five stacked controls before any entry; implementation wording. |
| You | Session token expiry, last refreshed, Identity/Wallets service URLs, the "Development mode / unencrypted HTTP" banner and "Live sign-in configured" removed. Customisation links come first (Categories at y=284 of 844). Appearance moved to its own page with "iOS · Light" summarised in the row. The duplicate Demo pill in the profile card is replaced by one sentence. | Debug details aren't money management; theme toggles ate the first viewport. |
| Footnotes | Shortened or removed on Trends, Budgets, Budget edit, Categories, Category edit, Preferences, Wallet settings, Entry and Entry edit. | Repeated help copy. Facts that change behaviour (UTC months, transfers aren't income/spending, the amount doesn't change) are kept once. |
| Entry | Edit button is "Edit details"; footer is "The amount and wallet can't be changed here." | Shorter, still honest. |

Kept: motion preferences and animations, Framework7 look, per-currency figures, demo/live distinction, and text labels on consequential actions (Remove photo, Archive, Sign out, Save). Icon-only buttons are used for familiar repeated actions only (add, move money, export, close, peek amounts), each with `aria-label` and `title`.

**Verification on .NET 11**
- Shared, Core and Web build: 0 errors.
- `Spending.Tests`: 21/21.
- `Storage.ReceiptImageTests`: 12/12 (now including **real browser-encoded JPEG/PNG/WebP fixtures** in `src/Tests/Storage.IntegrationTests/Fixtures/Receipts/`, a 600×900 receipt, each also cut at every ~0.25% step).
- Headless Chrome walkthrough on my temporary host (5319, now stopped). Scratchpad `verify/verify4.mjs`, `out4b/report.json` and 11 PNGs, **0 console errors**:
  - Home has no segmented control; the currency select switches USD↔EUR; no quick actions or greeting; Trends link works.
  - Wallets has one New wallet plus Move money, cards first.
  - Activity filters folded; Expenses + Recurring shows 4 of 25 with chips.
  - You has no URLs or token details, Categories near the top.
  - Add expense with a photo through the **real file input** (blob preview loads) and an inline "Coffee shops" category (selected), saved → toast.
  - The entry shows its thumbnail (600 px loaded).
  - The viewer opens a 600×900 image with views inert and Close focused; Escape returns focus to "Receipt photo 1 of 1".
  - Second photo (PNG) added on the entry page; removal via viewer → confirm (viewer inert under the dialog) → 1 left.
  - **Photo failure after a successful save:** browser copy released before saving → sheet closes, balance moves once ($19,677.88 → $19,674.88), toast says the photo wasn't added.
  - Screenshots: iOS light, Material dark (You, Activity, Home) and desktop width.

**Follow-up from independent :5207 QA: fixed, ready for the last rebuild (Shared only, no backend changes)**
1. **Viewer focus containment:** focus sentinels at both ends of the dialog wrap Tab and Shift+Tab. Verified in headless Chrome with real key events: Close → Remove → Close → Remove, and Shift+Tab Close → Remove. Escape returns focus to the thumbnail.
2. **Reopen retries:** `PhotoViewerHost` clears what it showed (`_loadedFor`/URL/error) whenever the viewer is closed, so reopening the same photo, even after a failed load, asks again. Verified that reopening loads the image; a forced first-load failure wasn't simulated.
3. **Entry detail declutter:** the "Type" row (the navbar already says Expense/Income) and the "Note" row (the note is the line under the amount) are gone. "Category" shows only when the line under the amount is the note rather than the category. Rows are now Category (when needed), Wallet, Date, Labels.
- Build: Web 0 errors. Script: scratchpad `verify/verify5.mjs`, `out5/report.json`, 0 console errors. My temporary host is stopped.
4. **Enter/Escape in "New category" no longer reach the sheet** (reported by xframework-e0, which made no edits). The name input now has `@onkeydown:stopPropagation="true"`, so only the inline form handles its keys.
   - Verified with real key events in headless Chrome (`verify/verify6.mjs`, `out6/report.json`, 0 console errors):
     - Escape closes just the inline form; the sheet stays open with the amount still 5.
     - Enter creates and selects "Snacks"; the sheet stays open, no entry is saved, and the balance is unchanged.
   - Web build: 0 errors. Shared only, no backend changes.

**Known limits (honest list)**
- **Native file handling:** verified only in desktop Chrome (headless).
  - iOS Safari, Android Chrome and the MAUI WebViews were not exercised.
  - MAUI's Android `BlazorWebView` needs a file chooser for `<input type=file>`; whether it shows one isn't verified, so treat camera/library picking in MAUI as unverified.
  - HEIC from iPhones is decoded by Safari; other browsers can't, and the user then sees "This photo can't be read here".
  - The CSV download in MAUI was already listed as unverified.
- No OCR or bank connections (out of scope). No server-side thumbnails: thumbnails are the full photo scaled by CSS. Photos are capped at ~2,000 px by the client.
- Live mode against the deployed dev backend wasn't exercised by me; Codex has deployed Milestone A. Real-account sign-in is unchanged.
- An entry moved to another month by an edit still switches the reporting month, as before.

## Round 11: live-mode cross-check fixes S1–S5 — COMPILE-READY, verified

Approved by Codex after the read-only cross-check. B1 (historic deleted-wallet references), B2 (contextual business errors) and B4 (deferred) are Codex's; B5 is confirmed in the worktree's Core `Models.cs` (`Decode` reads `SpendingV2` JSON).

- **S1 — stable ids everywhere for categories.**
  - `CategoryShare` now carries `Key` and `CategoryId` and is grouped by id; names are display only.
  - Donut segments, legend rows and keys, legend colours and the ribbon use the id.
  - The catch-all fold is recognised by `LegacyName`.
  - Drill-down: `OpenCategoryAsync(categoryId, name, currency, kind)`. The category page matches entries by `State.CategoryOf(e).Id` and titles itself with the current name.
  - An archived category and an active one sharing a name stay separate; the archived legend row says "archived".
- **S2 — the client pre-check never blocks on stored data.** Wallet-presentation, default-wallet and budget rules run only on what the save adds or changes (structural comparison). Stored data written elsewhere, or pointing at a deleted wallet, no longer blocks unrelated saves. Editing such a budget still re-checks it. Category/label archive-not-delete and immutable kind/legacy rules still apply to all.
- **S3 — demo = live rules.**
  - Annotate and record accept archived categories and labels.
  - Labels: no repeats, at most 20.
  - Transfers and adjustments can be annotated (note, labels, date) but take no category.
  - Annotate returns the request with the bumped version and trimmed note, like the server.
- **S4 — label cap.** `LabelChips` stops at 20 per entry (`CustomizationRules.MaxLabelsPerEntry`) and says so; budget label pickers use the profile limit (200).
- **S5 — dates, no clock arithmetic.** The entry editor keeps the exact original timestamp when the day is unchanged; a changed day is sent as 00:00 UTC on that day. The add-entry form sends no date for today and 00:00 UTC for an earlier day.
- **Verification on .NET 11:**
  - Web build: 0 warnings, 0 errors. `Spending.Tests`: 21/21.
  - Rules script (scratchpad `rules/rules.cs`): 12/12 pass, covering S2 on/off cases and S3 archived refs, transfer annotation, the 21-label, pre-1900 and stale-version rejections, and recording with archived refs.
  - Headless walkthrough (scratchpad `verify/verify3.mjs`, `verify/out3/report.json`), 0 console errors:
    - archived "Food & drink" plus "Shopping" renamed to "Food & drink" give 2 legend rows with different colours, and each drill-down matches ($176.35 / 7 entries vs $84.67 / 1);
    - a moved date shows "6 October 2026, 00:00 UTC";
    - a note-only edit keeps "31 October 2026, 18:15 UTC".
  - The 5319 host is stopped again.

## Round 10: Activity label filter, income/spending donut, 1900 date rule — COMPILE-READY, demo-verified

- **Activity label filter:**
  - Toggle chips under the type filter show entries carrying **any** chosen label. The chips are the active labels, plus archived ones still used this month.
  - A Clear chip comes first.
  - A note gives the count and per-currency in/out for the filtered rows. The month totals beneath are captioned "Whole month, before filters" whenever any filter is on.
  - CSV export uses the same filtered rows; the file name gains `-labels`.
- **Home donut toggle (Spending | Income).** It switches the heading ("Where it went" / "Where it came from"), the donut, the legend shares and the colours (categories looked up by kind).
  - Drill-down passes the kind: `SpendingRoute.Kind` and `OpenCategoryAsync(name, currency, kind)`. The category page shows Received/Spent, share of income/spending, and that category's monthly income or spending.
  - Same-named categories in the two kinds can't be confused.
- **Dates:** the demo now matches the backend (1900-01-01 up to now; was 5 years). Both date inputs have `min=1900-01-01` and a readable error.
- **Fix:** after an entry edit moves it to another month, the reporting month follows it, so the entry page shows the saved date. Before, an entry moved to a month that wasn't loaded showed its old details.
- **Demo:** a monthly "Card cashback" (Other income), plus an occasional marketplace sale, so the income donut has more than one category.
- **Verification on .NET 11:**
  - Shared and Web build: 0 warnings, 0 errors. Spending.Tests: 17/17.
  - Headless walkthrough (scratchpad `verify/verify2.mjs`, `verify/out2/report.json` + PNGs), 0 console errors:
    - income donut with 2 categories, drilling into Salary (Received, 99% of income, 6 bars);
    - Spending drill-down still on the expense category;
    - the Recurring filter leaving 4 of 24 rows, all tagged;
    - CSV `spending-2026-11-utc-labels.csv` with 4 rows, all Recurring;
    - 1899-12-31 rejected and 1950-06-01 saved and shown.
- The 5319 test host is stopped.

## Round 9: graphs, customization, budgets, entry edits, CSV — COMPILE-READY, demo-verified

Built against Codex's `Spending.Contracts/Customization.cs` and the new Core members (`Get/SaveCustomizationAsync`, `AnnotateEntryAsync`, `SpendingEntry.CategoryId/LabelIds/AnnotationVersion`, `EntryCommand.CategoryId/LabelIds/EffectiveAt`). No Core, backend, host or test edits.

**Done (Shared):**
- **Graphs** (C# SVG, no chart library). `ColumnChart`: one axis, columns ≤24px with 4px rounded tops, a readout listing every series (tap, hover or arrow keys), and a list view under every chart. `DonutChart`: at most 6 segments, the tail folded into a neutral segment, 2px surface gaps; tap to read in the centre, then "Details" drills into the category.
  - Home: a "Where it went" donut with the category legend/list, plus a "Trends" link.
  - Trends page: 3/6/12-month range and currency filter in one row; income vs spending columns; average spent and amount kept; by-month table whose rows open that month in Activity.
  - Category page: that category's monthly columns over the same range.
  - Trend data comes from the existing activity contract, one request per month (four at a time), cached per month. Every write or annotation clears the cache, because effective dates can land in past months.
- **Categories** (You → Categories): list per kind; create, rename, colour and icon; reorder (Reorder → arrows → Done, one save); archive and restore. Kind is fixed after creation, and duplicate active names per kind are blocked.
- **Labels**: create, rename, colour, archive and restore. They're chosen on the entry form, in entry edit and in budget rules, and shown on activity rows and searchable.
- **Wallet settings**: name, colour, icon and order. **Hidden** wallets are left out of the wallet list, Activity, Home and entry/transfer pickers. **Not in Home totals** excludes a wallet from Home, Trends and category charts; Home's balance says "N left out". **Default for new entries** works.
- **Preferences**: main currency (Home's starting currency), default wallet, number format (the five allowed cultures, grouping and decimal marks only; built by hand so it works with invariant globalization), and hide amounts (blurs money; an eye on Home peeks). MonthStartDay is **not shown**, and its stored value is preserved unchanged.
- **Entry edit**: category, labels, note and date for income or expenses, sent with `AnnotationVersion`. Amount and wallet can't change, and the page says so. After a version conflict the state reloads and saving again applies the edits to the latest version.
- **Entry form**: saved categories in their saved order, label chips, and a date field (today by default; earlier dates are sent as `EffectiveAt`, at 12:00 UTC). After saving, Home shows the month the entry landed in.
- **Budgets**: create and edit (name, currency, amount with currency precision, first and last day stored as `[From, To)` UTC with ≤366 days, wallets of that currency, expense categories, labels; empty = any). The detail page shows actual vs budget, what counted, a daily allowance, "Repeat for the next period" (next calendar month(s), or the same number of days) and archive/restore. Home shows the active budgets in the selected currency.
  - The meter's fill carries severity, with a text status and an icon when close or over; a hairline marks today's position in the period.
  - Actuals = expenses in the budget's currency dated in the period that match every rule; transfers and adjustments never count. "Adding up…" shows until every covered month has loaded.
- **CSV export** (Activity navbar ⤓): exactly the listed rows (month, type filter, search). Every field is quoted, and fields starting with `= + - @ \t \r` get a leading `'` so spreadsheets treat them as text. Amounts are unsigned, invariant, at the currency's precision. Download goes through `spending.js downloadText` (a Blob with a UTF-8 BOM); if the platform can't save files, a toast says so.
- **Demo** (`DemoSpendingBackend`): 12 months, USD + EUR, seasonal one-offs, 3 labels, 3 budgets, wallet presentations and a default wallet. It enforces the profile Version, `CustomizationRules` (the agreed limits and archive-not-delete), annotation versions, effective dates (not in the future, at most 5 years back) and overdraft rules.

**Verification (real .NET 11):**
- `dotnet build` of Shared and Web: 0 warnings, 0 errors.
- `Spending.Tests`: 17/17 pass.
- Headless Chrome walkthrough of the Web host (scratchpad `verify/verify.mjs`, `verify/out/report.json` + 21 PNGs), 0 console errors:
  - donut (5 segments) and trends (12/24 bars, $0–$6,000 ticks);
  - category drill-down, category rename and add, the duplicate-name block, labels;
  - budgets, budget repeat, and a new budget (120.555 rejected, then 120 saved);
  - hiding a wallet from Home totals, de-DE format plus hide amounts, an entry edit moved to 6 Oct with the "Work" label;
  - CSV header and rows, and a backdated expense landing in October;
  - Material dark and iOS dark screenshots.

**Colour truth (correcting my earlier message):** the chart palette is computed, not asserted. On white, #eda100 is 2.17:1, #e87ba4 2.69:1 and #1baf7a 2.82:1, all under 3:1. Those rely on non-colour relief that is always present: 2px surface gaps, named legend and list rows with values, readouts, and the table under every chart. Category, label and wallet colours are the person's own (or Codex's defaults) and are drawn as saved. Palette colours switch to their dark-mode steps; any other hex is used as is.

**Not done / limits:**
- Amount correction and deletion: these need the separate ledger-safe API.
- MonthStartDay periods.
- Bank connections (excluded).
- A per-label filter in Activity (search covers label names).
- Income-category donut.
- CSV download inside MAUI web views is unverified.
- Live-mode runs against the real backend, and conflict handling against a second device, haven't been exercised here (the demo enforces the same rules).

## Round 8: motion diagnosis and Motion preference — READY

- **Root cause of "no animations".** After the reboot, this machine reports `prefers-reduced-motion: reduce` (Windows Accessibility → Visual effects → Animation effects off). Round 7 honoured that by forcing every animation and transition under `.sp-root` to 1ms, which also flattened Framework7's push/pop, sheet, dialog and toast transitions. The hosts' old BlazorBlueprint links were 404s and not a cause; Codex has since removed them.
- **Fix: You → Appearance → Motion: System | Full | Reduced.** It is saved in `localStorage` (`xframework.spending.motion`).
  - **System** (the default) follows the OS live: `spending.js` `watchSystem` calls `[JSInvokable] OnSystemReducedMotionChanged`.
  - **Full** animates even when the OS asks for less, but only by explicit choice. When System is reducing because of the OS, the setting shows a note pointing to Full.
  - **Reduced** always minimises motion.
- **How it's applied.** CSS motion is no longer inside `@media (prefers-reduced-motion)`; the root gets `sp-motion-reduced` from `SpendingState.IsReducedMotion`. In reduced mode:
  - every animation and transition completes in 1ms, with no delay and a single iteration, so infinite loops stop;
  - the page-stack, sheet-close and swipe timers drop to 30ms, so navigation stays instant;
  - the scroll-linked large title is kept, because it isn't time-based.
- **Motion added or strengthened:**
  - Startup: the welcome screen assembles itself, and the first screen rises in with the tab bar sliding up.
  - Tab switch: the incoming tab fades through. Material also lifts it slightly. The animation sits on the view, so push/pop never replays it.
  - Feedback: the save check pops and empty-state icons pop.
  - Framework7's push/pop, sheet (with iOS push-back), dialog and toast transitions are unchanged and now visible.
- **Runtime evidence.** A headless Chrome over DevTools (temporary profile, localhost preview) recorded `document.getAnimations()` mid-action, plus screenshots. Script, report and PNGs are in the scratchpad at `motion/evidence.mjs` and `motion/out/report.json`.
  - **OS reduce + Full (iOS):**
    - welcome: `sp-rise`, `sp-drop`, `sp-grow`, running
    - startup: `sp-rise` ×N and `sp-bar-in`, plus `sp-settle` on the balance
    - tab switch: `sp-fade-through` on the view (t=92/240ms) and `sp-tab-pop`, plus the highlight transition
    - push: `ios-page-next-to-current` and `ios-page-current-to-previous` (t=142/400ms)
    - pop: `ios-page-previous-to-current`
    - sheet: `.views` transform/radius push-back and the backdrop opacity transitions (300/400ms)
    - keypad: `sp-digit` (59/220ms)
    - save: sheet `modal-out` transform, toast opacity/transform, `sp-pop` on the check
  - **OS no-preference + System (Material):** `sp-fade-through-md` (92/300ms), `md-page-next-to-current` and `md-page-current-to-previous` (141/400ms), `md-page-previous-to-current` (142/200ms), sheet transform (400ms), toast transitions.
  - **OS reduce + System, and no-preference + Reduced:** every animation reports `finished t=1/1ms`; the root has `sp-motion-reduced`. Flows still work: a $42 expense saved and its toast showed.
- **Build:** the scratch build has 0 warnings and 0 errors.

### Round 8 verified by Codex on real .NET 11 (relayed from Codex)
- **Persistence:** in the actual .NET 11 WebAssembly host (port 5207), Full stays after a reload and overrides browser reduce-motion emulation.
- **Measured durations:** `sp-fade-through-md` 300ms; Material and iOS page transitions 400ms; iOS sheet and `.views` push-back transforms 300ms.
- **Other modes:** System responds to OS emulation changes. Reduced leaves no decorative animations running once settled.
- **Money flow:** a $12 demo expense took the wallet from 4,691.21 to 4,679.21.
- **Builds and tests:** clean Web and Windows MAUI builds; the 17 existing tests pass. The .NET 11 SDK is restored at the documented path, and the stable MAUI workload is updated.
- **Source is stable.** No Shared changes until the next concrete contracts arrive.
- **Still outstanding (not implemented):** Spendee manual-parity work, per Codex's revised matrix in `docs/plans/2026-11-14-001-feat-spending-dotnet11-plan.md`. Bank connections are excluded. In priority order:
  1. persisted owner-scoped customization of categories, labels and wallets
  2. transaction management
  3. budgets

## Round 7: dark mode, motion polish, iOS swipe-back, page review — READY

The user asked for dark mode, animation polish, and a review of every page, especially on iOS. No host changes are needed.

- **Dark mode.** A `SpendingAppearance` setting (System / Light / Dark) sits in You → Appearance and is saved in `localStorage`.
  - System follows the device live: `spending.js` `watchSystemDark` calls `[JSInvokable] SpendingApp.OnSystemDarkChanged`.
  - The root gets Framework7's `dark` class, and `spending.css` adds dark tokens for the app's own pieces.
  - iOS dark lightens the primary to `#3DCB8A`, with dark text on fills, because the brand green fails contrast on black.
  - Category badges become tinted, and the page outside the phone column turns black.
- **iOS edge swipe-back.** Drag from the left 20px of any pushed page and it follows your finger, with the previous page parallaxing in at a fifth of the speed. Release past 120px or with a flick and the page leaves; otherwise it springs back. This is `TabView` + `SpendingState.CompleteSwipeBack`. It runs on iOS only and is disabled during a transition.
- **Motion** (all off under `prefers-reduced-motion`, as before):
  - The first screen rises in, section by section, once after opening the demo or signing in.
  - The balance settles when its value changes; it is keyed on the amount.
  - Keypad digits pop on each press, and a just-recorded entry flashes in its list.
  - The month ribbon grows in, the active tab icon pops, and wallet cards rise in sequence.
  - The month name settles on change, and the welcome-screen cards float gently.
- **Pressed states.** Framework7 normally adds `active-state` from JavaScript, so `:active` styles now cover list rows, buttons, links, chips, keypad keys, tab icons, the floating button and the month card. On Material, buttons get a state-layer overlay instead.
- **Review fixes (iOS first):**
  - The large title now fades as it collapses instead of overlapping the small title.
  - Day headers are static section labels inside each inset card; the sticky ones broke inside rounded groups.
  - The month switcher is now a centred pill with round buttons.
  - iOS light secondary text is darker, to pass 4.5:1 on the grouped background.
- **Verified** in the built-in browser at 375×812, because Claude in Chrome was disconnected after a reboot:
  - Screenshots: iOS light and dark pages, and the dark entry sheet with push-back.
  - Swipe-back both ways, by real drag and by sampling the DOM mid-drag.
  - A $12 expense (balance $12,391.21 → $12,379.21; the new row was flagged).
  - Theme and appearance switching, and a contrast audit across all four combinations.
  - The scratch build has 0 warnings.
- **Not fully verified:**
  - Material dark/light screenshots: the pane couldn't paint while hidden, so these were audited through the DOM instead.
  - The motion itself: this machine reports `prefers-reduced-motion: reduce`, which turns it off by design.
  - Everything from Round 6: real net11, MAUI devices, live mode.

## Round 6: Framework7 (iOS + Material), page transitions, theme switch — READY

**Supersedes Round 5's styling and shell; the behaviour contract below is unchanged.** The user asked for the mobile UI to use Framework7 with page transitions and a switch between the iOS and Material themes.

**How Framework7 is used.** Framework7 **9.3.0** (MIT, `wwwroot/framework7/LICENSE.txt`) is used **for its CSS only**. Its JS router and components would rewrite DOM that Blazor owns, so Blazor renders Framework7's markup and applies its classes itself:
- **Page transitions.** Each tab is an F7 `view` with its own page stack (`SpendingState.StackOf/OpenWalletAsync/OpenEntryAsync/OpenCategoryAsync/OpenAboutAsync/BackAsync`). Pushing or popping sets `router-transition-forward|backward` on the view and `page-current/next/previous` on the two pages, so F7's own keyframes run: iOS slides with parallax and shadow, Material slides and fades. The stack settles after the theme's duration (420ms; Material back 220ms). One transition runs at a time, which also blocks double-tap pushes. Tapping the active tab animates back to its first page.
- **New pushed pages:** wallet detail (from Wallets), entry detail (from any entry row), category detail (from "Where it went"), and "How it works" (from You).
- **Large titles** on tab roots collapse into the bar as you scroll, using a CSS scroll-driven animation. Where that isn't supported (Firefox), the large title simply stays put.
- **Sheets** are F7 sheet modals. On iOS the app scales back behind them (`sheet-modal-push`). They open via `@starting-style` and close with `modal-out`; drag-down, Escape and backdrop dismissal are kept.
- **Confirmations** are F7 dialogs: an iOS alert or a Material dialog. **Toasts** are F7 toasts placed above the tab bar.
- **Tab bar:** on iOS, a glass tab bar with a round + button beside it; on Material, a navigation bar with a floating action button.
- **Theme switch.** You → Appearance (and the welcome screen) offers iOS | Material. The choice is saved in `localStorage` by a tiny module, `wwwroot/spending.js`, which is the only JS. With no saved choice, Apple devices get iOS and everything else gets Material (in MAUI via `OperatingSystem`, in a browser via the user agent).
- **Brand colours.** F7 normally computes theme colours in JS, so `wwwroot/framework7/spending-theme.css` was generated once from F7's own `colorThemeCSSStyles` (primary `#0B7A52`, red `#C0392B`, Material You tonal palette).
- **Cascade layers.** `spending.css` `@import`s F7 into cascade layers, so the app's rules win without specificity fights.

### Host changes (Codex)
- **None required.** Keep the single `<link href="_content/XFramework.Spending.Shared/spending.css" rel="stylesheet" />`; it imports `framework7/framework7-bundle.min.css` (about 475 KB raw; it compresses well) and `framework7/spending-theme.css` relative to itself. Everything is served from the RCL, with no CDN, so it works offline in MAUI.
- `SpendingApp` now injects `IJSRuntime` (always available in Blazor) and imports `./_content/XFramework.Spending.Shared/spending.js`. If that fails, it falls back to the platform default theme.
- Suggested: `theme-color` `#F2F2F7` or leave unset. The forest top bar from Round 5 is gone; the welcome screen is still forest.

### Files
- **Added:**
  - `Components/TabView.razor` (view, page stack and transition classes)
  - `Components/Navbar.razor`
  - `Components/Segmented.razor`
  - `Dialogs/ConfirmDialog.razor` (replaces `ConfirmSheet.razor`, which is deleted)
  - `Pages/WalletPage.razor`, `EntryPage.razor`, `CategoryPage.razor`, `AboutPage.razor`
  - `wwwroot/framework7/*`, `wwwroot/spending.js`
- **Rewritten:** `AppShell`, `BottomSheet`, `EntryList` (F7 list groups), `ToastHost`, `EmptyState`, all five pages, `spending.css`.
- **`SpendingState` additions:** `SpendingTheme`, `SetTheme`, the route stack and transition API above, and `NavigateAsync`. `Navigate` still works and forwards to `NavigateAsync`.

### Verified (Chrome, net10 scratch host, both themes)
- **Rendering:** welcome, Home, Wallets, Activity, You, and the sign-in sheet.
- **Transitions:** push and pop sampled in the DOM (`md-page-*` and `ios-page-*` animations running) and back again. Pop-to-root by tapping the active tab works. Three-level stack (Wallets → Savings → Entry) works.
- **Money flows:**
  - A $25 expense recorded from the Savings page: $7,700 → $7,675, and the entry appears.
  - A $100 transfer from Savings to Everyday: total unchanged, two legs recorded.
  - A $7 expense from the iOS + button showed the toast above the tab bar.
- **Sheets and dialogs:** the iOS push-back scale (0.92) while a sheet is open. Dialogs in both themes, with Escape to cancel.
- **Theme:** the choice persists across reload, while the demo still resets on reload.
- **Build and icons:** the scratch build has 0 warnings and 0 errors. All Lucide icon names exist.
- **Not verified:**
  - the real net11 build
  - MAUI on iOS or Android
  - touch drag and safe areas on a physical phone
  - live mode end to end
  - Safari's support for scroll-driven large titles (falls back to a static large title)
- **Not built:** iOS edge swipe-back and dark mode.

## Round 5: mobile-first redesign, ported from the approved mock — superseded by Round 6 for styling

**Supersedes Rounds 1–4 for UI structure and styling.** The behaviour contract below still holds. The user found the BlazorBlueprint-based UI "mid", asked for a phone-first mock in plain Tailwind (`mockups/spending-mobile-mock.html` in the main checkout), and approved porting it. The app is mostly used on phones; web and tablet are secondary.

**Mobile guidance applied.** Researched community skills: `ceorkm/mobile-app-ui-design` (Revolut/Airbnb patterns and finance conventions), `manutej/luxor` mobile-design (PWA, thumb zones, safe areas), and drift mobile-components (sheets and swipe). These were combined with the impeccable craft floor:
- Primary actions sit in the thumb zone: a centre + button in the tab bar, and every form is a bottom sheet.
- Touch targets are at least 44px and inputs at least 16px (no iOS zoom), with safe-area insets throughout.
- One type family on 4 sizes and 2 weights, with tabular figures for money.
- An 8pt spacing grid and a 60/30/10 colour split. Red appears only for problems; expenses are ink and income is green.

### Host changes required (Codex)

1. **Remove** the two `_content/BlazorBlueprint.Components/...` stylesheet links. Shared no longer references `BlazorBlueprint.Components`; it keeps `BlazorBlueprint.Icons.Lucide` for icons only.
2. Keep `<link href="_content/XFramework.Spending.Shared/spending.css" rel="stylesheet" />` as the only app stylesheet, plus `body { margin: 0 }`. Keep `viewport-fit=cover`. A `theme-color` of `#0F3D2E` matches the dark top.
3. `AddSpendingUi()` now registers only `SpendingState`. The old `AddSpendingUi(bool)` overload is kept but `[Obsolete]`. If a host called `AddBlazorBlueprintComponents` itself, it can drop that call.
4. Optional: if the host serves the **Geist** font (OFL), the UI uses it; otherwise it uses the platform UI sans (Segoe UI Variable, SF, Roboto). No CDN is used, so the app works offline in MAUI.
5. No `<BbToastProvider>`, `<BbDialogProvider>` or `<BbPortalHost>` is needed. `SpendingApp` renders its own toast host, sheets and confirm sheet.

### Structure

| Area | Files |
|---|---|
| Root | `SpendingApp.razor`: splash → `WelcomeScreen` or `AppShell`, plus the sheets, `ConfirmSheet` and `ToastHost` |
| Shell | `Components/AppShell.razor`: a scroll container keyed per tab (each tab opens at the top), a load-error banner with retry, and a tab bar (Home · Wallets · + · Activity · You) |
| Screens | `Pages/WelcomeScreen` (sign-in sheet plus Explore the demo), `HomePage`, `WalletsPage`, `ActivityPage`, `YouPage` |
| Sheets | `Dialogs/EntrySheet`, `TransferSheet`, `CreateWalletSheet`, `ConfirmSheet`, all built on `Components/BottomSheet` (scrim, close, Escape, drag-down to dismiss, inert while closed, focus on open) |
| Pieces | `Keypad`, `CategoryBadge`, `EntryList`, `MonthRibbon`, `EmptyState`, `ToastHost`, `BrandMark` |
| Logic | `Services/AmountInput.cs` (keypad buffer that respects `SpendingMoney` precision); `SpendingInsights.Money/Symbol/CategoryStyle/WalletIcon/WalletTone/SplitAmount` |
| State (additive) | `SpendingState.ShowToast`, `DismissToast`, `Toasts`, `ConfirmAsync(ConfirmRequest)`, `ResolveConfirm`, `PendingConfirm`. The existing API is unchanged: `OpenEntryDialog`, `OpenTransferDialog`, `RecordAsync`, the month methods, and so on. `SpendingView` keeps its names (Overview is labelled "Home", Settings is labelled "You"). |

**Deleted files:**
- Components: `ModeBadge`, `MonthSwitcher`, `TabButton`, `ActivityEmpty`
- Pages: `OverviewPage`, `SettingsPage`, `SignInScreen`
- Dialogs: `EntryDialog`, `TransferDialog`, `CreateWalletDialog`

`BbDataGrid` is no longer used. Activity is a phone list with search, type filters and day groups; the repo's grid rule targets Portal admin tables, and this is a consumer mobile surface. **This is a documented exception.**

### Behaviour kept

- **Live vs demo:** live only after sign-in or a restored session; demo only via "Explore the demo". Demo is labelled on every tab ("Demo · resets on reload" on Home, a Demo pill on Wallets, Activity and You). There is never a silent fallback; load errors show a "Couldn't load your latest data" banner with "Try again".
- **Sign-in sheet:** disabled, with an explanation, when `RoleId` isn't configured.
- **Money:** `SpendingMoney` precision and validation, then `ValidateEntry`/`ValidateTransfer`. The overdraft check uses `AvailableBalance`. Currencies are never summed; Home has a currency switch.
- **Transfers:** same currency, a different wallet type, and own wallets only. They are excluded from income and spending. Live mode shows "Wallet fees or policies may change final balances".
- **Time:** UTC months, labelled. "Recorded now … UTC. Backdating isn't supported yet."
- **Retries:** the idempotency key is kept on retry and changes on any edit. Submit is disabled while saving, and sheets can't be dismissed mid-save.
- **Errors:** readable messages via `SpendingState.Describe`.

### Verification (Claude)

- **Compile:** the net10 harness (Shared plus Core, Lucide 2.0.2, no Blueprint) builds with 0 warnings and 0 errors. All 44 Lucide icon names used were checked with `IconExists`.
- **Browser:** checked in the user's Chrome against a scratch net10 WebAssembly host, at a phone-width column (about 480px) inside a 944px window:
  - Welcome
  - Home: a $25 expense was entered with the keyboard keypad and saved with Enter, and the balance went 12,391.21 → 12,366.21
  - Add sheet
  - Transfer: $100 Savings → Everyday; USD total and spending unchanged, and both legs listed
  - Wallets carousel, Activity (search, chips, totals), You
  - Confirm sheet: opened, then dismissed with Escape
- **Defects found and fixed during this pass:**
  - The root's `overflow: hidden` was scrolled by focus moves (73px shift); it now uses `overflow: clip`.
  - The toast and the check "pop" animated opacity from 0, so they stayed invisible when Chrome paused animations in a background window. Feedback now animates only transform.
  - A Razor parse error from the `< 12 =>` pattern in `@code` was rewritten.
- **Not verified:**
  - the real .NET 11 Web and MAUI builds and the host index changes (Codex)
  - a physical phone or iOS safe areas, live mode end to end, and drag-to-dismiss on touch
- **Dark mode:** dropped in this pass; Blueprint's ThemeService is gone. This is a follow-up if wanted.

## Round 4: browser findings from Codex — READY

1. **Ribbon legend mixed denominators.** Categories showed their share of spending while "Kept" showed its share of income (demo: Home 74% + Kept 50%). Every legend percentage now uses the ribbon's own scale, `max(Income, Spent)`, so segments and numbers agree and add up to about 100%. A small "Share of income" / "Share of spending" note above the legend states the basis. `CategoryShare.Share` is unchanged and no longer used by the legend.
2. **Transfer submit needed two clicks.** The preview block was inserted only once the amount was above zero. That happened when the amount field committed on blur, so the first click on Transfer blurred the field, the preview pushed the button down, and the click missed. This is expected behaviour for a layout shift, not a control bug. The preview now renders as soon as both wallets are chosen (with amount 0 it shows current balances), so nothing moves on blur. The live "before fees" note renders with it. The Entry and Create-wallet dialogs insert nothing on blur, so they don't have the issue.

Harness build: 0 warnings and 0 errors. Not re-rendered in my preview host; please confirm on :5207 after rebuilding.

**Verified by Codex (via the live relay, on the real .NET 11 build at localhost:5207):**
- Web and Windows MAUI (`net11.0-windows10.0.19041.0`) build with zero warnings and errors.
- Transfer submits on the first click after filling the amount. The toast confirms, and total balance and monthly income/spending stay unchanged.
- The ribbon legend reads Home 37% / Kept 50% under "Share of income".
- Mobile dark at 390×844: no horizontal overflow and no browser errors.
- Desktop light theme works. Wallet creation and Activity search verified.
- Tests: 17 Spending tests passed after Round 3. The 7 PostgreSQL REST/Bolt Wallets tests passed earlier.

Codex has left the updated app open for the user. Source is stable: no further Shared changes unless requested.

## Round 3: Impeccable design pass (user request) — READY_FOR_BUILD

The user asked for the impeccable.style design skill to be applied, still on BlazorBlueprint. Its launcher downloads a binary, so it was not run; the skill's playbooks were read directly (SKILL.md, craft-floor, operate, mode-operate, polish, typeset). Spending is an **Operate** surface, so this is a refinement: it keeps the sage and ink identity, behaviour, contracts and DI. **Razor, C# and CSS all changed, so the hosts need a rebuild.**

### What changed and why (craft-floor findings)

| Finding | Fix |
|---|---|
| Eyebrow labels above headings (a ban) | Removed everywhere. Pages use title plus subtitle (`.sp-page-head__text`, `.sp-page-sub`); the sign-in story has no kicker. |
| Hero-metric template: a gradient balance card plus 4 same-size icon stat tiles | A plain **balance statement** on the ground, plus one **month panel** with 4 figures split by rules. `StatTile.razor` is deleted. |
| Icon tiles stacked in lists (feed, categories, settings rules, sign-in points, wallet-type options) | Removed. The feed and grid use an 8px category **swatch**; rules and points are plain text with bold lead-ins. `SpendingInsights.CategoryIcon` is deleted. |
| Same-size wallet cards | Wallets are **account rows** per currency in one panel, the familiar bank-app pattern. |
| Serif display face that was only the closest installed font; `clamp()` fluid type | One platform sans (`Segoe UI Variable` / system-ui / SF / Roboto) on a **fixed rem scale**: 12 / 13 / 15 / 17 / 26 / 40. Money uses tabular numerals. |
| Gradients, radial glows, decorative circles, wallet gradient strip, hover lifts on non-clickable cards | Removed. The shell is solid ink, surfaces are flat, and motion is state-only (160–240ms ease-out, honours reduced-motion). |
| Ghost cards (a border under a wide shadow) | Elevation is declared once: panels have a 1px border and no shadow. Only overlays and the mobile + button cast a shadow. |
| 3px side-tab bar on the active nav item | Removed. The active item uses a filled background. |
| "AI beige" cream ground | Replaced with a cool, sage-tinted paper ground (`#f2f4f0`), white work surfaces and a dark-ink shell. |
| Redundant type chips next to coloured amounts in the Activity grid; Demo badge repeated in sidebar and banner | The Type column is plain text. The desktop sidebar drops its badge (banner plus footer "Demo · sample data"); mobile keeps the top-bar badge. |
| Browser surfaces unthemed | Themed `::selection`, `caret-color`, `accent-color`, scrollbars (standard and WebKit), focus ring and link underline offset. |

**Signature move: the month ribbon** (`Components/MonthRibbon.razor`, Overview). One bar shows where the month's income went, with a segment per spending category and a "kept" remainder. The caption says it in words ("You spent 51% of what came in and kept USD 2,065.14", or "spent USD x more than came in"). A legend follows with swatch, category, share and amount. Each currency is drawn separately and transfers are excluded.

**Also fixed in this pass:**
- **Toasts.** Blueprint's signature is `ToastService.Success(description, title)`, and all three calls passed the title first. They now use named arguments.
- **Percentages.** Invariant `P0` rendered "50 %"; the new `SpendingInsights.Percent` renders "50%", or "<1%" for small non-zero shares.
- **Margins.** The reset (`.sp-root dl`) out-specified component margins. It is now `:where()`, so it has zero specificity.
- **Category colours.** 9 expense categories wrapped onto 6 tones (Food & drink and Entertainment collided); there are now 9 distinct tones.
- **Layout.** The chart and latest-entries split now starts at a 900px content width.

### Design system (for future work; there is no DESIGN.md yet)

- **Tokens** live on `.sp-root` in `spending.css`:
  - `--sp-ground`, `--sp-surface`, `--sp-sunken`
  - `--sp-ink`, `--sp-ink-2`, `--sp-muted`, `--sp-line`, `--sp-line-strong`
  - `--sp-accent`, `--sp-accent-soft`, `--sp-accent-line`
  - `--sp-income`, `--sp-expense`, `--sp-transfer`
  - `--sp-warn-*`, `--sp-shell-*`, and `--fs-*` type roles

  Blueprint tokens (`--primary`, `--border`, …) are remapped from these, and `.dark .sp-root` overrides them for dark mode.
- **Accent use.** The accent marks primary actions, current selection and state only. Category tones (`.sp-tone-1..9`) are data colours, used only for swatches, ribbon segments and chart series.
- **Contrast** (WCAG, computed):
  - light: muted on ground 5.8, income 5.6, expense 5.4, transfer 5.9, primary button 7.8
  - dark: muted on ground 7.2, income 8.7, expense 7.5

### Verification (Claude)

- **Compile.** The harness (net10, Blueprint 4.1.0) builds with 0 warnings and 0 errors. The parameter audit is clean.
- **Rendered.** A throwaway net10 WebAssembly preview host (scratchpad, mirroring `XFramework.Spending.Web/Program.cs`) was exercised in demo mode:
  - desktop 1280 in dark and light: Overview, Wallets, Activity and Settings
  - mobile 375 in light: Overview and the Add entry dialog (the wallet select shows its name)
  - recorded a USD 42.50 expense: balance 12,391.21 → 12,348.71, the ribbon and legend updated, and the toast appeared
- **Not visually re-checked:** the Transfer dialog after this pass, dark mode on mobile, and MAUI. Please include these in your smoke test after rebuilding. Dark mode persists via Blueprint ThemeService localStorage; use Settings → Appearance to switch.

## Round 2 fixes: needs a host rebuild (Razor changed), then retest

1. **Select triggers showed raw values.** In compositional mode, `BbSelect` falls back to `Value.ToString()` for a pre-selected value unless `DisplayTextSelector` is set. Every `BbFormFieldSelect` now sets one:
   - Entry → Wallet: "Name · USD x".
   - Transfer → From: "Name · USD x available".
   - Transfer → To: "Name · USD x".
   - Entry → Category: identity.
   - Activity → Type: `all` now shows as "All types" instead of the raw value.

   There is **no fee-wallet selector**; Transfer has only From and To (the Core `TransferCommand` takes no fee wallet). Item labels and trigger labels share the same helper, so they can't drift.
2. **Stat amounts were ellipsized.** Content breakpoints now use container queries on `.sp-content` (`container: sp-content / inline-size`) instead of viewport media queries, because the desktop sidebar takes 264px:
   - stats: 2 columns, 4 at a content width of 880px or more
   - hero row layout: 680px or more
   - overview two-column grid: 980px or more
   - activity filters row: 680px or more
   - Activity grid vs feed: grid at 820px or more

   Stat values scale with the tile (`clamp(1rem, 11.5cqi, 1.6rem)`) and wrap as a last resort; they are never ellipsized. The hero amount also scales by `cqi`. Without container-query support (iOS < 16, below the MAUI iOS 15 minimum), the single-column mobile layout applies.
   - Browser-checked in demo at :5207 (CSS reloads without a rebuild) at 1036, 1600 and 375 wide: every amount is fully visible, with 2 columns at 1036, 4 at 1600, and the phone layout plus bottom tabs at 375.
3. **Transfer preview fees.** In live mode the labels read "<wallet> after, before fees", with the note "Estimate only. Wallet fees or policies may change the final balances." Demo mode keeps exact "after" balances and shows no note. The fee note uses the new `.sp-transfer-note` style.

Re-verified: the harness compiles with 0 warnings and 0 errors. The parameter audit is clean again (`DisplayTextSelector` is a real `Func<string,string>` parameter on `BbFormFieldSelect<string>`). I have not re-checked the select fix in the browser, because the running server predates the Razor change.

## Status: ready for host integration and browser smoke

- [x] Project, `AddSpendingUi()`, `SpendingState`, live and demo backends
- [x] Root `SpendingApp`. Shell: desktop sidebar from 960px; below that, a sticky top bar and a bottom tab bar with a centre "+" button.
- [x] Sign-in screen, Overview, Wallets, Activity and Settings pages, plus the Entry, Transfer and Create-wallet dialogs
- [x] `wwwroot/spending.css` (light and dark, no web fonts or external assets). Redesigned in Round 3 (Impeccable pass).
- [x] Blueprint parameter audit: every attribute matches a real `[Parameter]` (method below)
- [ ] Browser smoke on desktop, mobile and dark mode. **Codex owns this** (it needs the hosts).

## Host integration requirements

### DI (both hosts)

```csharp
services.AddSpendingUi();   // AddBlazorBlueprintComponents (Stone/Emerald theme, radius 0.75) + scoped SpendingState
// Host must ALSO register: SpendingOptions, ISessionStore, TimeProvider (TimeProvider.System),
// and SpendingApiClient with its HttpClient (e.g. AddHttpClient<SpendingApiClient>() or a scoped new HttpClient).
```

If the host already calls `AddBlazorBlueprintComponents`, use `AddSpendingUi(registerBlueprint: false)`. Do not register Blueprint twice. `SpendingState` is scoped: one per WASM app, one per MAUI BlazorWebView.

### Root component

Render `XFramework.Spending.Shared.SpendingApp` as the single root component; there is no `Router`. Navigation is internal view state (`SpendingState.View`), so the app avoids route conflicts between the hosts. The app already contains `BbToastProvider`, `BbDialogProvider` and `BbPortalHost`. **Hosts must not add a second set.** No `@rendermode` is needed (WASM and Hybrid are interactive). `SpendingApp` calls `ThemeService.InitializeAsync()` after the first render.

### Static assets (`index.html` / `wwwroot/index.html`), in this order

```html
<link href="_content/BlazorBlueprint.Components/css/themes.css" rel="stylesheet" />
<link href="_content/BlazorBlueprint.Components/blazorblueprint.css" rel="stylesheet" />
<link href="_content/XFramework.Spending.Shared/spending.css" rel="stylesheet" />
```

- Include `<meta name="viewport" content="width=device-width, initial-scale=1, viewport-fit=cover" />`. The CSS uses `env(safe-area-inset-*)` for notches and home indicators.
- Remove the template `app.css`/Bootstrap from the hosts, or at least don't let it style `body`. `.sp-root` paints its own full-height background. Setting `body { margin: 0; }` in the host is recommended.
- Charts use Blueprint's bundled ECharts (`_content/BlazorBlueprint.Components/lib/echarts`), which is loaded lazily by the package's own JS module. There is no CDN; it works offline in MAUI.

### Packages

No new central packages. The csproj references `Microsoft.AspNetCore.Components.Web`, `BlazorBlueprint.Components` and `BlazorBlueprint.Icons.Lucide`, all already in `Directory.Packages.props`, plus `../XFramework.Spending.Core`. The csproj also adds `<SupportedPlatform Include="browser" />`.

## Behaviour contract (what the UI guarantees)

- **Live vs demo.** Live is used only after sign-in or a restored session. Demo starts only from the explicit "Explore demo" button. It shows a persistent banner ("Demo mode… changes reset when you reload"), a Demo badge in the sidebar and top bar, and "Demo session" on Settings. **The app never falls back to demo when the API fails**; load errors show a "Try again" alert.
- **Unconfigured live.** When `SpendingOptions.IsConfigured` is false (no `RoleId`), sign-in shows a warning explaining that live sign-in isn't set up and the fields are disabled. The demo stays available.
- **Errors.** `SpendingState.Describe(ex)` maps `SpendingException`, HTTP, timeout and JSON failures to readable text, and everything else to a generic message. No exception text or stack traces are shown.
- **Session loss.** If a live call clears `api.Session` (a 401, or a failed refresh), the state returns to sign-in with "Your session has ended. Sign in again to continue."
- **Idempotency.** Each Entry or Transfer dialog keeps an `IdempotencyKey`. Retrying with unchanged fields reuses the key, the button reads "Try again", and an "won't record it twice" note appears. Any field change, or a success, issues a new key. Submit is disabled and shows a loading state while saving, and the dialog can't be dismissed mid-save. Wallet creation has no key in the Core contract, so it relies only on double-submit prevention (see requests below).
- **Money.** All formatting goes through `SpendingMoney.Format`. Amounts are checked with `SpendingMoney.Validate`, then `SpendingApiClient.ValidateEntry`/`ValidateTransfer` (the same validation the client uses), plus a client-side available-balance check for expenses and transfers. The demo backend enforces no-overdraft too.
- **Currencies.** Totals are only per currency (`SpendingSummary.Calculate` per code). Overview has a currency switch when wallets span currencies. The Wallets page groups by currency. Activity totals are per-currency chips.
- **Transfers.** Only same-currency, different wallet type, own wallets (the destination list is filtered). They are excluded from income, spending, the chart and the category breakdown; Activity shows "N transfer legs excluded".
- **Time.** Months are first-of-month UTC ("UTC reporting month" is labelled on the switcher, and dates in the grid read "Date (UTC)"). The Entry dialog says "Recorded now, <UTC time>. Backdating isn't supported yet." After a successful write, the view jumps to the current month.
- **Demo data.** Generated from a fixed seed relative to `TimeProvider` now (previous and current month, Everyday/Savings in USD and a Travel fund in EUR; Cash in USD and Japan trip in JPY can be created). Writes really mutate balances and activity, and a transfer creates debit and credit legs. Repeated keys are no-ops. `Latency` (default 250 ms) can be set to `TimeSpan.Zero` in tests. Settings → "Reset demo data" reseeds after a confirm dialog.

## Requests for Core / backend (not edited: Codex owns them; Core stays unchanged for now per Codex)

1. **Transfer direction.** `SpendingEntry` has no sign or direction, so transfer legs show as unsigned amounts in a neutral colour. A `Direction` field or a signed `Amount` on the activity line would let the UI show −/+ per leg. The demo labels legs "To X" / "From X" in `Note`.
2. **Wallet creation idempotency.** `CreateWalletAsync` takes no key. Accepting an idempotency key, or treating "already exists for this type" as success, would make retries safe.
3. **Server-side overdraft message.** `400` currently maps to a generic "Check the amount, available balance, and wallet rules." A specific insufficient-funds code would allow a precise message.

## Verification evidence (Claude)

- **SDK note.** No .NET 11 SDK exists at `C:/Users/Xeon/AppData/Local/Microsoft/dotnet-11/dotnet.exe` or anywhere I could see on disk (installed: 6.0.428, 9.0.x, 10.0.100). So I did **not** build the net11.0 csproj myself. Codex reports the Web and Windows MAUI hosts building on net11 with zero warnings.
- **Compile.** A scratch harness (outside the repo) compiles this project's `.cs`/`.razor` files plus Core's `.cs` against net10.0 with BlazorBlueprint.Components 4.1.0 and Lucide 2.0.2. Result: **0 warnings, 0 errors**. The obsolete `DialogService.Confirm` was replaced with `ConfirmAsync(...).Confirmed`.
- **Parameter audit.** Reflection over Blueprint 4.1.0 and Lucide 2.0.2 lists every `[Parameter]`, inherited ones included, and every attribute on a `Bb*`/`Lucide*` tag here was checked against that list. Every attribute maps to a real parameter, except the intentional HTML pass-throughs `role="alert"` on `BbAlert` and `autocomplete` on `BbFormFieldInput`. Those go through `AdditionalAttributes`, and whether `autocomplete` reaches the inner `<input>` is unverified.
- **Icons.** Every Lucide name used was checked with `LucideIconData.IconExists` (all present).
- **Not verified by me.** Rendering, overlay behaviour, chart rendering, mobile layout and dark mode were not checked in a browser. That needs a host. Please check: dialogs with nested Select inside (`TrapFocus="false"` is set), the bottom tab bar against the toast position (toasts are `TopCenter`), the Activity grid at ≥900px versus the feed below it, and dark mode via Settings → Appearance.

## File map

- `SpendingApp.razor`: the root component (providers, splash, sign-in or shell, dialogs).
- `SpendingUiServiceCollectionExtensions.cs`: `AddSpendingUi()`.
- `Services/`
  - `SpendingState.cs`: modes, data loading, commands, error mapping, dialog requests.
  - `ISpendingBackend.cs`: the interface, plus `LiveSpendingBackend`, which passes through to `SpendingApiClient`.
  - `DemoSpendingBackend.cs`: the in-memory sample.
  - `SpendingInsights.cs`: per-currency calculations, labels and icons, plus `IdempotencyKey`.
- `Components/`: shell, brand, mode badge, month switcher, month ribbon, entry feed, tab button and empty state.
- `Pages/`: sign-in, Overview, Wallets, Activity and Settings.
- `Dialogs/`: Entry, Transfer and CreateWallet.
- `wwwroot/spending.css`: the stylesheet.
