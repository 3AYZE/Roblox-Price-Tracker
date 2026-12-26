using System.Collections.Concurrent;

namespace RobloxPriceTracker.Gui;

/// <summary>
/// v0.8 Hunter implementation. The scan is still anonymous/catalog based, but ranking is
/// driven by estimated post-sellout resale economics. Only the strongest modeled candidates
/// are enriched with Roblox resale aggregates and reseller-book depth so normal refreshes do
/// not fan out into unbounded marketplace requests.
/// </summary>
public sealed class UgcHunterService
{
    private static readonly string[] SearchEndpoints =
    [
        // Collectibles is the authoritative marketplace bucket for Limited / collectible items.
        // Starting here avoids losing current UGC Limiteds behind the much broader Accessories feed.
        "https://catalog.roblox.com/v1/search/items/details?Category=2&SortType=3&Limit=30",
        "https://catalog.roblox.com/v1/search/items/details?Category=2&SortType=2&SortAggregation=1&Limit=30",
        // Broader community/accessory/clothing routes are fallbacks for Roblox catalog drift.
        "https://catalog.roblox.com/v1/search/items/details?Category=13&SortType=3&Limit=30",
        "https://catalog.roblox.com/v1/search/items/details?Category=11&Subcategory=19&SortType=3&Limit=30",
        "https://catalog.roblox.com/v1/search/items/details?Category=3&SortType=3&Limit=30",
        "https://catalog.roblox.com/v1/search/items/details?Category=1&SortType=3&Limit=30"
    ];

    private const int MaxPagesPerScan = 3;
    private const int ResaleEnrichmentLimit = 8;
    private const int PreferredCandidateCount = 8;
    private static readonly TimeSpan ResaleEvidenceLifetime = TimeSpan.FromMinutes(30);
    private readonly ConcurrentDictionary<long, ResaleSalesEvidence> _resaleSalesEvidence = new();
    private readonly HttpClient _httpClient;
    private readonly RobloxUgcDiscoveryService _discoveryService;
    private readonly RobloxThumbnailService _thumbnailService;
    private readonly RobloxResaleDataService _resaleDataService;
    private readonly RobloxResellerDataService _resellerDataService;
    private readonly AppLogger _logger;
    private readonly ScanDiagnostics? _scanDiagnostics;
    private readonly string _historyPath;
    private readonly UgcPriceIntegrityLedger _integrityLedger;
    private UgcCategoryBuyingPricePolicy.Configuration _buyingPriceRules = new();
    private long _resaleEnrichmentRotation;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Dictionary<long, List<UgcHunterObservation>> _history = new();
    private bool _initialized;
    private readonly object _priorityGate = new();
    private long[] _priorityAssetIds = [];

    public void SetCategorySearchSlots(int slots) => _discoveryService.SetCategorySearchSlots(slots);

    public void PrioritizeAsset(long assetId)
    {
        if (assetId <= 0) return;
        lock (_priorityGate)
            Volatile.Write(ref _priorityAssetIds, new[] { assetId }
                .Concat(_priorityAssetIds.Where(id => id != assetId)).Take(8).ToArray());
    }

    internal void SeedResaleEvidence(IEnumerable<UgcHunterItem> rows)
    {
        foreach (var row in rows) RememberResaleEvidence(row);
    }

    private void RememberResaleEvidence(UgcHunterItem item)
    {
        if (item.AssetId <= 0 || item.ResaleEvidenceAtUtc is not { } observedAt) return;
        _resaleSalesEvidence[item.AssetId] = new ResaleSalesEvidence(item.SalesLast7d,
            item.SalesLast30d, item.HasRecentResaleVolume, item.VerifiedCompletedResales30d,
            item.ResaleVolumeEvidenceDays, observedAt);
    }

    // Resale enrichment covers only a bounded set of assets per scan. Keep the
    // latest verified sales evidence so other rows do not flip between hidden
    // and visible on scans that did not request resale data again.
    internal UgcHunterItem ApplyCachedResaleEvidence(UgcHunterItem item, DateTimeOffset now)
    {
        if (!_resaleSalesEvidence.TryGetValue(item.AssetId, out var evidence)) return item;
        if (evidence.ObservedAtUtc > now || now - evidence.ObservedAtUtc > ResaleEvidenceLifetime)
        {
            _resaleSalesEvidence.TryRemove(item.AssetId, out _);
            return item;
        }
        return item with
        {
            SalesLast7d = evidence.SalesLast7d,
            SalesLast30d = evidence.SalesLast30d,
            HasRecentResaleVolume = evidence.HasRecentResaleVolume,
            VerifiedCompletedResales30d = evidence.VerifiedCompletedResales30d,
            ResaleVolumeEvidenceDays = evidence.ResaleVolumeEvidenceDays,
            ResaleEvidenceAtUtc = evidence.ObservedAtUtc
        };
    }

    private sealed record ResaleSalesEvidence(double SalesLast7d, double SalesLast30d,
        bool HasRecentResaleVolume, double? VerifiedCompletedResales30d,
        int ResaleVolumeEvidenceDays, DateTimeOffset ObservedAtUtc);

    public UgcHunterService(HttpClient httpClient, RobloxThumbnailService thumbnailService, AppLogger logger, string dataDirectory, ScanDiagnostics? scanDiagnostics = null)
    {
        _scanDiagnostics = scanDiagnostics;
        _httpClient = httpClient;
        _discoveryService = new RobloxUgcDiscoveryService(httpClient, logger,
            progressPath: Path.Combine(dataDirectory, "ugc-search-progress.json"));
        _thumbnailService = thumbnailService;
        _resaleDataService = new RobloxResaleDataService(httpClient, logger);
        _resellerDataService = new RobloxResellerDataService(httpClient, logger);
        _logger = logger;
        _historyPath = Path.Combine(dataDirectory, "ugc-hunter-history.json");
        _integrityLedger = new UgcPriceIntegrityLedger(dataDirectory, logger);
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_initialized) return;
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_initialized) return;
            if (File.Exists(_historyPath))
            {
                try
                {
                    await using var stream = File.OpenRead(_historyPath);
                    var persisted = await JsonSerializer.DeserializeAsync<List<UgcHunterObservation>>(stream, cancellationToken: cancellationToken).ConfigureAwait(false)
                        ?? new List<UgcHunterObservation>();
                    var cutoff = DateTimeOffset.UtcNow.AddHours(-24);
                    foreach (var group in persisted.Where(x => x.ObservedAtUtc >= cutoff).GroupBy(x => x.AssetId))
                        _history[group.Key] = group.OrderBy(x => x.ObservedAtUtc).TakeLast(360).ToList();
                }
                catch (Exception ex)
                {
                    _logger.Error($"UGC Hunter history could not be loaded: {ex.Message}");
                }
            }
            await _integrityLedger.InitializeAsync(cancellationToken).ConfigureAwait(false);
            _buyingPriceRules = await UgcCategoryBuyingPricePolicy.LoadAsync(
                Path.GetDirectoryName(_historyPath)!, _logger, cancellationToken).ConfigureAwait(false);
            _initialized = true;
        }
        finally
        {
            _gate.Release();
        }
    }

    public Task<UgcHunterMarketSnapshot> RefreshAsync(CancellationToken cancellationToken = default,
        IProgress<UgcHunterMarketSnapshot>? progress = null, IReadOnlyList<long>? recheckAssetIds = null,
        IReadOnlyList<RobloxUgcCatalogCandidate>? savedStock = null) =>
        _scanDiagnostics is null
            ? RefreshCoreAsync(cancellationToken, progress, recheckAssetIds, savedStock)
            : _scanDiagnostics.MeasureAsync("ugc-full",
                token => RefreshCoreAsync(token, progress, recheckAssetIds, savedStock), cancellationToken);

    private async Task<UgcHunterMarketSnapshot> RefreshCoreAsync(CancellationToken cancellationToken,
        IProgress<UgcHunterMarketSnapshot>? progress, IReadOnlyList<long>? recheckAssetIds,
        IReadOnlyList<RobloxUgcCatalogCandidate>? savedStock)
    {
        await InitializeAsync(cancellationToken).ConfigureAwait(false);
        var now = DateTimeOffset.UtcNow;
        var discovered = _scanDiagnostics is null
            ? await FetchCandidatesAsync(now, cancellationToken, recheckAssetIds, savedStock).ConfigureAwait(false)
            : await _scanDiagnostics.MeasureAsync("ugc-discovery-verify",
                token => FetchCandidatesAsync(now, token, recheckAssetIds, savedStock), cancellationToken).ConfigureAwait(false);
        var raw = discovered.Items;

        var baseline = new List<UgcHunterItem>(raw.Count);
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // Rotating discovery leaves many assets unseen for days. Prune the
            // entire short-term velocity store, not just this scan's assets.
            // The separate durable creator-price ledger is never pruned here.
            RollingObservationRetention.Prune(_history, now.AddHours(-24), static x => x.ObservedAtUtc);
            foreach (var candidate in raw)
            {
                if (!_history.TryGetValue(candidate.AssetId, out var observations))
                {
                    observations = new List<UgcHunterObservation>();
                    _history[candidate.AssetId] = observations;
                }

                var observation = new UgcHunterObservation(
                    candidate.AssetId,
                    candidate.PurchaseCount,
                    candidate.UnitsAvailable,
                    candidate.Price,
                    candidate.FavoriteCount,
                    candidate.ObservedAtUtc)
                {
                    VerifiedOriginalStock = candidate.PrimaryMarketVerified,
                    VerifiedTotal = candidate.TotalQuantity,
                    CreatorId = candidate.CreatorId,
                    CollectibleItemId = candidate.CollectibleItemId
                };

                if (observations.Count == 0 ||
                    candidate.ObservedAtUtc - observations[^1].ObservedAtUtc >= TimeSpan.FromSeconds(20))
                    observations.Add(observation);
                else if (candidate.ObservedAtUtc > observations[^1].ObservedAtUtc)
                    observations[^1] = observation;

                observations.RemoveAll(x => now - x.ObservedAtUtc > TimeSpan.FromHours(24));
                if (observations.Count > 360) observations.RemoveRange(0, observations.Count - 360);

                baseline.Add(ApplyCachedResaleEvidence(Analyze(candidate, observations, null), now));
            }

            await PersistLockedAsync(cancellationToken).ConfigureAwait(false);
            // Only marketplace-verified original listings enter the trusted
            // long-term history. Catalog-only quotes and prior UI price anchors
            // are NOT retroactively treated as verified creator prices.
            foreach (var candidate in raw)
            {
                if (!candidate.PrimaryMarketVerified || candidate.UnitsAvailable is not > 0)
                    continue;
                _integrityLedger.Observe(new UgcPriceIntegrityPolicy.PrimaryPriceObservation(
                    candidate.AssetId, candidate.CreatorId, candidate.AssetType,
                    candidate.Price, candidate.UnitsAvailable, candidate.ObservedAtUtc, true,
                    "RobloxMarketplacePrimary"));
            }
            await _integrityLedger.SaveIfChangedAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }

        // The stock/price screen has all necessary original-market evidence.
        // Publish research rows before image or resale requests; never publish
        // a provisional buy recommendation or paper-entry qualification.
        var screened = baseline.Select(x => ApplyBuyingPrice(ApplyPriceIntegrity(x, now), now)).ToArray();
        if (progress is not null)
        {
            var preview = screened.Select(x => x with { Recommendation = "DATA REVIEW" }).ToArray();
            progress.Report(new UgcHunterMarketSnapshot(preview,
                new UgcMarketState("SCANNING", preview.Length, 0, 0, "Loading resale evidence…"), now)
            {
                PriceIntegrityPolicyVersion = 7,
                IsPartial = discovered.IsPartial,
                InvalidatedAssetIds = discovered.InvalidatedAssetIds,
                DirectChecks = discovered.DirectChecks,
                Activity = discovered.Activity
            });
        }

        // Existing bounded image and resale requests can proceed independently.
        var thumbnailTask = LoadScanThumbnailsAsync(screened.Where(x => x.IsLiveScannerEligible && !x.StockOnlyRecheck)
            .Select(x => x.AssetId), cancellationToken);
        var resaleTask = _scanDiagnostics is null
            ? EnrichResaleEvidenceAsync(baseline, screened, now, cancellationToken)
            : _scanDiagnostics.MeasureAsync("ugc-resale-analysis",
                token => EnrichResaleEvidenceAsync(baseline, screened, now, token), cancellationToken);
        await Task.WhenAll(thumbnailTask, resaleTask).ConfigureAwait(false);
        var thumbnails = await thumbnailTask.ConfigureAwait(false);
        var enriched = (await resaleTask.ConfigureAwait(false)).Select(x =>
            thumbnails.TryGetValue(x.AssetId, out var url) ? x with { ThumbnailUrl = url } : x).ToArray();
        // The observed primary low is scoped to this scan, per exact asset type.
        // Never substitute seller floor/RAP, or call it Roblox's official floor.
        var lowest = UgcCategoryPrimaryPricePolicy.FindLowestObservedOriginalPricesByMaterial(
            enriched.Select(x => new UgcCategoryPrimaryPricePolicy.OriginalOffer(
                x.AssetId, x.AssetType, x.Price, x.PrimaryMarketVerified, x.UnitsAvailable,
                x.IsEmissive, x.IsPbr)));
        var ranked = enriched
            .Select(x => x with
            {
                LowestObservedPrimaryByType = lowest.TryGetValue(
                    new UgcCategoryPrimaryPricePolicy.MaterialCategory(x.AssetType, x.MaterialClass),
                    out var low) ? low : null
            })
            .Select(x => ApplyPriceIntegrity(x, now))
            .Select(x => ApplyBuyingPrice(x, now))
            .Select(x => x.StockOnlyRecheck ? x with { Recommendation = "DATA REVIEW" } : x)
            .OrderBy(x => x.IsGoodBuyingPrice && !x.IsExcludedPriceDistortion ? 0 : 1)
            .ThenByDescending(x => x.ResalePotentialScore)
            .ThenByDescending(x => x.EntryScore)
            .ThenBy(x => x.SelloutEta ?? TimeSpan.MaxValue)
            .ToArray();

        _logger.Info($"UgcHunterService.RefreshCoreAsync: candidates={ranked.Length}, buying-price good={ranked.Count(x => x.IsGoodBuyingPrice)}, " +
            $"above={ranked.Count(x => x.BuyingPriceClassification == UgcCategoryBuyingPricePolicy.Above)}, " +
            $"repriced={ranked.Count(x => x.EarlierLowerVerifiedOriginalPrice is not null && x.BuyingPriceClassification == UgcCategoryBuyingPricePolicy.Above)}, " +
            $"insufficient={ranked.Count(x => x.BuyingPriceClassification == UgcCategoryBuyingPricePolicy.Insufficient)}; " +
            "decision=exclude above/unknown from buying ranks; next=inspect item reference and Marketplace proof in research.");

        return new UgcHunterMarketSnapshot(ranked, BuildMarketState(ranked), now)
        {
            PriceIntegrityPolicyVersion = 7,
            IsPartial = discovered.IsPartial,
            InvalidatedAssetIds = discovered.InvalidatedAssetIds,
            DirectChecks = discovered.DirectChecks,
            Activity = discovered.Activity
        };
    }

    private async Task<IReadOnlyDictionary<long, string>> LoadScanThumbnailsAsync(
        IEnumerable<long> assetIds, CancellationToken cancellationToken)
    {
        try
        {
            return _scanDiagnostics is null
                ? await _thumbnailService.GetAssetThumbnailUrlsAsync(assetIds, cancellationToken).ConfigureAwait(false)
                : await _scanDiagnostics.MeasureAsync("ugc-thumbnails",
                    token => _thumbnailService.GetAssetThumbnailUrlsAsync(assetIds, token),
                    cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.Info($"UGC thumbnail request incomplete: {ex.Message}");
            return new Dictionary<long, string>();
        }
    }

    private UgcHunterItem ApplyBuyingPrice(UgcHunterItem item, DateTimeOffset now)
    {
        var current = new UgcPriceIntegrityPolicy.PrimaryPriceObservation(
            item.AssetId, item.CreatorId, item.AssetType, item.Price,
            item.UnitsAvailable, item.ObservedAtUtc, item.PrimaryMarketVerified, "RobloxMarketplacePrimary");
        var result = UgcCategoryBuyingPricePolicy.Evaluate(
            current, item.MaterialClass, _integrityLedger.History(item.AssetId), _buyingPriceRules);
        var updated = item with
        {
            BuyingPriceClassification = result.Classification,
            BuyingPriceCeiling = result.CeilingRobux,
            BuyingPriceExplanation = result.Explanation,
            EarlierLowerVerifiedOriginalPrice = result.EarlierVerifiedPrice
        };
        if (result.IsGoodBuyingPrice) return updated;
        return updated with
        {
            Recommendation = item.IsExcludedPriceDistortion ? "EXCLUDED" :
                result.Classification == UgcCategoryBuyingPricePolicy.Above ? result.StatusText : "DATA REVIEW",
            OpportunityScore = 0,
            ResalePotentialScore = 0,
            EntryScore = 0,
            ProfitabilityScore = 0,
            ProjectedNetRoi = 0,
            EntryWindow = result.Classification == UgcCategoryBuyingPricePolicy.Above ? "OVER PRICE" : "VERIFY"
        };
    }

    private UgcHunterItem ApplyPriceIntegrity(UgcHunterItem item, DateTimeOffset now)
    {
        var current = new UgcPriceIntegrityPolicy.PrimaryPriceObservation(
            item.AssetId, item.CreatorId, item.AssetType, item.Price,
            item.UnitsAvailable, item.ObservedAtUtc, item.PrimaryMarketVerified,
            "RobloxMarketplacePrimary");
        var market = new UgcPriceIntegrityPolicy.ResaleEvidence(
            item.CurrentResaleFloor,
            item.RecentAveragePrice,
            item.VerifiedCompletedResales30d,
            item.VerifiedDailyAverageResaleMedian30d,
            item.ResalePriceEvidenceDays,
            VolumeEvidenceDays: item.ResaleVolumeEvidenceDays);
        var decision = UgcPriceIntegrityPolicy.Evaluate(
            current, _integrityLedger.History(item.AssetId),
            market, _integrityLedger.Configuration);
        var updated = item with
        {
            PriceIntegrityClassification = decision.Classification,
            PriceIntegrityReasonCodes = decision.ReasonCodes,
            PriceIntegrityExplanation = decision.Explanation,
            EarliestVerifiedOriginalPrice = decision.EarliestVerifiedPrimaryPrice,
            VerifiedCreatorPriceMultiple = decision.CreatorPriceMultiple
        };
        // Catalog search/detail quotes are useful for research, not verified
        // original-stock costs. Never advertise these as actionable deals.
        if (!item.PrimaryMarketVerified)
            return updated with
            {
                Recommendation = "DATA REVIEW",
                OpportunityScore = Math.Min(updated.OpportunityScore, 49),
                ResalePotentialScore = Math.Min(updated.ResalePotentialScore, 49),
                EntryScore = Math.Min(updated.EntryScore, 49),
                EntryWindow = "VERIFY"
            };

        if (decision.IsExcluded)
        {
            _logger.Info($"UGC excluded from investment ranking: asset {item.AssetId}; " +
                $"reason codes {string.Join(",", decision.ReasonCodes)}");
            return updated with
            {
                Recommendation = "EXCLUDED",
                OpportunityScore = 0,
                ResalePotentialScore = 0,
                EntryScore = 0,
                ProfitabilityScore = 0,
                ProjectedNetRoi = 0,
                EntryWindow = "EXCLUDED"
            };
        }

        // Large observed repricing without enough corroboration must never
        // produce a creator-anchor-based BUY label, while remaining searchable.
        if (decision.Classification == UgcPriceIntegrityPolicy.Insufficient &&
            decision.ReasonCodes.Contains("LARGE_VERIFIED_REPRICING"))
            return updated with
            {
                Recommendation = "DATA REVIEW",
                OpportunityScore = Math.Min(updated.OpportunityScore, 49),
                ResalePotentialScore = Math.Min(updated.ResalePotentialScore, 49),
                EntryWindow = "REVIEW"
            };

        return updated;
    }

    private async Task<IReadOnlyList<UgcHunterItem>> EnrichResaleEvidenceAsync(
        IReadOnlyList<UgcHunterItem> baseline,
        IReadOnlyList<UgcHunterItem> screened,
        DateTimeOffset observedAtUtc,
        CancellationToken cancellationToken)
    {
        if (baseline.Count == 0) return baseline;
        // The exact same strict price, freshness, supply and age requirements
        // used by the live scanner also bound resale requests.
        var selectionCandidates = screened.Where(x => x.IsLiveScannerEligible && !x.StockOnlyRecheck)
            .Select(item => new UgcResaleEnrichmentSelectionPolicy.Candidate(
                item.AssetId, item.AssetType, item.PrimaryMarketVerified,
                item.IsGoodBuyingPrice, item.UnitsAvailable, item.TotalSupply,
                item.ObservationCount, item.VelocityPerMinute,
                item.ResalePotentialScore, item.EntryScore)).ToArray();
        var selectedCandidates = UgcResaleEnrichmentSelectionPolicy.Select(
            selectionCandidates, ResaleEnrichmentLimit,
            Interlocked.Increment(ref _resaleEnrichmentRotation) - 1);
        var itemsById = baseline.ToDictionary(x => x.AssetId);
        var selected = selectedCandidates.Select(x => itemsById[x.AssetId]).ToArray();
        var buyingReadyCount = selectedCandidates.Count(x => x.IsBuyingCandidate);
        var categoryCount = selectedCandidates.Select(x => x.AssetType).Distinct().Count();
        _logger.Info($"UgcHunterService.EnrichResaleEvidenceAsync: selected={selected.Length}/{ResaleEnrichmentLimit}, " +
            $"buying-pool={selectionCandidates.Count(x => x.IsBuyingCandidate)}, " +
            $"research-pool={selectionCandidates.Count(x => !x.IsBuyingCandidate)}, " +
            $"buying-ready={buyingReadyCount}, research={selected.Length - buyingReadyCount}, " +
            $"categories={categoryCount}; decision=use the full bounded budget for verified in-ceiling stock first; " +
            "research-only candidates fill unused capacity; next=collect resale evidence and re-evaluate all buy gates.");

        var tasks = selected.Select(async item =>
        {
            try
            {
                var market = !string.IsNullOrWhiteSpace(item.CollectibleItemId)
                    ? await _resaleDataService.GetModernAsync(item.AssetId, item.CollectibleItemId, cancellationToken).ConfigureAwait(false)
                    : await _resaleDataService.GetAsync(item.AssetId, cancellationToken).ConfigureAwait(false);
                RobloxResellerMarketData? book = null;
                var collectibleId = market.CollectibleItemId ?? item.CollectibleItemId;
                if (!string.IsNullOrWhiteSpace(collectibleId))
                    book = await _resellerDataService.GetAsync(item.AssetId, collectibleId, cancellationToken).ConfigureAwait(false);
                var updated = ApplyResaleEvidence(item, market, book);
                RememberResaleEvidence(updated);
                return updated;
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.Error($"UGC Hunter resale enrichment failed for asset {item.AssetId}: {ex.Message}");
                return item;
            }
        });

        var enriched = await Task.WhenAll(tasks).ConfigureAwait(false);
        var byId = enriched.ToDictionary(x => x.AssetId);
        return baseline.Select(x => byId.TryGetValue(x.AssetId, out var replacement) ? replacement : x).ToArray();
    }

    private async Task<(List<UgcRawCatalogItem> Items, bool IsPartial, IReadOnlyList<long> InvalidatedAssetIds, IReadOnlyDictionary<long, UgcDirectCheck> DirectChecks, UgcScanActivity? Activity)> FetchCandidatesAsync(DateTimeOffset observedAtUtc, CancellationToken cancellationToken, IReadOnlyList<long>? recheckAssetIds, IReadOnlyList<RobloxUgcCatalogCandidate>? savedStock)
    {
        // Roblox search is discovery-only: current Collectible rows can contain placeholder
        // price/sales fields. Hydrate IDs through batch details before filtering/scoring.
        var discovery = savedStock is { Count: > 0 }
            ? await _discoveryService.RecheckSavedAsync(savedStock, cancellationToken).ConfigureAwait(false)
            : await _discoveryService.DiscoverAsync(cancellationToken, Volatile.Read(ref _priorityAssetIds), recheckAssetIds).ConfigureAwait(false);
        var eligible = discovery.Items
            .Where(item => UgcHunterEntryPricePolicy.IsEligiblePrimaryPrice(item.Price))
            .ToArray();
        var excludedByEntryPrice = discovery.Items.Count - eligible.Length;
        if (excludedByEntryPrice > 0)
            _logger.Info($"UGC Hunter excluded {excludedByEntryPrice} items without a positive original-sale price.");

        return (eligible.Select(item => new UgcRawCatalogItem(
            item.AssetId,
            item.Name,
            item.CreatorName,
            item.CreatorId,
            item.AssetType,
            item.Category,
            item.Price,
            item.PurchaseCount,
            item.UnitsAvailable,
            item.TotalQuantity,
            item.FavoriteCount,
            item.VerifiedAtUtc ?? observedAtUtc,
            item.CollectibleItemId,
            item.LowestResalePrice,
            item.HasResellers,
            item.PrimaryMarketVerified,
            item.IsEmissive,
            item.IsPbr,
            item.CreatedAtUtc, item.StockOnlyRecheck)).ToList(), discovery.IsPartial, discovery.InvalidatedAssetIds, discovery.DirectChecks, discovery.Activity);
    }
    private async Task<HttpResponseMessage> SendSearchRequestWithRetryAsync(string url, CancellationToken cancellationToken)
    {
        const int maxAttempts = 2;
        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, url);
            request.Headers.Accept.ParseAdd("application/json");
            request.Headers.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");

            var response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode != System.Net.HttpStatusCode.TooManyRequests || attempt == maxAttempts - 1)
                return response;

            var retryAfter = RetryAfterHeader.GetDelay(response, DateTimeOffset.UtcNow) ?? TimeSpan.FromMilliseconds(900);
            var delay = TimeSpan.FromMilliseconds(Math.Clamp(retryAfter.TotalMilliseconds, 500, 5000));
            response.Dispose();
            _logger.Info($"UGC Hunter rate limited by Roblox; retrying after {delay.TotalMilliseconds:N0} ms.");
            await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
        }

        throw new InvalidOperationException("UGC Hunter retry loop ended unexpectedly.");
    }

    private static async Task<string?> ReadResponseDetailAsync(HttpResponseMessage response, CancellationToken cancellationToken)
    {
        try
        {
            var text = (await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false))
                .Replace('\r', ' ')
                .Replace('\n', ' ')
                .Trim();
            if (text.Length == 0) return null;
            return text.Length <= 220 ? text : text[..220] + "…";
        }
        catch
        {
            return null;
        }
    }

    private static bool TryParseCandidate(JsonElement element, DateTimeOffset observedAtUtc, out UgcRawCatalogItem item)
    {
        item = default!;
        if (!TryGetInt64(element, "id", out var id) || id <= 0) return false;
        if (!TryGetInt32(element, "price", out var price) || price <= 0) return false;
        if (!string.Equals(GetString(element, "itemType"), "Asset", StringComparison.OrdinalIgnoreCase)) return false;

        var creatorId = TryGetInt64(element, "creatorTargetId", out var parsedCreator) ? parsedCreator : 0;
        if (creatorId == 1) return false;

        var restrictions = GetStringArray(element, "itemRestrictions");
        if (!restrictions.Any(x =>
                x.Equals("Limited", StringComparison.OrdinalIgnoreCase) ||
                x.Equals("LimitedUnique", StringComparison.OrdinalIgnoreCase) ||
                x.Equals("Collectible", StringComparison.OrdinalIgnoreCase))) return false;

        var assetType = TryGetInt32(element, "assetType", out var parsedAssetType) ? parsedAssetType : 0;
        if (!IsAvatarAccessory(assetType)) return false;
        if (TryGetBoolean(element, "isOffSale", out var isOffSale) && isOffSale) return false;

        var priceStatus = GetString(element, "priceStatus");
        if (priceStatus is not null &&
            (priceStatus.Equals("OffSale", StringComparison.OrdinalIgnoreCase) ||
             priceStatus.Equals("Off Sale", StringComparison.OrdinalIgnoreCase) ||
             priceStatus.Equals("Free", StringComparison.OrdinalIgnoreCase))) return false;

        var saleLocationType = GetString(element, "saleLocationType");
        if (!string.IsNullOrWhiteSpace(saleLocationType) && !saleLocationType.StartsWith("Shop", StringComparison.OrdinalIgnoreCase)) return false;

        // TimedOptions describes rental-duration purchase choices for supported avatar items.
        // It is not an experience-only acquisition signal, so it must not suppress a valid Limited.

        long? unitsAvailable = TryGetInt64(element, "unitsAvailableForConsumption", out var units) ? Math.Max(0, units) : null;
        long? totalQuantity = TryGetInt64(element, "totalQuantity", out var total) && total > 0 ? total : null;
        var statuses = GetStringArray(element, "itemStatus");
        var hasSaleFlag = statuses.Any(x => x.Equals("Sale", StringComparison.OrdinalIgnoreCase) || x.Equals("SaleTimer", StringComparison.OrdinalIgnoreCase));
        if (unitsAvailable is not > 0 && !hasSaleFlag) return false;

        var purchaseCount = TryGetInt64(element, "purchaseCount", out var purchases) ? Math.Max(0, purchases) : 0;
        if (totalQuantity is { } knownTotal && unitsAvailable is { } remaining)
            purchaseCount = Math.Max(purchaseCount, Math.Max(0, knownTotal - remaining));

        var favorites = TryGetInt64(element, "favoriteCount", out var favs) ? Math.Max(0, favs) : 0;
        item = new UgcRawCatalogItem(
            id,
            GetString(element, "name") ?? $"Asset {id}",
            GetString(element, "creatorName") ?? "Unknown creator",
            creatorId,
            assetType,
            CategoryName(assetType),
            price,
            purchaseCount,
            unitsAvailable,
            totalQuantity,
            favorites,
            observedAtUtc);
        return true;
    }

    private static UgcHunterItem Analyze(UgcRawCatalogItem item, IReadOnlyList<UgcHunterObservation> history, string? thumbnail)
    {
        var stockHistory = history.Select(x => new UgcActiveStockPolicy.DepletionObservation(
            x.UnitsAvailable, x.VerifiedTotal, x.ObservedAtUtc,
            x.VerifiedOriginalStock && x.CreatorId == item.CreatorId &&
            !string.IsNullOrWhiteSpace(item.CollectibleItemId) &&
            string.Equals(x.CollectibleItemId, item.CollectibleItemId, StringComparison.OrdinalIgnoreCase)))
            .ToArray();
        var velocity1 = UgcActiveStockPolicy.DepletionPerMinute(stockHistory, TimeSpan.FromMinutes(1));
        var velocity5 = UgcActiveStockPolicy.DepletionPerMinute(stockHistory, TimeSpan.FromMinutes(5));
        var velocity15 = UgcActiveStockPolicy.DepletionPerMinute(stockHistory, TimeSpan.FromMinutes(15));
        var bestVelocity = velocity1 > 0 ? velocity1 : velocity5 > 0 ? velocity5 : velocity15;
        var acceleration = velocity5 > 0 && velocity1 > 0
            ? Math.Clamp((velocity1 - velocity5) / velocity5, -2.0, 4.0)
            : 0.0;

        // Purchase count is not proof of the original issued quantity.
        long? totalSupply = item.TotalQuantity is > 0 ? item.TotalQuantity : null;
        var remainingPct = totalSupply is { } supply && item.UnitsAvailable is { } left
            ? Math.Clamp((double)left / supply, 0d, 1d)
            : (double?)null;
        var absorptionPerHour = totalSupply is { } supply2 && bestVelocity > 0
            ? bestVelocity * 60.0 / supply2
            : 0d;

        var score = UgcResaleScoring.Evaluate(new UgcResaleScoringInput(
            item.Price,
            totalSupply,
            item.PurchaseCount,
            item.UnitsAvailable,
            bestVelocity,
            acceleration,
            item.FavoriteCount,
            history.Count));

        var entry = CalculateEntryScore(score, remainingPct, acceleration);
        var velocityLabel = bestVelocity <= 0.01 ? "CALIBRATING"
            : acceleration >= 0.25 ? "ACCELERATING"
            : acceleration <= -0.45 ? "COOLING FAST"
            : acceleration <= -0.15 ? "COOLING"
            : "SUSTAINED";
        var phase = remainingPct switch
        {
            >= 0.80 => "JUST DROPPED",
            >= 0.55 => acceleration >= 0.15 ? "LAUNCH SURGE" : "EARLY MARKET",
            >= 0.25 => acceleration < -0.2 ? "SLOWING" : "SUSTAINED DEMAND",
            > 0 => "SCARCITY PHASE",
            0 => "SOLD OUT",
            null => history.Count < 3 ? "DISCOVERED" : "LIVE",
            _ => "LIVE"
        };
        TimeSpan? eta = item.UnitsAvailable is { } unitsLeft && bestVelocity > 0.01
            ? TimeSpan.FromMinutes(unitsLeft / bestVelocity)
            : null;
        if (eta > TimeSpan.FromDays(7)) eta = null;

        var analyzed = CreateHunterItem(item, thumbnail, velocity1, velocity5, velocity15, acceleration, absorptionPerHour,
            totalSupply, score, entry, phase, velocityLabel, eta, history.Count, null, null);
        return analyzed with
        {
            CollectibleItemId = item.CollectibleItemId,
            CurrentResaleFloor = item.CurrentResaleFloor,
            HasLiveResaleMarket = item.HasResellers && item.CurrentResaleFloor is > 0,
            PrimaryMarketVerified = item.PrimaryMarketVerified
        };
    }

    private static UgcHunterItem ApplyResaleEvidence(UgcHunterItem item, RobloxResaleMarketData market, RobloxResellerMarketData? book)
    {
        var currentFloor = book?.LowestPrice ?? item.CurrentResaleFloor;
        var hasMarket = market.IsAvailable || book is { IsAvailable: true } || currentFloor is > 0;
        var sales30 = SalesLast30d(market);
        var score = UgcResaleScoring.Evaluate(new UgcResaleScoringInput(
            item.Price,
            item.TotalSupply,
            item.PurchaseCount,
            item.UnitsAvailable,
            item.VelocityPerMinute,
            item.Acceleration,
            item.FavoriteCount,
            item.ObservationCount,
            market.RecentAveragePrice,
            currentFloor,
            book?.ObservedListings ?? 0,
            book?.HasMoreListings ?? false,
            book?.ListingsWithin10Pct ?? 0,
            book?.ListingsWithin20Pct ?? 0,
            market.SalesLast7d,
            sales30,
            book?.MedianTop10,
            hasMarket));

        var remainingPct = item.TotalSupply is { } supply && item.UnitsAvailable is { } left
            ? Math.Clamp((double)left / supply, 0d, 1d)
            : (double?)null;
        var entry = CalculateEntryScore(score, remainingPct, item.Acceleration);
        var entryWindow = EntryWindow(score.Recommendation, entry);

        return item with
        {
            OpportunityScore = score.ResalePotential,
            EntryScore = entry,
            RiskScore = score.RiskScore,
            Confidence = score.Confidence,
            EntryWindow = entryWindow,
            BearValue = ToIntPrice(score.BearResale),
            BaseValue = ToIntPrice(score.BaseResale),
            BullValue = ToIntPrice(score.BullResale),
            Reasons = score.Reasons,
            Risks = score.Risks,
            CollectibleItemId = market.CollectibleItemId ?? item.CollectibleItemId,
            ResalePotentialScore = score.ResalePotential,
            LiquidityScore = score.LiquidityScore,
            ProfitabilityScore = score.ProfitabilityScore,
            ProjectedNetRoi = score.BaseNetRoi,
            BreakEvenResalePrice = score.BreakEvenResale,
            CurrentResaleFloor = currentFloor,
            RecentAveragePrice = market.RecentAveragePrice,
            ObservedResellers = book?.ObservedListings ?? 0,
            ResellerBookTruncated = book?.HasMoreListings ?? false,
            SalesLast7d = market.SalesLast7d,
            SalesLast30d = sales30,
            HasRecentResaleVolume = market.HasSalesSeries,
            VerifiedCompletedResales30d = VerifiedResales30d(market),
            ResaleVolumeEvidenceDays = RelevantResaleVolumePoints30d(market)
                .Select(x => x.Date.UtcDateTime.Date).Distinct().Count(),
            ResaleEvidenceAtUtc = DateTimeOffset.UtcNow,
            VerifiedDailyAverageResaleMedian30d = VerifiedDailyResalePriceMedian30d(market),
            ResalePriceEvidenceDays = RelevantDailyPricePoints30d(market).Length,
            LiquidityLabel = score.LiquidityLabel,
            Recommendation = score.Recommendation,
            HasLiveResaleMarket = hasMarket,
            PrimaryMarketVerified = item.PrimaryMarketVerified
        };
    }

    private static UgcHunterItem CreateHunterItem(
        UgcRawCatalogItem item,
        string? thumbnail,
        double velocity1,
        double velocity5,
        double velocity15,
        double acceleration,
        double absorptionPerHour,
        long? totalSupply,
        UgcResaleScore score,
        double entry,
        string phase,
        string velocityLabel,
        TimeSpan? eta,
        int observationCount,
        RobloxResaleMarketData? market,
        RobloxResellerMarketData? book)
    {
        var entryWindow = EntryWindow(score.Recommendation, entry);
        return new UgcHunterItem(
            item.AssetId,
            item.Name,
            item.CreatorName,
            item.CreatorId,
            item.Category,
            thumbnail,
            item.Price,
            item.PurchaseCount,
            item.UnitsAvailable,
            totalSupply,
            item.FavoriteCount,
            velocity1,
            velocity5,
            velocity15,
            acceleration,
            absorptionPerHour,
            score.ResalePotential,
            entry,
            score.RiskScore,
            score.Confidence,
            phase,
            velocityLabel,
            entryWindow,
            eta,
            ToIntPrice(score.BearResale),
            ToIntPrice(score.BaseResale),
            ToIntPrice(score.BullResale),
            score.Reasons,
            score.Risks,
            item.ObservedAtUtc)
        {
            CollectibleItemId = market?.CollectibleItemId,
            ResalePotentialScore = score.ResalePotential,
            LiquidityScore = score.LiquidityScore,
            ProfitabilityScore = score.ProfitabilityScore,
            ProjectedNetRoi = score.BaseNetRoi,
            BreakEvenResalePrice = score.BreakEvenResale,
            CurrentResaleFloor = book?.LowestPrice,
            RecentAveragePrice = market?.RecentAveragePrice,
            ObservedResellers = book?.ObservedListings ?? 0,
            ResellerBookTruncated = book?.HasMoreListings ?? false,
            SalesLast7d = market?.SalesLast7d ?? 0,
            SalesLast30d = market is null ? 0 : SalesLast30d(market),
            HasRecentResaleVolume = market?.HasSalesSeries == true,
            ResaleEvidenceAtUtc = market is null ? null : DateTimeOffset.UtcNow,
            LiquidityLabel = score.LiquidityLabel,
            Recommendation = score.Recommendation,
            HasLiveResaleMarket = market?.IsAvailable == true || book?.IsAvailable == true,
            ObservationCount = observationCount,
            AssetType = item.AssetType,
            IsEmissive = item.IsEmissive,
            IsPbr = item.IsPbr,
            CreatedAtUtc = item.CreatedAtUtc,
            StockOnlyRecheck = item.StockOnlyRecheck
        };
    }

    private static double CalculateEntryScore(UgcResaleScore score, double? remainingPct, double acceleration)
    {
        // Being near sellout is useful when resale economics are strong. It is not a reason to
        // buy by itself, and the profitability hard gates in UgcResaleScoring always win.
        double timing = remainingPct switch
        {
            >= 0.75 => 45d,
            >= 0.50 => 55d,
            >= 0.30 => 66d,
            >= 0.15 => 78d,
            >= 0.05 => 90d,
            > 0 => 96d,
            0 => 20d,
            null => 58d,
            _ => 58d
        };
        var entry = ClampScore(score.ResalePotential * 0.60d + timing * 0.25d + score.DemandScore * 0.15d);
        if (score.Recommendation == "AVOID") entry = Math.Min(entry, 30d);
        if (acceleration < -0.45d) entry = ClampScore(entry - 16d);
        return entry;
    }

    private static string EntryWindow(string recommendation, double entry) => recommendation == "AVOID" ? "AVOID"
        : entry >= 82 ? "STRONG"
        : entry >= 65 ? "OPEN"
        : entry >= 45 ? "CLOSING"
        : "LATE";

    // Roblox resale-data volume points are secondary transactions, unlike the
    // catalog's primary purchaseCount. No reported days means UNKNOWN, not zero.
    private static double? VerifiedResales30d(RobloxResaleMarketData market)
    {
        var valid = RelevantResaleVolumePoints30d(market);
        return valid.Length == 0 ? null : valid.Sum(x => x.Value);
    }

    private static ResaleDataPoint[] RelevantResaleVolumePoints30d(RobloxResaleMarketData market)
    {
        var now = DateTimeOffset.UtcNow;
        if (!market.HasSalesCoverage(now)) return [];
        return market.VolumeDataPoints.Where(x =>
            x.Date >= now.AddDays(-30) && x.Date <= now &&
            double.IsFinite(x.Value) && x.Value >= 0).ToArray();
    }

    private static ResaleDataPoint[] RelevantDailyPricePoints30d(RobloxResaleMarketData market) =>
        market.PriceDataPoints.Where(x =>
            x.Date >= DateTimeOffset.UtcNow.AddDays(-30) &&
            x.Date <= DateTimeOffset.UtcNow && x.Value > 0).ToArray();

    private static double? VerifiedDailyResalePriceMedian30d(RobloxResaleMarketData market)
    {
        var prices = RelevantDailyPricePoints30d(market).Select(x => x.Value).OrderBy(x => x).ToArray();
        if (prices.Length == 0) return null;
        var half = prices.Length / 2;
        return prices.Length % 2 == 1 ? prices[half] : (prices[half - 1] + prices[half]) / 2;
    }

    private static double SalesLast30d(RobloxResaleMarketData market) => market.SalesLast30d;

    private static UgcMarketState BuildMarketState(IReadOnlyList<UgcHunterItem> items)
    {
        if (items.Count == 0)
            return new UgcMarketState("QUIET", 0, 0, 0, "No qualifying paid catalog-buyable UGC Limiteds found in the current scan.");

        var eligible = items.Where(x => x.IsLiveScannerEligible && x.IsGoodBuyingPrice).ToArray();
        if (eligible.Length == 0)
            return new UgcMarketState("QUIET", 0, 0, 0,
                "No items currently pass the category entry-price and price-integrity buying gates.");
        var average = eligible.Average(x => x.ResalePotentialScore);
        var averageVelocity = eligible.Average(x => x.VelocityPerMinute);
        var strong = eligible.Count(x => x.IsQualifiedOpportunity);
        var regime = average >= 76 || strong >= 5 ? "VERY HOT"
            : average >= 66 || strong >= 3 ? "HOT"
            : average >= 54 ? "NORMAL"
            : average >= 42 ? "COOLING"
            : "WEAK";
        var detail = $"{strong} qualified opportunit{(strong == 1 ? "y" : "ies")} · avg resale {average:0} · avg velocity {averageVelocity:0.0}/m";
        return new UgcMarketState(regime, items.Count, strong, average, detail);
    }

    private async Task PersistLockedAsync(CancellationToken cancellationToken)
    {
        try
        {
            var directory = Path.GetDirectoryName(_historyPath);
            if (!string.IsNullOrWhiteSpace(directory)) Directory.CreateDirectory(directory);
            var temp = _historyPath + ".tmp";
            var all = _history.Values.SelectMany(x => x).OrderBy(x => x.ObservedAtUtc).ToArray();
            await File.WriteAllTextAsync(temp, JsonSerializer.Serialize(all, new JsonSerializerOptions { WriteIndented = false }), cancellationToken).ConfigureAwait(false);
            File.Move(temp, _historyPath, overwrite: true);
        }
        catch (Exception ex)
        {
            _logger.Error($"UGC Hunter history could not be saved: {ex.Message}");
        }
    }

    private static bool IsAvatarAccessory(int assetType) =>
        assetType == 8 || assetType == 61 ||
        assetType is >= 41 and <= 47 ||
        assetType is >= 64 and <= 72 ||
        assetType is 76 or 77 or 79 ||
        assetType is >= 88 and <= 90;

    private static string CategoryName(int assetType) => assetType switch
    {
        8 => "Hat",
        61 => "Emote",
        41 => "Hair",
        42 => "Face",
        43 => "Neck",
        44 => "Shoulder",
        45 => "Front",
        46 => "Back",
        47 => "Waist",
        64 => "T-Shirt",
        65 => "Shirt",
        66 => "Pants",
        67 => "Jacket",
        68 => "Sweater",
        69 => "Shorts",
        70 or 71 => "Shoes",
        72 => "Dress / Skirt",
        76 => "Eyebrow",
        77 => "Eyelash",
        79 => "Dynamic Head",
        88 => "Face Makeup",
        89 => "Lip Makeup",
        90 => "Eye Makeup",
        _ => "Accessory"
    };

    private static int ToIntPrice(long value) => (int)Math.Clamp(value, 1L, int.MaxValue);
    private static double ClampScore(double value) => Math.Clamp(Math.Round(value), 0, 100);

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static string[] GetStringArray(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array) return Array.Empty<string>();
        return value.EnumerateArray()
            .Where(x => x.ValueKind == JsonValueKind.String)
            .Select(x => x.GetString() ?? string.Empty)
            .Where(x => x.Length > 0)
            .ToArray();
    }

    private static bool TryGetInt32(JsonElement element, string name, out int value)
    {
        value = 0;
        return element.TryGetProperty(name, out var token) && token.ValueKind == JsonValueKind.Number && token.TryGetInt32(out value);
    }

    private static bool TryGetInt64(JsonElement element, string name, out long value)
    {
        value = 0;
        return element.TryGetProperty(name, out var token) && token.ValueKind == JsonValueKind.Number && token.TryGetInt64(out value);
    }

    private static bool TryGetBoolean(JsonElement element, string name, out bool value)
    {
        value = false;
        if (!element.TryGetProperty(name, out var token)) return false;
        if (token.ValueKind == JsonValueKind.True) { value = true; return true; }
        if (token.ValueKind == JsonValueKind.False) { value = false; return true; }
        return false;
    }

    private sealed record UgcRawCatalogItem(
        long AssetId,
        string Name,
        string CreatorName,
        long CreatorId,
        int AssetType,
        string Category,
        int Price,
        long PurchaseCount,
        long? UnitsAvailable,
        long? TotalQuantity,
        long FavoriteCount,
        DateTimeOffset ObservedAtUtc,
        string? CollectibleItemId = null,
        long? CurrentResaleFloor = null,
        bool HasResellers = false,
        bool PrimaryMarketVerified = false,
        bool? IsEmissive = null,
        bool? IsPbr = null,
        DateTimeOffset? CreatedAtUtc = null,
        bool StockOnlyRecheck = false);
}

public readonly record struct UgcHunterObservation(
    long AssetId,
    long PurchaseCount,
    long? UnitsAvailable,
    int Price,
    long FavoriteCount,
    DateTimeOffset ObservedAtUtc)
{
    // Missing fields in legacy JSON intentionally deserialize as unverified.
    public bool VerifiedOriginalStock { get; init; }
    public long? VerifiedTotal { get; init; }
    public long CreatorId { get; init; }
    public string? CollectibleItemId { get; init; }
}

public sealed record UgcHunterMarketSnapshot(
    IReadOnlyList<UgcHunterItem> Items,
    UgcMarketState Market,
    DateTimeOffset ObservedAtUtc)
{
    // Old snapshots predate price-integrity exclusions. Never restore their
    // historical BUY labels or numeric scores as if they were screened.
    public int PriceIntegrityPolicyVersion { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsIndexView { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public UgcScanActivity? Activity { get; init; }
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<long, UgcDirectCheck> DirectChecks { get; init; } = new Dictionary<long, UgcDirectCheck>();
    [System.Text.Json.Serialization.JsonIgnore]
    public IReadOnlyDictionary<long, UgcHunterItem> DirectCheckCandidates { get; init; } = new Dictionary<long, UgcHunterItem>();
    public bool IsPartial { get; init; }
    public IReadOnlyList<long> InvalidatedAssetIds { get; init; } = Array.Empty<long>();
}

public sealed record UgcMarketState(
    string Regime,
    int LiveDrops,
    int StrongDrops,
    double AverageOpportunity,
    string Detail);

public sealed record UgcHunterItem(
    long AssetId,
    string Name,
    string CreatorName,
    long CreatorId,
    string Category,
    string? ThumbnailUrl,
    int Price,
    long PurchaseCount,
    long? UnitsAvailable,
    long? TotalSupply,
    long FavoriteCount,
    double Velocity1m,
    double Velocity5m,
    double Velocity15m,
    double Acceleration,
    double AbsorptionPerHour,
    double OpportunityScore,
    double EntryScore,
    double RiskScore,
    double Confidence,
    string Phase,
    string VelocityLabel,
    string EntryWindow,
    TimeSpan? SelloutEta,
    int BearValue,
    int BaseValue,
    int BullValue,
    IReadOnlyList<string> Reasons,
    IReadOnlyList<string> Risks,
    DateTimeOffset ObservedAtUtc)
{
    public string? CollectibleItemId { get; init; }
    public double ResalePotentialScore { get; init; }
    public double LiquidityScore { get; init; }
    public double ProfitabilityScore { get; init; }
    public double ProjectedNetRoi { get; init; }
    public long BreakEvenResalePrice { get; init; }
    public long? CurrentResaleFloor { get; init; }
    public double? RecentAveragePrice { get; init; }
    public int ObservedResellers { get; init; }
    public bool ResellerBookTruncated { get; init; }
    public double SalesLast7d { get; init; }
    public double SalesLast30d { get; init; }
    public bool HasRecentResaleVolume { get; init; }
    public string LiquidityLabel { get; init; } = "MODELED";
    public string Recommendation { get; init; } = "WATCH";
    public bool HasLiveResaleMarket { get; init; }
    public int ObservationCount { get; init; }
    public bool PrimaryMarketVerified { get; init; }
    public string PriceIntegrityClassification { get; init; } = UgcPriceIntegrityPolicy.Insufficient;
    public IReadOnlyList<string> PriceIntegrityReasonCodes { get; init; } = [];
    public string PriceIntegrityExplanation { get; init; } = "Verified creator price history has not been evaluated.";
    public string BuyingPriceClassification { get; init; } = UgcCategoryBuyingPricePolicy.Insufficient;
    public int? BuyingPriceCeiling { get; init; }
    public string BuyingPriceExplanation { get; init; } = "Category buying reference has not been verified.";
    public int? EarlierLowerVerifiedOriginalPrice { get; init; }
    public bool IsGoodBuyingPrice => BuyingPriceClassification == UgcCategoryBuyingPricePolicy.Good;
    public string BuyingPriceText => BuyingPriceClassification switch
    {
        UgcCategoryBuyingPricePolicy.Good => "GOOD BUYING PRICE",
        UgcCategoryBuyingPricePolicy.Above when EarlierLowerVerifiedOriginalPrice is not null => "ABOVE ENTRY PRICE — CREATOR REPRICED",
        UgcCategoryBuyingPricePolicy.Above => "ABOVE ENTRY PRICE",
        _ => "ENTRY PRICE — INSUFFICIENT EVIDENCE"
    };
    public int? EarliestVerifiedOriginalPrice { get; init; }
    public double? VerifiedCreatorPriceMultiple { get; init; }
    public double? VerifiedCompletedResales30d { get; init; }
    public int ResaleVolumeEvidenceDays { get; init; }
    public DateTimeOffset? ResaleEvidenceAtUtc { get; init; }
    public double? VerifiedDailyAverageResaleMedian30d { get; init; }
    public int ResalePriceEvidenceDays { get; init; }
    public bool IsExcludedPriceDistortion => PriceIntegrityClassification == UgcPriceIntegrityPolicy.Excluded;
    public DateTimeOffset? CreatedAtUtc { get; init; }
    public bool HasScannerBuyingPrice => UgcCategoryBuyingPricePolicy.IsLiveScannerListing(
        BuyingPriceClassification, Price, BuyingPriceCeiling, IsExcludedPriceDistortion,
        EarlierLowerVerifiedOriginalPrice, AssetType, MaterialClass);
    public bool CanShowStockAndAge(bool includeEarlier) => UgcActiveStockPolicy.CanShowInStock(
        PrimaryMarketVerified, UnitsAvailable, TotalSupply, includeEarlier) &&
        UgcActiveStockPolicy.IsWithinScannerAge(CreatedAtUtc, DateTimeOffset.UtcNow);
    public bool MeetsScannerStockAndAge => CanShowStockAndAge(includeEarlier: false);
    public bool MeetsScannerPriceAndStock => MeetsScannerStockAndAge && HasScannerBuyingPrice;
    public bool PassesSlowSalesFilter => UgcSlowSalesPolicy.IsVisible(
        HasRecentResaleVolume, SalesLast7d, VerifiedCompletedResales30d,
        ResaleVolumeEvidenceDays, UnitsAvailable);
    [System.Text.Json.Serialization.JsonIgnore]
    public bool IsSavedOnly { get; init; }
    public bool IsLiveScannerEligible => !IsSavedOnly && MeetsScannerPriceAndStock &&
        UgcActiveStockPolicy.IsActiveSnapshot(PrimaryMarketVerified, UnitsAvailable, Price,
            ObservedAtUtc, DateTimeOffset.UtcNow);
    public bool StockOnlyRecheck { get; init; }
    public bool IsQualifiedOpportunity => !StockOnlyRecheck && IsLiveScannerEligible && PassesSlowSalesFilter && UgcQualifiedOpportunityPolicy.Evaluate(
        new UgcQualifiedOpportunityPolicy.Evidence(
            PrimaryMarketVerified, ObservedAtUtc, Price, UnitsAvailable, TotalSupply,
            ObservationCount, VelocityPerMinute, HasRecentResaleVolume,
            VerifiedCompletedResales30d, ResaleVolumeEvidenceDays,
            VerifiedDailyAverageResaleMedian30d, ResalePriceEvidenceDays,
            CurrentResaleFloor, RiskScore, IsExcludedPriceDistortion, IsGoodBuyingPrice),
        DateTimeOffset.UtcNow).Qualified;
    public string PriceIntegrityText => PriceIntegrityClassification switch
    {
        UgcPriceIntegrityPolicy.Excluded => "EXCLUDED · PRICE",
        UgcPriceIntegrityPolicy.Insufficient => "DATA INCOMPLETE",
        _ => "PASSED"
    };
    public int AssetType { get; init; }
    public bool? IsEmissive { get; init; }
    public bool? IsPbr { get; init; }
    public string MaterialClass => UgcCategoryPrimaryPricePolicy.MaterialClass(IsEmissive, IsPbr);
    public string MaterialText => MaterialClass switch
    {
        UgcCategoryPrimaryPricePolicy.Emissive => "EMISSIVE VERIFIED",
        UgcCategoryPrimaryPricePolicy.Pbr => "PBR VERIFIED",
        UgcCategoryPrimaryPricePolicy.Standard => "STANDARD VERIFIED",
        _ => "MATERIAL UNKNOWN"
    };
    public int? HistoricalTypicalOriginalReference =>
        UgcCategoryPrimaryPricePolicy.October2026TypicalOriginalReference(AssetType, MaterialClass);
    public string HistoricalReferenceText =>
        HistoricalTypicalOriginalReference is { } value
            ? $"{value:N0} R$ (Oct 2026 research, not official floor)" : "No matched research benchmark";
    public int? LowestObservedPrimaryByType { get; init; }

    public bool IsLowestObservedOriginalSale =>
        PrimaryMarketVerified && UnitsAvailable is > 0 &&
        LowestObservedPrimaryByType is > 0 && Price == LowestObservedPrimaryByType;

    public string OriginalPriceText => PrimaryMarketVerified ? $"{Price:N0} R$" : $"{Price:N0} R$ (catalog-only, unverified)";
    public string ObservedCategoryLowText =>
        LowestObservedPrimaryByType is > 0
            ? $"{LowestObservedPrimaryByType:N0} R$ ({MaterialClass.ToLowerInvariant()})" : "—";
    public string PrimaryPriceStatusText =>
        !PrimaryMarketVerified ? "CATALOG ONLY" :
        LowestObservedPrimaryByType is not > 0 ? "NO COMPARISON" :
        IsLowestObservedOriginalSale ? "OBSERVED LOW" : "ABOVE OBSERVED";
    public string OfficialCategoryFloorText => "Unverified (authentication required)";
    public bool PossibleEmissiveByName =>
        UgcCategoryPrimaryPricePolicy.HasEmissiveNameHint(Name);
    public bool PossibleDanceByName => AssetType == 61 &&
        UgcCategoryPrimaryPricePolicy.HasDanceNameHint(Name);

    public int DataQualityScore
    {
        get
        {
            var score = 0;
            if (PrimaryMarketVerified) score += 25;
            if (Price > 0) score += 10;
            if (TotalSupply is > 0) score += 10;
            if (UnitsAvailable is not null) score += 10;
            if (CurrentResaleFloor is > 0) score += 15;
            if (RecentAveragePrice is > 0) score += 10;
            if (ObservedResellers > 0) score += 10;
            if (HasRecentResaleVolume) score += 10;
            return Math.Clamp(score, 0, 100);
        }
    }
    public string DataQualityLabel => DataQualityScore switch
    {
        >= 85 => "VERIFIED",
        >= 70 => "STRONG",
        >= 50 => "PARTIAL",
        _ => "LOW"
    };
    public string DataQualityText => $"{DataQualityScore}% {DataQualityLabel}";
    public string FreshnessText
    {
        get
        {
            var age = DateTimeOffset.UtcNow - ObservedAtUtc;
            if (age < TimeSpan.Zero) age = TimeSpan.Zero;
            return age switch
            {
                { TotalMinutes: < 2 } => "LIVE",
                { TotalMinutes: < 10 } => $"{Math.Max(1, age.TotalMinutes):0}m old",
                { TotalMinutes: < 60 } => $"{age.TotalMinutes:0}m old",
                _ => $"{age.TotalHours:0.0}h old"
            };
        }
    }
    public string EvidenceText
    {
        get
        {
            var evidence = new List<string>();
            evidence.Add(PrimaryMarketVerified ? "✓ Roblox primary market" : "— catalog fallback");
            evidence.Add(TotalSupply is > 0 && UnitsAvailable is not null ? "✓ supply" : "— supply missing");
            evidence.Add(CurrentResaleFloor is > 0 ? "✓ floor" : "— floor unavailable");
            evidence.Add(RecentAveragePrice is > 0 ? "✓ RAP" : "— RAP unavailable");
            evidence.Add(ObservedResellers > 0 ? "✓ reseller book" : "— reseller book unavailable");
            evidence.Add(HasRecentResaleVolume ? "✓ current resale volume" : "— current resale volume unavailable");
            return string.Join(" · ", evidence);
        }
    }

    public double VelocityPerMinute => Velocity1m > 0 ? Velocity1m : Velocity5m > 0 ? Velocity5m : Velocity15m;
    public string PriceText => $"{Price:N0} R$";
    public string RemainingText => UnitsAvailable is { } left && TotalSupply is { } total
        ? $"{left:N0} · {(double)left / total:P0}"
        : UnitsAvailable is { } only ? only.ToString("N0") : "—";
    public string VelocityText => VelocityPerMinute > 0 ? $"{VelocityPerMinute:0.0}/m" : "CAL";
    public string AccelerationText => VelocityPerMinute <= 0 ? "—" : $"{Acceleration:+0%;-0%;0%}";
    public string EtaText => SelloutEta is null ? "—" : SelloutEta.Value.TotalHours >= 1 ? $"{SelloutEta.Value.TotalHours:0.0}h" : $"{Math.Max(1, SelloutEta.Value.TotalMinutes):0}m";
    public string OpportunityText => ResalePotentialScore.ToString("0");
    public string ResalePotentialText => ResalePotentialScore.ToString("0");
    public string EntryText => EntryScore.ToString("0");
    public string RiskText => RiskScore.ToString("0");
    public string ConfidenceText => $"{Confidence:0}%";
    public string ForecastText => $"{BearValue:N0}–{BullValue:N0} R$";
    public string BaseValueText => $"{BaseValue:N0} R$";
    public string SupplyText => TotalSupply is { } supply ? supply.ToString("N0") : "—";
    public string PurchaseCountText => PurchaseCount.ToString("N0");
    public string FavoriteCountText => FavoriteCount.ToString("N0");
    public string NetRoiText => $"{ProjectedNetRoi:+0%;-0%;0%}";
    public string BreakEvenText => BreakEvenResalePrice > 0 ? $"{BreakEvenResalePrice:N0} R$" : "—";
    public string CurrentResaleText => CurrentResaleFloor is > 0 ? $"{CurrentResaleFloor:N0} R$" : "—";
    public string RapText => RecentAveragePrice is > 0 ? $"{RecentAveragePrice.Value:N0} R$" : "—";
    public string ResellersText => ObservedResellers <= 0 ? "—" : ResellerBookTruncated ? $"{ObservedResellers:N0}+" : ObservedResellers.ToString("N0");
    public string SalesText => HasRecentResaleVolume ? $"{SalesLast7d:0.#}/7d · {SalesLast30d:0.#}/30d" : "—";
    public string LiquidityText => $"{LiquidityLabel} · {LiquidityScore:0}";
    public string VerificationText => PrimaryMarketVerified ? "ROBLOX VERIFIED" : "CATALOG FALLBACK";
    public string RobloxUrl => $"https://www.roblox.com/catalog/{AssetId}";
}
