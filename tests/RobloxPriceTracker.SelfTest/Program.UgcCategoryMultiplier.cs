using System.Text.Json;
using RobloxPriceTracker.Infrastructure;

internal static partial class Program
{
    private static Task TestUgcDirectCheckExplanationAsync()
    {
        var now = new DateTimeOffset(2026, 12, 4, 0, 0, 0, TimeSpan.Zero);
        AssertTrue(UgcDirectCheckExplanation.ScannerFilterReason(150, 95, 95, false, 20, 100, false, now, now)!
            .Contains("raised the price"));
        AssertTrue(UgcDirectCheckExplanation.ScannerFilterReason(150, 95, null, false, 20, 100, false, now, now)!
            .Contains("category cap"));
        AssertTrue(UgcDirectCheckExplanation.ScannerFilterReason(95, 95, null, true, 20, 100, false, now.AddYears(-1), now)!
            .Contains("one year"));
        AssertTrue(UgcDirectCheckExplanation.ScannerFilterReason(95, 95, null, true, 20, null, false, now, now)!
            .Contains("edition size"));
        AssertTrue(UgcDirectCheckExplanation.ScannerFilterReason(95, 95, null, true, 51, 100, false, now, now)!
            .Contains("Under 50%"));
        AssertEqual<string?>(null, UgcDirectCheckExplanation.ScannerFilterReason(95, 95, null, true, 51, 100, true, now, now));
        return Task.CompletedTask;
    }

    private static async Task TestUgcCategoryMultiplierAsync()
    {
        AssertEqual(2, UgcDiscoverySelectionPolicy.CategorySlots(int.MinValue));
        AssertEqual(4, UgcDiscoverySelectionPolicy.CategorySlots(int.MaxValue));
        var served = new Dictionary<string, int>();
        for (var i = 0; i < 5; i++)
            foreach (var lane in UgcDiscoverySelectionPolicy.LeastCoveredCategories(served, i, 4))
                served[lane] = served.GetValueOrDefault(lane) + 1;
        AssertEqual(18, served.Count);
        var clock = new DiscoveryProbeClock();
        var searchCalls = new List<string>();
        var detailIds = new HashSet<long>();
        long listing = 80070, checkedMissing = 80072;
        var pass = 0;
        using var http = new HttpClient(new DelegateHandler(async (request, token) =>
        {
            if (request.Method == HttpMethod.Get)
            {
                searchCalls.Add(request.RequestUri!.Query);
                return JsonResponse(new { data = new[] { new { id = pass == 0 ? listing : 80071, itemType = "Asset", assetType = 8 } } });
            }

            using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
            if (request.RequestUri!.Host == "catalog.roblox.com")
            {
                if (pass == 2) return new HttpResponseMessage(System.Net.HttpStatusCode.ServiceUnavailable);
                var ids = json.RootElement.GetProperty("items").EnumerateArray()
                    .Select(a => a.GetProperty("id").GetInt64()).ToArray();
                detailIds.UnionWith(ids);
                AssertTrue(ids.Length <= 40);
                return JsonResponse(new { data = ids.Where(id => id != checkedMissing).Select(id => new
                {
                    id, itemType = "Asset", assetType = 8, creatorTargetId = 555, name = "Fixture",
                    itemRestrictions = new[] { "Collectible" }, collectibleItemId = $"fixture-{id}",
                    itemCreatedUtc = "2026-11-08T00:00:00Z", price = 95, totalQuantity = 100,
                    unitsAvailableForConsumption = 10, saleLocationType = "ShopAndAllExperiences"
                }) });
            }

            var quotes = json.RootElement.GetProperty("itemIds").EnumerateArray()
                .Select(x => x.GetString()!).ToArray();
            return JsonResponse(quotes.Select(id => new
            {
                collectibleItemId = id, itemTargetId = long.Parse(id[8..]), price = 95, assetStock = 100,
                unitsAvailableForConsumption = 10, saleLocationType = "ShopAndAllExperiences"
            }));
        }));
        var scanner = new RobloxUgcDiscoveryService(http, MissingUgcProbeLog(), clock: clock);
        scanner.SetCategorySearchSlots(3);
        var first = await scanner.DiscoverAsync(priorityAssetIds: [listing]);
        AssertEqual(6, searchCalls.Count);
        AssertEqual(3, searchCalls.Count(IsCategory));
        AssertTrue(first.DirectChecks[listing].InAutomaticSelection);

        scanner.SetCategorySearchSlots(4);
        clock.Now = clock.Now.AddMinutes(5);
        pass++;
        searchCalls.Clear();
        detailIds.Clear();
        var next = await scanner.DiscoverAsync(priorityAssetIds: [checkedMissing]);
        AssertEqual(6, searchCalls.Count);
        AssertEqual(4, searchCalls.Count(IsCategory));
        AssertTrue(searchCalls.Any(x => x.StartsWith("?Category=1&salesTypeFilter=2&SortType=3&Limit=30")));
        AssertTrue(detailIds.Contains(listing)); // it left search but was rechecked in the same total budget
        AssertTrue(next.Items.Any(x => x.AssetId == listing && x.PrimaryMarketVerified));
        AssertTrue(!next.DirectChecks[checkedMissing].InAutomaticSelection);
        AssertTrue(next.DirectChecks[checkedMissing].Verification.Contains("could not be verified"));
        AssertTrue(next.Items.All(x => x.AssetId != checkedMissing));
        clock.Now = clock.Now.AddMinutes(5);
        pass++;
        var unavailable = await scanner.DiscoverAsync(priorityAssetIds: [checkedMissing]);
        AssertTrue(unavailable.IsPartial);
        AssertTrue(unavailable.DirectChecks[checkedMissing].Verification.Contains("could not be verified"));
        static bool IsCategory(string query) => query.Contains("Keyword=") || query.Contains("Subcategory=");
    }
}
