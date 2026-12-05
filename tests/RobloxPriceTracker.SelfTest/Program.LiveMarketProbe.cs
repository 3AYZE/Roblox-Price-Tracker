using System.Diagnostics;
using System.Net;
using RobloxPriceTracker.Infrastructure;

internal static partial class Program
{
    // Diagnostic only: uses the actual infrastructure services, not fixtures.
    // Network failures are explicitly inconclusive, never counted as offline tests.
    static async Task<int> RunLiveMarketProbeAsync()
    {
        var dir = Path.Combine(Path.GetTempPath(), "rpt-live-probe-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var logger = new AppLogger(Path.Combine(dir, "probe.log"));
        var failures = 0;
        var verifiedSources = 0;
        try
        {
            // Exercise Official first on this run; the previous live check
            // consumed catalog quota in UGC before Official got its first page.
            foreach (var source in new[] { "Official", "UGC" })
            {
                using var handler = new ProbeRequestCounter();
                using var client = new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15) };
                client.DefaultRequestHeaders.UserAgent.ParseAdd("RobloxPriceTracker/0.15.9");
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(130));
                using var process = Process.GetCurrentProcess();
                var cpuStart = process.TotalProcessorTime;
                var timer = Stopwatch.StartNew();
                try
                {
                    if (source == "UGC")
                    {
                        var scanner = new RobloxUgcDiscoveryService(client, logger);
                        scanner.SetCategorySearchSlots(3);
                        var result = await scanner.DiscoverAsync(deadline.Token);
                        var now = DateTimeOffset.UtcNow;
                        var fresh = result.Items.Count(x => UgcActiveStockPolicy.IsActiveSnapshot(
                            x.PrimaryMarketVerified, x.UnitsAvailable, x.Price, x.VerifiedAtUtc, now));
                        bool AffordableInStock(RobloxUgcCatalogCandidate x)
                        {
                            var material = UgcCategoryPrimaryPricePolicy.MaterialClass(x.IsEmissive, x.IsPbr);
                            var current = new UgcPriceIntegrityPolicy.PrimaryPriceObservation(
                                x.AssetId, x.CreatorId, x.AssetType, x.Price, x.UnitsAvailable,
                                x.VerifiedAtUtc ?? default, x.PrimaryMarketVerified, "RobloxMarketplacePrimary");
                            var price = UgcCategoryBuyingPricePolicy.Evaluate(current, material, []);
                            return UgcActiveStockPolicy.IsActiveSnapshot(x.PrimaryMarketVerified,
                                x.UnitsAvailable, x.Price, x.VerifiedAtUtc, now) &&
                                UgcActiveStockPolicy.CanShowInStock(x.PrimaryMarketVerified, x.UnitsAvailable, x.TotalQuantity, includeEarlier: true) &&
                                UgcActiveStockPolicy.IsWithinScannerAge(x.CreatedAtUtc, now) &&
                                UgcCategoryBuyingPricePolicy.IsLiveScannerListing(price.Classification,
                                    x.Price, price.CeilingRobux, false, price.EarlierVerifiedPrice, x.AssetType, material);
                        }
                        var affordableAll = result.Items.Count(AffordableInStock);
                        var affordable = result.Items.Count(x => AffordableInStock(x) &&
                            UgcActiveStockPolicy.HasMinimumSellThrough(x.PrimaryMarketVerified, x.UnitsAvailable, x.TotalQuantity));
                        var valid = result.Items.All(x => x.PrimaryMarketVerified && x.Price > 0 &&
                            x.UnitsAvailable is > 0 && x.VerifiedAtUtc.HasValue &&
                            (x.TotalQuantity is null || x.UnitsAvailable <= x.TotalQuantity)) &&
                            result.Items.Select(x => x.AssetId).Distinct().Count() == result.Items.Count;
                        Console.WriteLine($"LIVE UGC discovered={result.DiscoveredCount} hydrated={result.HydratedCount} verified={result.Items.Count} fresh={fresh} affordableHalfSold={affordable} affordableIncludingEarlier={affordableAll} partial={result.IsPartial} invariants={valid}");
                        if (!valid) failures++;
                        else if (fresh > 0) verifiedSources++;
                        else Console.WriteLine("LIVE UGC INCONCLUSIVE: no fresh original-stock rows");
                    }
                    else
                    {
                        var result = await new RobloxOfficialLimitedMarketService(client, logger,
                            new RobloxResaleDataService(client, logger)).ScanAsync(deadline.Token);
                        var rap = result.Items.Count(x => x.Rap is > 0);
                        var volume = result.Items.Count(x => x.HasRecentSalesCoverage);
                        var valid = result.Items.Select(x => x.AssetId).Distinct().Count() == result.Items.Count &&
                            result.Items.All(x => (!x.HasRecentSalesCoverage || double.IsFinite(x.Sales7d) && x.Sales7d >= 0) &&
                                (x.HasRecentSalesCoverage || !x.IsHuntCandidate));
                        Console.WriteLine($"LIVE Official discovered={result.DiscoveredCount} enriched={result.EnrichedCount} RAP={rap} complete7d={volume} complete30d={result.Items.Count(x => x.HasComplete30DaySalesCoverage)} discoveryComplete={result.DiscoveryComplete} invariants={valid}");
                        if (!valid) failures++;
                        else if (rap > 0 && volume > 0) verifiedSources++;
                        else Console.WriteLine("LIVE Official INCONCLUSIVE: incomplete RAP or daily coverage");
                    }
                }
                catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException or RobloxUgcDiscoveryException)
                {
                    Console.WriteLine($"LIVE {source} INCONCLUSIVE: {ex.GetType().Name}");
                }
                catch (Exception ex)
                {
                    failures++;
                    Console.WriteLine($"LIVE {source} FAILURE: {ex.GetType().Name}");
                }
                finally
                {
                    process.Refresh();
                    Console.WriteLine($"METRICS {source} wallMs={timer.ElapsedMilliseconds} cpuMs={(process.TotalProcessorTime - cpuStart).TotalMilliseconds:F0} managedBytes={GC.GetTotalMemory(false)} workingSetBytes={process.WorkingSet64} requests={handler.Requests} http429={handler.RateLimited}");
                }
            }
            Console.WriteLine($"LIVE SUMMARY verifiedSources={verifiedSources}/2 invariantFailures={failures} (headless service probe; no GUI, no purchases, no historical price assumptions)");
            return failures == 0 ? 0 : 1;
        }
        finally { try { Directory.Delete(dir, recursive: true); } catch { } }
    }

    private sealed class ProbeRequestCounter : DelegatingHandler
    {
        private int _requests, _rateLimited;
        public int Requests => _requests;
        public int RateLimited => _rateLimited;
        public ProbeRequestCounter() : base(new SocketsHttpHandler
        {
            UseCookies = false, AutomaticDecompression = DecompressionMethods.All,
            ConnectTimeout = TimeSpan.FromSeconds(10), MaxConnectionsPerServer = 2
        }) { }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            if (Interlocked.Increment(ref _requests) > 150)
                throw new HttpRequestException("Diagnostic request budget exhausted.");
            var response = await base.SendAsync(request, token);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
                Interlocked.Increment(ref _rateLimited);
            return response;
        }
    }
}
