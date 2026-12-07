using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace RobloxPriceTracker.Infrastructure;

public enum RobloxUgcDiscoveryFailureKind
{
    RateLimited,
    Offline,
    Protocol
}

public sealed class RobloxUgcDiscoveryException : Exception
{
    public RobloxUgcDiscoveryException(
        RobloxUgcDiscoveryFailureKind kind,
        string message,
        int? statusCode = null,
        TimeSpan? retryAfter = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        Kind = kind;
        StatusCode = statusCode;
        RetryAfter = retryAfter;
    }

    public RobloxUgcDiscoveryFailureKind Kind { get; }
    public int? StatusCode { get; }
    public TimeSpan? RetryAfter { get; }
}

public sealed record RobloxUgcCatalogCandidate(
    long AssetId,
    string Name,
    string CreatorName,
    long CreatorId,
    int AssetType,
    string Category,
    int Price,
    long PurchaseCount,
    long? UnitsAvailable,
    long? TotalQuantity,
    long FavoriteCount,
    string? CollectibleItemId = null,
    long? LowestResalePrice = null,
    bool HasResellers = false,
    bool PrimaryMarketVerified = false,
    bool? IsEmissive = null,
    bool? IsPbr = null)
{
    public DateTimeOffset? VerifiedAtUtc { get; init; }
    public DateTimeOffset? CreatedAtUtc { get; init; }
    public bool StockOnlyRecheck { get; init; }
}

public sealed record UgcDirectCheck(bool InAutomaticSelection, string Verification);

public sealed record UgcScanActivity(bool SavedStockPass, int Candidates, int VerifiedStock,
    int Pages, int NewIds, int RepeatHits, int SuppressedHits, bool UsedCache);

public sealed record RobloxUgcDiscoveryResult(
    IReadOnlyList<RobloxUgcCatalogCandidate> Items,
    int DiscoveredCount,
    int HydratedCount)
{
    public bool IsPartial { get; init; }
    public UgcScanActivity? Activity { get; init; }
    public IReadOnlyDictionary<long, UgcDirectCheck> DirectChecks { get; init; } = new Dictionary<long, UgcDirectCheck>();
    public IReadOnlyList<long> InvalidatedAssetIds { get; init; } = Array.Empty<long>();
}

/// <summary>
/// UGC Limited discovery with bounded multi-window momentum scanning and defensive compatibility
/// fallbacks. Verified Category=1 Limited feeds cover typed accessories and emotes.
/// Unsupported category and subcategory routes are excluded from production scanning.
/// Search rows only discover IDs; hydrated catalog and Marketplace Item data remain authoritative.
/// </summary>
public sealed class RobloxUgcDiscoveryService
{
    private sealed record DiscoveryFeed(
        string Name,
        Uri PrimaryEndpoint,
        Uri? FallbackEndpoint,
        int MaxPages,
        int Budget,
        double Weight,
        bool ReserveRecent = false,
        bool ReserveEmotes = false,
        string? CategoryLane = null);

    private sealed class DiscoverySignal
    {
        private readonly HashSet<string> _feeds = new(StringComparer.OrdinalIgnoreCase);

        public DiscoverySignal(long assetId) => AssetId = assetId;

        public long AssetId { get; }
        public double Score { get; private set; }
        public int BestRank { get; private set; } = int.MaxValue;
        public int FeedHits => _feeds.Count;
        public int OfferHint { get; private set; } = -1;

        public void Observe(string feedName, int rank, double weight, int offerHint)
        {
            OfferHint = Math.Max(OfferHint, offerHint);
            if (!_feeds.Add(feedName)) return;
            BestRank = Math.Min(BestRank, rank);
            var rankStrength = Math.Clamp(1d - (rank - 1d) / 120d, 0.08d, 1d);
            Score += weight * rankStrength * 100d;
        }

        public double CompositeScore => Score + Math.Max(0, FeedHits - 1) * 18d + OfferHint * 105d;
    }

    private sealed record DiscoveryIdSet(long[] Ids, int FeedsUsed, int PagesUsed, bool FromCache, bool IsPartial)
    {
        public int NewIds { get; init; }
        public int RepeatHits { get; init; }
        public int SuppressedHits { get; init; }
        public UgcScanActivity Activity(int verified) => new(false, Ids.Length, verified,
            FromCache ? 0 : PagesUsed, FromCache ? 0 : NewIds, FromCache ? 0 : RepeatHits,
            FromCache ? 0 : SuppressedHits, FromCache);
    }
    private sealed record FeedResume(Uri Endpoint, string Cursor, int PageIndex, DateTimeOffset StartedAt, bool RefreshHead = false);
    private readonly Dictionary<string, FeedResume> _feedResumes = new(StringComparer.Ordinal);
    private readonly HashSet<Uri> _unsupportedCategoryRoutes = new();
    private readonly UgcDiscoveryBacklog _discoveryBacklog;
    private readonly Queue<long> _recentSelectionOrder = new();
    private readonly HashSet<long> _recentSelections = new();
    private const int RecentSelectionLimit = MaxDiscoveryIds * 5;
    private const int MaxPagesPerFeedSweep = 24;
    private const string RecentHeadFeed = "recent-head";
    private const string RecentDeepFeed = "recent-limiteds";
    private readonly UgcDiscoveryMemory _discoveryMemory = new();
    private readonly Dictionary<string, UgcFeedYield> _feedYields = new(StringComparer.Ordinal);
    private static readonly TimeSpan FeedSweepLifetime = TimeSpan.FromHours(12);

    private sealed record HydrationResult(IReadOnlyList<RobloxUgcCatalogCandidate> Items, int Rows, int Requests);

    private static readonly DiscoveryFeed[] DiscoveryFeeds =
    [
        new(
            "limited-sales-day",
            new Uri("https://catalog.roblox.com/v1/search/items/details?Category=1&salesTypeFilter=2&SortType=2&SortAggregation=1&Limit=30"),
            new Uri("https://catalog.roblox.com/v1/search/items/details?Category=1&salesTypeFilter=2&SortType=3&Limit=30"),
            MaxPages: 1,
            Budget: 30,
            Weight: 1.35d),
        new(
            "limited-sales-week",
            new Uri("https://catalog.roblox.com/v1/search/items/details?Category=1&salesTypeFilter=2&SortType=2&SortAggregation=3&Limit=30"),
            null,
            MaxPages: 1,
            Budget: 30,
            Weight: 1.50d),
        new(
            "limited-sales-month",
            new Uri("https://catalog.roblox.com/v1/search/items/details?Category=1&salesTypeFilter=2&SortType=2&SortAggregation=4&Limit=30"),
            null,
            MaxPages: 1,
            Budget: 30,
            Weight: 1.05d),
        new(
            "recent-limiteds",
            new Uri("https://catalog.roblox.com/v1/search/items/details?Category=1&salesTypeFilter=2&SortType=3&Limit=30"),
            null,
            MaxPages: 1,
            Budget: 30,
            Weight: 0.50d,
            ReserveRecent: true,
            ReserveEmotes: true),
    ];

    private readonly Dictionary<string, int> _categoryVisits = new();
    private int _categorySlots = 2;
    private readonly object _recheckGate = new();
    private readonly Dictionary<long, (DateTimeOffset Checked, DateTimeOffset Attempted)> _recentOffers = new();

    public void SetCategorySearchSlots(int slots) =>
        Volatile.Write(ref _categorySlots, UgcDiscoverySelectionPolicy.CategorySlots(slots));

    private IReadOnlyList<DiscoveryFeed> BuildDiscoveryFeeds(long rotation)
    {
        var (pairRotation, _) = UgcDiscoverySelectionPolicy.LeadingFeed(rotation);
        var slots = Volatile.Read(ref _categorySlots);
        var categories = slots == 2 ? UgcDiscoverySelectionPolicy.CategoryKeywordsForScan(pairRotation)
            : UgcDiscoverySelectionPolicy.LeastCoveredCategories(_categoryVisits, rotation, slots);
        // Two distinct newest-feed slots: one always reads the head, the
        // other continues the existing cursor. Keep the six-page budget.
        // The multiplier still reserves exactly 2–4 category slots.
        var broad = DiscoveryFeeds.Take(3).ToArray();
        var newest = DiscoveryFeeds[3];
        var head = newest with { Name = RecentHeadFeed };
        var broadCount = 4 - slots;
        var selectedBroad = new List<DiscoveryFeed>();
        if (broadCount == 2) selectedBroad.Add(broad[0]);
        selectedBroad.AddRange(broad.Where(x => !selectedBroad.Contains(x))
            .OrderByDescending(x => FeedPriority(x.Name, rotation))
            .ThenBy(x => x.Name, StringComparer.Ordinal)
            .Take(broadCount - selectedBroad.Count));
        var categoryFeeds = categories.Select(keyword =>
            {
                var query = "https://catalog.roblox.com/v1/search/items/details?Category=1&salesTypeFilter=2&Limit=30&Keyword=" +
                    Uri.EscapeDataString(keyword);
                // Use search prices only to discover affordable candidates.
                // The authoritative Marketplace quote still decides what appears.
                var ceiling = keyword switch
                {
                    "Hat" => 95, "Hair" => 65, "Face" or "Neck" or "Shoulder" => 55,
                    "Back" => 140, "Emote" => 50, _ => 0
                };
                var sort = ceiling > 0 ? "&MaxPrice=" + ceiling + "&SortType=2&SortAggregation=4" : "&SortType=3";
                var keywordFeed = new Uri(query + sort);
                var typed = keyword switch
                {
                    "Hat" => (11, 54), "Face" => (11, 21), "Neck" => (11, 22),
                    "Shoulder" => (11, 23), "Front" => (11, 24), "Back" => (11, 25),
                    "Waist" => (11, 26), "Emote" => (12, 39), "Jacket" => (3, 61),
                    "Shirt" => (3, 59), "Pants" => (3, 60), "Sweater" => (3, 62),
                    "Dress" => (3, 65), _ => (0, 0)
                };
                // Typed routes find accessories whose names never mention their category.
                // Incompatible categories retain the existing keyword search.
                var primary = typed.Item1 == 0 ? keywordFeed : new Uri(
                    $"https://catalog.roblox.com/v1/search/items/details?Category={typed.Item1}&Subcategory={typed.Item2}&salesTypeFilter=2&Limit=30" + sort);
                var useKeyword = typed.Item1 == 0 || (slots == 2
                    ? rotation / UgcDiscoverySelectionPolicy.CategoryPairCount % 3 == 2
                    : _categoryVisits.GetValueOrDefault(keyword) % 3 == 2);
                return new DiscoveryFeed("category-" + keyword.ToLowerInvariant() + (useKeyword ? "-keyword" : "-typed"),
                    useKeyword ? keywordFeed : primary,
                    useKeyword ? ceiling > 0 ? new Uri(query + "&SortType=3") : null : keywordFeed,
                    MaxPages: 1, Budget: 30, Weight: 0.65d, ReserveEmotes: keyword == "Emote", CategoryLane: keyword);
            }).ToArray();
        var feeds = new List<DiscoveryFeed>(6);
        // Fairness under throttling: on alternate visits let a category lead;
        // otherwise give the newest head first access. Preserve first-pass
        // day-feed compatibility with existing saved cursors.
        if (rotation == 0 && selectedBroad.Count > 0)
        {
            feeds.Add(selectedBroad[0]);
            selectedBroad.RemoveAt(0);
        }
        else if (rotation % 3 == 2 && categoryFeeds.Length > 0)
        {
            feeds.Add(categoryFeeds[0]);
            categoryFeeds = categoryFeeds.Skip(1).ToArray();
        }
        feeds.Add(head);
        feeds.Add(newest);
        feeds.AddRange(selectedBroad);
        feeds.AddRange(categoryFeeds);
        return feeds;
    }

    private double FeedPriority(string name, long rotation)
    {
        if (!_feedYields.TryGetValue(name, out var stats)) return 2;
        // Exploration bonus prevents permanent starvation of a low-yield feed.
        return stats.UniqueRate + Math.Clamp((rotation - stats.LastVisit) / 6d, 0, 2);
    }

    private static readonly Uri DetailsEndpoint = new("https://catalog.roblox.com/v1/catalog/items/details");

    private const int MaxDiscoveryIds = 120;
    private const int RecentReserve = UgcDiscoverySelectionPolicy.RecentReserve;
    private const int MaxDetailBatchSize = 40;
    private const int DetailIsolationChunkSize = 10;
    private const int MaxMarketplaceBatchSize = 40;
    private const int MaxRateLimitAttempts = 1;
    // Only coalesce immediate duplicate callers. The 45-second facade and
    // continuous-scan schedule already bound real discovery cadence.
    private static readonly TimeSpan DiscoveryCacheDuration = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan InterPageDelay = TimeSpan.FromMilliseconds(300);
    private static readonly TimeSpan InterFeedDelay = TimeSpan.FromMilliseconds(400);
    private static readonly TimeSpan InterDetailBatchDelay = TimeSpan.FromMilliseconds(350);
    private static readonly TimeSpan InterMarketplaceBatchDelay = TimeSpan.FromMilliseconds(250);

    private readonly HttpClient _httpClient;
    private readonly AppLogger _logger;
    private readonly RobloxMarketplaceItemService _marketplaceItems;
    private IReadOnlySet<long> _recentVerifiedIds = new HashSet<long>();
    private readonly bool _expandDiscovery;
    private readonly TimeProvider _clock;
    private readonly SemaphoreSlim _discoveryGate = new(1, 1);
    private readonly SemaphoreSlim _pipelineGate = new(1, 1);
    private readonly string? _progressPath;
    private bool _progressLoaded;
    private UgcPendingCandidate[] _inFlight = [];
    private DiscoveryIdSet? _cachedDiscovery;
    private long _categoryRotation;
    private DateTimeOffset _cachedDiscoveryExpiresAtUtc;
    private DateTimeOffset _searchRetryAtUtc;
    private DateTimeOffset _detailsRetryAtUtc;
    private string? _anonymousCsrfToken;

    public RobloxUgcDiscoveryService(HttpClient httpClient, AppLogger logger, bool expandDiscovery = true, TimeProvider? clock = null, string? progressPath = null)
    {
        _httpClient = httpClient;
        _logger = logger;
        _marketplaceItems = new RobloxMarketplaceItemService(httpClient, logger);
        _expandDiscovery = expandDiscovery;
        _clock = clock ?? TimeProvider.System;
        _progressPath = expandDiscovery ? progressPath : null;
        _discoveryBacklog = new UgcDiscoveryBacklog(_progressPath is null
            ? TimeSpan.FromMinutes(40) : UgcSavedIndexPolicy.MaximumAge);
    }

    // Saved rows already contain a previously verified asset/collectible pair.
    // Stock revalidation needs no search or catalog-detail quota. Do not infer
    // withdrawal from a missing/error response, or renew a cached timestamp.
    public async Task<RobloxUgcDiscoveryResult> RecheckSavedAsync(
        IReadOnlyList<RobloxUgcCatalogCandidate> saved, CancellationToken cancellationToken = default)
    {
        var rows = saved.Where(x => x.AssetId > 0 && x.PrimaryMarketVerified &&
                x.VerifiedAtUtc.HasValue && !string.IsNullOrWhiteSpace(x.CollectibleItemId))
            .DistinctBy(x => x.AssetId).Take(UgcSavedIndexPolicy.MaximumRechecksPerScan).ToArray();
        var quotes = await _marketplaceItems.GetManyAsync(rows.Select(x => x.CollectibleItemId!),
            cancellationToken).ConfigureAwait(false);
        var active = new List<RobloxUgcCatalogCandidate>();
        var withdrawn = new HashSet<long>();
        var partial = false;
        foreach (var row in rows)
        {
            if (!quotes.TryGetValue(row.CollectibleItemId!, out var quote) ||
                quote.VerifiedAtUtc is not { } verified || verified < row.VerifiedAtUtc!.Value)
            {
                partial = true;
                continue;
            }
            if (UgcActiveStockPolicy.IsConfirmedWithdrawal(row.AssetId, row.CollectibleItemId, quote))
            {
                withdrawn.Add(row.AssetId);
                continue;
            }
            if (!UgcActiveStockPolicy.IsMarketplaceVerified(row.AssetId, row.CollectibleItemId, quote))
            {
                partial = true;
                continue;
            }
            // A verified higher creator price violates the historical entry
            // rule even if the catalog endpoint is currently inaccessible.
            if (quote.Price > row.Price)
            {
                withdrawn.Add(row.AssetId);
                continue;
            }
            if (!UgcActiveStockPolicy.CanShowInStock(true, quote.UnitsAvailable, quote.TotalStock, true))
            {
                partial = true;
                continue;
            }
            active.Add(row with
            {
                Price = quote.Price!.Value, UnitsAvailable = quote.UnitsAvailable,
                TotalQuantity = quote.TotalStock, PurchaseCount = quote.PrimarySales ?? row.PurchaseCount,
                LowestResalePrice = quote.LowestResalePrice, HasResellers = quote.HasResellers,
                VerifiedAtUtc = verified, StockOnlyRecheck = true
            });
        }
        _logger.Info($"UGC saved-stock recheck: {rows.Length} requested, {active.Count} verified, " +
            $"{withdrawn.Count} withdrawn or repriced, {rows.Length - active.Count - withdrawn.Count} unresolved.");
        return new RobloxUgcDiscoveryResult(active, rows.Length, 0)
        { IsPartial = partial, InvalidatedAssetIds = withdrawn.ToArray(),
            Activity = new(true, rows.Length, active.Count, 0, 0, 0, 0, false) };
    }

    public async Task<RobloxUgcDiscoveryResult> DiscoverAsync(CancellationToken cancellationToken = default,
        IReadOnlyList<long>? priorityAssetIds = null, IReadOnlyList<long>? recheckAssetIds = null)
    {
        await _pipelineGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await LoadCheckpointAsync(cancellationToken).ConfigureAwait(false);
            // Failed work must survive the next pass in the same process,
            // not only a restart. Preserve original enqueue times.
            if (_progressPath is not null && _inFlight.Length > 0)
                _discoveryBacklog.Restore(_inFlight, _clock.GetUtcNow());
            var result = await DiscoverCoreAsync(cancellationToken, priorityAssetIds, recheckAssetIds).ConfigureAwait(false);
            if (_expandDiscovery)
            {
                var now = _clock.GetUtcNow();
                foreach (var row in result.Items)
                    _discoveryMemory.MarkChecked(row.AssetId, now,
                        row.UnitsAvailable > row.TotalQuantity / 2 ? TimeSpan.FromMinutes(3) : TimeSpan.FromMinutes(5));
                foreach (var id in result.InvalidatedAssetIds)
                    _discoveryMemory.MarkChecked(id, now, TimeSpan.FromMinutes(30));
                _discoveryMemory.TrimIfNeeded(now);
            }
            if (_inFlight.Length > 0)
            {
                // If discovery or hydrate threw before reaching here, keep
                // the saved in-flight batch available for a restart.
                var completed = result.Items.Select(x => x.AssetId).Concat(result.InvalidatedAssetIds).ToHashSet();
                if (!result.IsPartial) completed.UnionWith(_inFlight.Select(x => x.Id));
                _discoveryBacklog.Remove(completed);
                _inFlight = _inFlight.Where(x => !completed.Contains(x.Id)).ToArray();
            }
            // Persist successful verification memory even when the final
            // batch emptied the queue or there was no in-flight checkpoint.
            if (_progressPath is not null)
                await SaveCheckpointAsync(cancellationToken).ConfigureAwait(false);
            return result;
        }
        catch (RobloxUgcDiscoveryException)
        {
            // A first-page throttle may not have generated a candidate batch.
            await SaveCheckpointAsync(cancellationToken).ConfigureAwait(false);
            throw;
        }
        finally { _pipelineGate.Release(); }
    }

    private async Task LoadCheckpointAsync(CancellationToken cancellationToken)
    {
        if (_progressLoaded || _progressPath is null) return;
        var disk = await SafeJsonStore.LoadWithRecoveryAsync<UgcSearchCheckpoint>(_progressPath,
            logger: _logger, cancellationToken: cancellationToken).ConfigureAwait(false);
        var now = _clock.GetUtcNow();
        if (disk is { Schema: 1 } && disk.SavedAt <= now && now - disk.SavedAt <= UgcSavedIndexPolicy.MaximumAge)
        {
            _categoryRotation = Math.Clamp(disk.Rotation, 0, 1_000_000_000);
            var knownCategories = Enumerable.Range(0, UgcDiscoverySelectionPolicy.CategoryPairCount)
                .SelectMany(i => UgcDiscoverySelectionPolicy.CategoryKeywordsForScan(i)).ToHashSet();
            foreach (var pair in (disk.CategoryVisits ?? new()).Where(x => knownCategories.Contains(x.Key)))
                _categoryVisits[pair.Key] = Math.Clamp(pair.Value, 0, 1_000_000_000);
            foreach (var row in (disk.Cursors ?? []).Take(64))
            {
                if (string.IsNullOrWhiteSpace(row.Name) || row.Name.Length > 90 || row.StartedAt > now ||
                    now - row.StartedAt >= FeedSweepLifetime || row.PageIndex is < 1 or >= 100_000 ||
                    string.IsNullOrWhiteSpace(row.Cursor) || row.Cursor.Length > 2048 || row.Cursor.Any(char.IsControl) ||
                    !Uri.TryCreate(row.Endpoint, UriKind.Absolute, out var endpoint)) continue;
                // The URL is matched against the feed's hardcoded endpoints
                // before use; the checkpoint cannot introduce new endpoints.
                _feedResumes[row.Name] = new(endpoint, row.Cursor, row.PageIndex, row.StartedAt, row.RefreshHead);
            }

            foreach (var id in (disk.RecentlySelected ?? []).Where(id => id > 0).Distinct().Take(RecentSelectionLimit))
            {
                _recentSelections.Add(id);
                _recentSelectionOrder.Enqueue(id);
            }
            _discoveryBacklog.Restore((disk.InFlight ?? []).Concat(disk.Pending ?? []), now);
            _discoveryMemory.Restore(disk.DiscoveryMemory ?? [], now);
            foreach (var pair in (disk.FeedYields ?? new()).Where(x =>
                         DiscoveryFeeds.Any(feed => feed.Name == x.Key) &&
                         double.IsFinite(x.Value.UniqueRate) && x.Value.UniqueRate is >= 0 and <= 1 &&
                         x.Value.LastVisit >= 0 && x.Value.LastVisit <= _categoryRotation))
                _feedYields[pair.Key] = pair.Value;
            _searchRetryAtUtc = RestoreDeadline(disk.SearchRetryAt, now);
            _detailsRetryAtUtc = RestoreDeadline(disk.DetailsRetryAt, now);
        }
        _progressLoaded = true;
    }

    private static DateTimeOffset RestoreDeadline(DateTimeOffset deadline, DateTimeOffset now) =>
        deadline > now ? deadline : default;

    private async Task SaveCheckpointAsync(CancellationToken cancellationToken)
    {
        if (_progressPath is null) return;
        try
        {
            var checkpoint = new UgcSearchCheckpoint(1, _categoryRotation, _clock.GetUtcNow(),
                _searchRetryAtUtc, _detailsRetryAtUtc,
                _feedResumes.Select(x => new UgcFeedCheckpoint(x.Key, x.Value.Endpoint.AbsoluteUri,
                    x.Value.Cursor, x.Value.PageIndex, x.Value.StartedAt, x.Value.RefreshHead)).ToArray(),
                _discoveryBacklog.Snapshot(), _inFlight, _recentSelectionOrder.ToArray())
                { CategoryVisits = new Dictionary<string, int>(_categoryVisits),
                    DiscoveryMemory = _discoveryMemory.Snapshot(_clock.GetUtcNow()),
                    FeedYields = new Dictionary<string, UgcFeedYield>(_feedYields) };
            await SafeJsonStore.SaveWithBackupAsync(_progressPath, checkpoint, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        { _logger.Info($"UGC search progress could not be saved: {ex.Message}"); }
    }

    private async Task<RobloxUgcDiscoveryResult> DiscoverCoreAsync(CancellationToken cancellationToken,
        IReadOnlyList<long>? priorityAssetIds, IReadOnlyList<long>? recheckAssetIds)
    {
        var priority = (priorityAssetIds ?? []).Where(id => id > 0).Distinct().Take(8).ToArray();
        var rechecks = (recheckAssetIds ?? []).Where(id => id > 0).Distinct()
            .Take(UgcSavedIndexPolicy.MaximumRechecksPerScan).ToArray();
        var checks = priority.ToDictionary(id => id, _ => new UgcDirectCheck(false, "Creator stock could not be verified."));
        void Report(long id, string message)
        {
            if (checks.TryGetValue(id, out var existing))
                checks[id] = existing with { Verification = message };
        }
        // Don't advance the search cursors while item details cannot be
        // verified. Keep the current page available for the next scan.
        if (_clock.GetUtcNow() < _detailsRetryAtUtc)
            return new RobloxUgcDiscoveryResult([], 0, 0) { IsPartial = true, DirectChecks = checks };
        DiscoveryIdSet discovery;
        try
        {
            discovery = await GetDiscoveryIdsAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (RobloxUgcDiscoveryException) when (priority.Length > 0 || rechecks.Length > 0)
        {
            // An explicitly known ID does not depend on search. Verification
            // still respects the separate detail and Marketplace cooldowns.
            discovery = new([], 0, 0, true, true);
        }
        var automatic = discovery.Ids.ToHashSet();
        var reserved = _expandDiscovery && Volatile.Read(ref _categorySlots) > 2 && !discovery.FromCache
            ? ReserveOfferRechecks(automatic, priority.Concat(rechecks).ToArray(),
                Math.Min(8, UgcSavedIndexPolicy.MaximumRechecksPerScan - rechecks.Length)) : [];
        foreach (var id in priority)
            checks[id] = checks[id] with { InAutomaticSelection = automatic.Contains(id) || rechecks.Contains(id) || reserved.Contains(id) };
        if (rechecks.Length > 0)
            Volatile.Write(ref _recentVerifiedIds, rechecks.Concat(Volatile.Read(ref _recentVerifiedIds))
                .Distinct().Take(300).ToHashSet());
        if (priority.Length > 0 || rechecks.Length > 0 || reserved.Length > 0)
            discovery = discovery with { Ids = priority.Concat(rechecks).Concat(reserved).Concat(discovery.Ids).Distinct().Take(MaxDiscoveryIds).ToArray() };

        if (_clock.GetUtcNow() < _detailsRetryAtUtc)
            return new RobloxUgcDiscoveryResult([], discovery.Ids.Length, 0) { IsPartial = true, DirectChecks = checks };
        if (discovery.Ids.Length == 0)
        {
            _logger.Info("UGC Hunter discovery returned no UGC Collectible asset IDs.");
            return new RobloxUgcDiscoveryResult(Array.Empty<RobloxUgcCatalogCandidate>(), 0, 0)
            { IsPartial = discovery.IsPartial, Activity = discovery.Activity(0) };
        }

        if (_progressPath is not null)
        {
            // The final hydration list includes manual/index IDs and can
            // displace automatic IDs. Save the actual batch, and requeue
            // displaced automatic IDs before touching the network.
            var now = _clock.GetUtcNow();
            var remembered = _inFlight.Concat(_discoveryBacklog.Snapshot())
                .GroupBy(x => x.Id).ToDictionary(x => x.Key, x => x.OrderBy(r => r.QueuedAt).First());
            var selected = discovery.Ids.ToHashSet();
            _discoveryBacklog.Restore(_inFlight.Where(x => !selected.Contains(x.Id)), now);
            _inFlight = discovery.Ids.Select(id => remembered.TryGetValue(id, out var row)
                ? row : new UgcPendingCandidate(id, 0, 0, now)).ToArray();
            _discoveryBacklog.Remove(selected);
            await SaveCheckpointAsync(cancellationToken).ConfigureAwait(false);
        }

        var catalogCandidates = new List<RobloxUgcCatalogCandidate>(discovery.Ids.Length);
        var hydratedRows = 0;
        var detailRequests = 0;
        var isPartial = discovery.IsPartial;

        foreach (var (batch, index) in discovery.Ids.Chunk(MaxDetailBatchSize).Select((ids,index) => (ids,index)))
        {
            if (index > 0)
                await Task.Delay(InterDetailBatchDelay, cancellationToken).ConfigureAwait(false);
            try
            {
                var hydrated = await HydrateBatchResilientAsync(batch, cancellationToken).ConfigureAwait(false);
                catalogCandidates.AddRange(hydrated.Items);
                hydratedRows += hydrated.Rows;
                detailRequests += hydrated.Requests;
            }
            catch (RobloxUgcDiscoveryException ex) when (catalogCandidates.Count > 0 || priority.Length > 0)
            {
                isPartial = true;
                _logger.Info($"UGC Hunter kept {catalogCandidates.Count} hydrated candidates after a detail batch failed: {ex.Message}");
                break;
            }

        }

        catalogCandidates = catalogCandidates
            .GroupBy(x => x.AssetId)
            .Select(x => x.First())
            .ToList();

        var collectibleIds = catalogCandidates
            .Select(x => x.CollectibleItemId)
            .Where(x => !string.IsNullOrWhiteSpace(x))
            .Select(x => x!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToArray();
        var marketplace = await GetMarketplaceInBatchesAsync(collectibleIds, cancellationToken).ConfigureAwait(false);

        var candidates = new List<RobloxUgcCatalogCandidate>(catalogCandidates.Count);
        var verified = 0;
        var rejectedUnavailable = 0;
        var missingCollectibleId = 0;
        var missingMarketplaceQuote = 0;
        var invalidOriginalStock = 0;
        var rejectedCandidates = new List<RobloxUgcCatalogCandidate>();
        var uncertainQuote = false;
        var rejectionReasons = new Dictionary<string, int>(StringComparer.Ordinal);
        var invalidatedAssetIds = new HashSet<long>();
        foreach (var candidate in catalogCandidates)
        {
            // Catalog-only data is discovery evidence, not an active stock quote.
            // Never use its remaining count, seller book, or resale price as proof.
            if (string.IsNullOrWhiteSpace(candidate.CollectibleItemId))
            {
                Report(candidate.AssetId, "Roblox didn't provide a collectible ID for creator-stock verification.");
                missingCollectibleId++;
                rejectedUnavailable++;
                rejectedCandidates.Add(candidate);
                continue;
            }
            if (!marketplace.TryGetValue(candidate.CollectibleItemId, out var authoritative))
            {
                Report(candidate.AssetId, "Roblox didn't return a creator-stock quote.");
                missingMarketplaceQuote++;
                rejectedUnavailable++;
                rejectedCandidates.Add(candidate);
                continue;
            }
            var reason = UgcActiveStockPolicy.MarketplaceRejectionReason(
                candidate.AssetId, candidate.CollectibleItemId, authoritative);
            if (reason is not null)
            {
                var confirmedWithdrawal = UgcActiveStockPolicy.IsConfirmedWithdrawal(
                    candidate.AssetId, candidate.CollectibleItemId, authoritative);
                Report(candidate.AssetId, confirmedWithdrawal ? "No creator stock available to buy in the Shop." :
                    "Creator stock could not be verified.");
                invalidOriginalStock++;
                rejectedUnavailable++;
                rejectedCandidates.Add(candidate);
                rejectionReasons[reason] = rejectionReasons.GetValueOrDefault(reason) + 1;
                if (confirmedWithdrawal)
                    invalidatedAssetIds.Add(candidate.AssetId);
                else
                    uncertainQuote = true;
                continue;
            }

            verified++;
            Report(candidate.AssetId, "Verified creator stock.");
            candidates.Add(candidate with
            {
                Price = authoritative.Price!.Value,
                PurchaseCount = authoritative.PrimarySales ?? candidate.PurchaseCount,
                UnitsAvailable = authoritative.UnitsAvailable,
                // Use only the verified original total; an unknown total is
                // displayed as an unknown denominator, never catalog-inferred.
                TotalQuantity = authoritative.TotalStock,
                LowestResalePrice = authoritative.LowestResalePrice,
                HasResellers = authoritative.HasResellers,
                PrimaryMarketVerified = true,
                VerifiedAtUtc = authoritative.VerifiedAtUtc,
                CollectibleItemId = authoritative.CollectibleItemId
            });
        }

        var rejectionSummary = string.Join(",", rejectionReasons.OrderBy(x => x.Key).Select(x => $"{x.Key}:{x.Value}"));
        _logger.Info(
            $"UGC Hunter resilient momentum discovery: {discovery.FeedsUsed} feed(s), {discovery.PagesUsed} page(s), " +
            $"{discovery.Ids.Length} selected IDs{(discovery.FromCache ? " (cached discovery)" : string.Empty)}, " +
            $"{detailRequests} detail request(s), {hydratedRows} catalog rows, {verified} marketplace-verified, " +
            $"{rejectedUnavailable} unavailable rejected (missing ID={missingCollectibleId}, " +
            $"missing Marketplace quote={missingMarketplaceQuote}, invalid original stock={invalidOriginalStock}, " +
            $"reasons={rejectionSummary}), " +
            $"{candidates.Count} active candidates. Hydrated types: {TypeCounts(catalogCandidates)}; " +
            $"active types: {TypeCounts(candidates)}; rejected types: {TypeCounts(rejectedCandidates)}.");

        // An absent or ambiguous response is not proof of a sold-out market.
        // Successful, explicitly sold-out or off-shop rows are not uncertainty.
        isPartial |= hydratedRows < discovery.Ids.Length || missingCollectibleId > 0 ||
            missingMarketplaceQuote > 0 || uncertainQuote;
        // Check withdrawn catalog hints only for recently verified assets; do not
        // flood Marketplace with sold-out entries from the general discovery feeds.
        Volatile.Write(ref _recentVerifiedIds, candidates.Select(x => x.AssetId)
            .Concat(Volatile.Read(ref _recentVerifiedIds))
            .Where(x => !invalidatedAssetIds.Contains(x)).Distinct().Take(300).ToHashSet());
        if (_expandDiscovery && Volatile.Read(ref _categorySlots) > 2)
        {
            lock (_recheckGate)
            {
                foreach (var c in candidates)
                    if (c.AssetType != 61 &&
                        UgcActiveStockPolicy.CanShowInStock(true, c.UnitsAvailable, c.TotalQuantity, includeEarlier: true) &&
                        UgcActiveStockPolicy.IsWithinScannerAge(c.CreatedAtUtc, _clock.GetUtcNow()) &&
                        UgcCategoryPrimaryPricePolicy.October2026TypicalOriginalReference(c.AssetType,
                            UgcCategoryPrimaryPricePolicy.Standard) is { } cap && c.Price <= cap)
                        _recentOffers[c.AssetId] = (c.VerifiedAtUtc ?? _clock.GetUtcNow(), _clock.GetUtcNow());
                foreach (var id in invalidatedAssetIds)
                    _recentOffers.Remove(id);
                foreach (var row in _recentOffers.OrderByDescending(x => x.Value.Checked).Skip(96).ToArray())
                    _recentOffers.Remove(row.Key);
            }
        }
        return new RobloxUgcDiscoveryResult(candidates, discovery.Ids.Length, hydratedRows)
        { IsPartial = isPartial, InvalidatedAssetIds = invalidatedAssetIds.ToArray(), DirectChecks = checks,
            Activity = discovery.Activity(candidates.Count(x => x.PrimaryMarketVerified)) };
    }

    private long[] ReserveOfferRechecks(IReadOnlySet<long> automatic, IReadOnlyList<long> priority, int budget)
    {
        var now = _clock.GetUtcNow();
        lock (_recheckGate)
        {
            var ids = _recentOffers.Where(x => now - x.Value.Attempted >= TimeSpan.FromMinutes(3) &&
                    now - x.Value.Checked < TimeSpan.FromHours(2) &&
                    !automatic.Contains(x.Key) && !priority.Contains(x.Key))
                .OrderBy(x => x.Value.Attempted).Select(x => x.Key).Take(budget).ToArray();
            foreach (var id in ids)
                _recentOffers[id] = (_recentOffers[id].Checked, now);
            return ids;
        }
    }

    private async Task<HydrationResult> HydrateBatchResilientAsync(long[] batch, CancellationToken cancellationToken)
    {
        try
        {
            return await HydrateOnceAsync(batch, cancellationToken).ConfigureAwait(false);
        }
        catch (RobloxUgcDiscoveryException ex) when (
            ex.Kind == RobloxUgcDiscoveryFailureKind.Protocol &&
            ex.StatusCode == (int)HttpStatusCode.BadRequest &&
            batch.Length > DetailIsolationChunkSize)
        {
            var recovered = new List<RobloxUgcCatalogCandidate>();
            var rows = 0;
            var requests = 1;
            var successes = 0;

            foreach (var chunk in batch.Chunk(DetailIsolationChunkSize))
            {
                try
                {
                    var partial = await HydrateOnceAsync(chunk, cancellationToken).ConfigureAwait(false);
                    recovered.AddRange(partial.Items);
                    rows += partial.Rows;
                    requests += partial.Requests;
                    successes++;
                }
                catch (RobloxUgcDiscoveryException child) when (
                    child.Kind == RobloxUgcDiscoveryFailureKind.Protocol &&
                    child.StatusCode == (int)HttpStatusCode.BadRequest)
                {
                    requests++;
                    _logger.Info(
                        $"UGC Hunter skipped a {chunk.Length}-ID hydration chunk after Roblox HTTP 400. " +
                        $"First asset: {chunk[0]}.");
                }
            }

            if (successes == 0)
                throw;

            _logger.Info($"UGC Hunter recovered {recovered.Count} candidates from a partially invalid detail batch.");
            return new HydrationResult(recovered, rows, requests);
        }
    }

    private async Task<HydrationResult> HydrateOnceAsync(long[] ids, CancellationToken cancellationToken)
    {
        using var document = await FetchDetailsAsync(ids, cancellationToken).ConfigureAwait(false);
        var rows = 0;
        if (document.RootElement.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Array)
            rows = data.GetArrayLength();
        var parsed = RobloxUgcCatalogDiscoveryParser.ParseHydratedCandidates(document.RootElement,
            Volatile.Read(ref _recentVerifiedIds));
        return new HydrationResult(parsed, rows, 1);
    }

    private async Task<DiscoveryIdSet> GetDiscoveryIdsAsync(CancellationToken cancellationToken)
    {
        if (!_expandDiscovery)
        {
            if (_clock.GetUtcNow() < _searchRetryAtUtc)
                return new DiscoveryIdSet([], 0, 0, true, true);
            return await DiscoverIdsFromFeedsAsync(DiscoveryFeeds.Take(1).ToArray(), cancellationToken).ConfigureAwait(false);
        }

        var now = _clock.GetUtcNow();
        if (_cachedDiscovery is { } cached && _cachedDiscoveryExpiresAtUtc > now)
            return cached with { FromCache = true,
                Ids = cached.Ids.Where(id => _discoveryMemory.IsDue(id, now)).ToArray() };

        await _discoveryGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            now = _clock.GetUtcNow();
            if (_cachedDiscovery is { } insideCached && _cachedDiscoveryExpiresAtUtc > now)
                return insideCached with { FromCache = true,
                    Ids = insideCached.Ids.Where(id => _discoveryMemory.IsDue(id, now)).ToArray() };

            if (now < _searchRetryAtUtc)
                return new DiscoveryIdSet([], 0, 0, true, true);
            var rotation = _categoryRotation++;
            var refreshed = await DiscoverIdsFromFeedsAsync(BuildDiscoveryFeeds(rotation),
                cancellationToken, rotation).ConfigureAwait(false);
            if (_progressPath is not null)
                await SaveCheckpointAsync(cancellationToken).ConfigureAwait(false);
            if (!refreshed.IsPartial || refreshed.Ids.Length > 0)
            {
                _cachedDiscovery = refreshed with { FromCache = false };
                // Partial IDs are only discovery hints; all original stock
                // still needs independent current Marketplace verification.
                _cachedDiscoveryExpiresAtUtc = _clock.GetUtcNow() +
                    DiscoveryCacheDuration;
            }
            return refreshed;
        }
        finally
        {
            _discoveryGate.Release();
        }
    }

    private async Task<DiscoveryIdSet> DiscoverIdsFromFeedsAsync(
        IReadOnlyList<DiscoveryFeed> feeds,
        CancellationToken cancellationToken, long rotation = 0)
    {
        var signals = new Dictionary<long, DiscoverySignal>();
        var recentIds = new List<long>(RecentReserve * 2);
        var recentSeen = new HashSet<long>();
        var emoteIds = new List<long>(16);
        var emoteSeen = new HashSet<long>();
        var feedIdLists = new List<IReadOnlyList<long>>(feeds.Count);
        var feedsUsed = 0;
        var pagesUsed = 0;
        RobloxUgcDiscoveryException? firstFailure = null;
        var discoveryRateLimited = false;
        var assetTypes = new Dictionary<long, int>();
        var now = _clock.GetUtcNow();
        var newIds = new HashSet<long>();
        var duplicateHits = 0;
        var suppressedHits = 0;
        var requestedFeeds = new HashSet<string>(StringComparer.Ordinal);

        for (var feedIndex = 0; feedIndex < feeds.Count; feedIndex++)
        {
            var feed = feeds[feedIndex];
            // A head with no continuation cannot yield a distinct deep page.
            // Spend that slot on an unused broad feed, not the same head twice.
            if (_expandDiscovery && feed.Name == RecentDeepFeed &&
                (!_feedResumes.TryGetValue(RecentDeepFeed, out var knownDeep) ||
                 now - knownDeep.StartedAt >= FeedSweepLifetime ||
                 knownDeep.Endpoint != feed.PrimaryEndpoint))
            {
                var alternate = DiscoveryFeeds.Take(3)
                    .Where(x => !requestedFeeds.Contains(x.Name) && !feeds.Any(f => f.Name == x.Name))
                    .OrderByDescending(x => FeedPriority(x.Name, rotation)).FirstOrDefault();
                if (alternate is null) continue;
                feed = alternate;
            }
            requestedFeeds.Add(feed.Name);
            var activeEndpoint = _unsupportedCategoryRoutes.Contains(feed.PrimaryEndpoint)
                ? feed.FallbackEndpoint! : feed.PrimaryEndpoint;
            string? cursor = null;
            var pageIndex = 0;
            var startedAt = _clock.GetUtcNow();
            // A 429 often lands on page two. Keep the last successful page's
            // cursor so the next visit covers new ground at the same request rate.
            if (_expandDiscovery && feed.Name != RecentHeadFeed &&
                _feedResumes.TryGetValue(feed.Name, out var resume))
            {
                if (startedAt - resume.StartedAt < FeedSweepLifetime &&
                    (feed.PrimaryEndpoint.Equals(resume.Endpoint) || feed.FallbackEndpoint?.Equals(resume.Endpoint) == true))
                {
                    activeEndpoint = feed.PrimaryEndpoint.Equals(resume.Endpoint) ? feed.PrimaryEndpoint : feed.FallbackEndpoint!;
                    // The separate head lane now owns head refreshes.
                    // Resume the deep cursor even if an older checkpoint
                    // carried the legacy RefreshHead flag.
                    cursor = resume.Cursor;
                    pageIndex = resume.PageIndex;
                    startedAt = resume.StartedAt;
                }
                else
                    _feedResumes.Remove(feed.Name);
            }
            var rowsConsidered = 0;
            var producedPage = false;
            var idsFromFeed = new List<long>(feed.Budget);
            var idsFromFeedSeen = new HashSet<long>();
            var novelFromFeed = 0;
            var uniqueFromFeed = new HashSet<long>();

            for (var page = 0; page < feed.MaxPages && rowsConsidered < feed.Budget; page++)
            {
                JsonDocument document;
                try
                {
                    document = await FetchDiscoveryAsync(BuildPageUri(activeEndpoint, cursor), cancellationToken).ConfigureAwait(false);
                }
                catch (RobloxUgcDiscoveryException ex) when (
                    page == 0 &&
                    cursor is null &&
                    feed.FallbackEndpoint is not null && activeEndpoint != feed.FallbackEndpoint &&
                    ex.Kind == RobloxUgcDiscoveryFailureKind.Protocol)
                {
                    if (activeEndpoint.Query.Contains("&Subcategory=", StringComparison.Ordinal) &&
                        ex.StatusCode is 400 or 404)
                        _unsupportedCategoryRoutes.Add(activeEndpoint);
                    activeEndpoint = feed.FallbackEndpoint;
                    cursor = null;
                    _logger.Info(
                        $"UGC Hunter {feed.Name} primary route returned protocol error; retrying with supported alternate sort. " +
                        ex.Message);
                    try
                    {
                        document = await FetchDiscoveryAsync(activeEndpoint, cancellationToken).ConfigureAwait(false);
                    }
                    catch (RobloxUgcDiscoveryException fallbackEx)
                    {
                        firstFailure ??= fallbackEx;
                        _logger.Info($"UGC Hunter skipped {feed.Name}: fallback failed: {fallbackEx.Message}");
                        if (fallbackEx.Kind == RobloxUgcDiscoveryFailureKind.RateLimited)
                            discoveryRateLimited = true;
                        break;
                    }
                }
                catch (RobloxUgcDiscoveryException ex)
                {
                    firstFailure ??= ex;
                    _logger.Info($"UGC Hunter discovery skipped {feed.Name} page {pageIndex + 1}: {ex.Message}");
                    if (_expandDiscovery && cursor is not null && ex.Kind == RobloxUgcDiscoveryFailureKind.Protocol)
                        _feedResumes.Remove(feed.Name); // invalid cursor; restart on the next visit
                    if (ex.Kind == RobloxUgcDiscoveryFailureKind.RateLimited)
                        discoveryRateLimited = true;
                    break;
                }

                using (document)
                {
                    producedPage = true;
                    pagesUsed++;
                    var pageHits = RobloxUgcCatalogDiscoveryParser.ParseDiscoveryHits(document.RootElement);
                    for (var rowIndex = 0; rowIndex < pageHits.Count && rowsConsidered < feed.Budget; rowIndex++)
                    {
                        var id = pageHits[rowIndex].Id;
                        rowsConsidered++;
                        if (_expandDiscovery)
                        {
                            var novel = _discoveryMemory.Observe(id, now);
                            if (novel) newIds.Add(id);
                            else duplicateHits++;
                            if (uniqueFromFeed.Add(id) && novel) novelFromFeed++;
                            // Recently verified IDs belong to the stock
                            // monitor, not the ordinary discovery batch.
                            // Failed checks are never suppressed by this gate.
                            if (!_discoveryMemory.IsDue(id, now)) { suppressedHits++; continue; }
                        }
                        if (pageHits[rowIndex].AssetType > 0)
                            assetTypes[id] = pageHits[rowIndex].AssetType;
                        // Rank within this scan; older results still get a fair
                        // hydration chance when their page leads today.
                        var rank = page * 30 + rowIndex + 1;
                        if (!signals.TryGetValue(id, out var signal))
                        {
                            signal = new DiscoverySignal(id);
                            signals[id] = signal;
                        }

                        signal.Observe(feed.Name, rank, feed.Weight, pageHits[rowIndex].OfferHint);
                        if (idsFromFeedSeen.Add(id)) idsFromFeed.Add(id);
                        if (feed.ReserveRecent && recentSeen.Add(id)) recentIds.Add(id);
                        if (feed.ReserveEmotes && pageHits[rowIndex].AssetType == 61 &&
                            emoteSeen.Add(id)) emoteIds.Add(id);
                    }

                    var next = GetNextPageCursor(document.RootElement);
                    pageIndex++;
                    if (string.Equals(cursor, next, StringComparison.Ordinal) ||
                        (_progressPath is null && pageIndex >= MaxPagesPerFeedSweep))
                        next = null;
                    cursor = next;
                    if (_expandDiscovery)
                    {
                        if (feed.Name == RecentHeadFeed)
                        {
                            // Seed a deep sweep only when none exists. Never
                            // replace an in-progress cursor with page two.
                            if (!string.IsNullOrWhiteSpace(cursor) &&
                                (!_feedResumes.TryGetValue(RecentDeepFeed, out var deep) ||
                                 startedAt - deep.StartedAt >= FeedSweepLifetime))
                                _feedResumes[RecentDeepFeed] = new(activeEndpoint, cursor, pageIndex, startedAt);
                        }
                        else if (string.IsNullOrWhiteSpace(cursor))
                            _feedResumes.Remove(feed.Name);
                        else
                            _feedResumes[feed.Name] = new(activeEndpoint, cursor, pageIndex, startedAt);
                    }
                }

                if (string.IsNullOrWhiteSpace(cursor) || rowsConsidered >= feed.Budget || page + 1 >= feed.MaxPages)
                    break;

                await Task.Delay(InterPageDelay, cancellationToken).ConfigureAwait(false);
            }

            if (producedPage)
            {
                feedsUsed++;
                if (_expandDiscovery && DiscoveryFeeds.Take(3).Any(x => x.Name == feed.Name))
                {
                    var rate = uniqueFromFeed.Count == 0 ? 0 : (double)novelFromFeed / uniqueFromFeed.Count;
                    var smoothed = _feedYields.TryGetValue(feed.Name, out var oldYield)
                        ? oldYield.UniqueRate * .65 + rate * .35 : rate;
                    _feedYields[feed.Name] = new(smoothed, rotation);
                }
                if (feed.CategoryLane is { } category)
                    _categoryVisits[category] = _categoryVisits.GetValueOrDefault(category) + 1;
            }
            if (idsFromFeed.Count > 0)
                feedIdLists.Add(idsFromFeed.OrderByDescending(id => newIds.Contains(id))
                    .ThenBy(id => _expandDiscovery && _recentSelections.Contains(id))
                    .ThenByDescending(id => signals[id].OfferHint).ToArray());
            // Retry-After applies to the entire scanner, not just one feed.
            if (discoveryRateLimited)
            {
                _logger.Info($"UGC Hunter stopped remaining discovery feeds after HTTP 429; retaining {signals.Count} discovered IDs.");
                break;
            }
            if (feedIndex + 1 < feeds.Count)
                await Task.Delay(InterFeedDelay, cancellationToken).ConfigureAwait(false);
        }

        if (pagesUsed == 0 && firstFailure is not null)
            throw firstFailure;
        if (_expandDiscovery)
        {
            _discoveryBacklog.Remove(_discoveryBacklog.Snapshot()
                .Where(x => !_discoveryMemory.IsDue(x.Id, now)).Select(x => x.Id));
            _logger.Info($"UGC discovery novelty: {newIds.Count} new IDs, {duplicateHits} repeat hits, " +
                $"{signals.Count} due candidates, {pagesUsed} pages.");
        }

        // Move recently selected IDs behind unexplored candidates; a healthy
        // repeat snapshot still fills any unused slots and rechecks old offers.
        bool RecentlySelected(long id) => _expandDiscovery && _recentSelections.Contains(id);
        var ordered = signals.Values
            .OrderByDescending(x => newIds.Contains(x.AssetId))
            .ThenBy(x => RecentlySelected(x.AssetId))
            .ThenByDescending(x => x.CompositeScore)
            .ThenByDescending(x => x.FeedHits)
            .ThenBy(x => x.BestRank)
            .Select(x => x.AssetId)
            .ToArray();

        var preferred = UgcDiscoverySelectionPolicy.Select(
            ordered, feedIdLists,
            recentIds.OrderByDescending(id => newIds.Contains(id)).ThenBy(id => RecentlySelected(id))
                .ThenByDescending(id => signals[id].OfferHint).ToArray(),
            emoteIds.OrderBy(id => RecentlySelected(id))
                .ThenByDescending(id => signals[id].OfferHint).ToArray(), MaxDiscoveryIds, assetTypes,
            Volatile.Read(ref _categorySlots) > 2 ? 0 : rotation);
        var selected = _expandDiscovery
            ? _discoveryBacklog.SelectAndRemember(preferred, ordered, assetTypes,
                id => signals[id].OfferHint, RecentlySelected, MaxDiscoveryIds, _clock.GetUtcNow(),
                allowPendingOnly: pagesUsed > 0)
            : preferred.ToArray();
        if (_expandDiscovery)
            foreach (var id in selected)
            {
                if (!_recentSelections.Add(id)) continue;
                _recentSelectionOrder.Enqueue(id);
                if (_recentSelectionOrder.Count > RecentSelectionLimit)
                    _recentSelections.Remove(_recentSelectionOrder.Dequeue());
            }
        if (_progressPath is not null)
        {
            var old = _inFlight.GroupBy(x => x.Id).ToDictionary(x => x.Key, x => x.First());
            _inFlight = selected.Select(id => old.TryGetValue(id, out var prior) ? prior :
                new UgcPendingCandidate(id, assetTypes.GetValueOrDefault(id),
                    signals.TryGetValue(id, out var signal) ? Math.Max(0, signal.OfferHint) : 0, _clock.GetUtcNow())).ToArray();
        }
        return new DiscoveryIdSet(selected, feedsUsed, pagesUsed, FromCache: false,
            IsPartial: firstFailure is not null || discoveryRateLimited)
        { NewIds = newIds.Count, RepeatHits = duplicateHits, SuppressedHits = suppressedHits };
    }

    private static string TypeCounts(IEnumerable<RobloxUgcCatalogCandidate> rows) =>
        string.Join(",", rows.GroupBy(x => x.AssetType).OrderBy(x => x.Key)
            .Select(group => $"{group.Key}:{group.Count()}"));

    private static Uri BuildPageUri(Uri endpoint, string? cursor)
    {
        if (string.IsNullOrWhiteSpace(cursor)) return endpoint;
        var separator = endpoint.Query.Length == 0 ? "?" : "&";
        return new Uri(endpoint.AbsoluteUri + separator + "Cursor=" + Uri.EscapeDataString(cursor));
    }

    private static string? GetNextPageCursor(JsonElement root)
    {
        if (root.TryGetProperty("nextPageCursor", out var cursor) && cursor.ValueKind == JsonValueKind.String)
            return cursor.GetString();
        if (root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object &&
            data.TryGetProperty("nextPageCursor", out cursor) && cursor.ValueKind == JsonValueKind.String)
            return cursor.GetString();
        return null;
    }

    private async Task<Dictionary<string, RobloxMarketplaceItemData>> GetMarketplaceInBatchesAsync(
        string[] collectibleIds,
        CancellationToken cancellationToken)
    {
        var result = new Dictionary<string, RobloxMarketplaceItemData>(StringComparer.OrdinalIgnoreCase);
        for (var offset = 0; offset < collectibleIds.Length; offset += MaxMarketplaceBatchSize)
        {
            var batch = collectibleIds.Skip(offset).Take(MaxMarketplaceBatchSize).ToArray();
            var rows = await _marketplaceItems.GetManyAsync(batch, cancellationToken).ConfigureAwait(false);
            foreach (var pair in rows) result[pair.Key] = pair.Value;
            if (offset + MaxMarketplaceBatchSize < collectibleIds.Length)
                await Task.Delay(InterMarketplaceBatchDelay, cancellationToken).ConfigureAwait(false);
        }
        return result;
    }

    private async Task<JsonDocument> FetchDiscoveryAsync(Uri endpoint, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < MaxRateLimitAttempts; attempt++)
        {
            HttpResponseMessage response;
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, endpoint);
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
                request.Headers.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");
                response = await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new RobloxUgcDiscoveryException(RobloxUgcDiscoveryFailureKind.Offline, "Roblox UGC catalog search timed out.");
            }
            catch (HttpRequestException ex)
            {
                throw new RobloxUgcDiscoveryException(
                    RobloxUgcDiscoveryFailureKind.Offline,
                    $"Roblox UGC catalog search failed: {ex.Message}",
                    innerException: ex);
            }

            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var retryAfter = GetRetryAfter(response) ?? TimeSpan.FromMinutes(1);
                _searchRetryAtUtc = RetryDeadline(retryAfter);
                response.Dispose();
                if (attempt + 1 < MaxRateLimitAttempts)
                {
                    var delay = ClampRetryDelay(retryAfter);
                    _logger.Info($"UGC Hunter discovery rate limited; retrying after {delay.TotalSeconds:0.#}s.");
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                throw new RobloxUgcDiscoveryException(
                    RobloxUgcDiscoveryFailureKind.RateLimited,
                    "Roblox catalog is rate limiting UGC Hunter. Wait a few seconds and refresh again.",
                    429,
                    retryAfter);
            }

            using (response)
            {
                await EnsureSuccessAsync(response, $"UGC catalog search ({endpoint.AbsolutePath})", cancellationToken).ConfigureAwait(false);
                try
                {
                    await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                    return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
                }
                catch (JsonException ex)
                {
                    throw new RobloxUgcDiscoveryException(
                        RobloxUgcDiscoveryFailureKind.Protocol,
                        $"Roblox UGC search returned malformed JSON: {ex.Message}",
                        innerException: ex);
                }
            }
        }

        throw new InvalidOperationException("UGC discovery retry loop ended unexpectedly.");
    }

    private async Task<JsonDocument> FetchDetailsAsync(long[] ids, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < MaxRateLimitAttempts; attempt++)
        {
            var response = await SendDetailsWithCsrfHandshakeAsync(ids, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                var retryAfter = GetRetryAfter(response) ?? TimeSpan.FromMinutes(1);
                _detailsRetryAtUtc = RetryDeadline(retryAfter);
                response.Dispose();
                if (attempt + 1 < MaxRateLimitAttempts)
                {
                    var delay = ClampRetryDelay(retryAfter);
                    _logger.Info($"UGC Hunter detail hydration rate limited; retrying after {delay.TotalSeconds:0.#}s.");
                    await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                    continue;
                }

                throw new RobloxUgcDiscoveryException(
                    RobloxUgcDiscoveryFailureKind.RateLimited,
                    "Roblox catalog is rate limiting UGC item details. Wait a few seconds and refresh again.",
                    429,
                    retryAfter);
            }

            using (response)
            {
                await EnsureSuccessAsync(response, "UGC item detail hydration", cancellationToken).ConfigureAwait(false);
                try
                {
                    await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
                    return await JsonDocument.ParseAsync(stream, cancellationToken: cancellationToken).ConfigureAwait(false);
                }
                catch (JsonException ex)
                {
                    throw new RobloxUgcDiscoveryException(
                        RobloxUgcDiscoveryFailureKind.Protocol,
                        $"Roblox UGC item details returned malformed JSON: {ex.Message}",
                        innerException: ex);
                }
            }
        }

        throw new InvalidOperationException("UGC detail retry loop ended unexpectedly.");
    }

    private async Task<HttpResponseMessage> SendDetailsWithCsrfHandshakeAsync(long[] ids, CancellationToken cancellationToken)
    {
        try
        {
            var response = await SendDetailsRequestAsync(ids, _anonymousCsrfToken, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == HttpStatusCode.Forbidden && TryGetCsrfToken(response, out var token))
            {
                response.Dispose();
                _anonymousCsrfToken = token;
                response = await SendDetailsRequestAsync(ids, token, cancellationToken).ConfigureAwait(false);
            }
            return response;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new RobloxUgcDiscoveryException(RobloxUgcDiscoveryFailureKind.Offline, "Roblox UGC item detail request timed out.");
        }
        catch (HttpRequestException ex)
        {
            throw new RobloxUgcDiscoveryException(
                RobloxUgcDiscoveryFailureKind.Offline,
                $"Roblox UGC item detail request failed: {ex.Message}",
                innerException: ex);
        }
    }

    private async Task<HttpResponseMessage> SendDetailsRequestAsync(
        long[] ids,
        string? csrfToken,
        CancellationToken cancellationToken)
    {
        var payload = new { items = ids.Select(id => new { itemType = "Asset", id }).ToArray() };
        using var request = new HttpRequestMessage(HttpMethod.Post, DetailsEndpoint)
        {
            Content = JsonContent.Create(payload)
        };
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));
        request.Headers.TryAddWithoutValidation("X-Requested-With", "XMLHttpRequest");
        if (!string.IsNullOrWhiteSpace(csrfToken))
            request.Headers.TryAddWithoutValidation("x-csrf-token", csrfToken);
        return await _httpClient.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken).ConfigureAwait(false);
    }

    private static async Task EnsureSuccessAsync(
        HttpResponseMessage response,
        string operation,
        CancellationToken cancellationToken)
    {
        if (response.IsSuccessStatusCode) return;

        var detail = await ReadResponseDetailAsync(response, cancellationToken).ConfigureAwait(false);
        var suffix = string.IsNullOrWhiteSpace(detail) ? string.Empty : $" · {detail}";
        var status = (int)response.StatusCode;
        var kind = status >= 500 ? RobloxUgcDiscoveryFailureKind.Offline : RobloxUgcDiscoveryFailureKind.Protocol;

        if (response.StatusCode == HttpStatusCode.Forbidden)
        {
            throw new RobloxUgcDiscoveryException(
                kind,
                $"Roblox rejected anonymous {operation} with HTTP 403 after the CSRF handshake{suffix}.",
                status);
        }

        throw new RobloxUgcDiscoveryException(
            kind,
            $"Roblox {operation} returned HTTP {status} ({response.StatusCode}){suffix}.",
            status);
    }

    private static bool TryGetCsrfToken(HttpResponseMessage response, out string token)
    {
        token = string.Empty;
        if (!response.Headers.TryGetValues("x-csrf-token", out var values)) return false;
        token = values.FirstOrDefault(x => !string.IsNullOrWhiteSpace(x))?.Trim() ?? string.Empty;
        return token.Length > 0;
    }

    private TimeSpan? GetRetryAfter(HttpResponseMessage response)
    {
        if (response.Headers.RetryAfter?.Delta is { } delta && delta > TimeSpan.Zero) return delta;
        if (response.Headers.RetryAfter?.Date is { } date)
        {
            var remaining = date - _clock.GetUtcNow();
            if (remaining > TimeSpan.Zero) return remaining;
        }
        return null;
    }

    private DateTimeOffset RetryDeadline(TimeSpan delay)
    {
        var now = _clock.GetUtcNow();
        if (delay < TimeSpan.FromMinutes(1)) delay = TimeSpan.FromMinutes(1);
        return delay >= DateTimeOffset.MaxValue - now ? DateTimeOffset.MaxValue : now.Add(delay);
    }

    private static TimeSpan ClampRetryDelay(TimeSpan delay) =>
        TimeSpan.FromMilliseconds(Math.Clamp(delay.TotalMilliseconds, 1000d, 10000d));

    private static async Task<string?> ReadResponseDetailAsync(
        HttpResponseMessage response,
        CancellationToken cancellationToken)
    {
        try
        {
            var text = (await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false))
                .Replace('\r', ' ')
                .Replace('\n', ' ')
                .Trim();
            if (text.Length == 0) return null;
            return text.Length <= 180 ? text : text[..180] + "…";
        }
        catch
        {
            return null;
        }
    }
}

public static class RobloxUgcCatalogDiscoveryParser
{
    public static IReadOnlyList<long> ParseDiscoveryIds(JsonElement root) =>
        ParseDiscoveryHits(root).Select(x => x.Id).ToArray();

    public readonly record struct DiscoveryHit(long Id, int AssetType, int OfferHint);

    // Search-row fields are ranking hints within a fixed verification budget.
    // They never establish actual price, availability, category, or sell-through.
    public static IReadOnlyList<DiscoveryHit> ParseDiscoveryHits(JsonElement root)
    {
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            return Array.Empty<DiscoveryHit>();

        var result = new List<DiscoveryHit>();
        foreach (var row in data.EnumerateArray())
        {
            if (!TryGetInt64(row, "id", out var id) || id <= 0) continue;
            var itemType = GetString(row, "itemType");
            if (!string.Equals(itemType, "Asset", StringComparison.OrdinalIgnoreCase)) continue;

            var restrictions = GetStringArray(row, "itemRestrictions");
            if (restrictions.Length > 0 && !HasLimitedRestriction(row)) continue;

            var creatorId = TryGetInt64(row, "creatorTargetId", out var creator) ? creator : 0;
            if (creatorId == 1) continue;

            var assetType = TryGetInt32(row, "assetType", out var parsedAssetType) ? parsedAssetType : 0;
            if (assetType > 0 && !IsSupportedUgcAssetType(assetType)) continue;
            var hint = 0;
            if (TryGetInt64(row, "unitsAvailableForConsumption", out var left))
            {
                if (left == 0)
                    hint = -1;
                else if (left > 0 && TryGetInt64(row, "totalQuantity", out var total) && total >= left &&
                         TryGetInt32(row, "price", out var price) && price > 0 &&
                         UgcCategoryPrimaryPricePolicy.October2026TypicalOriginalReference(
                             assetType, UgcCategoryPrimaryPricePolicy.Standard) is { } ceiling && price <= ceiling)
                    hint = left <= total / 2 ? 2 : 1;
            }
            result.Add(new(id, assetType, hint));
        }
        return result;
    }

    public static IReadOnlyList<RobloxUgcCatalogCandidate> ParseHydratedCandidates(JsonElement root,
        IReadOnlySet<long>? recentlyVerifiedIds = null)
    {
        if (!root.TryGetProperty("data", out var data) || data.ValueKind != JsonValueKind.Array)
            return Array.Empty<RobloxUgcCatalogCandidate>();

        var result = new List<RobloxUgcCatalogCandidate>();
        foreach (var row in data.EnumerateArray())
        {
            if (TryParseHydratedCandidate(row, recentlyVerifiedIds, out var candidate)) result.Add(candidate);
        }
        return result;
    }

    private static bool TryParseHydratedCandidate(JsonElement row, IReadOnlySet<long>? recentlyVerifiedIds,
        out RobloxUgcCatalogCandidate candidate)
    {
        candidate = default!;
        if (!TryGetInt64(row, "id", out var id) || id <= 0) return false;
        var includeWithdrawalCandidates = recentlyVerifiedIds?.Contains(id) == true;
        // Search and catalog hydration may omit/zero the original sale price.
        // It is only a discovery hint: Marketplace Items must independently
        // confirm a positive creator price and active original stock later.
        var price = TryGetInt32(row, "price", out var catalogPrice) && catalogPrice > 0
            ? catalogPrice : 0;
        if (!string.Equals(GetString(row, "itemType"), "Asset", StringComparison.OrdinalIgnoreCase)) return false;
        if (!HasLimitedRestriction(row)) return false;

        var creatorId = TryGetInt64(row, "creatorTargetId", out var creator) ? creator : 0;
        if (creatorId == 1) return false;

        var assetType = TryGetInt32(row, "assetType", out var parsedAssetType) ? parsedAssetType : 0;
        if (!IsSupportedUgcAssetType(assetType)) return false;
        if (!includeWithdrawalCandidates && TryGetBoolean(row, "isOffSale", out var isOffSale) && isOffSale)
            return false;

        var priceStatus = GetString(row, "priceStatus");
        if (!includeWithdrawalCandidates && !string.IsNullOrWhiteSpace(priceStatus) &&
            (priceStatus.Equals("OffSale", StringComparison.OrdinalIgnoreCase) ||
             priceStatus.Equals("Off Sale", StringComparison.OrdinalIgnoreCase) ||
             priceStatus.Equals("Free", StringComparison.OrdinalIgnoreCase)))
            return false;

        var saleLocationType = GetString(row, "saleLocationType");
        if (!includeWithdrawalCandidates && !string.IsNullOrWhiteSpace(saleLocationType) &&
            !saleLocationType.StartsWith("Shop", StringComparison.OrdinalIgnoreCase))
            return false;

        long? unitsAvailable = TryGetInt64(row, "unitsAvailableForConsumption", out var units)
            ? Math.Max(0, units)
            : null;
        // A catalog reported stockout never creates a primary listing. A
        // recently verified asset gets a Marketplace recheck before removal.
        if (!includeWithdrawalCandidates && unitsAvailable is 0) return false;
        long? totalQuantity = TryGetInt64(row, "totalQuantity", out var total) && total > 0
            ? total
            : null;
        var purchases = TryGetInt64(row, "purchaseCount", out var purchaseCount)
            ? Math.Max(0, purchaseCount)
            : 0;
        if (totalQuantity is { } knownTotal && unitsAvailable is { } remaining)
            purchases = Math.Max(purchases, Math.Max(0, knownTotal - remaining));

        var favorites = TryGetInt64(row, "favoriteCount", out var favoriteCount)
            ? Math.Max(0, favoriteCount)
            : 0;

        candidate = new RobloxUgcCatalogCandidate(
            id,
            GetString(row, "name") ?? $"Asset {id}",
            GetString(row, "creatorName") ?? "Unknown creator",
            creatorId,
            assetType,
            CategoryName(assetType),
            price,
            purchases,
            unitsAvailable,
            totalQuantity,
            favorites,
            GetString(row, "collectibleItemId"))
        {
            CreatedAtUtc = ReadCreationDate(row),
            IsEmissive = TryGetBoolean(row, "isEmissive", out var emissive) ? emissive : null,
            IsPbr = ReadConsistentMaterialFlag(row, "isPbr", "isAdvancedMaterials")
        };
        return true;
    }

    private static DateTimeOffset? ReadCreationDate(JsonElement row)
    {
        foreach (var field in new[] { "itemCreatedUtc", "created", "createdAt" })
            if (row.TryGetProperty(field, out var value) && value.ValueKind == JsonValueKind.String &&
                value.TryGetDateTimeOffset(out var date) && date != default && date <= DateTimeOffset.UtcNow)
                return date.ToUniversalTime();
        return null;
    }

    private static bool? ReadConsistentMaterialFlag(JsonElement row, string primaryName, string alternateName)
    {
        var hasPrimaryProperty = row.TryGetProperty(primaryName, out _);
        var hasAlternateProperty = row.TryGetProperty(alternateName, out _);
        var hasPrimary = TryGetBoolean(row, primaryName, out var primary);
        var hasAlternate = TryGetBoolean(row, alternateName, out var alternate);
        // A present but malformed value is uncertainty, even when the alias
        // contains a valid boolean. Never turn partial metadata into STANDARD.
        if ((hasPrimaryProperty && !hasPrimary) || (hasAlternateProperty && !hasAlternate)) return null;
        if (hasPrimary && hasAlternate && primary != alternate) return null;
        if (hasPrimary) return primary;
        return hasAlternate ? alternate : null;
    }

    public static bool IsSupportedUgcAssetType(int assetType) =>
        assetType == 8 ||
        assetType == 61 ||
        assetType is >= 41 and <= 47 ||
        assetType is >= 64 and <= 72 ||
        assetType is 76 or 77 or 79 ||
        assetType is >= 88 and <= 90;

    public static string CategoryName(int assetType) => assetType switch
    {
        8 => "Hat",
        61 => "Emote",
        41 => "Hair",
        42 => "Face",
        43 => "Neck",
        44 => "Shoulder",
        45 => "Front",
        46 => "Back",
        47 => "Waist",
        64 => "T-Shirt",
        65 => "Shirt",
        66 => "Pants",
        67 => "Jacket",
        68 => "Sweater",
        69 => "Shorts",
        70 or 71 => "Shoes",
        72 => "Dress / Skirt",
        76 => "Eyebrow",
        77 => "Eyelash",
        79 => "Dynamic Head",
        88 => "Face Makeup",
        89 => "Lip Makeup",
        90 => "Eye Makeup",
        _ => "Accessory"
    };

    private static bool HasLimitedRestriction(JsonElement row) =>
        GetStringArray(row, "itemRestrictions").Any(x =>
            x.Equals("Limited", StringComparison.OrdinalIgnoreCase) ||
            x.Equals("LimitedUnique", StringComparison.OrdinalIgnoreCase) ||
            x.Equals("Collectible", StringComparison.OrdinalIgnoreCase));

    private static string? GetString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static string[] GetStringArray(JsonElement element, string name)
    {
        if (!element.TryGetProperty(name, out var value) || value.ValueKind != JsonValueKind.Array)
            return Array.Empty<string>();
        return value.EnumerateArray()
            .Where(x => x.ValueKind == JsonValueKind.String)
            .Select(x => x.GetString() ?? string.Empty)
            .Where(x => x.Length > 0)
            .ToArray();
    }

    private static bool TryGetInt32(JsonElement element, string name, out int value)
    {
        value = 0;
        return element.TryGetProperty(name, out var token) &&
               token.ValueKind == JsonValueKind.Number &&
               token.TryGetInt32(out value);
    }

    private static bool TryGetInt64(JsonElement element, string name, out long value)
    {
        value = 0;
        return element.TryGetProperty(name, out var token) &&
               token.ValueKind == JsonValueKind.Number &&
               token.TryGetInt64(out value);
    }

    private static bool TryGetBoolean(JsonElement element, string name, out bool value)
    {
        value = false;
        if (!element.TryGetProperty(name, out var token)) return false;
        if (token.ValueKind == JsonValueKind.True) { value = true; return true; }
        if (token.ValueKind == JsonValueKind.False) { value = false; return true; }
        return false;
    }
}
