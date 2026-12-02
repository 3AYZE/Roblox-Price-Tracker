using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using RobloxPriceTracker.Infrastructure;

internal static partial class Program
{
    static async Task TestOfficialProgressiveEnrichmentAsync()
    {
        var searches = new List<string>();
        var resaleCalls = 0;
        var root = Path.Combine(Path.GetTempPath(), "rpt-official-progressive-" + Guid.NewGuid().ToString("N"));
        using var client = new HttpClient(new DelegateHandler((request, _) =>
        {
            if (request.RequestUri!.Host == "catalog.roblox.com")
            {
                searches.Add(request.RequestUri.Query);
                var json = """
                {"nextPageCursor":"page2","data":[{"id":991001,"itemType":"Asset","name":"Synthetic Limited",
                  "creatorTargetId":1,"creatorType":"User","assetType":8,"lowestPrice":100,
                  "collectibleItemId":"6fc33531-3a2d-4c27-9d47-74f4bdc2d6f0","itemRestrictions":["Limited"]}]}
                """;
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json) });
            }
            resaleCalls++;
            var now = DateTimeOffset.UtcNow;
            var jsonResale = JsonSerializer.Serialize(new {
                recentAveragePrice = 150,
                priceDataPoints = Enumerable.Range(1, 7).Select(i => new { date = now.AddDays(-i), value = 150 }),
                volumeDataPoints = Enumerable.Range(1, 7).Select(i => new { date = now.AddDays(-i), value = 2 })
            });
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(jsonResale) });
        }));
        try
        {
            var logger = new AppLogger(Path.Combine(root, "test.log"));
            var service = new RobloxOfficialLimitedMarketService(client, logger, new RobloxResaleDataService(client, logger));
            var result = await service.ScanAsync();
            AssertEqual(1, searches.Count);
            AssertEqual(1, resaleCalls);
            AssertEqual(150d, result.Items.Single().Rap);
            AssertTrue(result.Items.Single().HasRecentSalesCoverage);
            AssertEqual(14d, result.Items.Single().Sales7d);
            AssertTrue(!result.DiscoveryComplete);
            await service.ScanAsync();
            AssertEqual(2, searches.Count);
            AssertTrue(searches[0] != searches[1]);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    static async Task TestUgcDiscoveryCooldownAsync()
    {
        var requests = 0;
        var root = Path.Combine(Path.GetTempPath(), "rpt-ugc-cooldown-" + Guid.NewGuid().ToString("N"));
        using var client = new HttpClient(new DelegateHandler((_, _) =>
        {
            requests++;
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(12));
            return Task.FromResult(response);
        }));
        try
        {
            var service = new RobloxUgcDiscoveryService(client, new AppLogger(Path.Combine(root, "test.log")));
            try { await service.DiscoverAsync(); throw new InvalidOperationException("Expected throttling"); }
            catch (RobloxUgcDiscoveryException ex) { AssertEqual(RobloxUgcDiscoveryFailureKind.RateLimited, ex.Kind); }
            var next = await service.DiscoverAsync();
            AssertTrue(next.IsPartial);
            AssertEqual(1, requests);
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
