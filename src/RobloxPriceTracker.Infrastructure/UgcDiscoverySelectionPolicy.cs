namespace RobloxPriceTracker.Infrastructure;

/// <summary>
/// Selects IDs already found by existing public catalog feeds. Reserving a small
/// number from each feed prevents a single popular momentum window from filling
/// the entire scanner, without adding hydration requests or trusting catalog
/// prices/stock as purchase evidence.
/// </summary>
public static class UgcDiscoverySelectionPolicy
{
    public const int RecentReserve = 20;
    public const int EmoteReserve = 4;
    public const int MaximumEmotes = 8;
    public const int FeedDiversityReserve = 28;
    public const int PerFeedReserve = 4;

    // Two category keyword requests per uncached scan; the hydration budget stays
    // unchanged. Search keywords are hints only, never proof of category/material.
    private static readonly string[] CategoryKeywords =
        ["Hair", "Hat", "Face", "Neck", "Shoulder", "Back", "Front", "Waist",
         "Emote", "Jacket", "Shirt", "Pants", "Sweater", "Dress", "Shoes", "Emissive", "PBR", "Accessory"];

    /// <summary>Category multiplier shifts the six page slots, never increases them.</summary>
    public static int CategorySlots(int multiplierSteps) => Math.Clamp(multiplierSteps, 2, 4);

    public static IReadOnlyList<string> LeastCoveredCategories(
        IReadOnlyDictionary<string, int> successfulVisits, long rotation, int multiplierSteps)
    {
        var offset = (int)(Math.Max(0, rotation) % CategoryKeywords.Length);
        return CategoryKeywords.Skip(offset).Concat(CategoryKeywords.Take(offset))
            .OrderBy(category => successfulVisits.GetValueOrDefault(category))
            .Take(CategorySlots(multiplierSteps)).ToArray();
    }

    public static int CategoryPairCount => CategoryKeywords.Length / 2;

    // A three-round cycle gives one broad feed and both members of a
    // category pair first place. Every category eventually leads even when
    // throttling prevents the scanner from reaching later feeds.
    public static (long CategoryPairRotation, int LeadingFeedIndex) LeadingFeed(long rotation)
    {
        var normalized = rotation < 0 ? 0 : rotation;
        var pairCount = CategoryPairCount;
        var pair = normalized % pairCount;
        return (pair, (normalized / pairCount % 3) switch
        {
            0 => (int)(pair % 4),
            1 => 4,
            _ => 5
        });
    }

    public static IReadOnlyList<string> CategoryKeywordsForScan(long rotation)
    {
        var pairs = CategoryKeywords.Length / 2;
        var pair = (int)(rotation % pairs);
        if (pair < 0) pair += pairs;
        return new[] { CategoryKeywords[pair * 2], CategoryKeywords[pair * 2 + 1] };
    }

    public static IReadOnlyList<long> Select(
        IReadOnlyList<long> rankedMomentumIds,
        IReadOnlyList<IReadOnlyList<long>> feedIds,
        IReadOnlyList<long> recentIds,
        IReadOnlyList<long> emoteIds,
        int capacity,
        IReadOnlyDictionary<long, int>? assetTypes = null, long rotation = 0)
    {
        if (capacity <= 0) return Array.Empty<long>();

        var selected = new List<long>(capacity);
        var seen = new HashSet<long>();
        var typeCounts = new Dictionary<int, int>();
        var momentumCapacity = capacity - Math.Min(RecentReserve, Math.Max(1, capacity / 6));

        bool TryAdd(long id, int limit)
        {
            if (id <= 0 || selected.Count >= limit || seen.Contains(id)) return false;
            var type = assetTypes is not null && assetTypes.TryGetValue(id, out var knownType)
                ? knownType : 0;
            if (type == 61 && typeCounts.GetValueOrDefault(61) >= MaximumEmotes) return false;
            seen.Add(id);
            selected.Add(id);
            if (type > 0) typeCounts[type] = typeCounts.GetValueOrDefault(type) + 1;
            return true;
        }

        // Keep the strongest 32 discovery IDs and rotate the remaining
        // momentum tail on new scans; otherwise a popular but overpriced item
        // can occupy the same hydration slot indefinitely. No new requests.
        var momentumOrder = RotateMomentumTail(rankedMomentumIds, rotation, capacity);

        // Give distinct known accessory types first access to the same ID budget.
        // Search type is a discovery hint; hydration and Marketplace still verify stock.
        if (assetTypes is not null)
        {
            var distinctTypes = rankedMomentumIds
                .Where(id => assetTypes.TryGetValue(id, out var type) && type is > 0 and not 61)
                .Select(id => assetTypes[id]).Distinct().ToArray();
            foreach (var type in distinctTypes)
            {
                foreach (var id in rankedMomentumIds.Where(id => assetTypes.TryGetValue(id, out var t) && t == type).Take(4))
                    TryAdd(id, momentumCapacity);
            }
        }

        // Keep only a small typed emote reserve; never infer emotes from names.
        foreach (var id in emoteIds.Take(EmoteReserve))
            TryAdd(id, momentumCapacity);

        // Each source contributes up to four distinct IDs, subject to a shared
        // 28-ID reserve. A source that repeats existing IDs cannot consume slots.
        var diverseCount = 0;
        foreach (var feed in feedIds)
        {
            var addedFromFeed = 0;
            foreach (var id in feed)
            {
                if (diverseCount >= FeedDiversityReserve ||
                    addedFromFeed >= PerFeedReserve || selected.Count >= momentumCapacity)
                    break;
                if (!TryAdd(id, momentumCapacity)) continue;
                diverseCount++;
                addedFromFeed++;
            }

            if (diverseCount >= FeedDiversityReserve || selected.Count >= momentumCapacity)
                break;
        }

        foreach (var id in momentumOrder)
        {
            if (selected.Count >= momentumCapacity) break;
            TryAdd(id, momentumCapacity);
        }

        // Guarantee room for newer listings, even when older listings dominate sales.
        foreach (var id in recentIds)
        {
            if (selected.Count >= capacity) break;
            TryAdd(id, capacity);
        }

        // Backfill any unused reserve from scored candidates, then each feed.
        foreach (var id in momentumOrder)
        {
            if (selected.Count >= capacity) break;
            TryAdd(id, capacity);
        }

        foreach (var feed in feedIds)
        {
            foreach (var id in feed)
            {
                if (selected.Count >= capacity) break;
                TryAdd(id, capacity);
            }
            if (selected.Count >= capacity) break;
        }

        return selected;
    }

    private static IReadOnlyList<long> RotateMomentumTail(
        IReadOnlyList<long> ranked, long rotation, int capacity)
    {
        const int stablePrefix = 32;
        if (rotation == 0 || ranked.Count <= stablePrefix) return ranked;
        var tail = ranked.Skip(stablePrefix).ToArray();
        // Advance the tail by the number of tail IDs one scan actually consumes.
        // A fixed stride that shares a factor with the tail length (or a tail no
        // longer than the prefix) revisits the same offsets on every scan, which
        // pins the same popular-but-ineligible items in the hydration budget.
        var consumed = Math.Max(1, capacity - stablePrefix);
        var stride = consumed % tail.Length;
        if (stride == 0) stride = 1;
        var offset = (int)((rotation * (long)stride) % tail.Length);
        if (offset < 0) offset += tail.Length;
        return ranked.Take(stablePrefix).Concat(tail.Skip(offset))
            .Concat(tail.Take(offset)).ToArray();
    }
}
