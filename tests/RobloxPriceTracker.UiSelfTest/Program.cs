using System.Windows;
using System.IO;
using System.Net.Http;
using RobloxPriceTracker.Infrastructure;
using System.Windows.Controls;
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
