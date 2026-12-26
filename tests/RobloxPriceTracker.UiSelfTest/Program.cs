using System.Windows;
using System.IO;
using System.Net.Http;
using System.Reflection;
using RobloxPriceTracker.Infrastructure;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Threading;
using RobloxPriceTracker.Gui;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        TestRestoredIndex();
        TestDisposeDuringInitialize();
        TestUgcHunterRetryAfterDate();
        TestUgcScanWaitReason();
        TestUgcSlowSalesItem();
        TestStockSortAndItemHitTargets();
        TestPolishedUiPreferences();
        var grid = MainWindow.CreateLiveDropGrid();
        grid.Columns.Add(new DataGridTextColumn { Header = "Item", Binding = new Binding(nameof(LiveDropRow.Name)) });
        var fixture = Enumerable.Range(1, 27).Select(id => new LiveDropRow { Id = id, Name = $"Fixture {id}" }).ToArray();
        var matches = new ListCollectionView(fixture) { Filter = value => ((LiveDropRow)value).Id <= 9 };
        grid.ItemsSource = matches;
        var host = new Window { Width = 480, Height = 360, Content = grid, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            host.Show();
            FlushLayout();
            var scroll = Descendants(grid).OfType<ScrollViewer>().First(x => x.Name == "DG_ScrollViewer");
            Require(grid.Items.Count == 9, "The grid exposes exactly the nine filtered matches.");
            Require(scroll.ScrollableHeight > 0 && scroll.ComputedVerticalScrollBarVisibility == Visibility.Visible,
                "Matches below the fold must show a scrollbar.");
            grid.ScrollIntoView(fixture[8]);
            FlushLayout();
            var last = grid.ItemContainerGenerator.ContainerFromItem(fixture[8]) as DataGridRow;
            Require(scroll.VerticalOffset > 0 && last?.IsVisible == true, "The ninth match must be reachable by scrolling.");
            Require(!grid.Items.Contains(fixture[9]), "Scrolling must not expose a filtered-out item.");
            matches.Filter = null;
            FlushLayout();
            Require(grid.Items.Count == 27, "Clearing the filter exposes all 27 entries.");
            grid.ScrollIntoView(fixture[^1]);
            FlushLayout();
            Require(grid.ItemContainerGenerator.ContainerFromItem(fixture[^1]) is DataGridRow { IsVisible: true },
                "The last unfiltered entry must be reachable.");
            Console.WriteLine("PASS UGC WPF grid: scrollbar appears on overflow, and both the ninth match and 27th unfiltered row are reachable.");
        }
        finally
        {
            host.Close();
            app.Shutdown();
        }
    }

    private static void TestStockSortAndItemHitTargets()
    {
        var now = DateTimeOffset.UtcNow;
        LiveDropRow Row(long id, long left, long total, bool lastSeen = false)
        {
            var item = new UgcHunterItem(id, $"Fixture {id}", "Creator", 2, "Hair", null,
                65, total - left, left, total, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, "Open", "", "", null,
                0, 0, 0, [], [], now)
            {
                AssetType = 41, PrimaryMarketVerified = true, BuyingPriceCeiling = 65,
                BuyingPriceClassification = UgcCategoryBuyingPricePolicy.Good,
                PriceIntegrityClassification = UgcPriceIntegrityPolicy.Passed,
                IsSavedOnly = lastSeen
            };
            return MainWindow.FromUgc(item, now);
        }

        // The stock count and sell-through order intentionally disagree.
        var fixtures = new[] { Row(11, 2, 3), Row(12, 10, 1000), Row(13, 100, 10000),
            Row(14, 9, 10), Row(15, 1, 100, true), new LiveDropRow { Id = 16, Name = "Unknown stock" } };
        var grid = MainWindow.CreateLiveDropGrid();
        grid.Columns.Add(new DataGridTextColumn { Header = "ITEM", Binding = new Binding(nameof(LiveDropRow.Name)) });
        var stock = MainWindow.CreateLiveDropStockColumn();
        grid.Columns.Add(stock);
        var view = new ListCollectionView(fixtures);
        grid.ItemsSource = view;
        MainWindow.ApplyLiveDropStockSort(view, grid, false);
        Require(view.Cast<LiveDropRow>().Select(x => x.Id).SequenceEqual(new long[] { 15, 11, 14, 12, 13, 16 }),
            "Least stock is numeric, including last-seen counts, with unknown at the end.");
        Require(stock.SortDirection == ListSortDirection.Ascending, "Ascending header arrow.");
        MainWindow.ApplyLiveDropStockSort(view, grid, true);
        Require(view.Cast<LiveDropRow>().Select(x => x.Id).SequenceEqual(new long[] { 13, 12, 14, 11, 15, 16 }),
            "Most stock is numeric, not percentage or text, with unknown at the end.");
        Require(stock.SortDirection == ListSortDirection.Descending, "Descending header arrow.");
        view.Refresh();
        Require(view.Cast<LiveDropRow>().First().Id == 13, "Stock order survives refreshing the collection view.");
        var host = new Window { Width = 460, Height = 230, Content = grid, ShowActivated = false, ShowInTaskbar = false };
        try
        {
            host.Show();
            FlushLayout();
            var headers = Descendants(grid).OfType<DataGridColumnHeader>().ToArray();
            var stockHeader = headers.First(x => ReferenceEquals(x.Column, stock));
            var scrollbar = Descendants(grid).OfType<ScrollBar>().First(x => x.Orientation == Orientation.Vertical);
            Require(MainWindow.GetLiveDropItemClickTarget(grid, stockHeader) is null, "Stock header cannot open a listing.");
            Require(MainWindow.GetLiveDropItemClickTarget(grid, scrollbar) is null, "Scrollbar cannot open a listing.");
            Require(MainWindow.GetLiveDropItemClickTarget(grid, grid) is null, "Grid background cannot open a listing.");
            var row = grid.ItemContainerGenerator.ContainerFromItem(fixtures[2]) as DataGridRow
                ?? throw new InvalidOperationException("Expected first realized sorted row.");
            var itemCell = Descendants(row).OfType<DataGridCell>().First(x => ReferenceEquals(x.Column, grid.Columns[0]));
            var stockCell = Descendants(row).OfType<DataGridCell>().First(x => ReferenceEquals(x.Column, stock));
            grid.SelectedItem = fixtures[1];
            Require(ReferenceEquals(MainWindow.GetLiveDropItemClickTarget(grid, itemCell), fixtures[2]),
                "Opening an ITEM cell targets the clicked row, not a previously selected item.");
            Require(MainWindow.GetLiveDropItemClickTarget(grid, stockCell) is null, "Stock cell cannot open a listing.");
            Console.WriteLine("PASS UGC WPF stock sorting and navigation: numeric ascending/descending, unknown last, safe header/scrollbar/stock-cell hit targets.");
        }
        finally { host.Close(); }
    }

    private static void TestPolishedUiPreferences()
    {
        var folder = Path.Combine(Path.GetTempPath(), "rpt-ui-prefs-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var store = new AppSettingsStore(Path.Combine(folder, "settings.json"));
            var original = new AppSettings { UgcCategorySearchSlots = 4, LiveDropUi = new(
                new(2, 5, false, true, 1, 3, [340, 110, 125]), new(1, 8),
                false, 280, 1320, 800, true) };
            store.SaveAsync(original).GetAwaiter().GetResult();
            var restored = store.LoadAsync().GetAwaiter().GetResult();
            Require(restored.UgcCategorySearchSlots == 4 && restored.LiveDropUi?.Ugc?.Sort == 5 &&
                restored.LiveDropUi.Ugc.MaximumStock == 3 && restored.LiveDropUi.Official?.Sort == 8 &&
                restored.LiveDropUi.Ugc.ColumnWidths?.SequenceEqual(new double[] { 340, 110, 125 }) == true &&
                !restored.LiveDropUi.DetailsVisible && restored.LiveDropUi.Maximized,
                "UI preferences roundtrip without replacing scanner settings.");
            Require(MainWindow.ValidLiveDropDimension(double.NaN, 240, 440, 300) == 300 &&
                MainWindow.ValidLiveDropDimension(99999, 240, 440, 300) == 440,
                "Invalid saved dimensions are clamped.");
            var old = new AppSettingsStore(Path.Combine(folder, "old-settings.json"));
            File.WriteAllText(Path.Combine(folder, "old-settings.json"), "{\"UgcCategorySearchSlots\":2}");
            var oldSettings = old.LoadAsync().GetAwaiter().GetResult();
            Require(oldSettings.LiveDropUi is null && oldSettings.UgcCategorySearchSlots == 2, "Legacy settings remain readable.");
            var rows = new[] {
                new LiveDropRow { Id = 1, Name = "Zeta", QuotedPrice = 95 },
                new LiveDropRow { Id = 2, Name = "Alpha", QuotedPrice = 9 },
                new LiveDropRow { Id = 3, Name = "Unknown" },
                new LiveDropRow { Id = 4, Name = "Beta", QuotedPrice = 100 }
            };
            var view = new ListCollectionView(rows);
            Require(MainWindow.TryApplyLiveDropExplicitSort(view, null, "Lowest price") &&
                view.Cast<LiveDropRow>().Select(x => x.Id).SequenceEqual(new long[] { 2, 1, 4, 3 }), "Numeric price ascending.");
            Require(MainWindow.TryApplyLiveDropExplicitSort(view, null, "Highest price") &&
                view.Cast<LiveDropRow>().Select(x => x.Id).SequenceEqual(new long[] { 4, 1, 2, 3 }), "Numeric price descending; missing last.");
            Require(MainWindow.LiveDropHeaderSortOption(nameof(LiveDropRow.SortRapLow), true) == "Highest RAP" &&
                MainWindow.LiveDropHeaderSortOption(nameof(LiveDropRow.SortSalesLow), false) == "Fewest sales",
                "Official data column header mapping uses numeric sorts.");
            Console.WriteLine("PASS UGC WPF preferences: scoped filters and widths roundtrip; numeric price sorting and header mappings.");
        }
        finally { Directory.Delete(folder, true); }
    }

    private static void TestRestoredIndex()
    {
        var folder = Path.Combine(Path.GetTempPath(), "RPT-index-wpf-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var now = DateTimeOffset.UtcNow;
            var item = new UgcHunterItem(106965602704801, "Fixture hair", "Creator", 2, "Hair", null,
                65, 60, 40, 100, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, "Open", "", "", null, 0, 0, 0, [], [], now)
            {
                AssetType = 41, PrimaryMarketVerified = true, BuyingPriceCeiling = 65,
                BuyingPriceClassification = UgcCategoryBuyingPricePolicy.Good,
                PriceIntegrityClassification = UgcPriceIntegrityPolicy.Passed
            };
            var snapshot = new UgcHunterMarketSnapshot([item], new("NEUTRAL", 1, 0, 0, ""), now)
            { PriceIntegrityPolicyVersion = 7 };
            var path = Path.Combine(folder, "ugc-hunter-snapshot.json");
            SafeJsonStore.SaveWithBackupAsync(path, snapshot).GetAwaiter().GetResult();

            using var client = new HttpClient(new NoNetwork());
            var logger = new AppLogger(Path.Combine(folder, "test.log"));
            var service = new UgcHunterService(client, new RobloxThumbnailService(client), logger, folder);
            using var index = new UgcHunterServiceFacade(service, logger, folder);
            var restored = index.LoadIndexAsync().GetAwaiter().GetResult();
            Require(restored is { IsIndexView: true } && restored.Items.Count == 1, "One saved row restored without network.");
            var indexed = restored!.Items.Single();
            var row = MainWindow.FromUgc(indexed, now);
            Require(indexed.IsSavedOnly && indexed.ObservedAtUtc == now && row.IsLastSeen &&
                !row.IsOpportunity && !indexed.IsLiveScannerEligible, "Even recently saved stock is last-seen until reverified.");
            Require(MainWindow.BuildRobloxListingUrl(row.Id, false) == "https://www.roblox.com/catalog/106965602704801",
                "Saved items open their official Roblox listing.");
            Require(MainWindow.BuildRobloxListingUrl(44, true) == "https://www.roblox.com/bundles/44" &&
                MainWindow.BuildRobloxListingUrl(-1, false) is null, "Bundle links use Roblox and invalid IDs cannot navigate.");
            Console.WriteLine("PASS UGC index: restored offline as last-seen with official Roblox links.");
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private static void TestUgcHunterRetryAfterDate()
    {
        var folder = Path.Combine(Path.GetTempPath(), "RPT-retry-date-wpf-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            var calls = 0;
            using var client = new HttpClient(new RetryDateHandler(() =>
            {
                calls++;
                if (calls == 1)
                {
                    var limited = new HttpResponseMessage(System.Net.HttpStatusCode.TooManyRequests);
                    limited.Headers.RetryAfter = new System.Net.Http.Headers.RetryConditionHeaderValue(
                        DateTimeOffset.UtcNow.AddSeconds(3));
                    return Task.FromResult(limited);
                }
                return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK));
            }));
            var logger = new AppLogger(Path.Combine(folder, "test.log"));
            var service = new UgcHunterService(client, new RobloxThumbnailService(client), logger, folder);
            var method = typeof(UgcHunterService).GetMethod(
                "SendSearchRequestWithRetryAsync", BindingFlags.Instance | BindingFlags.NonPublic)!;
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var task = (Task<HttpResponseMessage>)method.Invoke(service,
                new object[] { "https://example.test/retry", CancellationToken.None })!;
            using var response = task.GetAwaiter().GetResult();
            watch.Stop();
            Require(response.StatusCode == System.Net.HttpStatusCode.OK && calls == 2,
                "The retry reused the HTTP-date Retry-After value.");
            Require(watch.Elapsed >= TimeSpan.FromSeconds(2),
                "UGC Hunter waits for the HTTP-date delay instead of the numeric fallback.");
            Console.WriteLine("PASS UGC Hunter retry: HTTP-date Retry-After controls the retry delay.");
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private static void TestUgcScanWaitReason()
    {
        var now = new DateTimeOffset(2026, 12, 18, 13, 0, 0, TimeSpan.Zero);
        var schedule = new UgcContinuousScanSchedule();
        Require(MainWindow.UgcScanWaitReason(schedule, now) is null, "A fresh scan schedule can start.");
        Require(schedule.TryBegin(now), "The first scan can start.");
        var running = MainWindow.UgcScanWaitReason(schedule, now.AddSeconds(5));
        Require(running is not null && running.Contains("already running", StringComparison.Ordinal),
            "A running scan explains why Refresh cannot start another scan.");
        schedule.Finish(now.AddSeconds(20), UgcContinuousScanSchedule.Outcome.Complete);
        var waiting = MainWindow.UgcScanWaitReason(schedule, now.AddSeconds(21));
        Require(waiting is not null && waiting.Contains("Next UGC scan at", StringComparison.Ordinal) &&
            waiting.Contains("Roblox request limits", StringComparison.Ordinal),
            "A waiting refresh shows the next scan time and the rate-limit reason.");
        Require(MainWindow.UgcScanWaitReason(schedule, now.AddMinutes(1)) is null,
            "A due scan is allowed to start.");
        schedule.Stop();
        Require(MainWindow.UgcScanWaitReason(schedule, now.AddMinutes(2)) == "UGC scanning is stopped.",
            "A stopped scanner explains why Refresh does nothing.");
        Console.WriteLine("PASS UGC refresh button: early clicks explain running, waiting and stopped scans.");
    }

    private static void TestUgcSlowSalesItem()
    {
        var now = DateTimeOffset.UtcNow;
        UgcHunterItem Item(long stock, bool hasSales, double sales7, double? sales30, int days) =>
            new UgcHunterItem(9001, "Slow fixture", "Creator", 2, "Hair", null,
                65, 1000 - stock, stock, 1000, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, "Open", "", "", null,
                0, 0, 0, [], [], now)
            {
                AssetType = 41, PrimaryMarketVerified = true, BuyingPriceCeiling = 65,
                BuyingPriceClassification = UgcCategoryBuyingPricePolicy.Good,
                PriceIntegrityClassification = UgcPriceIntegrityPolicy.Passed,
                HasRecentResaleVolume = hasSales, SalesLast7d = sales7,
                SalesLast30d = sales30 ?? 0, VerifiedCompletedResales30d = sales30,
                ResaleVolumeEvidenceDays = days,
                ResaleEvidenceAtUtc = hasSales ? now : null
            };
        Require(!Item(501, true, 35, 150, 30).PassesSlowSalesFilter, "501 stock at 5/day is hidden.");
        Require(Item(500, true, 35, 150, 30).PassesSlowSalesFilter, "500 stock keeps 5/day visible.");
        Require(Item(501, false, 0, null, 0).PassesSlowSalesFilter, "Missing sales evidence stays visible.");

        var folder = Path.Combine(Path.GetTempPath(), "RPT-slow-sales-wpf-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            using var client = new HttpClient(new NoNetwork());
            var logger = new AppLogger(Path.Combine(folder, "test.log"));
            var service = new UgcHunterService(client, new RobloxThumbnailService(client), logger, folder);
            var prior = Item(501, true, 35, 150, 30);
            service.SeedResaleEvidence([prior]);
            var carried = service.ApplyCachedResaleEvidence(Item(501, false, 0, null, 0), now.AddMinutes(5));
            Require(carried.HasRecentResaleVolume && carried.VerifiedCompletedResales30d == 150 &&
                !carried.PassesSlowSalesFilter, "Recent resale evidence survives a stock-only scan.");
            var expired = service.ApplyCachedResaleEvidence(Item(501, false, 0, null, 0), now.AddMinutes(31));
            Require(!expired.HasRecentResaleVolume && expired.PassesSlowSalesFilter,
                "Expired resale evidence is not reused.");
        }
        finally { Directory.Delete(folder, recursive: true); }
        Console.WriteLine("PASS UGC slow sales: 501/500 stock boundary, missing data visibility and evidence carry-forward.");
    }

    private static void TestDisposeDuringInitialize()
    {
        var folder = Path.Combine(Path.GetTempPath(), "RPT-dispose-wpf-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            using var client = new HttpClient(new NoNetwork());
            var logger = new AppLogger(Path.Combine(folder, "test.log"));
            var service = new UgcHunterService(client, new RobloxThumbnailService(client), logger, folder);
            var facade = new UgcHunterServiceFacade(service, logger, folder);
            var gate = (SemaphoreSlim)typeof(UgcHunterServiceFacade)
                .GetField("_initializeGate", BindingFlags.Instance | BindingFlags.NonPublic)!
                .GetValue(facade)!;
            gate.Wait();
            var initTask = facade.InitializeAsync();
            Thread.Sleep(50);
            Require(!initTask.IsCompleted, "Initialization is waiting on the occupied gate.");
            facade.Dispose();
            gate.Release();
            initTask.GetAwaiter().GetResult();
            facade.Dispose();
            var threw = false;
            try { facade.LoadIndexAsync().GetAwaiter().GetResult(); }
            catch (ObjectDisposedException) { threw = true; }
            Require(threw, "A disposed facade rejects new work.");
            Console.WriteLine("PASS UGC facade dispose: an in-flight initialization finishes safely and later calls are rejected.");
        }
        finally { Directory.Delete(folder, recursive: true); }
    }

    private sealed class RetryDateHandler : HttpMessageHandler
    {
        private readonly Func<Task<HttpResponseMessage>> _handler;

        public RetryDateHandler(Func<Task<HttpResponseMessage>> handler) => _handler = handler;

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken) => _handler();
    }

    private sealed class NoNetwork : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            throw new InvalidOperationException("Index restoration must not request Roblox.");
    }

    private static void FlushLayout() =>
        Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child)) yield return descendant;
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
