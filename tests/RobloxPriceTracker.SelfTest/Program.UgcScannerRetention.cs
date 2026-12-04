using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using RobloxPriceTracker.Infrastructure;

internal static partial class Program
{
    static Task TestUgcScannerReturnFromBackgroundAsync()
    {
        var now = DateTimeOffset.UtcNow;
        var old = new[]
        {
            (Id: 1, Type: 8, Price: 95, Verified: now.AddMinutes(-15)),
            (Id: 2, Type: 42, Price: 95, Verified: now.AddMinutes(-16)),
            (Id: 3, Type: 61, Price: 50, Verified: now.AddMinutes(-17))
        };
        var partial = new[] { (Id: 3, Type: 61, Price: 50, Verified: now) };

        var returned = KeyedSnapshotReconciler.MergeScannerRows(old, partial,
            x => x.Id, Array.Empty<int>(), x => x.Price <= 95, x => x.Verified);
        AssertEqual(3, returned.Length);
        AssertEqual(3, returned[0].Id);
        AssertEqual(old[0].Verified, returned.Single(x => x.Id == 1).Verified);
        AssertTrue(!UgcActiveStockPolicy.IsActiveSnapshot(true, 4, 95, returned[1].Verified, now));
        AssertTrue(UgcActiveStockPolicy.IsActiveSnapshot(true, 4, 50, returned[0].Verified, now));

        var changes = new[] { (Id: 1, Type: 8, Price: 150, Verified: now) };
        var after = KeyedSnapshotReconciler.MergeScannerRows(returned, changes,
            x => x.Id, new[] { 2 }, x => x.Price <= 95, x => x.Verified);
        AssertEqual(150, after.Single(x => x.Id == 1).Price); // no obsolete cheap copy
        AssertTrue(after.All(x => x.Id != 2)); // verified withdrawal wins
        AssertEqual(2, KeyedSnapshotReconciler.MergeScannerRows(old, partial,
            x => x.Id, Array.Empty<int>(), _ => true, x => x.Verified, maximumRows: 2).Length);
        return Task.CompletedTask;
    }

    static async Task TestUgcStockThrottlePreservesPriorRowsAsync()
    {
        const long id = 991042;
        const string catalog = """
        {"data":[{"id":991042,"itemType":"Asset","name":"Fixture Hat","creatorTargetId":991,
          "assetType":8,"price":95,"collectibleItemId":"fixture-42","itemRestrictions":["Collectible"],
          "unitsAvailableForConsumption":4,"totalQuantity":100}]}
        """;
        var root = Path.Combine(Path.GetTempPath(), "rpt-ugc-last-seen-" + Guid.NewGuid().ToString("N"));
        try
        {
            async Task<RobloxUgcDiscoveryResult> Scan(int? units)
            {
                using var client = new HttpClient(new DelegateHandler((request, _) =>
                {
                    if (request.RequestUri!.Host == "catalog.roblox.com")
                        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                            { Content = new StringContent(catalog) });
                    if (units is null)
                    {
                        var blocked = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                        blocked.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(1));
                        return Task.FromResult(blocked);
                    }
                    var json = JsonSerializer.Serialize(new [] { new { collectibleItemId = "fixture-42",
                        itemTargetId = id, price = 95, unitsAvailableForConsumption = units, assetStock = 100,
                        saleLocationType = "Shop" } });
                    return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                        { Content = new StringContent(json) });
                }));
                return await new RobloxUgcDiscoveryService(client,
                    new AppLogger(Path.Combine(root, "fixture.log")), expandDiscovery: false).DiscoverAsync();
            }

            var before = await Scan(4);
            var incoming = await Scan(null);
            AssertTrue(incoming.IsPartial);
            AssertEqual(0, incoming.Items.Count);
            AssertEqual(0, incoming.InvalidatedAssetIds.Count);
            var retained = KeyedSnapshotReconciler.MergeScannerRows(before.Items, incoming.Items,
                x => x.AssetId, incoming.InvalidatedAssetIds, x => x.PrimaryMarketVerified,
                x => x.VerifiedAtUtc ?? DateTimeOffset.MinValue);
            AssertEqual(id, retained.Single().AssetId);
            AssertEqual(before.Items.Single().VerifiedAtUtc, retained.Single().VerifiedAtUtc);

            var soldOut = await Scan(0);
            AssertEqual(id, soldOut.InvalidatedAssetIds.Single());
            AssertEqual(0, KeyedSnapshotReconciler.MergeScannerRows(retained, soldOut.Items,
                x => x.AssetId, soldOut.InvalidatedAssetIds, x => x.PrimaryMarketVerified,
                x => x.VerifiedAtUtc ?? DateTimeOffset.MinValue).Length);

            using var soldInCatalog = JsonDocument.Parse(catalog.Replace("Consumption\":4", "Consumption\":0"));
            AssertEqual(0, RobloxUgcCatalogDiscoveryParser.ParseHydratedCandidates(soldInCatalog.RootElement).Count);
            AssertEqual(id, RobloxUgcCatalogDiscoveryParser.ParseHydratedCandidates(
                soldInCatalog.RootElement, new HashSet<long> { id }).Single().AssetId);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); }
    }
}
