using RobloxPriceTracker.Infrastructure;

internal static partial class Program
{
    static Task TestUgcSlowSalesRuleAsync()
    {
        bool Visible(long? stock, bool hasSeries = true, double sales7 = 35, double? sales30 = 150, int days = 30) =>
            UgcSlowSalesPolicy.IsVisible(hasSeries, sales7, sales30, days, stock);

        // Exactly five sales per day hides while stock is above 500; 500 or less stays visible.
        AssertTrue(!Visible(501));
        AssertTrue(Visible(500));
        AssertTrue(!Visible(501, sales7: 0, sales30: 0));
        AssertTrue(Visible(500, sales7: 0, sales30: 0));

        // More than five sales per day in either window keeps the listing visible.
        AssertTrue(Visible(1000, sales7: 42, sales30: 180));
        AssertTrue(Visible(1000, sales7: 42, sales30: 150));
        AssertTrue(Visible(1000, sales7: 35, sales30: 180));
        AssertTrue(Visible(501, sales7: 35, sales30: 150.01));

        // Missing, thin or invalid sales evidence never hides a listing.
        AssertTrue(Visible(1000, hasSeries: false, sales7: 0, sales30: null, days: 0));
        AssertTrue(Visible(1000, sales7: 0, sales30: 0, days: 6));
        AssertTrue(Visible(1000, sales30: null));
        AssertTrue(Visible(1000, sales7: double.NaN));
        AssertTrue(Visible(1000, sales30: -1));
        AssertTrue(Visible(null));
        AssertTrue(Visible(500, hasSeries: false, sales7: 0, sales30: null, days: 0));

        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var slowReason = UgcDirectCheckExplanation.ScannerFilterReason(65, 65, null, true,
            400, 1000, false, now, now, passesSlowSalesRule: false);
        AssertTrue(slowReason is not null && slowReason.Contains("5 or fewer", StringComparison.Ordinal) &&
            slowReason.Contains("500", StringComparison.Ordinal));
        AssertEqual<string?>(null, UgcDirectCheckExplanation.ScannerFilterReason(65, 65, null, true,
            400, 1000, false, now, now));
        return Task.CompletedTask;
    }
}
