using System.Collections.Concurrent;
using RobloxPriceTracker.Infrastructure;

internal static partial class Program
{
    static Task TestExpiredCacheMaintenanceAsync()
    {
        var now = new DateTimeOffset(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);
        var cache = new ConcurrentDictionary<int, DateTimeOffset>();
        cache[1] = now;
        cache[2] = now.AddMinutes(3);
        cache[3] = now.AddMinutes(-1);
        var maintenance = new ExpiringCacheMaintenance();
        var removed = maintenance.Sweep(cache, now, value =>
        {
            if (value == now.AddMinutes(-1))
                cache[3] = now.AddMinutes(5); // replacement during enumeration
            return value;
        });
        AssertEqual(1, removed);
        AssertTrue(!cache.ContainsKey(1));
        AssertEqual(now.AddMinutes(3), cache[2]);
        AssertEqual(now.AddMinutes(5), cache[3]);
        cache[4] = now;
        AssertEqual(0, maintenance.Sweep(cache, now.AddSeconds(10), x => x));
        AssertEqual(2, maintenance.Sweep(cache, now.AddMinutes(4), x => x));
        AssertTrue(cache.ContainsKey(3));
        return Task.CompletedTask;
    }

    static Task TestRollingObservationRetentionAsync()
    {
        var now = DateTimeOffset.UtcNow;
        var history = new Dictionary<int, List<DateTimeOffset>>
        {
            [1] = [now.AddHours(-25)],
            [2] = [now.AddHours(-26), now.AddHours(-24), now],
            [3] = []
        };
        RollingObservationRetention.Prune(history, now.AddHours(-24), x => x);
        AssertEqual(1, history.Count);
        AssertEqual(2, history[2].Count);
        AssertEqual(now.AddHours(-24), history[2][0]);
        return Task.CompletedTask;
    }
}
