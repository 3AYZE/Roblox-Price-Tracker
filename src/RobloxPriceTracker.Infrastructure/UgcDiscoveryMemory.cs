namespace RobloxPriceTracker.Infrastructure;

internal sealed record UgcFeedYield(double UniqueRate, long LastVisit);

// This index tracks discovery work only; it never authorizes a purchase or
// replaces the saved-stock index, Marketplace cache, or durable price ledger.
internal sealed class UgcDiscoveryMemory
{
    public sealed record Entry(long Id, DateTimeOffset LastSeen, DateTimeOffset NextCheck);
    private const int Capacity = 12_000;
    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);
    private readonly Dictionary<long, Entry> _entries = new();

    public bool Observe(long id, DateTimeOffset now)
    {
        if (_entries.TryGetValue(id, out var old) && now - old.LastSeen < Lifetime)
        {
            _entries[id] = old with { LastSeen = now };
            return false;
        }
        _entries[id] = new(id, now, default);
        return true;
    }

    public bool IsDue(long id, DateTimeOffset now) =>
        !_entries.TryGetValue(id, out var old) || now >= old.NextCheck || now - old.LastSeen >= Lifetime;

    public void MarkChecked(long id, DateTimeOffset now, TimeSpan interval) =>
        _entries[id] = new(id, now, now + interval);

    public void TrimIfNeeded(DateTimeOffset now)
    {
        if (_entries.Count > Capacity) Snapshot(now);
    }

    public Entry[] Snapshot(DateTimeOffset now)
    {
        var retained = _entries.Values.Where(x => x.LastSeen <= now && now - x.LastSeen < Lifetime)
            .OrderByDescending(x => x.LastSeen).ThenBy(x => x.Id).Take(Capacity).ToArray();
        _entries.Clear();
        foreach (var row in retained) _entries[row.Id] = row;
        return retained;
    }

    public void Restore(IEnumerable<Entry> entries, DateTimeOffset now)
    {
        foreach (var row in entries.Take(Capacity).Where(x => x.Id > 0 && x.LastSeen <= now &&
                     now - x.LastSeen < Lifetime && x.NextCheck <= now.AddMinutes(30)))
            _entries.TryAdd(row.Id, row);
    }
}
