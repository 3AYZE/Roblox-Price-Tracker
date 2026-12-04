namespace RobloxPriceTracker.Infrastructure;

/// <summary>Only independently verified sightings may enter the last-seen index.</summary>
public static class UgcSavedIndexPolicy
{
    public const int MaximumRows = 1200;
    public static readonly TimeSpan MaximumAge = TimeSpan.FromHours(24);

    public static T[] Merge<T>(IEnumerable<T> previous, IEnumerable<T> latest, IEnumerable<long> withdrawn,
        Func<T, long> key, Func<T, DateTimeOffset> verifiedAt, Func<T, bool> eligible, DateTimeOffset now)
    {
        var blocked = withdrawn.ToHashSet();
        var seen = new HashSet<long>();
        return latest.Concat(previous)
            .Where(x => key(x) > 0 && !blocked.Contains(key(x)) && seen.Add(key(x)) &&
                eligible(x) && verifiedAt(x) <= now && now - verifiedAt(x) <= MaximumAge)
            .OrderByDescending(verifiedAt)
            .Take(MaximumRows).ToArray();
    }
}
