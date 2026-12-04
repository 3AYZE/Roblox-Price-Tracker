namespace RobloxPriceTracker.Infrastructure;

public static class TrackerWorkspacePolicy
{
    public const string HomePage = "UgcDrops";
    public const string MyItemsPage = "Watchlist";
    public const string SettingsPage = "Settings";
    public const string SavedSimulationsPage = "Portfolio";

    // Older entry points must not open retired screens or leave a blank panel.
    public static string Normalize(string page) => page switch
    {
        HomePage or MyItemsPage or SettingsPage or SavedSimulationsPage => page,
        "Alerts" or "Analyzer" or "Reports" => MyItemsPage,
        _ => HomePage
    };
}
