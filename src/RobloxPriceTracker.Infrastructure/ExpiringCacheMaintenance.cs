using System.Collections.Concurrent;

namespace RobloxPriceTracker.Infrastructure;

// Opportunistic maintenance: no timer, no requests and no removal of fresh
// entries. A cache hit never extends the underlying evidence lifetime.
public sealed class ExpiringCacheMaintenance
{
    private long _nextSweepUtcTicks;

    public int Sweep<TKey, TValue>(ConcurrentDictionary<TKey, TValue> cache,
        DateTimeOffset now, Func<TValue, DateTimeOffset> expiresAt) where TKey : notnull
    {
        var ticks = now.UtcTicks;
        var next = Interlocked.Read(ref _nextSweepUtcTicks);
        if (ticks < next || Interlocked.CompareExchange(ref _nextSweepUtcTicks,
            now.AddMinutes(1).UtcTicks, next) != next) return 0;

        var removed = 0;
        // ICollection.Remove compares key AND value atomically; another worker
        // may have refreshed the key since enumeration.
        var entries = (ICollection<KeyValuePair<TKey, TValue>>)cache;
        foreach (var entry in cache)
            if (expiresAt(entry.Value) <= now && entries.Remove(entry))
                removed++;
        return removed;
    }
}

public static class RollingObservationRetention
{
    public static void Prune<TKey, T>(Dictionary<TKey, List<T>> history,
        DateTimeOffset cutoff, Func<T, DateTimeOffset> observedAt) where TKey : notnull
    {
        foreach (var key in history.Keys.ToArray())
        {
            var observations = history[key];
            observations.RemoveAll(x => observedAt(x) < cutoff);
            if (observations.Count == 0) history.Remove(key);
        }
    }
}
