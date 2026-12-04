using RobloxPriceTracker.Infrastructure;

internal static partial class Program
{
    static Task TestUgcListCountsAsync()
    {
        AssertEqual("9 matches · 18 filtered out", LiveDropScopePolicy.ListCountText(9, 27, 0));
        AssertEqual("27 matches", LiveDropScopePolicy.ListCountText(27, 27, 0));
        AssertEqual("1 match · 2 filtered out · 1 last seen", LiveDropScopePolicy.ListCountText(1, 3, 1));
        return Task.CompletedTask;
    }
}
