namespace RobloxPriceTracker.Infrastructure;

/// <summary>Only independently verified sightings may enter the last-seen index.</summary>
public static class UgcSavedIndexPolicy
{
    public const int MaximumRows = 1200;
    public static readonly TimeSpan MaximumAge = TimeSpan.FromHours(24);
    public const int MaximumRechecksPerScan = 40;

    public static bool IsRetained(DateTimeOffset verifiedAt, DateTimeOffset now) =>
        verifiedAt != default && verifiedAt <= now && now - verifiedAt <= MaximumAge;

    public readonly record struct Recheck(long Id, int AssetType, long? Remaining, DateTimeOffset VerifiedAt,
        DateTimeOffset LastAttempt, bool SavedOnly);

    // Reserve half the slots for the oldest attempts, so urgency cannot
    // starve less-popular entries indefinitely. The other half is low stock.
    // Rechecks substitute for ordinary hydration; they never raise its cap.
    public static long[] SelectRechecks(IEnumerable<Recheck> candidates, DateTimeOffset now)
    {
        var due = candidates.Where(x => x.Id > 0 && IsRetained(x.VerifiedAt, now) &&
            (x.SavedOnly || now - x.VerifiedAt >= TimeSpan.FromSeconds(90)) &&
            now - x.LastAttempt >= TimeSpan.FromMinutes(3))
            .GroupBy(x => x.Id).Select(x => x.First()).ToArray();
        // A dedicated Marketplace pass fits forty saved collectibles in one
        // request. Small indexes should not need several passes to get checked.
        var budget = Math.Min(MaximumRechecksPerScan, due.Length);
        var selected = new List<long>(budget);
        var seen = new HashSet<long>();
        var emotes = 0;
        void Add(Recheck row)
        {
            if (selected.Count >= budget || seen.Contains(row.Id) ||
                (row.AssetType == 61 && emotes >= 8)) return;
            if (row.AssetType == 61) emotes++;
            seen.Add(row.Id);
            selected.Add(row.Id);
        }
        var oldest = due.OrderBy(x => x.LastAttempt).ThenBy(x => x.VerifiedAt).ThenBy(x => x.Id).ToArray();
        foreach (var row in oldest)
        {
            if (selected.Count >= budget / 2) break;
            Add(row);
        }
        foreach (var row in due.OrderBy(x => x.Remaining is > 0 ? x.Remaining.Value : long.MaxValue)
                     .ThenBy(x => x.LastAttempt).ThenBy(x => x.VerifiedAt).ThenBy(x => x.Id))
        {
            if (selected.Count >= budget) break;
            Add(row);
        }
        return selected.ToArray();
    }

    public static T[] Merge<T>(IEnumerable<T> previous, IEnumerable<T> latest, IEnumerable<long> withdrawn,
        Func<T, long> key, Func<T, DateTimeOffset> verifiedAt, Func<T, bool> eligible, DateTimeOffset now)
    {
        var blocked = withdrawn.ToHashSet();
        var seen = new HashSet<long>();
        return latest.Concat(previous)
            .Where(x => key(x) > 0 && !blocked.Contains(key(x)) && seen.Add(key(x)) &&
                eligible(x) && IsRetained(verifiedAt(x), now))
            .OrderByDescending(verifiedAt)
            .Take(MaximumRows).ToArray();
    }
}
