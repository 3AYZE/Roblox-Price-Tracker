namespace RobloxPriceTracker.Infrastructure;

internal sealed record UgcPendingCandidate(long Id, int Type, int Hint, DateTimeOffset QueuedAt);
internal sealed record UgcFeedCheckpoint(string Name, string Endpoint, string Cursor, int PageIndex,
    DateTimeOffset StartedAt, bool RefreshHead);
internal sealed record UgcSearchCheckpoint(int Schema, long Rotation, DateTimeOffset SavedAt,
    DateTimeOffset SearchRetryAt, DateTimeOffset DetailsRetryAt, UgcFeedCheckpoint[] Cursors,
    UgcPendingCandidate[] Pending, UgcPendingCandidate[] InFlight, long[] RecentlySelected)
{
    public Dictionary<string, int>? CategoryVisits { get; init; }
    public UgcDiscoveryMemory.Entry[]? DiscoveryMemory { get; init; }
    public Dictionary<string, UgcFeedYield>? FeedYields { get; init; }
}
