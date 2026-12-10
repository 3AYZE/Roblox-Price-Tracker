using System.Text.Json;
using RobloxPriceTracker.Infrastructure;

internal static partial class Program
{
    static Task TestUgcCategoryRegistryAsync()
    {
        var now = DateTimeOffset.UtcNow;
        var defaults = new UgcCategoryBuyingPricePolicy.Configuration();
        var reviewed = new (int Type, string Name, int Cap)[] {
            (8,"Hat",95), (41,"Hair",65), (42,"Face",95), (43,"Neck",55),
            (44,"Shoulder",55), (45,"Front",55), (46,"Back",140), (47,"Waist",65), (61,"Emote",50)
        };
        foreach (var (type, name, cap) in reviewed)
        {
            AssertEqual<int?>(cap, UgcCategoryPriceRegistry.StandardCeiling(type));
            AssertEqual<int?>(cap, UgcCategoryPriceRegistry.SearchCeiling(name));
            AssertEqual<int?>(cap, UgcCategoryPriceRegistry.EffectiveCeiling(type, defaults));
            var point = new UgcPriceIntegrityPolicy.PrimaryPriceObservation(84001, 900, type, cap, 400, now, true, "RobloxMarketplacePrimary");
            foreach (var material in new[] { "STANDARD", "UNKNOWN" })
            {
                var result = UgcCategoryBuyingPricePolicy.Evaluate(point, material, []);
                AssertTrue(UgcCategoryBuyingPricePolicy.IsLiveScannerListing(result.Classification, cap,
                    result.CeilingRobux, false, null, type, material));
                AssertTrue(!UgcCategoryBuyingPricePolicy.IsLiveScannerListing(result.Classification, cap + 1,
                    result.CeilingRobux, false, null, type, material));
            }
        }
        // A front pin with 668/1000 is retained for rechecks, but not
        // displayed in the default >=50% sold list until it crosses 500.
        AssertTrue(UgcActiveStockPolicy.CanShowInStock(true, 668, 1000, includeEarlier: true));
        AssertTrue(!UgcActiveStockPolicy.CanShowInStock(true, 668, 1000, includeEarlier: false));
        AssertTrue(UgcActiveStockPolicy.CanShowInStock(true, 500, 1000, includeEarlier: false));
        var original = new UgcPriceIntegrityPolicy.PrimaryPriceObservation(84002, 900, 45, 55, 500,
            now.AddDays(-1), true, "RobloxMarketplacePrimary");
        var moved = original with { AssetType = 46, PrimaryPrice = 140, ObservedAtUtc = now };
        var decision = UgcCategoryBuyingPricePolicy.Evaluate(moved, "STANDARD", [original]);
        AssertEqual(UgcCategoryBuyingPricePolicy.Above, decision.Classification);
        AssertEqual<int?>(55, decision.EarlierVerifiedPrice);
        AssertTrue(!UgcCategoryBuyingPricePolicy.IsLiveScannerListing(decision.Classification, moved.PrimaryPrice,
            decision.CeilingRobux, false, decision.EarlierVerifiedPrice, moved.AssetType, "STANDARD"));
        var unchanged = moved with { PrimaryPrice = 55 };
        AssertEqual(UgcCategoryBuyingPricePolicy.Good,
            UgcCategoryBuyingPricePolicy.Evaluate(unchanged, "STANDARD", [original]).Classification);
        AssertEqual(UgcCategoryBuyingPricePolicy.Good,
            UgcCategoryBuyingPricePolicy.Evaluate(moved, "STANDARD", [original with { CreatorId = 999 }]).Classification);
        var legacy = JsonSerializer.Deserialize<UgcCategoryBuyingPricePolicy.Configuration>("{\"ReferencePeriod\":\"2026-10\",\"Face\":55}")!;
        AssertTrue(legacy.IsValid);
        AssertEqual<int?>(55, UgcCategoryPriceRegistry.EffectiveCeiling(42, legacy));
        AssertEqual<int?>(55, UgcCategoryPriceRegistry.EffectiveCeiling(45, legacy));
        AssertEqual<int?>(65, UgcCategoryPriceRegistry.EffectiveCeiling(47, legacy));
        AssertEqual<int?>(55, UgcCategoryPriceRegistry.EffectiveCeiling(45, defaults with { Front = 999 }));
        AssertTrue(UgcCategoryPriceRegistry.StandardCeiling(64) is null);
        AssertTrue(UgcCategoryPriceRegistry.SearchCeiling("PBR") is null);
        AssertTrue(UgcDirectCheckExplanation.ScannerFilterReason(55, null, null, false, 400, 1000, false, now, now)!
            .Contains("No trusted category/material"));
        return Task.CompletedTask;
    }
}
