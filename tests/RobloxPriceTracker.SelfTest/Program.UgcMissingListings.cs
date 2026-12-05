using System.Net;
using System.Text.Json;
using RobloxPriceTracker.Infrastructure;

internal static partial class Program
{
    private sealed class DiscoveryProbeClock : TimeProvider
    {
        public DateTimeOffset Now = new(2026, 12, 4, 14, 0, 0, TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static HttpResponseMessage JsonResponse(object value) =>
        new(HttpStatusCode.OK) { Content = new StringContent(JsonSerializer.Serialize(value)) };

    private static AppLogger MissingUgcProbeLog() =>
        new(Path.Combine(Path.GetTempPath(), "rpt-selftest", Guid.NewGuid().ToString("N"), "app.log"));

    static async Task TestUgcDiscoveryResumesAfterThrottleAsync()
    {
        var clock = new DiscoveryProbeClock();
        var searchCalls = new List<string>();
        var cycle = 1;
        using var http = new HttpClient(new DelegateHandler((request, _) =>
        {
            if (request.Method != HttpMethod.Get)
                return Task.FromResult(JsonResponse(new { data = Array.Empty<object>() }));
            var query = request.RequestUri!.Query;
            searchCalls.Add(query);
            var day = query.Contains("SortAggregation=1", StringComparison.OrdinalIgnoreCase);
            var continued = query.Contains("Cursor=resume-2", StringComparison.OrdinalIgnoreCase);
            if (cycle == 1 && searchCalls.Count > 1)
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.TooManyRequests));
            if (!day)
                return Task.FromResult(JsonResponse(new { data = Array.Empty<object>() }));
            var id = continued ? 76002 : 76001;
            return Task.FromResult(JsonResponse(new { nextPageCursor = continued ? null : "resume-2",
                data = new[] { new { id, itemType = "Asset", assetType = 8 } } }));
        }));
        var service = new RobloxUgcDiscoveryService(http, MissingUgcProbeLog(), clock: clock);
        var first = await service.DiscoverAsync();
        AssertTrue(first.IsPartial);
        AssertEqual(2, searchCalls.Count);
        AssertTrue(!searchCalls[1].Contains("SortAggregation=1", StringComparison.Ordinal));
        AssertTrue(!searchCalls.Any(x => x.Contains("Cursor=resume-2", StringComparison.Ordinal)));
        clock.Now = clock.Now.AddMinutes(2);
        cycle++;
        var before = searchCalls.Count;
        var next = await service.DiscoverAsync();
        var resumed = searchCalls.Skip(before).Where(query => query.Contains("SortAggregation=1")).ToArray();
        AssertEqual(1, resumed.Length);
        AssertTrue(resumed[0].Contains("Cursor=resume-2", StringComparison.Ordinal));
        AssertEqual(1, next.DiscoveredCount);
    }

    static async Task TestReportedUgcListingsAsync()
    {
        var reported = new[]
        {
            (Id:106965602704801L, Type:41, Name:"Frutiger Aero Scene Hair V2", Price:65, Left:340, Total:1000),
            (Id:105668180547176L, Type:8, Name:"Black Eclipse Voidstar", Price:95, Left:447, Total:3000),
            (Id:112118907523792L, Type:44, Name:"White Starry Heart Aura", Price:55, Left:419, Total:1000),
            (Id:108303540623500L, Type:61, Name:"MM2 Fake Death Troll", Price:50, Left:993, Total:3000)
        };
        var searchCalls = 0;
        var detailCalls = 0;
        var stockCalls = 0;
        using var http = new HttpClient(new DelegateHandler(async (request, cancellationToken) =>
        {
            if (request.Method == HttpMethod.Get)
            {
                searchCalls++;
                return new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            }
            if (request.RequestUri!.Host == "catalog.roblox.com")
            {
                detailCalls++;
                using var payload = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                var wanted = payload.RootElement.GetProperty("items").EnumerateArray()
                    .Select(row => row.GetProperty("id").GetInt64());
                AssertTrue(wanted.SequenceEqual(reported.Select(row => row.Id)));
                return JsonResponse(new { data = reported.Select(row => new {
                    id = row.Id, itemType = "Asset", assetType = row.Type, name = row.Name, creatorTargetId = 12345,
                    itemRestrictions = new[] {"Collectible"}, collectibleItemId = $"fixture-{row.Id}",
                    itemCreatedUtc = "2026-09-08T15:20:01Z", price = 500,
                    totalQuantity = 3000, unitsAvailableForConsumption = 2999, saleLocationType = "ShopAndAllExperiences"
                }) });
            }
            stockCalls++;
            return JsonResponse(reported.Select(row => new {
                collectibleItemId = $"fixture-{row.Id}", itemTargetId = row.Id, price = row.Price,
                unitsAvailableForConsumption = row.Left, assetStock = row.Total, saleLocationType = "ShopAndAllExperiences"
            }));
        }));
        var clock = new DiscoveryProbeClock();
        var service = new RobloxUgcDiscoveryService(http, MissingUgcProbeLog(), clock: clock);
        var ids = reported.Select(x => x.Id).ToArray();
        for (var pass = 0; pass < 2; pass++)
        {
            var result = await service.DiscoverAsync(priorityAssetIds: ids.Concat(ids).ToArray());
            AssertTrue(result.IsPartial);
            AssertEqual(4, result.Items.Count);
            AssertEqual(4, result.DirectChecks.Count);
            AssertTrue(result.DirectChecks.Values.All(x => !x.InAutomaticSelection && x.Verification == "Verified creator stock."));
            foreach (var row in result.Items)
            {
                var input = reported.Single(x => x.Id == row.AssetId);
                AssertEqual(input.Price, row.Price);
                AssertEqual((long?)input.Left, row.UnitsAvailable);
                AssertEqual((long?)input.Total, row.TotalQuantity);
                AssertTrue(row.CreatedAtUtc.HasValue); // current catalog field
                AssertTrue(UgcActiveStockPolicy.HasMinimumSellThrough(row.PrimaryMarketVerified, row.UnitsAvailable, row.TotalQuantity));
                AssertTrue(UgcActiveStockPolicy.IsWithinScannerAge(row.CreatedAtUtc, clock.Now));
                var material = UgcCategoryPrimaryPricePolicy.MaterialClass(row.IsEmissive, row.IsPbr);
                var ceiling = UgcCategoryPrimaryPricePolicy.October2026TypicalOriginalReference(row.AssetType, UgcCategoryPrimaryPricePolicy.Standard);
                AssertTrue(UgcCategoryBuyingPricePolicy.IsLiveScannerListing(UgcCategoryBuyingPricePolicy.Insufficient,
                    row.Price, ceiling, false, row.Price, row.AssetType, material));
                AssertTrue(!UgcCategoryBuyingPricePolicy.IsLiveScannerListing(UgcCategoryBuyingPricePolicy.Insufficient,
                    row.Price, ceiling, false, row.Price - 1, row.AssetType, material)); // repricing protection intact
            }
        }
        AssertEqual(1, searchCalls); // cooldown prevents additional search traffic
        AssertEqual(2, detailCalls);
        AssertEqual(1, stockCalls); // the independently verified quote is reused only within its existing short TTL
    }
}
