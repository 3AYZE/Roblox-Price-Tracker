namespace RobloxPriceTracker.Infrastructure;

/// <summary>
/// Hides slow-selling UGC Limiteds from the live list. Verified resale sales
/// must exceed five units per day, unless the remaining original stock is
/// already scarce. Missing or thin resale evidence never hides a listing.
/// </summary>
public static class UgcSlowSalesPolicy
{
    public const double MaximumSlowSalesPerDay = 5d;
    public const long LowStockException = 500;
    public const int MinimumVolumeEvidenceDays = 7;

    public static bool IsVisible(
        bool hasRecentResaleVolume,
        double salesLast7d,
        double? completedResales30d,
        int volumeEvidenceDays,
        long? remainingOriginalStock)
    {
        // The low-stock exception also covers unknown stock: never hide a
        // listing when original stock is not proven to be above the limit.
        if (remainingOriginalStock is not > LowStockException) return true;
        if (!hasRecentResaleVolume || volumeEvidenceDays < MinimumVolumeEvidenceDays) return true;
        if (completedResales30d is not { } sales30 ||
            !double.IsFinite(sales30) || sales30 < 0d ||
            !double.IsFinite(salesLast7d) || salesLast7d < 0d)
            return true;
        return sales30 / 30d > MaximumSlowSalesPerDay ||
               salesLast7d / 7d > MaximumSlowSalesPerDay;
    }
}
