using System.Net;
using System.Net.Http.Headers;
using RobloxPriceTracker.Infrastructure;

internal static partial class Program
{
    static async Task TestOfficialDiscoveryRateLimitStopsAsync()
    {
        var requests = 0;
        var root = Path.Combine(Path.GetTempPath(), "rpt-official-cooldown", Guid.NewGuid().ToString("N"));
        using var client = new HttpClient(new DelegateHandler((_, _) =>
        {
            requests++;
            var response = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
            response.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromMinutes(12));
            return Task.FromResult(response);
        }));
        try
        {
            var logger = new AppLogger(Path.Combine(root, "test.log"));
            var service = new RobloxOfficialLimitedMarketService(client, logger,
                new RobloxResaleDataService(client, logger));
            var first = await service.ScanAsync();
            AssertEqual(1, requests);
            AssertTrue(!first.DiscoveryComplete);
            AssertTrue(!OfficialLimitedRefreshPolicy.ShouldReplaceRows(first));
            var second = await service.ScanAsync();
            AssertEqual(1, requests);
            AssertTrue(!second.DiscoveryComplete);
            AssertTrue(!OfficialLimitedRefreshPolicy.ShouldReplaceRows(second));
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }
}
