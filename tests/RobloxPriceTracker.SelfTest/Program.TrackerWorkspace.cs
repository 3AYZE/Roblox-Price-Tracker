using RobloxPriceTracker.Infrastructure;

internal static partial class Program
{
    static Task TestTrackerWorkspaceNavigationAsync()
    {
        foreach (var page in new[] { "Dashboard", "OfficialDrops", "OfficialMarket", "Hunt", "Hunter", "UgcDrops" })
            AssertEqual(TrackerWorkspacePolicy.HomePage, TrackerWorkspacePolicy.Normalize(page));
        foreach (var page in new[] { "Watchlist", "Alerts", "Reports", "Analyzer" })
            AssertEqual(TrackerWorkspacePolicy.MyItemsPage, TrackerWorkspacePolicy.Normalize(page));
        AssertEqual(TrackerWorkspacePolicy.SettingsPage, TrackerWorkspacePolicy.Normalize("Settings"));
        AssertEqual(TrackerWorkspacePolicy.SavedSimulationsPage, TrackerWorkspacePolicy.Normalize("Portfolio"));
        return Task.CompletedTask;
    }

    static Task TestTrackedResaleSummaryAsync()
    {
        var now = new DateTimeOffset(2026, 12, 4, 12, 0, 0, TimeSpan.Zero);
        var market = new RobloxResaleMarketData(1, true, "Roblox Economy", null, 125,
            [], Enumerable.Range(1, 7).Select(x => new ResaleDataPoint(now.AddDays(-x), 2)).ToArray(),
            null, null);
        AssertEqual(125d, TrackedResaleSummary.From(market, now).Rap);
        AssertEqual(14d, TrackedResaleSummary.From(market, now).CompletedSales7d);
        AssertTrue(TrackedResaleSummary.From(market with { VolumeDataPoints = market.VolumeDataPoints.Take(6).ToArray() },
            now).CompletedSales7d is null);
        AssertTrue(TrackedResaleSummary.From(market, now.AddDays(42)).Rap is null);
        AssertTrue(TrackedResaleSummary.From(market with { IsAvailable = false }, now).Rap is null);
        return Task.CompletedTask;
    }
}
