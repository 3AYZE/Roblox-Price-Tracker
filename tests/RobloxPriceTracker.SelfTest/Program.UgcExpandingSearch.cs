using System.Net;
using System.Text.Json;
using RobloxPriceTracker.Infrastructure;

internal static partial class Program
{
    static async Task TestUgcExpandingSearchAsync()
    {
        var targets = new[]
        {
            (Id:106965602704801L, Type:41, Name:"Frutiger Aero Scene Hair V2", Price:65, Left:340, Total:1000),
            (Id:105668180547176L, Type:8, Name:"Black Eclipse Voidstar", Price:95, Left:447, Total:3000),
            (Id:112118907523792L, Type:44, Name:"White Starry Heart Aura", Price:55, Left:419, Total:1000),
            (Id:108303540623500L, Type:61, Name:"MM2 Fake Death Troll", Price:50, Left:993, Total:3000)
        };
        var clock = new DiscoveryProbeClock();
        var queries = new List<string>();
        var selected = new HashSet<long>();
        var seenTargets = new HashSet<long>();
        var refreshedRecentHead = false;
        var reachedPastSixPages = false;
        var attemptedTypedFallback = 0;
        var fixtureScan = 0;
        var nextFixture = 100_000L;
        var firstPassFixtures = new HashSet<long>();
        using var http = new HttpClient(new DelegateHandler(async (request, cancellationToken) =>
        {
            if (request.Method == HttpMethod.Get)
            {
                var query = request.RequestUri!.Query;
                queries.Add(query);
                if (query.Contains("Subcategory=21&", StringComparison.Ordinal))
                {
                    attemptedTypedFallback++;
                    return new HttpResponseMessage(HttpStatusCode.BadRequest);
                }
                var cursorIndex = query.IndexOf("&Cursor=fixture-", StringComparison.Ordinal);
                var page = cursorIndex < 0 ? 1 : int.Parse(query[(cursorIndex + "&Cursor=fixture-".Length)..]);
                var recent = query.StartsWith("?Category=1&salesTypeFilter=2&SortType=3&Limit=30", StringComparison.Ordinal);
                var desired = query.Contains("Keyword=Hair") ? targets[0]
                    : query.Contains("Subcategory=54") ? targets[1]
                    : query.Contains("Subcategory=23") ? targets[2]
                    : query.Contains("Subcategory=39") ? targets[3] : default;
                if (recent && fixtureScan == 4 && page == 1) refreshedRecentHead = true;
                if (recent && page > 6) reachedPastSixPages = true;
                var batch = Enumerable.Range(0, 30).Select(i => new
                {
                    id = i == 0 && desired.Id > 0 ? desired.Id : ++nextFixture,
                    assetType = i == 0 && desired.Id > 0 ? desired.Type : 8,
                    itemType = "Asset",
                    unitsAvailableForConsumption = i == 0 && desired.Id > 0 ? desired.Left : 1,
                    totalQuantity = i == 0 && desired.Id > 0 ? desired.Total : 2,
                    price = i == 0 && desired.Id > 0 ? desired.Price : 99,
                }).ToArray();
                if (fixtureScan == 0) firstPassFixtures.UnionWith(batch.Select(x => x.id));
                return JsonResponse(new { nextPageCursor = $"fixture-{page + 1}", data = batch });
            }

            if (request.RequestUri!.Host == "catalog.roblox.com")
            {
                using var post = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
                var ids = post.RootElement.GetProperty("items").EnumerateArray()
                    .Select(x => x.GetProperty("id").GetInt64()).ToArray();
                AssertTrue(ids.Length <= 40);
                selected.UnionWith(ids);
                return JsonResponse(new { data = ids.Select(id =>
                {
                    var t = targets.FirstOrDefault(x => x.Id == id);
                    return new {
                        id, itemType = "Asset", assetType = t.Id > 0 ? t.Type : 8, name = t.Name ?? $"Fixture {id}",
                        creatorTargetId = 12345, itemRestrictions = new[] { "Collectible" },
                        collectibleItemId = t.Id > 0 ? $"fixture-{id}" : null, itemCreatedUtc = "2026-09-08T15:20:01Z",
                        price = 95, unitsAvailableForConsumption = 1, totalQuantity = 2,
                        saleLocationType = "ShopAndAllExperiences"
                    };
                }) });
            }

            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            var requestedQuoteIds = request.Content is not null
                ? body.RootElement.GetProperty("itemIds").EnumerateArray()
                    .Select(x => x.GetString()).ToHashSet()
                : [];
            return JsonResponse(targets.Where(row => requestedQuoteIds.Contains($"fixture-{row.Id}")).Select(row => new
            {
                collectibleItemId = $"fixture-{row.Id}", itemTargetId = row.Id, price = row.Price,
                unitsAvailableForConsumption = row.Left, assetStock = row.Total, saleLocationType = "ShopAndAllExperiences"
            }));
        }));

        var scanner = new RobloxUgcDiscoveryService(http, MissingUgcProbeLog(), clock: clock);
        var recoveredOverflow = false;
        for (; fixtureScan < 11; ++fixtureScan)
        {
            var before = queries.Count;
            var previouslySelected = selected.ToHashSet();
            var scan = await scanner.DiscoverAsync(); // no item IDs are fed into discovery
            AssertTrue(queries.Count - before <= 7); // six feeds, one explicitly rejected route can fall back
            AssertTrue(scan.DiscoveredCount <= 120);
            if (fixtureScan == 1)
                recoveredOverflow = selected.Except(previouslySelected).Any(firstPassFixtures.Contains);
            foreach (var row in scan.Items)
            {
                var target = targets.Single(x => x.Id == row.AssetId);
                AssertEqual(target.Price, row.Price);
                AssertTrue(UgcActiveStockPolicy.HasMinimumSellThrough(row.PrimaryMarketVerified, row.UnitsAvailable, row.TotalQuantity));
                AssertTrue(UgcActiveStockPolicy.IsWithinScannerAge(row.CreatedAtUtc, clock.Now));
                seenTargets.Add(row.AssetId);
            }
            clock.Now = clock.Now.AddMinutes(3);
        }
        AssertTrue(queries.Any(x => x.Contains("Keyword=Face")));
        AssertEqual(1, attemptedTypedFallback);
        AssertTrue(recoveredOverflow);
        AssertTrue(refreshedRecentHead);
        AssertTrue(reachedPastSixPages);
        AssertEqual(4, seenTargets.Count);
    }
}
