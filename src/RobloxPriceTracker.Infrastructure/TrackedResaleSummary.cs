namespace RobloxPriceTracker.Infrastructure;

public readonly record struct TrackedResaleSummary(double? Rap, double? CompletedSales7d)
{
    public static TrackedResaleSummary From(RobloxResaleMarketData? market, DateTimeOffset now)
    {
        if (market is not { IsAvailable: true } ||
            OfficialResaleCoveragePolicy.IsDemonstrablyStaleLegacy(market, now))
            return default;
        var rap = market.RecentAveragePrice is > 0 and < double.PositiveInfinity
            ? market.RecentAveragePrice : null;
        return new TrackedResaleSummary(rap,
            OfficialResaleCoveragePolicy.CompletedDailyVolume(market.VolumeDataPoints, 7, now));
    }
}
