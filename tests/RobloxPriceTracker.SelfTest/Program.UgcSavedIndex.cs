using System.Net;
using System.Text.Json;
using RobloxPriceTracker.Infrastructure;

internal static partial class Program
{
    private static Task TestUgcSavedIndexMergeAsync()
    {
        var now = new DateTimeOffset(2026, 12, 4, 0, 0, 0, TimeSpan.Zero);
        var saved = new[] {
            (Id: 1L, Verified: now.AddHours(-2), Eligible: true),
            (Id: 2L, Verified: now.AddMinutes(-5), Eligible: true),
            (Id: 3L, Verified: now.AddHours(-25), Eligible: true),
            (Id: 4L, Verified: now.AddHours(-1), Eligible: true),
            (Id: 5L, Verified: now.AddMinutes(5), Eligible: true)
        };
        var verified = new[] { (Id: 2L, Verified: now, Eligible: false), (Id: 6L, Verified: now, Eligible: true) };
        var indexed = UgcSavedIndexPolicy.Merge(saved, verified, new long[] { 4 }, x => x.Id,
            x => x.Verified, x => x.Eligible, now);
        AssertTrue(indexed.Select(x => x.Id).SequenceEqual(new long[] { 6, 1 }));
        AssertEqual(now.AddHours(-2), indexed[1].Verified);
        AssertTrue(!UgcSavedIndexPolicy.IsRetained(now.AddHours(-25), now));
        AssertTrue(!UgcSavedIndexPolicy.IsRetained(now.AddSeconds(1), now));
        return Task.CompletedTask;
    }

    private static Task TestUgcAdaptiveRechecksAsync()
    {
        var now = new DateTimeOffset(2026, 12, 4, 0, 0, 0, TimeSpan.Zero);
        var rows = Enumerable.Range(1, 300).Select(i =>
            new UgcSavedIndexPolicy.Recheck(i, 8, 301 - i, now.AddMinutes(-5),
                i <= 12 ? default : now.AddMinutes(-5), false)).ToArray();
        var selected = UgcSavedIndexPolicy.SelectRechecks(rows, now);
        AssertEqual(24, selected.Length);
        AssertEqual(24, selected.Distinct().Count());
        AssertTrue(Enumerable.Range(1, 12).All(i => selected.Contains(i)));
        AssertTrue(selected.Contains(300));
        var next = UgcSavedIndexPolicy.SelectRechecks(rows.Select(x =>
            selected.Contains(x.Id) ? x with { LastAttempt = now } : x), now.AddMinutes(1));
        AssertTrue(!next.Intersect(selected).Any());
        AssertTrue(UgcSavedIndexPolicy.SelectRechecks(rows.Take(4), now).Length == 4);
        return Task.CompletedTask;
    }

    private static async Task TestUgcSearchCheckpointAcrossRestartAsync()
    {
        var clock = new DiscoveryProbeClock();
        var folder = Path.Combine(Path.GetTempPath(), "rpt-checkpoint", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var path = Path.Combine(folder, "state.json");
            var observed = new List<string>();
            var requested = new HashSet<long>();
            var phase = 0;
            var endpoint = "https://catalog.roblox.com/v1/search/items/details?Category=1&salesTypeFilter=2&SortType=2&SortAggregation=1&Limit=30";
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(new
            {
                Schema = 1, Rotation = 0, SavedAt = clock.Now, SearchRetryAt = default(DateTimeOffset), DetailsRetryAt = default(DateTimeOffset),
                Cursors = new[] {
                    new { Name = "limited-sales-day", Endpoint = endpoint, Cursor = "page-24",
                        PageIndex = 23, StartedAt = clock.Now.AddHours(-1), RefreshHead = false },
                    new { Name = "limited-sales-week", Endpoint = "https://invalid.example/search", Cursor = "untrusted",
                        PageIndex = 23, StartedAt = clock.Now.AddHours(-1), RefreshHead = false }
                },
                Pending = new[] { new { Id = 70001L, Type = 8, Hint = 1, QueuedAt = clock.Now.AddMinutes(-10) } },
                InFlight = new[] { new { Id = 70002L, Type = 8, Hint = 1, QueuedAt = clock.Now.AddMinutes(-4) } },
                RecentlySelected = new long[] { 70002 }
            }));

            using var http = new HttpClient(new DelegateHandler(async (req, token) =>
            {
                AssertEqual("catalog.roblox.com", req.RequestUri!.Host);
                if (req.Method == HttpMethod.Get)
                {
                    observed.Add(req.RequestUri.Query);
                    if (!req.RequestUri.Query.Contains("SortAggregation=1"))
                        return JsonResponse(new { data = Array.Empty<object>() });
                    var id = phase == 0 ? 70124L : 70125L;
                    var cursor = phase == 0 ? "page-25" : "page-26";
                    return JsonResponse(new { nextPageCursor = cursor, data = new[] { new { id, itemType = "Asset", assetType = 8 } } });
                }
                using var payload = JsonDocument.Parse(await req.Content!.ReadAsStringAsync(token));
                var ids = payload.RootElement.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("id").GetInt64()).ToArray();
                AssertTrue(ids.Length <= 40);
                requested.UnionWith(ids);
                // The catalog is deliberately unavailable. The next scan must
                // not pretend any of these IDs were verified Marketplace rows.
                return JsonResponse(new { data = Array.Empty<object>() });
            }));

            var first = new RobloxUgcDiscoveryService(http, MissingUgcProbeLog(), clock: clock, progressPath: path);
            var scan = await first.DiscoverAsync();
            AssertTrue(observed.Any(x => x.Contains("Cursor=page-24")));
            AssertTrue(observed.All(x => !x.Contains("untrusted")));
            AssertTrue(requested.SetEquals(new long[] { 70001, 70002, 70124 }));
            AssertTrue(scan.IsPartial && scan.Items.Count == 0);

            clock.Now = clock.Now.AddMinutes(3);
            observed.Clear();
            requested.Clear();
            phase = 1;
            // A failed hydration batch also survives another pass in the
            // same running process, not just a restart.
            var again = await first.DiscoverAsync();
            AssertTrue(requested.SetEquals(new long[] { 70001, 70002, 70124, 70125 }));
            AssertTrue(again.IsPartial && again.Items.Count == 0);
            clock.Now = clock.Now.AddMinutes(3);
            observed.Clear();
            requested.Clear();
            // New service instance over the same checkpoint, not a warm process cache.
            var restarted = new RobloxUgcDiscoveryService(http, MissingUgcProbeLog(), clock: clock, progressPath: path);
            var next = await restarted.DiscoverAsync();
            AssertTrue(observed.Any(x => x.Contains("Cursor=page-26")));
            AssertTrue(requested.SetEquals(new long[] { 70001, 70002, 70124, 70125 }));
            AssertTrue(next.IsPartial && next.Items.Count == 0);
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
