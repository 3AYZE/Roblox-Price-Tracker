using System.Windows;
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
