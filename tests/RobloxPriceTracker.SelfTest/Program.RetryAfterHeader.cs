using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using System.Reflection;
using RobloxPriceTracker.Infrastructure;

internal static partial class Program
{
    static async Task TestRetryAfterHeaderDateAsync()
    {
        var now = new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero);
        using (var numeric = new HttpResponseMessage(HttpStatusCode.TooManyRequests))
        {
            numeric.Headers.RetryAfter = new RetryConditionHeaderValue(TimeSpan.FromSeconds(30));
            AssertEqual(TimeSpan.FromSeconds(30), RetryAfterHeader.GetDelay(numeric, now) ?? TimeSpan.MinValue);
        }
        using (var dated = new HttpResponseMessage(HttpStatusCode.TooManyRequests))
        {
            dated.Headers.RetryAfter = new RetryConditionHeaderValue(now.AddSeconds(45));
            AssertEqual(TimeSpan.FromSeconds(45), RetryAfterHeader.GetDelay(dated, now) ?? TimeSpan.MinValue);
        }
        using (var past = new HttpResponseMessage(HttpStatusCode.TooManyRequests))
        {
            past.Headers.RetryAfter = new RetryConditionHeaderValue(now.AddSeconds(-5));
            AssertEqual(TimeSpan.Zero, RetryAfterHeader.GetDelay(past, now) ?? TimeSpan.MinValue);
        }
        using (var none = new HttpResponseMessage(HttpStatusCode.TooManyRequests))
            AssertTrue(RetryAfterHeader.GetDelay(none, now) is null);

        var folder = Path.Combine(Path.GetTempPath(), "rpt-retry-date-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var calls = 0;
            using var client = new HttpClient(new DelegateHandler((_, _) =>
            {
                calls++;
                if (calls == 1)
                {
                    var limited = new HttpResponseMessage(HttpStatusCode.TooManyRequests);
                    limited.Headers.RetryAfter =
                        new RetryConditionHeaderValue(DateTimeOffset.UtcNow.AddSeconds(-10));
                    return Task.FromResult(limited);
                }
                return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
                {
                    Content = new StringContent("{}")
                });
            }));
            var logger = new AppLogger(Path.Combine(folder, "test.log"));
            var service = new RobloxUgcItemIntelligenceService(
                client, logger, new RobloxResaleDataService(client, logger));
            var method = typeof(RobloxUgcItemIntelligenceService).GetMethod(
                "SendGetWithRetryAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var watch = Stopwatch.StartNew();
            var task = (Task<HttpResponseMessage>)method.Invoke(service,
                new object[] { new Uri("https://example.test/retry"), "test", CancellationToken.None })!;
            using var response = await task;
            watch.Stop();
            AssertEqual(HttpStatusCode.OK, response.StatusCode);
            AssertEqual(2, calls);
            AssertTrue(watch.Elapsed < TimeSpan.FromMilliseconds(2500));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }
}
