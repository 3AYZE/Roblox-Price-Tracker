using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Net;
using System.Text.Json;
using RobloxPriceTracker.Infrastructure;

internal static partial class Program
{
    private const string MarketplaceSource = "RobloxMarketplacePrimary";

    private static UgcPriceIntegrityPolicy.PrimaryPriceObservation Offer(
        long assetId, int assetType, int price, long? units, DateTimeOffset at) =>
        new(assetId, 900 + assetId, assetType, price, units, at, true, MarketplaceSource);

    // Buyer-facing regression: a creator who raises a verified original price must
    // stop being recommended, with no item-ID exceptions.
    static Task TestBuyingPriceRejectsCreatorRepricingAsync()
    {
        var now = new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);
        int? CeilingFor(int original, int current, int assetType, string material = "STANDARD")
        {
            var history = new[] { Offer(5001, assetType, original, 10, now.AddDays(-5)) };
            var decision = UgcCategoryBuyingPricePolicy.Evaluate(
                Offer(5001, assetType, current, 3, now), material, history);
            AssertEqual(UgcCategoryBuyingPricePolicy.Above, decision.Classification);
            AssertTrue(!UgcCategoryBuyingPricePolicy.IsLiveScannerListing(decision.Classification,
                current, decision.CeilingRobux, false, decision.EarlierVerifiedPrice, assetType, material));
            return decision.EarlierVerifiedPrice;
        }

        // 95 -> 150 and 95 -> 249 are both rejected, even though the second is the
        // only one large enough for the multiple-based Hunter guard.
        AssertEqual(95, CeilingFor(95, 150, 8).GetValueOrDefault());
        AssertEqual(95, CeilingFor(95, 249, 8).GetValueOrDefault());
        AssertTrue(UgcHunterPrimaryPricePolicy.IsLargeIncrease(249, 95));
        AssertTrue(!UgcHunterPrimaryPricePolicy.IsLargeIncrease(150, 95));

        // A verified increase inside the category reference is still not an entry
        // at the previously available price.
        AssertEqual(65, CeilingFor(65, 70, 41).GetValueOrDefault());

        // An unverified seller quote can never qualify in the first place.
        var unverified = new UgcPriceIntegrityPolicy.PrimaryPriceObservation(
            5002, 42, 8, 95, 5, now, false, MarketplaceSource);
        AssertEqual(UgcCategoryBuyingPricePolicy.Insufficient,
            UgcCategoryBuyingPricePolicy.Evaluate(unverified, "STANDARD", []).Classification);
        return Task.CompletedTask;
    }

    // Ceilings must follow the asset type, not one universal cap.
    static Task TestCategoryCeilingsAreCategorySpecificAsync()
    {
        var now = new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);
        void AssertCeiling(int assetType, int ceiling)
        {
            UgcCategoryBuyingPricePolicy.Decision At(int price) => UgcCategoryBuyingPricePolicy.Evaluate(
                Offer(6000 + assetType, assetType, price, 4, now), "STANDARD", []);
            AssertEqual(UgcCategoryBuyingPricePolicy.Good, At(ceiling).Classification);
            AssertTrue(UgcCategoryBuyingPricePolicy.IsLiveScannerListing(
                At(ceiling).Classification, ceiling, At(ceiling).CeilingRobux, false, null,
                assetType, "STANDARD"));
            AssertEqual(UgcCategoryBuyingPricePolicy.Above, At(ceiling + 1).Classification);
            AssertTrue(!UgcCategoryBuyingPricePolicy.IsLiveScannerListing(
                At(ceiling + 1).Classification, ceiling + 1, At(ceiling + 1).CeilingRobux, false,
                null, assetType, "STANDARD"));
        }

        AssertCeiling(8, 95);    // Hat
        AssertCeiling(41, 65);   // Hair
        AssertCeiling(42, 95);   // Face
        AssertCeiling(45, 55);   // Front
        AssertCeiling(46, 140);  // Back
        AssertCeiling(47, 65);   // Waist
        AssertCeiling(61, 50);   // Emote
        // No trusted reference for an unsupported category, so never a live listing.
        AssertTrue(!UgcCategoryBuyingPricePolicy.IsLiveScannerListing(
            UgcCategoryBuyingPricePolicy.Good, 55, 55, false, null, 64, "STANDARD"));
        return Task.CompletedTask;
    }

    // Low stock means "most of the original supply is gone", not "the edition was small".
    static Task TestLowStockRequiresMajoritySellThroughAsync()
    {
        // Small original supply with almost nothing sold is not a low-stock chance.
        AssertTrue(!UgcActiveStockPolicy.HasMinimumSellThrough(true, 10, 10));
        AssertTrue(!UgcActiveStockPolicy.HasMinimumSellThrough(true, 9, 10));
        AssertTrue(!UgcActiveStockPolicy.HasMinimumSellThrough(true, 6, 10));
        AssertTrue(!UgcActiveStockPolicy.HasMinimumSellThrough(true, 2, 3)); // one of three sold
        // At least half the verified supply sold, with an acceptable price.
        AssertTrue(UgcActiveStockPolicy.HasMinimumSellThrough(true, 1, 3)); // two of three sold
        AssertTrue(UgcActiveStockPolicy.HasMinimumSellThrough(true, 5, 10));
        AssertTrue(UgcActiveStockPolicy.HasMinimumSellThrough(true, 37, 75));
        var affordable = UgcCategoryBuyingPricePolicy.IsLiveScannerListing(
            UgcCategoryBuyingPricePolicy.Good, 95, 95, false, null, 8, "STANDARD");
        AssertTrue(affordable && UgcActiveStockPolicy.HasMinimumSellThrough(true, 5, 10));
        // A sold-out or unverified edition is never a low-stock opportunity.
        AssertTrue(!UgcActiveStockPolicy.HasMinimumSellThrough(true, 0, 10));
        AssertTrue(!UgcActiveStockPolicy.HasMinimumSellThrough(false, 0, 10));
        AssertTrue(!UgcActiveStockPolicy.HasMinimumSellThrough(true, 5, null));
        AssertTrue(!UgcActiveStockPolicy.HasMinimumSellThrough(true, 5, 0));
        return Task.CompletedTask;
    }

    // Unavailable or contradictory marketplace data is shown as missing, never invented.
    static Task TestUnavailableMarketplaceDataStaysUnknownAsync()
    {
        AssertEqual("—", UgcScannerPriceVisibilityPolicy.DisplayQuote(null, null));
        AssertEqual("95 R$ · verified", UgcScannerPriceVisibilityPolicy.DisplayQuote(95, null));
        AssertEqual("95 R$ · catalog", UgcScannerPriceVisibilityPolicy.DisplayQuote(null, 95));

        var missing = new RobloxMarketplaceItemData(0, "c1", false, null, null, null, null,
            null, false, null, null, null, "unavailable");
        AssertTrue(!UgcActiveStockPolicy.IsMarketplaceVerified(1001, "c1", missing));
        AssertTrue(!string.IsNullOrWhiteSpace(missing.Error));

        var soldOut = new RobloxMarketplaceItemData(1001, "c1", true, 95, 40, 0, 50, null,
            false, "Shop", 1, "p1", null);
        AssertEqual("sold out original inventory",
            UgcActiveStockPolicy.MarketplaceRejectionReason(1001, "c1", soldOut));
        AssertEqual(0L, soldOut.UnitsAvailable!.Value);

        var mismatched = new RobloxMarketplaceItemData(1002, "c1", true, 95, 10, 4, 50, null,
            false, "Shop", 1, "p1", null);
        AssertEqual("mismatched asset or collectible ID",
            UgcActiveStockPolicy.MarketplaceRejectionReason(1001, "c1", mismatched));

        var noStock = new RobloxMarketplaceItemData(1001, "c1", true, 95, 10, null, 50, null,
            false, "Shop", 1, "p1", null);
        AssertEqual("unknown original remaining",
            UgcActiveStockPolicy.MarketplaceRejectionReason(1001, "c1", noStock));

        var resaleOnly = new RobloxMarketplaceItemData(1001, "c1", true, 95, 10, 4, 50, 700,
            true, "Resale", 1, "p1", null);
        AssertEqual("not purchasable in Shop",
            UgcActiveStockPolicy.MarketplaceRejectionReason(1001, "c1", resaleOnly));

        // A published zero is real evidence of no supply; a zero price is not a quote.
        var zeroPrice = new RobloxMarketplaceItemData(1001, "c1", true, 0, 10, 4, 50, null,
            false, "Shop", 1, "p1", null);
        AssertEqual("unknown or zero primary price",
            UgcActiveStockPolicy.MarketplaceRejectionReason(1001, "c1", zeroPrice));
        return Task.CompletedTask;
    }

    // The scanner looks at releases from the last year only.
    static Task TestScannerAgeWindowAsync()
    {
        var now = new DateTimeOffset(2026, 11, 27, 12, 0, 0, TimeSpan.Zero);
        AssertTrue(UgcActiveStockPolicy.IsWithinScannerAge(now.AddDays(-1), now));
        AssertTrue(UgcActiveStockPolicy.IsWithinScannerAge(now.AddMonths(-11), now));
        AssertTrue(!UgcActiveStockPolicy.IsWithinScannerAge(now.AddYears(-1).AddDays(-1), now));
        AssertTrue(!UgcActiveStockPolicy.IsWithinScannerAge(now.AddYears(-3), now));
        // An unknown or impossible creation date is not evidence of age.
        AssertTrue(UgcActiveStockPolicy.IsWithinScannerAge(null, now));
        AssertTrue(UgcActiveStockPolicy.IsWithinScannerAge(now.AddDays(1), now));

        var old = UgcBrandedEligibility(now.AddYears(-2), 5, 10, now);
        AssertTrue(!old);
        var fresh = UgcBrandedEligibility(now.AddMonths(-2), 5, 10, now);
        AssertTrue(fresh);
        return Task.CompletedTask;

        static bool UgcBrandedEligibility(DateTimeOffset? created, long left, long total,
            DateTimeOffset nowUtc) =>
            UgcActiveStockPolicy.HasMinimumSellThrough(true, left, total) &&
            UgcActiveStockPolicy.IsWithinScannerAge(created, nowUtc);
    }

    // Empty or partially failed scans keep the last valid rows instead of clearing them.
    static Task TestEmptyAndPartialResponsesPreserveValidRowsAsync()
    {
        var previous = new (int Id, int Price, bool Fresh)[]
            { (1, 95, true), (2, 65, true) };

        // A wholly failed request returns nothing: fresh rows survive.
        var kept = KeyedSnapshotReconciler.MergeFresh(previous,
            Array.Empty<(int Id, int Price, bool Fresh)>(),
            x => x.Id, Array.Empty<int>(), x => x.Fresh);
        AssertEqual(2, kept.Length);

        // Stale rows are not resurrected by an empty scan.
        var stale = KeyedSnapshotReconciler.MergeFresh(
            new (int Id, int Price, bool Fresh)[] { (3, 95, false) },
            Array.Empty<(int Id, int Price, bool Fresh)>(),
            x => x.Id, Array.Empty<int>(), x => x.Fresh);
        AssertEqual(0, stale.Length);

        // A confirmed invalidation beats a retained row, and a new row wins by key.
        var merged = KeyedSnapshotReconciler.MergeFresh(previous,
            new (int Id, int Price, bool Fresh)[] { (1, 249, true) },
            x => x.Id, new[] { 2 }, x => x.Fresh);
        AssertEqual(1, merged.Length);
        AssertEqual(249, merged[0].Price);

        // An empty JSON payload parses to no rows rather than an exception.
        using var emptyArray = JsonDocument.Parse("[]");
        AssertEqual(0, RobloxMarketplaceItemParser.Parse(emptyArray.RootElement).Count);
        using var notAnArray = JsonDocument.Parse("{\"error\":\"unavailable\"}");
        AssertEqual(0, RobloxMarketplaceItemParser.Parse(notAnArray.RootElement).Count);
        return Task.CompletedTask;
    }

    // Repeated refreshes must converge, never duplicate or briefly empty the board.
    static Task TestRepeatedRefreshesAreIdempotentAsync()
    {
        var rows = new ObservableCollection<(int Id, int Price)>
            { (1, 95), (2, 65), (3, 55) };
        var resets = 0;
        var everEmpty = false;
        rows.CollectionChanged += (_, e) =>
        {
            if (e.Action == NotifyCollectionChangedAction.Reset) resets++;
            if (rows.Count == 0) everEmpty = true;
        };

        for (var pass = 0; pass < 25; pass++)
            KeyedSnapshotReconciler.Apply(rows,
                new (int Id, int Price)[] { (1, 95), (2, 65), (3, 55) }, x => x.Id);

        AssertEqual(3, rows.Count);
        AssertEqual(0, resets);
        AssertTrue(!everEmpty);

        // A sold-out or now-overpriced row is removed; a surviving row keeps its place.
        KeyedSnapshotReconciler.Apply(rows,
            new (int Id, int Price)[] { (1, 95), (3, 150) }, x => x.Id);
        AssertEqual(2, rows.Count);
        AssertEqual(1, rows[0].Id);
        AssertEqual(0, resets);
        AssertTrue(!everEmpty);

        // Duplicate identities in one payload collapse instead of rendering twice.
        KeyedSnapshotReconciler.Apply(rows,
            new (int Id, int Price)[] { (1, 95), (1, 95), (1, 150) }, x => x.Id);
        AssertEqual(1, rows.Count);
        AssertEqual(95, rows[0].Price);
        return Task.CompletedTask;
    }

    // Selection stays deduplicated, category-fair and material-separated.
    static Task TestDuplicateAndCategorySelectionAsync()
    {
        var duplicated = UgcDiscoverySelectionPolicy.Select(
            new long[] { 1, 1, 2, 2, 3 }, [], [1], [], 10);
        AssertEqual(duplicated.Distinct().Count(), duplicated.Count);
        AssertEqual(3, duplicated.Count);

        // One category cannot own the whole request budget.
        var types = new Dictionary<long, int>();
        for (var id = 1; id <= 40; id++) types[id] = id <= 30 ? 8 : 41;
        var fair = UgcDiscoverySelectionPolicy.Select(
            Enumerable.Range(1, 40).Select(x => (long)x).ToArray(), [], [], [], 12, types);
        AssertTrue(fair.Any(id => types[id] == 41));

        // Duplicate asset IDs collapse to one enrichment request per asset.
        var candidates = new[]
        {
            new UgcResaleEnrichmentSelectionPolicy.Candidate(7, 8, true, true, 5, 10, 3, 1.5, 60, 60),
            new UgcResaleEnrichmentSelectionPolicy.Candidate(7, 8, true, true, 4, 10, 3, 1.5, 60, 60)
        };
        var selected = UgcResaleEnrichmentSelectionPolicy.Select(candidates, 5);
        AssertEqual(1, selected.Count);
        AssertEqual(5L, selected[0].UnitsAvailable!.Value); // first observation wins

        // Standard and emissive benchmarks never share a reference price.
        var offers = new[]
        {
            new UgcCategoryPrimaryPricePolicy.OriginalOffer(11, 8, 95, true, 5, false, false),
            new UgcCategoryPrimaryPricePolicy.OriginalOffer(12, 8, 190, true, 5, true, false)
        };
        var byMaterial = UgcCategoryPrimaryPricePolicy.FindLowestObservedOriginalPricesByMaterial(offers);
        AssertEqual(95, byMaterial[new UgcCategoryPrimaryPricePolicy.MaterialCategory(8, "STANDARD")]);
        AssertEqual(190, byMaterial[new UgcCategoryPrimaryPricePolicy.MaterialCategory(8, "EMISSIVE")]);
        var byType = UgcCategoryPrimaryPricePolicy.FindLowestObservedOriginalPrices(offers);
        AssertEqual(95, byType[8]);
        return Task.CompletedTask;
    }

    // The endpoint batches at 40; a larger request must not lose the tail.
    static async Task TestMarketplaceBatchSplitsBeyondEndpointLimitAsync()
    {
        var requestSizes = new List<int>();
        var ids = Enumerable.Range(0, 90).Select(x => $"item{x}").ToArray();
        using var client = new HttpClient(new DelegateHandler(async (request, cancellationToken) =>
        {
            using var body = JsonDocument.Parse(
                await request.Content!.ReadAsStringAsync(cancellationToken));
            var requested = body.RootElement.GetProperty("itemIds").EnumerateArray()
                .Select(x => x.GetString()!).ToArray();
            requestSizes.Add(requested.Length);
            var rows = requested.Select(id =>
            {
                var index = int.Parse(id[4..]) + 1;
                return new
                {
                    collectibleItemId = id, itemTargetId = index, price = 95, sales = 2,
                    unitsAvailableForConsumption = 1, assetStock = 10,
                    saleLocationType = "Shop"
                };
            });
            return new HttpResponseMessage(HttpStatusCode.OK)
            { Content = new StringContent(JsonSerializer.Serialize(rows)) };
        }));
        var dir = Path.Combine(Path.GetTempPath(), "rpt-marketplace-chunk", Guid.NewGuid().ToString("N"));
        try
        {
            var service = new RobloxMarketplaceItemService(client,
                new AppLogger(Path.Combine(dir, "test.log")));
            var rows = await service.GetManyAsync(ids);

            AssertEqual(90, rows.Count);
            AssertEqual(3, requestSizes.Count);
            AssertTrue(requestSizes.All(size => size <= 40));
            AssertEqual(90, requestSizes.Sum());
            AssertTrue(rows.Values.All(x => x.UnitsAvailable == 1));
            AssertTrue(UgcActiveStockPolicy.IsMarketplaceVerified(90, "item89", rows["item89"]));
            AssertTrue(UgcActiveStockPolicy.IsMarketplaceVerified(1, "item0", rows["item0"]));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    // A rate-limit cooldown stops later batches instead of fanning out requests.
    static async Task TestMarketplaceBatchStopsAtRateLimitAsync()
    {
        var calls = 0;
        using var client = new HttpClient(new DelegateHandler((_, _) =>
        {
            Interlocked.Increment(ref calls);
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter =
                new System.Net.Http.Headers.RetryConditionHeaderValue(TimeSpan.FromMinutes(5));
            return Task.FromResult(response);
        }));
        var dir = Path.Combine(Path.GetTempPath(), "rpt-marketplace-chunk-429",
            Guid.NewGuid().ToString("N"));
        try
        {
            var service = new RobloxMarketplaceItemService(client,
                new AppLogger(Path.Combine(dir, "test.log")));
            var ids = Enumerable.Range(0, 90).Select(x => $"item{x}").ToArray();
            var rows = await service.GetManyAsync(ids);
            AssertEqual(90, rows.Count);
            AssertEqual(1, calls); // The cooldown blocks every later batch.
            AssertTrue(rows.Values.All(x => x.UnitsAvailable is null));
            AssertTrue(rows.Values.All(x => !string.IsNullOrWhiteSpace(x.Error)));
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    // Momentum rotation must reach candidates beyond the first page on later scans.
    static Task TestMomentumRotationReachesTailCandidatesAsync()
    {
        var ranked = Enumerable.Range(1, 130).Select(x => (long)x).ToArray();
        var seen = new HashSet<long>();
        for (var rotation = 0; rotation < 12; rotation++)
            seen.UnionWith(UgcDiscoverySelectionPolicy.Select(ranked, [], [], [], 120,
                rotation: rotation));
        AssertEqual(130, seen.Count);

        // A capacity that divides the tail length must not freeze the offsets.
        var narrow = Enumerable.Range(1, 120 + 32).Select(x => (long)x).ToArray();
        var first = UgcDiscoverySelectionPolicy.Select(narrow, [], [], [], 120);
        var second = UgcDiscoverySelectionPolicy.Select(narrow, [], [], [], 120, rotation: 1);
        AssertTrue(second.Any(id => !first.Contains(id)));
        AssertEqual(120, second.Distinct().Count());
        return Task.CompletedTask;
    }
}
