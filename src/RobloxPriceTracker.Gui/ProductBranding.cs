using System.Reflection;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace RobloxPriceTracker.Gui;

internal static class ProductBrandingBootstrap
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        EventManager.RegisterClassHandler(
            typeof(MainWindow),
            FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnLoaded));
    }

    private static void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is not MainWindow window) return;

        // Run after the legacy/clean-UI loaded handlers so old labels cannot overwrite the
        // public product name or version text.
        window.Dispatcher.BeginInvoke(
            DispatcherPriority.ContextIdle,
            new Action(window.ApplyProductBranding));
    }
}

internal static class TrackerVersionLabel
{
    public static string Format(Version version) =>
        version.Build > 0 && (version.Major != 1 || version.Minor != 6)
            ? version.ToString(3)
            : version.ToString(2);
}

public partial class MainWindow
{
    internal void ApplyProductBranding()
    {
        Title = "Roblox Price Tracker";

        var version = TrackerVersionLabel.Format(Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 0));
        foreach (var text in FindVisualChildren<TextBlock>(this))
        {
            if (string.Equals(text.Text, "RPT TERMINAL", StringComparison.OrdinalIgnoreCase))
            {
                text.Text = "ROBLOX PRICE TRACKER";
                text.FontSize = 9.8;
                continue;
            }

            if (string.Equals(text.Text, "ROBLOX RESALE MONITOR", StringComparison.OrdinalIgnoreCase))
            {
                text.Text = "LIMITED MARKET TERMINAL";
                continue;
            }

            if (text.Text.TrimStart().StartsWith("v0.", StringComparison.OrdinalIgnoreCase) &&
                text.Text.Contains("3AYZE", StringComparison.OrdinalIgnoreCase))
            {
                text.Text = $"v{version} · 3AYZE";
            }
        }
    }
}
