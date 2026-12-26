namespace RobloxPriceTracker.Infrastructure;

public static class UgcDirectCheckExplanation
{
    public static string? ScannerFilterReason(int price, int? ceiling, int? earlierPrice, bool passesPrice,
        long? remaining, long? total, bool includeEarlier, DateTimeOffset? createdAt, DateTimeOffset now,
        bool passesSlowSalesRule = true)
    {
        if (!passesPrice)
        {
            if (earlierPrice is { } old && price > old)
                return $"Creator raised the price from {old:N0} to {price:N0} R$.";
            if (ceiling is { } limit && price > limit)
                return $"Creator price is {price:N0} R$; category cap is {limit:N0} R$.";
            if (ceiling is null)
                return "No trusted category/material buying ceiling. Research only; not eligible for the affordable scanner.";
            return "Creator price did not pass the scanner’s buying rules.";
        }
        if (!UgcActiveStockPolicy.IsWithinScannerAge(createdAt, now))
            return "Listing is at least one year old.";
        if (total is not > 0)
            return "Roblox did not verify the original edition size.";
        if (!UgcActiveStockPolicy.CanShowInStock(true, remaining, total, includeEarlier))
            return remaining is > 0 && remaining <= total && !includeEarlier
                ? "Under 50% sold. Enable Include under 50% sold to view it."
                : "No eligible original creator stock.";
        if (!passesSlowSalesRule)
            return $"Sells {UgcSlowSalesPolicy.MaximumSlowSalesPerDay:0.#} or fewer units per day " +
                $"with more than {UgcSlowSalesPolicy.LowStockException:N0} original units left.";
        return null;
    }
}
