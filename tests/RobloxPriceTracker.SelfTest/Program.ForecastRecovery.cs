using RobloxPriceTracker.Core;
using RobloxPriceTracker.Infrastructure;

internal static partial class Program
{
    static async Task TestForecastRecoveryQuarantinesCorruptPrimaryAsync()
    {
        var directory = Path.Combine(Path.GetTempPath(), $"rpt-forecast-recovery-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "forecast-history.json");
        try
        {
            var key = new ItemKey(CatalogItemType.Asset, 905);
            var forecast = new PriceForecastResult(
                true, "test", 950, 940, 900, 1_000, 70, ForecastDirection.Bearish,
                2, 50, 10, 10, 25, 50, 5, 20, 1, -50, true, PriceForecastEngine.ModelVersion);
            var now = DateTimeOffset.UtcNow;

            var first = new ForecastHistoryStore(path);
            await first.InitializeAsync();
            await first.RecordAsync(key, 1, forecast, 1_000, now);
            await first.RecordAsync(key, 2, forecast with { NextPrice = 900 }, 900, now.AddMinutes(5));
            AssertTrue(File.Exists(path) && File.Exists(path + ".bak"));

            File.WriteAllText(path, "{ corrupted forecast history");

            var recovered = new ForecastHistoryStore(path);
            await recovered.InitializeAsync();
            var restored = await recovered.GetRecentAsync(key);
            AssertEqual(1, restored.Count);
            var quarantine = Directory.GetFiles(directory, "forecast-history.json.corrupt-*");
            AssertEqual(1, quarantine.Length);
            AssertTrue(File.ReadAllText(quarantine[0]).Contains("corrupted forecast history"));

            await recovered.RecordAsync(key, 3, forecast with { NextPrice = 880 }, 950, now.AddMinutes(10));
            AssertTrue(!File.ReadAllText(path + ".bak").Contains("corrupted forecast history"));
            var stats = await recovered.GetStatsAsync(key);
            AssertEqual(1, stats.EvaluatedForecasts);
            var recent = await recovered.GetRecentAsync(key);
            AssertEqual(2, recent.Count);
        }
        finally
        {
            try { Directory.Delete(directory, recursive: true); } catch { }
        }
    }

    static Task TestDefaultHttpClientUsesAppVersionAsync()
    {
        using var client = RobloxCatalogProvider.CreateDefaultHttpClient();
        var userAgent = client.DefaultRequestHeaders.UserAgent.ToString();
        AssertTrue(userAgent.StartsWith("RobloxPriceTracker/", StringComparison.Ordinal));
        AssertTrue(!userAgent.Contains("/0.3.0", StringComparison.Ordinal));
        return Task.CompletedTask;
    }
}
