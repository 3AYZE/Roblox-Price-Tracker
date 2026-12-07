using System.Text.Json;
using RobloxPriceTracker.Infrastructure;

internal static partial class Program
{
    static async Task TestUgcNovelDiscoveryAsync()
    {
        var clock = new DiscoveryProbeClock();
        var folder = Path.Combine(Path.GetTempPath(), "rpt-novel-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        var queries = new List<string>();
        var hydrated = new List<long>();
        var pass = 0;
        try
        {
            using var http = new HttpClient(new DelegateHandler(async (request, token) =>
            {
                if (request.Method == HttpMethod.Get)
                {
                    var query = request.RequestUri!.Query;
                    queries.Add(query);
                    var recent = query.StartsWith("?Category=1&salesTypeFilter=2&SortType=3&Limit=30", StringComparison.Ordinal);
                    if (!recent)
                        return JsonResponse(new { data = new[] { new { id = 970001L, itemType = "Asset", assetType = 8 } } });
                    var cursor = query.Contains("Cursor=deep-2") ? 2 : query.Contains("Cursor=deep-3") ? 3 : 1;
                    var id = cursor == 1 ? (pass == 0 ? 970001L : 970004L) : 970000L + cursor;
                    return JsonResponse(new { nextPageCursor = $"deep-{cursor + 1}",
                        data = new[] { new { id, itemType = "Asset", assetType = 8 } } });
                }
                using var json = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(token));
                if (request.RequestUri!.Host == "catalog.roblox.com")
                {
                    var ids = json.RootElement.GetProperty("items").EnumerateArray()
                        .Select(x => x.GetProperty("id").GetInt64()).ToArray();
                    hydrated.AddRange(ids);
                    return JsonResponse(new { data = ids.Select(id => new {
                        id, itemType = "Asset", assetType = 8, name = "Fixture", creatorTargetId = 555,
                        itemRestrictions = new[] { "Collectible" }, collectibleItemId = $"fixture-{id}",
                        price = 95, totalQuantity = 100, unitsAvailableForConsumption = 10,
                        saleLocationType = "ShopAndAllExperiences"
                    }) });
                }
                return JsonResponse(json.RootElement.GetProperty("itemIds").EnumerateArray()
                    .Select(x => x.GetString()!).Select(id => new {
                        collectibleItemId = id, itemTargetId = long.Parse(id[8..]),
                        price = 95, assetStock = 100, unitsAvailableForConsumption = 10,
                        saleLocationType = "ShopAndAllExperiences"
                    }).ToArray());
            }));
            var path = Path.Combine(folder, "checkpoint.json");
            var service = new RobloxUgcDiscoveryService(http, MissingUgcProbeLog(), clock: clock, progressPath: path);
            var first = await service.DiscoverAsync();
            AssertEqual(6, queries.Count);
            AssertTrue(queries.Any(x => x.Contains("Cursor=deep-2")));
            AssertTrue(hydrated.ToHashSet().SetEquals(new long[] { 970001, 970002 }));
            AssertEqual(2, first.Items.Count);

            pass++;
            clock.Now = clock.Now.AddMinutes(1);
            queries.Clear(); hydrated.Clear();
            service = new RobloxUgcDiscoveryService(http, MissingUgcProbeLog(), clock: clock, progressPath: path);
            var second = await service.DiscoverAsync();
            AssertEqual(6, queries.Count);
            AssertTrue(queries.Any(x => x.Contains("SortType=3&Limit=30") && !x.Contains("Cursor=")));
            AssertTrue(queries.Any(x => x.Contains("Cursor=deep-3")));
            AssertTrue(hydrated.ToHashSet().SetEquals(new long[] { 970003, 970004 }));
            AssertEqual(2, second.Items.Count);
            AssertTrue(second.Items.All(x => x.PrimaryMarketVerified));
            // An explicit Check Link must bypass duplicate suppression.
            clock.Now = clock.Now.AddMinutes(1);
            hydrated.Clear();
            var manual = await service.DiscoverAsync(priorityAssetIds: [970001]);
            AssertTrue(hydrated.Contains(970001));
            AssertTrue(manual.DirectChecks.ContainsKey(970001));
        }
        finally { Directory.Delete(folder, true); }
    }
}
