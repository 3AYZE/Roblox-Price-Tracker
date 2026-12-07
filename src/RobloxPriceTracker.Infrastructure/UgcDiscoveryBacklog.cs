namespace RobloxPriceTracker.Infrastructure;

/// <summary>
/// Carries a small set of unchecked discovery hints to later passes. Only the
/// existing catalog-detail and Marketplace checks can turn them into listings.
/// Owned by the discovery gate; no additional search or detail requests.
/// </summary>
internal sealed class UgcDiscoveryBacklog(TimeSpan maxAge)
{
    private const int Reserve = 24;
    private const int MaxPending = 360;
    private readonly Dictionary<long, UgcPendingCandidate> _pending = new();

    public UgcPendingCandidate[] Snapshot() => _pending.Values.ToArray();

    public void Remove(IEnumerable<long> ids)
    {
        foreach (var id in ids) _pending.Remove(id);
    }

    public void Restore(IEnumerable<UgcPendingCandidate> candidates, DateTimeOffset now)
    {
        var rows = _pending.Values.Concat(candidates.Take(MaxPending * 2))
            .Where(x => x.Id > 0 && x.Hint is >= 0 and <= 2 &&
                     x.QueuedAt <= now && now - x.QueuedAt < maxAge)
            .OrderBy(x => x.QueuedAt).ThenByDescending(x => x.Hint)
            .DistinctBy(x => x.Id).Take(MaxPending).ToArray();
        _pending.Clear();
        foreach (var row in rows) _pending[row.Id] = row;
    }

    public long[] SelectAndRemember(IReadOnlyList<long> preferred, IReadOnlyList<long> found,
        IReadOnlyDictionary<long, int> types, Func<long, int> hint, Func<long, bool> recentlySelected,
        int capacity, DateTimeOffset now, bool allowPendingOnly = false)
    {
        var foundSet = found.ToHashSet();
        var selected = new List<long>(capacity);
        var seen = new HashSet<long>();
        var emotes = 0;

        bool Add(long id, int type)
        {
            if (selected.Count >= capacity || seen.Contains(id)) return false;
            if (type == 61 && emotes >= UgcDiscoverySelectionPolicy.MaximumEmotes) return false;
            if (type == 61) emotes++;
            seen.Add(id);
            selected.Add(id);
            return true;
        }

        foreach (var row in _pending.Values.ToArray())
            if (now - row.QueuedAt >= maxAge || (foundSet.Contains(row.Id) && hint(row.Id) < 0))
                _pending.Remove(row.Id);

        // Give old overflow a turn, while leaving most slots for current
        // feeds. Do not verify only backlog when every search feed failed.
        if (found.Count > 0 || allowPendingOnly)
            foreach (var row in _pending.Values.OrderBy(x => x.QueuedAt).ThenByDescending(x => x.Hint))
            {
                if (selected.Count >= Math.Min(Reserve, capacity / 5)) break;
                var type = types.GetValueOrDefault(row.Id, row.Type);
                if (type == 61 && emotes >= 2) continue;
                Add(row.Id, type);
            }

        foreach (var id in preferred)
            Add(id, types.GetValueOrDefault(id));
        foreach (var id in found)
        {
            if (seen.Contains(id) || recentlySelected(id) || hint(id) < 0) continue;
            _pending.TryAdd(id, new(id, types.GetValueOrDefault(id), hint(id), now));
        }
        foreach (var id in seen)
            _pending.Remove(id);
        // Retain older pending entries first. A faster crawl must not lead
        // to unbounded memory use if verification falls behind discovery.
        if (_pending.Count > MaxPending)
        {
            var excess = _pending.Count - MaxPending;
            foreach (var id in _pending.Values.OrderByDescending(x => x.QueuedAt)
                         .ThenBy(x => x.Hint).Take(excess).Select(x => x.Id).ToArray())
                _pending.Remove(id);
        }
        return selected.ToArray();
    }
}
