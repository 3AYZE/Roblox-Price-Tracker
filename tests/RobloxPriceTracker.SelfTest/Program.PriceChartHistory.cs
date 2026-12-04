using RobloxPriceTracker.Core;
using RobloxPriceTracker.Infrastructure;

internal static partial class Program
{
    static async Task TestWatchlistPriceChartHistoryAsync()
    {
        var path = TempStatePath();
        try
        {
            var repo = new JsonFileRepository(path);
            await repo.InitializeAsync();
            var a = new ItemKey(CatalogItemType.Asset, 31301);
            var b = new ItemKey(CatalogItemType.Asset, 31302);
            var other = new ItemKey(CatalogItemType.Asset, 31303);
            var now = DateTimeOffset.UtcNow;
            var engine = new AlertEngine();

            foreach (var key in new[] { a, b, other })
                await repo.AddOrUpdateTrackedAssetAsync(Available(key, 1_000, now, $"Asset {key.Id}"), 25);

            async Task Observe(ItemKey key, long price, long sequence)
            {
                var snapshot = await repo.LoadSnapshotAsync(key) ?? throw new InvalidOperationException("Missing fixture");
                var t = now.AddMinutes(sequence);
                var decision = engine.Evaluate(snapshot, Available(key, price, t, $"Asset {key.Id}"), sequence, t);
                AssertTrue(await repo.CommitDecisionAsync(decision, sequence));
            }

            await Observe(a, 120, 1);
            await Observe(b, 70, 2);
            await Observe(a, 130, 3);
            await Observe(other, 200, 4);
            await Observe(b, 60, 5);
            await Observe(a, 90, 6);

            var points = await repo.GetPriceChartHistoryAsync([a, b, a], pointsPerItem: 2);
            AssertEqual(2, points.Count);
            AssertEqual(2, points[a].Count);
            AssertEqual(130L, points[a][0].Price!.Value);
            AssertEqual(90L, points[a][1].Price!.Value);
            AssertEqual(70L, points[b][0].Price!.Value);
            AssertEqual(60L, points[b][1].Price!.Value);
            AssertEqual(0, (await repo.GetPriceChartHistoryAsync(Array.Empty<ItemKey>())).Count);
            AssertEqual(0, (await repo.GetPriceChartHistoryAsync([other], pointsPerItem: 0)).Count);
        }
        finally { TryDeleteState(path); }
    }
}
