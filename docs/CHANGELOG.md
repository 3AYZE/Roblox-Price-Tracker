# Roblox Price Tracker changelog

## v0.16.1 — Restore My Items price charts

- Restore the stock-style chart of recent observed resale prices per tracked item.
- Remove the Updated column and the Last checked sort option. Monitoring timestamps and saved history are unchanged.
- Load bounded chart histories together from local data without extra Roblox requests.

## v0.16.0 — UGC-first scanner and steadier refresh

- Open to UGC Limiteds and keep My Items and Settings as the only other main screens.
- Track Official and UGC Limiteds from My Items. Existing targets, alerts, and history are preserved; saved simulations remain accessible in Settings.
- Preserve last-seen scanner items when returning to the app or when Roblox returns an incomplete response. Label stale results clearly and remove confirmed sellouts and ineligible reprices.
- Use the existing verified in-app update channel.

## v0.15.9 — Complete marketplace answers and fairer scan rotation
- **Marketplace batches:** A collectible request larger than the endpoint's 40-ID limit was silently truncated, so IDs past the fortieth had no stock row at all. Requests are now split into bounded, sequentially paced batches and every requested ID gets an explicit answer (verified row, or an unverified row explaining why). A rate-limit cooldown skips the remaining batches instead of fanning out requests.
- **Discovery rotation:** The momentum tail rotated with a fixed stride that collapsed whenever it shared a factor with the tail length, so later scans kept hydrating the same popular-ineligible items while the tail was never reached. The stride now advances by the IDs one scan actually consumes, with a single-step fallback.
- **Regression tests:** Added deterministic coverage for a 95 → 150 and 95 → 249 creator repricing, category-specific ceilings (hat, hair, face, back, emote) and unsupported categories, small editions below 50% sell-through, half-sold stock at an acceptable price, sold-out and mismatched stock, unavailable price display, the one-year age window, empty and partially failed scans, 25 consecutive refreshes, duplicate IDs and cross-category selection, 90-ID marketplace batching, cooldown propagation across batches, and momentum coverage of the full ranked set.
- No change to saved data, update channel, scoring rules or the single-EXE updater.

## v0.15.7 — Broader UGC discovery and Official Limited resale-data recovery
- **UGC Limiteds:** Default price screen is now ≤500 R$, adjustable to 1,000/2,500/5,000 R$ or Any. This is a buyer budget filter, not an official dynamic floor or a manipulation verdict.
- **UGC discovery:** Add a single recent-community discovery page and reserve distinct ID slots across existing feeds, recent candidates and verified emote types while retaining the 120-ID per-scan hydration cap. Marketplace-verified positive original stock is still mandatory for active UGC results.
- **Official Limiteds:** Rotate the bounded 36-item resale-enrichment budget across up to 180 discovered Official assets instead of repeatedly targeting the same initial assets; reuse short-lived, in-memory evidence across scans.
- **Official RAP and sales:** Attempt modern collectible Marketplace Sales recovery when old Economy price/volume history has become demonstrably stale; obtain missing collectible IDs through anonymous public asset detail when available. Don't label historical volume as current 7-day sales. Missing RAP/sales remain unavailable; verified zero volume displays 0.
- **Official visibility:** Show compact RAP and fresh 7-day data-coverage counts in the Official scanner status.
- Preserve the existing single-EXE updater, Official/UGC isolation, item thumbnails, original-vs-resale distinction, alerts, saved data and no-cookie architecture. Synthetic regression tests cover mixed-category reserves, bounded selection, stale history, zero sales, rotated coverage and migrated collectible fallback. Live Roblox data availability still varies.


## v0.15.6 — Verified creator stock and simpler market workspaces
- UGC scanner is now **verified in-stock original inventory only**. Missing, expired, zero, sold-out, catalog-only, mismatched-ID or resale-only stock never enters active results. Includes verified Limited animation bundles, with bundles still research-only.
- Verify the candidate asset ID AND collectible ID against Marketplace; original price and remaining count must come from the matching Marketplace item. Use only a validated original-stock total, not inferred resale counts.
- Shorten primary-stock cache TTL to 30 seconds, refresh active UGC sources before 120-second display expiry, and hide stale results after failed refreshes. Revalidate current inventory AND price before simulated UGC paper entries.
- UGC table shows **PNG item · original price · stock left**. Official table shows **PNG item · lowest resale ask · RAP · 7-day sales**. Model scores, risk and resale details remain in the selected-item inspector.
- Keep the main toolbar compact, with category, stock, price, opportunity and sorting filters behind one expandable control. Default maximum UGC original price remains 1,000 R$; changing it cannot admit unverified or sold-out items.
- Overview highlights Official picks, verified in-stock UGC picks, alert count and source-specific data readiness; expired stock never becomes a market recommendation.
- Recent alerts in Tracker now open their tracked item when double-clicked; Research tabs use clearer **Item Details** and **Price History** labels.
- Deterministic tests cover malformed, mismatched, missing, sold-out and resale-only inventory, stock expiry, and the end-to-end verified discovery gate. Existing user data, alert logic, portfolios, and permanent `latest` release URL are preserved.


## v0.15.5 — UGC pricing evidence and default budget screen
- Show source-labeled numeric UGC prices in the scanner. **Verified original** is distinguished from a **catalog-only quote**, which is not proof of a purchasable item or a verified historical original cost.
- Set the UGC scanner's adjustable default maximum price to **1,000 R$** (optional 500/2,500/5,000 R$ or **Any price (research)**). Extremely expensive or confirmed price-distorted items no longer clutter the default scan. This cap is a presentation filter, not a Roblox-imposed floor or a statement of fair value.
- Include an optional **Verified originals** switch to hide catalog-only quotes. Explicit Any price mode can also show unpriced research items.
- Label unavailable resale asks as unavailable rather than substituting catalog quotes, RAP or zeros. Display verified-vs-catalog counts for clearer API coverage status.
- Keep the item inspector and selection synchronized with filters and distinguish verified creator stock, catalog-only quotes and resale asks separately.
- Add source-provenance and extreme-price regression tests. Official Limited market logic, stored items, investment safeguards and updater remain unchanged.


## v0.15.4 — Item PNG previews and clearer market scanning
- Official and UGC Limited scanner rows now display Roblox PNG item thumbnails next to names and typed IDs. The selected-item inspector includes a larger, aspect-preserving preview with an honest unavailable-image state.
- Animation packs use the separate public **bundle thumbnail** endpoint. The stand-alone animation research window also displays previews without changing any resale evidence or bundle-ID safety rules.
- The paper portfolio now shows images for saved asset positions, without storing image URLs in user trading data.
- Add a sort selector for best matches, lowest verified price, highest verified price, and alphabetical names. Missing price data is never treated as zero.
- Hide inapplicable investment actions from bundle/Official inspectors while preserving read-only Roblox links.
- Shared thumbnail loader uses batched PNG requests, separate asset/bundle caches, bounded cache lifetimes, retryable pending results, and safe rate-limit handling.
- Add tests for thumbnail response states, requested-ID isolation, empty responses, and untrusted image links. No changes to scoring, purchasing, update tag, or saved data.


## v0.15.3 — Separate Official and UGC Limited scanners
- Discover now offers **Overview**, **Official Limiteds**, and **UGC Limiteds** as separate tabs. The previous combined Live Drops list is no longer displayed.
- Official Limiteds displays Roblox-published assets, resale floor, RAP and 7-day sales. Official-only filters include below RAP, high liquidity and price drops.
- UGC Limiteds contains creator Limited assets, emotes and research-only animation bundles, with original creator-stock prices kept separate from resale asking prices. UGC filters include accessories, emotes, animation packs and verified emissive/PBR.
- Each tab refreshes only its own market data sources, preserving source-specific freshness, API pacing and cached results.
- Overview shortcuts open the appropriate separate scanner, and Analyzer back navigation returns to the correct tab.
- No changes to underlying investment scoring, local data, backups, update URLs or bundle research-only protections.
- Added deterministic tests for scanner-source isolation and source-specific refresh planning.


## v0.15.2 — Unified Live Drop Scanner and simpler navigation
- Combine Roblox-published Limiteds, UGC Limited assets, emotes and verified Limited animation packs into one **Discover → Live Drops** table with type search, verified-material filters, and an evidence-backed **Opportunities only** switch.
- Replace three overlapping Discover scanner tabs with one Live Drops tab; preserve the overview signal board and the existing specialized scanners behind the shared view. Signal-board navigation now selects the relevant Live Drops source.
- Scan animation bundles with a separate bundle-ID pipeline, bounded pagination, paced detail requests and safe HTTP 429 backoff. Recover sparse candidates only when detail metadata **or matching Marketplace collectible-stock verification** confirms Limited status. Never display a rejected or off-sale detail as active.
- Preserve the original-stock/resale-ask distinction. Bundle rows are research-only: no model score, asset analyzer, tracker misuse, or paper entry. Only verified qualifying UGC asset opportunities enable paper entry.
- Keep all user data, alerts, analysis, backup and updater behavior intact. Simplify the README and release description.
- Extend deterministic regression coverage for sparse bundle metadata, invalid detail rejection and bounded duplicate-safe pagination.


## v0.15.1 — Material-aware original-price research and animation packs
- Compare current Marketplace-verified original-stock lows **by asset type and explicit material classification** (standard, PBR, emissive or unknown). Missing material metadata is never treated as confirmed standard; titles are only search hints.
- Keep historical October–November 2026 typical category prices explicitly informational, separate from scanned observed lows and from inaccessible live official Roblox dynamic floors. Do not substitute these references for actual purchase costs, resale asks, RAP, or completed trades.
- Add an on-demand **Animation Packs** research window with separate Limited animation-bundle discovery (BundleType.Animations = 2), bounded sequential detail queries, and Marketplace Items verification for original-stock amounts. No bundle asset-ID conflation, automatic investment recommendation, Tracker alert, or paper-position action.
- Harden Market signal picks so excluded and creator-repricing evidence-review items cannot slip into the investment shortlist. Invalidate cached Hunter rows from older material-free policy versions.
- Preserve stable scanner request pacing, all user data, backup behavior, privacy, and permanent one-EXE update stream. Extend deterministic material, bundle parsing and Marketplace-verification tests.
- Source and limitations: docs/PRIMARY_PRICE_CATEGORY_RESEARCH_2026-11-17.md.


## v0.15.0 — Research-backed UGC price integrity
- Add a trusted, timestamped and backed-up local timeline of Marketplace-verified original creator prices; catalog-only snapshots do not qualify as confirmed creator price history.
- Classify UGC Hunter items as PASSED, INSUFFICIENT_PRICE_DATA, or EXCLUDED_PRICE_DISTORTION using configurable multi-signal rules rather than hardcoded item IDs, creator prices, resale asks or RAP alone.
- Hard exclusion requires verified large creator repricing, a reseller-to-creator anchor discount, and corroborating low completed resale demand, supported lower traded prices or valid independent comparables. An additional 30-day minimum observed-original-history age and seven separate volume-observation days protect newly released or sparsely observed Limiteds from false exclusions during Roblox's potential resale holding period or incomplete resale telemetry. Strong independently observed resale activity protects legitimate price rises.
- Remove legacy unverified 1.75× anchor as an exclusion gate. Excluded entries are absent from default investment rankings and paper entry selections, but remain searchable in the explicit research view.
- Use only existing resale API data; no new network requests, credentials or dependencies. Add synthetic regression coverage for source completeness, price corrections, categories and independent-demand overrides.
- Publish an evidence-labeled multi-item research report with direct public item links and documented gaps: docs/UGC_PRICE_INTEGRITY_RESEARCH_2026-11-17.md.

## v0.14.3 — UGC Primary Market category coverage
- Include eligible paid Limited emotes (asset type 61) using a single paced discovery feed while retaining the existing 120-item scan limit.
- Remove the invalid fixed 95 Robux restriction so shoulder, hat, emote and clothing Limiteds can each retain their actual verified original-sale price.
- Compute an explicitly labeled **lowest observed original-sale price per asset type in the current scan**, only using Marketplace-verified original stock; never confuse it with official Roblox category price floors, RAP or lowest resale listings.
- Add category-aware price screening, name-hint filters for possible emissive items and dance emotes, and separate original price versus resale floor labels.
- Preserve existing backoff, caching, resale scoring, state backups and crash diagnostics. The documented official price-floor endpoint requires authentication, so no anonymous app claim of a verified official floor is made.

## v0.14.2 — V2 Phase 1: stability instrumentation
- Add local fatal-error reporting, best-effort unobserved task diagnostics and previous-session unclean exit detection.
- Record UGC scan discovery, thumbnails, resale analysis and end-to-end duration, plus Official Market duration; separate bounded local metrics files.
- Keep the v0.14.1 scanner, request pacing, UI refresh behavior, cache semantics, updater and user data unchanged.
- Add deterministic tests for success, failure, cancellation, marker lifecycle and sensitive-value redaction.
- Document gated future modernization phases; no experimental parallel scanner is enabled.

## v0.14.1 — Stability recovery
- Restore the v0.13.12 scanner, request pacing, resale cache, and Hunter UI update path after reports of slower scans and crashes in v0.14.0.
- Withdraw v0.14.0's adaptive shared network scheduler, parallel feed discovery, preliminary Hunter notifications and in-flight resale request coalescing pending separate diagnosis and measured testing.
- Keep the permanent single-EXE auto-updater, desktop icon enhancements, tray-menu behavior, and all existing locally saved data unchanged.

## v0.14.0 — Withdrawn from current release
- Experimental adaptive scanner and incremental UI updates were released but rolled back in v0.14.1 following performance and crash reports. The old build is not the recommended version.

## v0.13.12
- Optimized separate small/medium icon designs and added 20, 40 and 96px DPI frames.
- Verify all ten raw icon resource images inside each built EXE and the actual downloaded GitHub release EXE.
- Request Explorer's icon cache refresh after in-app updates.

## v0.13.11
- Fixed outside-click dismissal of the background system-tray menu.

## v0.13.10
- Simplified the GitHub project page and release notes for the permanent single-EXE download.
- Shortened application metadata and removed obsolete generated/base64 artwork, redundant legacy implementation files and outdated documentation.
- Kept the original tracker-data storage and the older updater compatibility releases unchanged.

## v0.13.9
- Published one permanent Latest release containing only `RobloxPriceTracker.exe`, with built-in SHA-256 verification and in-app updates.
- Retained one-time compatibility paths for existing Stable and old Latest users.

## v0.13.8
- Introduced the cleaner Roblox-inspired icon in multiple Windows sizes and consistently named the app Roblox Price Tracker.

## v0.9.0
- Added a dedicated **Analyzer** workspace: paste any Roblox catalog URL or asset ID for a direct market deep-dive.
- Analyzer separates Roblox-observed primary price, sold/remaining supply, resale floor, RAP, seller depth, and resale volume from modeled economics.
- Added a weighted **Data Quality** grade with explicit verified/missing evidence and observation freshness instead of hiding incomplete inputs behind a score.
- Added Hunter DATA grades and evidence tooltips; the selected-drop inspector now shows freshness and source quality alongside supply.
- Added one-click **ANALYZE** from a Hunter row so scanner candidates can be promoted into deeper research without copying IDs manually.
- Added **Creator Intelligence** using a bounded sample of recent Limiteds: verified count, active/sold-out mix, average sell-through, profitable-floor rate after Roblox reseller proceeds, and median floor/cost multiple.
- Creator history is on-demand only and capped to a small sample so normal Hunter refreshes remain lightweight and avoid unnecessary Roblox requests.
- Added analyzer/catalog/data-quality/creator-track-record regressions and bumped the Lite Windows app to v0.9.0.

## v0.8.4
- Reworked UGC Hunter market data around Roblox's authoritative collectible Marketplace Items API instead of relying on incomplete catalog fields.
- Primary price, sold count, remaining stock, total stock, current resale floor, reseller availability, and collectible IDs now come from verified Roblox marketplace data when available.
- Sold-out/unpurchasable items are rejected after authoritative verification and are also blocked from catalog fallback when remaining stock is zero.
- Hunter uses the modern collectible resale endpoint directly when the collectible ID is already known, reducing stale legacy lookups and unnecessary requests.
- Reworked Hunter columns and inspector to prioritize real sold/remaining/floor/RAP/resale-volume/break-even data, with model estimates clearly separated.
- Added frozen regression references from `[ANIMATED] White Heart Aura` (asset `129868485129975`): 1,000 R$ original price, 3,000 sold, 0 remaining, 999 R$ live floor, and a 2,000 R$ reseller break-even.

## v0.8.2
- Fixed UGC Hunter showing **QUIET / OFFLINE** even while Roblox had active Limited UGC listings.
- Confirmed Roblox's current Limited search response can return placeholder `price: 0` and null purchase counts; Hunter now treats search rows as discovery IDs instead of final market data.
- Added two-stage discovery: best-selling Limited IDs are hydrated through Roblox's catalog batch-details endpoint before paid/on-sale/supply filters and resale scoring run.
- Added Roblox's anonymous CSRF challenge/retry flow to Hunter detail hydration without cookies or `.ROBLOSECURITY` credentials.
- Replaced the six-route catalog fan-out with one bounded Limited discovery request plus one detail batch, reducing HTTP 429 exposure.
- Added bounded Retry-After-aware throttling and a distinct **RATE LIMITED** state instead of mislabeling Roblox throttling as OFFLINE.
- Expanded the Hunter category filter to every UGC wearable category already supported by the scanner.
- Added four regression cases for placeholder search rows, hydrated Shop candidates, experience-only exclusion, and anonymous CSRF hydration; suite is now 33 tests.

## v0.8.1
- Expanded Hunter coverage beyond legacy accessories to layered clothing, shoes, dresses/skirts, dynamic heads, eyebrows/eyelashes, and makeup asset types.
- Stopped treating `timedOptions` metadata as an automatic experience-only exclusion.
- Added broader source diagnostics while investigating Roblox Marketplace catalog drift.

## v0.8.0
- Rebuilt **UGC Hunter** around post-sellout resale economics instead of treating fast sellout as a buy signal by itself.
- Added Roblox community-Limited reseller-share economics, including gross break-even, estimated net proceeds, net profit, and net ROI.
- Added dedicated resale-potential scoring with profitability hard gates so expensive near-sellout items with weak expected returns are capped or marked as poor entries.
- Added reseller-market enrichment for the strongest Hunter candidates, including current floor, RAP, recent resale volume, active reseller count, listing depth, liquidity, and floor-stability signals.
- Added penalties for thin or crowded resale books, unstable floors, weak resale volume, excessive purchase price, and live resale markets that do not clear break-even.
- Recalibrated scarcity and near-sellout entry timing for the paid UGC Limited market so low remaining supply helps only when demand and resale economics support it.
- Corrected Paper Portfolio market value, P/L, ROI, win rate, and profit coloring to use estimated reseller net proceeds instead of gross listing value.
- Limited resale enrichment to the strongest candidates and retained caching/bounded requests to avoid excessive Roblox API traffic.
- Added five resale-intelligence regression cases covering break-even math, expensive fast-sellout rejection, profitable/liquid ranking, unprofitable live-market rejection, and reseller-book parsing.
- Bumped the Windows application to v0.8.0 while preserving existing Hunter history, paper positions, tracker data, updater behavior, and the single-EXE release pipeline.

## v0.7.1
- Fixed the UGC Hunter startup/live-scan HTTP 400 by removing the incompatible Updated + SortAggregation query combination.
- Replaced the failing legacy Collectibles route with Accessories-first Marketplace discovery plus broader fallbacks, bounded 429 retry/backoff, and paced pagination.
- Added response-detail logging for failed Hunter catalog routes so future Roblox API changes are diagnosable without exposing credentials.
- Preserved the last successful Hunter rows and selected asset across refreshes instead of degrading the workspace when a later live request fails.
- Background Hunter refresh failures are now non-blocking when cached market data exists; first-load failures show an explicit OFFLINE state.
- Bumped the verified Windows release to v0.7.1 so the existing in-app updater can deliver the fix.

## v0.7.0
- Reorganized the desktop application into a market-terminal workspace: **Market / UGC Hunter / Tracker / Portfolio / Research / Alerts / Settings**.
- Added a live **UGC Hunter** scanner for qualifying catalog-buyable Limited UGC drops using anonymous Roblox catalog data.
- Hunter scans multiple recent collectible result pages and excludes Roblox-authored classics, free/off-sale items, timed-ownership items, and experience-only/developer-API-only sale locations.
- Added Opportunity, Entry, Risk, and Confidence scores with separate meanings instead of collapsing every signal into one opaque rating.
- Added repeated 1m/5m/15m sales-velocity tracking, acceleration/cooling classification, remaining-supply analysis, supply absorption, launch lifecycle phases, and sellout ETA.
- Hunter prefers Roblox `totalQuantity` and `unitsAvailableForConsumption` when available and can infer sold quantity from decreasing remaining supply when aggregate `purchaseCount` lags.
- Added bear/base/bull resale scenario ranges and deterministic explanation/risk text; scenario values are explicitly presented as estimates rather than guaranteed resale prices.
- Added a persistent right-side selected-drop inspector and stock-screener-style Hunter table with price, remaining supply, velocity, ETA, Opportunity, Entry, Risk, Confidence, and lifecycle phase.
- Added local Hunter history in `%LOCALAPPDATA%\RobloxPriceTracker\ugc-hunter-history.json`.
- Added a functional **Paper Portfolio**. `PAPER ENTRY` records a simulated 1-unit Hunter position with the exact model snapshot at entry and never spends Robux.
- Added paper-position persistence in `%LOCALAPPDATA%\RobloxPriceTracker\paper-portfolio.json`.
- Portfolio refreshes actual lowest reseller floors after a paper-traded item becomes resellable and calculates simulated market value, P/L, ROI, and priced-position win rate.
- Preserved the existing resale Tracker, statistical forecast/backtesting, alert engine, background monitoring, tray workflow, updater, local data formats, and single-EXE publish pipeline.

## v0.6.2
- Fixed the v0.6.1 startup failure caused by the WPF runtime failing to decode the application ICO while loading window XAML.
- Reworked icon generation to create a native Windows/WPF-compatible ICO from the canonical PNG artwork during the Windows build.
- Added build-time validation through both the Win32 icon decoder and WPF `BitmapFrame` decoder before compiling the release.
- Added a packaged EXE startup smoke test using `--background`; releases now fail if the finished WPF application cannot initialize and remain running.
- Enabled .NET single-file compression while keeping the app self-contained and requiring no separate .NET installation.
- Reduced the standalone EXE from 170,496,514 bytes in v0.6.1 to approximately 74,404,812 bytes, a reduction of about 56%.
- Preserved the embedded EXE/taskbar icon, background monitoring, updater, forecasts, watchlist data, and all existing local app-data formats.

## v0.6.0
- Added a deterministic **Market Forecast** engine for the next observed lowest reseller quote, with expected range, fair value, market direction, and confidence instead of presenting a single price as certain.
- Forecasting requires at least **8 valid local price observations**; before that the UI explicitly reports **Insufficient data**.
- Added anonymous Roblox resale-aggregate retrieval for **Recent Average Price (RAP)** and daily sales-volume history. Legacy Limiteds use the Economy resale-data endpoint; migrated collectible items can fall back through `collectibleItemId` to the Marketplace Sales resale-data endpoint.
- Added a 15-minute success cache / 5-minute failure cache for resale aggregates so normal UI refreshes do not repeatedly hammer Roblox analytics endpoints.
- Added **sales/day** and a 0–100 **liquidity score** derived from recent sale-volume aggregates and data recency.
- Forecast inputs now combine recent quote momentum, short/medium EMA behavior, robust median, log-linear trend, normalized volatility, RAP, sales liquidity, and data age.
- Added **1H / 6H / 24H target-hit probability** estimates plus an estimated time-to-target when the fitted direction supports a meaningful ETA.
- Added a persistent `forecast-history.json` backtest store outside core tracker state. Every forecast can be evaluated against the next observed reseller quote.
- Added rolling forecast quality metrics: evaluated sample count, mean absolute percentage error (MAPE), derived accuracy, and expected-range coverage.
- Expanded the stock quote board with **Forecast / Confidence / Sales per Day / Target 24H** fields plus forecast-confidence and forecast-price sorting.
- Added a dedicated Market Forecast panel to Item Details showing next forecast, fair value, expected range, direction, confidence, RAP, sales velocity, liquidity, target probabilities, ETA, and backtest performance.
- Forecast direction uses conventional market colors (green bullish / red bearish) and all forecast UI clearly labels the output as a statistical estimate rather than a guaranteed future price.
- Roblox sales inputs are aggregate RAP and daily volume series; the application does not claim to receive private or individual transaction records.
- Added five forecasting regression tests covering resale parsing, minimum-data gating, clean downtrend behavior, liquidity/confidence behavior, and persistent next-quote backtesting.

## v0.5.1
- Reworked the watchlist into a more recognizable stock-app quote board with **Last / 24H / Trend / Vs Target / Target / Low / Signal / Updated** market data.
- Added 24-hour price movement in both percent and Robux, using conventional green/red market colors.
- Added compact per-item sparklines built from locally recorded resale-price observations.
- Added a **24H change** sort mode for quickly finding the strongest movers.
- Added a **1 Hour** range alongside 24H / 7D / 30D / All History in market reports and item details.
- Upgraded price charts with range-direction coloring, hover crosshair, exact price/time quote tooltip, area fill, and target reference line.
- Updated item details to behave more like a quote page, including range-colored movement metrics and dark market-status badges.
- Added desktop-terminal keyboard controls: **F5** refresh, **Ctrl+F** search, **Ctrl+N** track asset, **Ctrl+,** settings, **Enter** details, **Delete** remove, and **Esc** close details.
- Renamed the presentation to **RPT MARKETS / ROBLOX MARKET WATCH** while preserving the original mouse artwork and the existing background/startup/update systems.
- Switched displayed version/backup metadata to the executable's runtime version so future releases stay synchronized automatically.

## v0.4.2
- Restored the exact original mouse artwork supplied for Roblox Price Tracker branding instead of the later cropped/tiny logo treatment.
- Regenerated the Windows multi-size `.ico` from the original mouse image for the EXE, taskbar, and WPF window icon.
- Unified the sidebar/menu/dialog PNG resources around the original mouse artwork so the branding stays consistent throughout the application.
- Bumped the desktop application and diagnostics metadata to v0.4.2 so the corrected icon build can be published as a distinct verified update.

## v0.4.1
- Fixed the Price History item/range selectors using a fully custom dark WPF ComboBox template so Windows light-theme chrome no longer produces white unreadable dropdowns.
- Increased Price History title, metric, table, and header contrast for better readability against the market-terminal background.
- Corrected the sidebar brand icon by using the dedicated logo asset with a larger native-proportion container instead of the clipped menu artwork.
- Added an optional in-app GitHub Release updater with automatic six-hour checks and a manual **Check for Update** action in Settings.
- Added staged update downloads under the local app-data directory, Windows PE validation, SHA-256 verification, writable-install-location validation, restart-to-install replacement, and safe preservation of watchlist/history/settings.
- Added a versioned GitHub Release workflow that only publishes when the application version is new and attaches `RobloxPriceTracker.exe` plus `RobloxPriceTracker.exe.sha256` after the Windows build and regression suite succeed.
- Added private-release support through optional `RPT_GITHUB_TOKEN` and configurable release source through `RPT_UPDATE_REPOSITORY`, without embedding GitHub credentials into the EXE.
- Published v0.4.1 after a clean Windows build with 0 warnings / 0 errors and 19/19 regression tests passing.

## v0.4.0
- Redesigned the application around a professional dark **market-terminal / stock-dashboard** visual system.
- Added a compact quote tape for tracked items, near-target signals, target hits, and Roblox API health.
- Reworked the watchlist into a denser quote board with **Last / Vs Target / Target / Session Low / Signal / Updated** information.
- Added finance-style signal colors: green for target hits, amber for near-target items, and red/orange for market/data issues.
- Reworked price-history rendering with a dark trading chart, subtle area fill, grid, compact price labels, and target reference line.
- Restyled Add Item as an asset verification/target-entry workflow and Item Details as a market quote/history view.
- Preserved search, filters, sorting, empty states, report metrics/export, diagnostics, startup/background controls, tray monitoring, and persistent alerts.
- Updated executable metadata and diagnostics to v0.4.0.
- Validated the redesign through the repository's Windows GitHub Actions build/test/single-EXE pipeline.

## v0.3.3
- Added per-user **Start with Windows** registration through HKCU with automatic moved-EXE path repair.
- Added `--startup` and optional `--background` launch modes with configurable 0-120 second startup delay.
- Added background startup with no main-window requirement, close-to-tray control, tray startup toggle, and monitoring-state tray text.
- Added second-instance activation so opening the EXE while it is already running brings the existing window forward.
- Added creator attribution for [3AYZE](https://github.com/3AYZE) in the UI, README, and executable metadata.

## v0.3.0
- Reworked the WPF application shell and navigation into a denser business dashboard.
- Added thumbnail presentation through Roblox's public asset thumbnail endpoint.
- Added watchlist search, status filtering, sorting, target-distance text, near-target status, issue state, and empty states.
- Reworked Add Item into a verify-first workflow with item identity and current-market preview.
- Reworked Item Details with range controls, current/target/tracked-low metrics, range low/high/change, and chart target line.
- Reworked Reports with 24h/7d/30d/all ranges, metrics, CSV export.
- Added settings diagnostics and ZIP backup creation.
- Added a dependency-free Windows tray workflow with alert balloons, open/check/pause-resume/exit actions, and optional close-to-tray behavior.
- Serialized GUI-triggered/automatic check entry to reduce overlapping poll races.
- Preserved v0.2.7 self-contained single-file publish flow and the existing persistent state format.