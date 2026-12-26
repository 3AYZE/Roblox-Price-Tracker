using RobloxPriceTracker.Core;

namespace RobloxPriceTracker.Gui;

/// <summary>
/// Display-only union of distinct marketplace product kinds. Asset and bundle IDs
/// must never be sent into the same analyzer, tracker, or paper-trading pipeline.
/// </summary>
public sealed class LiveDropRow : INotifyPropertyChanged
{
    private string? _thumbnailUrl;
    public event PropertyChangedEventHandler? PropertyChanged;
    public string? ThumbnailUrl
    {
        get => _thumbnailUrl;
        set
        {
            if (string.Equals(_thumbnailUrl, value, StringComparison.Ordinal)) return;
            _thumbnailUrl = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ThumbnailUrl)));
        }
    }
    public long Id { get; init; }
    public string Name { get; init; } = "";
    public string Creator { get; init; } = "";
    public string Kind { get; init; } = "";
    public string Category { get; init; } = "";
    public string OriginalPrice { get; init; } = "—";
    public string CatalogQuote { get; init; } = "—";
    public string PriceDisplay { get; init; } = "—";
    public int? QuotedPrice { get; init; }
    public bool PrimaryVerified { get; init; }
    public string ResaleAsk { get; init; } = "—";
    public string Score { get; init; } = "—";
    public string Rap => Official?.RapText ?? "—";
    public string Sales7d => Official?.Sales7dText ?? "—";
    public long? OriginalUnitsLeft =>
        Ugc is { PrimaryMarketVerified: true } ? Ugc.UnitsAvailable :
        Bundle is { PrimaryMarketVerified: true } ? Bundle.OriginalUnitsAvailable : null;
    public string StockLeft => OriginalUnitsLeft is > 0
        ? Ugc?.TotalSupply is > 0
            ? $"{OriginalUnitsLeft:N0}/{Ugc.TotalSupply:N0}" + (IsLastSeen ? " last seen" : " left")
            : $"{OriginalUnitsLeft:N0}" + (IsLastSeen ? " last seen" : " left")
        : "—";
    public double RemainingStockRatio => Ugc?.TotalSupply is > 0 && OriginalUnitsLeft is > 0
        ? (double)OriginalUnitsLeft.Value / Ugc.TotalSupply.Value : double.MaxValue;
    public long SortStockLow => OriginalUnitsLeft is > 0 ? OriginalUnitsLeft.Value : long.MaxValue;
    // Both keys sort ascending so unknown stock stays at the end in either direction.
    public long SortStockHigh => OriginalUnitsLeft is > 0 ? -OriginalUnitsLeft.Value : long.MaxValue;
    public long SortPriceLow => PriceNumber is > 0 ? PriceNumber.Value : long.MaxValue;
    public long SortPriceHigh => PriceNumber is > 0 ? -PriceNumber.Value : long.MaxValue;
    public double SortRapLow => Official?.Rap is > 0 ? Official.Rap.Value : double.MaxValue;
    public double SortRapHigh => Official?.Rap is > 0 ? -Official.Rap.Value : double.MaxValue;
    public double SortSalesLow => Official is { HasRecentSalesCoverage: true } ? Official.Sales7d : double.MaxValue;
    public double SortSalesHigh => Official is { HasRecentSalesCoverage: true } ? -Official.Sales7d : double.MaxValue;
    public DateTimeOffset? StockVerifiedAt => Ugc is { PrimaryMarketVerified: true } ? Ugc.ObservedAtUtc :
        Bundle is { PrimaryMarketVerified: true } ? Bundle.VerifiedAtUtc : null;
    public bool HasUrgentStock => !IsLastSeen && OriginalUnitsLeft is > 0 and <= 10;
    public string StockFreshness => StockVerifiedAt is { } at
        ? (IsLastSeen ? "Last seen " : "Verified ") + at.ToLocalTime().ToString("MMM d, h:mm:ss tt")
        : "Stock not verified";
    private long? PriceNumber => Official?.FloorPrice ?? QuotedPrice;
    public string Status { get; init; } = "RESEARCH";
    public string Evidence { get; init; } = "";
    public string Explanation { get; init; } = "";
    public string RobloxUrl { get; init; } = "";
    public bool IsLastSeen { get; init; }
    public bool IsOpportunity { get; init; }
    public bool IsEmote { get; init; }
    public bool IsVerifiedSpecialMaterial { get; init; }
    public int ScoreRank { get; init; }
    public int OpportunityRank => IsOpportunity ? 1 : 0;
    public bool IsAffordableListing => Ugc is { } item &&
        UgcCategoryBuyingPricePolicy.IsLiveScannerListing(item.BuyingPriceClassification,
            item.Price, item.BuyingPriceCeiling, item.IsExcludedPriceDistortion,
            item.EarlierLowerVerifiedOriginalPrice, item.AssetType, item.MaterialClass);
    public long AffordableStockOrder => UgcCategoryBuyingPricePolicy.AffordableStockOrder(
        IsAffordableListing, OriginalUnitsLeft);
    public UgcHunterItem? Ugc { get; init; }
    public OfficialLimitedRow? Official { get; init; }
    public RobloxAnimationBundleOffer? Bundle { get; init; }
    public string Identity => Bundle is null ? $"Asset {Id}" : $"Bundle {Id}";
    public bool IsBundle => Bundle is not null;
}

public partial class MainWindow
{
    private readonly ObservableCollection<LiveDropRow> _liveDropRows = new();
    private readonly List<RobloxAnimationBundleOffer> _liveBundles = new();
    private readonly Dictionary<long, string> _liveBundleImages = new();
    private ICollectionView? _liveDropView;
    private Grid? _liveDropPage;
    private DataGrid? _liveDropGrid;
    private ComboBox? _liveDropSort;
    private ComboBox? _ugcMaximumPrice;
    private ComboBox? _ugcStockFilter;
    private CheckBox? _ugcShowEarlier;
    private Image? _liveDropPreviewImage;
    private TextBlock? _liveDropPreviewPlaceholder;
    private ComboBox? _liveDropTypeFilter;
    private TextBox? _liveDropSearch;
    private Button? _ugcCheckLink;
    private ComboBox? _ugcCategoryMultiplier;
    private UgcDirectCheck? _lastUgcDirectCheck;
    private UgcHunterItem? _lastUgcDirectCandidate;
    private long _lastRequestedUgcAsset;
    private DateTimeOffset _lastUgcLinkRequestedAt;
    private CheckBox? _liveDropOnlyOpportunities;
    private TextBlock? _liveDropStatus;
    private TextBlock? _liveDropCount;
    private TextBlock? _ugcCheckFeedback;
    private TextBlock? _liveDropInspectorTitle;
    private TextBlock? _liveDropInspectorMeta;
    private TextBlock? _liveDropInspectorPrices;
    private TextBlock? _liveDropInspectorEvidence;
    private Button? _liveDropOpenButton;
    private Button? _liveDropTrackButton;
    private RobloxAnimationBundleResearchService? _liveBundleResearch;
    private DateTimeOffset? _liveBundleScanUtc;
    private DispatcherTimer? _liveDropTimer;
    private bool _liveDropBusy;
    private bool _liveDropRebuildQueued;
    private bool _liveDropSwitchPending;
    private string _liveDropScope = "UGC";
    private bool _liveDropScopeInitialized;
    private bool _restoringLiveDropFilters;
    private sealed record LiveDropFilters(string Search, int Category, int Sort, bool Opportunities, bool ShowEarlier,
        int MaximumPrice = 0, int MaximumStock = 0, double[]? ColumnWidths = null);
    private UgcScanActivity? _lastLiveDropActivity;
    private bool _lastLiveDropRateLimited;
    private TextBlock? _liveDropActivityText;
    private Button? _liveDropDetailsToggle;
    private Button? _liveDropRecheckButton;
    private ColumnDefinition? _liveDropDetailsColumn;
    private ColumnDefinition? _liveDropSplitterColumn;
    private FrameworkElement? _liveDropInspector;
    private GridSplitter? _liveDropSplitter;
    private bool _liveDropDetailsVisible = true;
    private double _liveDropDetailsWidth = 300;
    private DispatcherTimer? _liveDropPreferenceTimer;
    private bool _liveDropPreferencesReady;
    private bool _liveDropManualCheck;
    private static readonly string[] LiveDropBaseSorts =
        ["Best matches", "Lowest price", "Highest price", "Least stock", "Name A–Z", "Most stock", "Name Z–A"];
    private static readonly string[] LiveDropOfficialSorts =
        ["Best matches", "Lowest price", "Highest price", "Lowest RAP", "Name A–Z", "Highest RAP", "Name Z–A", "Fewest sales", "Most sales"];
    private readonly Dictionary<string, LiveDropFilters> _liveDropFilters = new();
    private string? _liveBundleScanError;

    private void ConfigureLiveDropUi()
    {
        if (DashboardPage.Parent is not Grid host) return;
        _liveBundleResearch = new RobloxAnimationBundleResearchService(_services.HttpClient, _services.Logger);
        var prefs = _services.Settings.LiveDropUi;
        if (prefs?.Ugc is { } ugc) _liveDropFilters["UGC"] = FromSavedLiveDropFilters(ugc);
        if (prefs?.Official is { } official) _liveDropFilters["Official"] = FromSavedLiveDropFilters(official);
        _liveDropDetailsVisible = prefs?.DetailsVisible ?? true;
        _liveDropDetailsWidth = ValidLiveDropDimension(prefs?.DetailsWidth ?? 300, 240, 440, 300);
        _liveDropPage = BuildLiveDropPage();
        host.Children.Add(_liveDropPage);

        _liveDropView = CollectionViewSource.GetDefaultView(_liveDropRows);
        _liveDropView.Filter = FilterLiveDropRow;
        ApplyLiveDropSort();
        if (_liveDropGrid is not null) _liveDropGrid.ItemsSource = _liveDropView;
        SetLiveDropScope("UGC");
        ApplyLiveDropDetailsVisibility();
        _liveDropPreferencesReady = true;

        _hunterRows.CollectionChanged += (_, _) => QueueLiveDropRebuild();
        _officialRows.CollectionChanged += (_, _) => QueueLiveDropRebuild();

        // The app owns one UGC loop. The visible page and manual button
        // share its scan gate; visibility only affects other catalog sources.
        _liveDropTimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(15) };
        _liveDropTimer.Tick += async (_, _) => await RefreshContinuousUgcAsync();
        Activated += async (_, _) =>
        {
            if (_liveDropScope != "UGC" || _liveDropPage?.IsVisible != true ||
                WindowState == WindowState.Minimized) return;
            RebuildLiveDropRows();
            await RefreshLiveDropsAsync(force: false);
        };
    }

    private async Task RefreshContinuousUgcAsync()
    {
        await RefreshHunterAsync(silent: true);
        if (_ugcScanSchedule.IsStopped || _liveDropPage?.IsVisible != true ||
            WindowState == WindowState.Minimized) return;
        // Age visible stock in place and refresh the selected ancillary source.
        // Never queue another UGC pass simply because a timer tick arrived.
        RebuildLiveDropRows();
        if (!_liveDropBusy && (_liveDropScope == "Official" ||
            _liveDropTypeFilter?.SelectedItem?.ToString() == "Animation Packs"))
            await RefreshLiveDropsAsync(force: false);
    }

    private void SetLiveDropPageVisibility(string page)
    {
        if (_liveDropPage is not null)
        {
            _liveDropPage.Visibility = page is "UgcDrops" or "OfficialDrops"
                ? Visibility.Visible : Visibility.Collapsed;
            if (page == "UgcDrops") RebuildLiveDropRows();
        }
    }

    private void SetLiveDropScope(string scope)
    {
        if (scope is not ("UGC" or "Official")) return;
        if (_liveDropScopeInitialized && _liveDropScope == scope)
        {
            UpdateLiveDropVisibleRows();
            UpdateLiveDropScopeStatus();
            return;
        }
        if (_liveDropScopeInitialized) CaptureLiveDropFilters();
        _liveDropScopeInitialized = true;
        _restoringLiveDropFilters = true;
        _liveDropScope = scope;
        var saved = _liveDropFilters.TryGetValue(scope, out var previousFilters)
            ? previousFilters : new LiveDropFilters("", 0, 0, false, false);
        if (_liveDropOnlyOpportunities is not null)
            _liveDropOnlyOpportunities.IsChecked = saved.Opportunities;
        if (_liveDropSort is not null)
        {
            _liveDropSort.Items.Clear();
            foreach (var option in scope == "Official" ? LiveDropOfficialSorts : LiveDropBaseSorts)
                _liveDropSort.Items.Add(option);
            _liveDropSort.SelectedIndex = Math.Clamp(saved.Sort, 0, _liveDropSort.Items.Count - 1);
        }
        if (_ugcMaximumPrice is not null) _ugcMaximumPrice.SelectedIndex = Math.Clamp(saved.MaximumPrice, 0, 4);
        if (_ugcStockFilter is not null) _ugcStockFilter.SelectedIndex = Math.Clamp(saved.MaximumStock, 0, 3);
        if (_ugcShowEarlier is not null)
        {
            _ugcShowEarlier.Visibility = scope == "UGC" ? Visibility.Visible : Visibility.Collapsed;
            _ugcShowEarlier.IsChecked = saved.ShowEarlier;
        }
        if (_ugcMaximumPrice is not null)
            _ugcMaximumPrice.Visibility = scope == "UGC" ? Visibility.Visible : Visibility.Collapsed;
        if (_ugcCheckLink is not null)
            _ugcCheckLink.Visibility = scope == "UGC" ? Visibility.Visible : Visibility.Collapsed;
        if (_ugcCategoryMultiplier is not null)
            _ugcCategoryMultiplier.Visibility = scope == "UGC" ? Visibility.Visible : Visibility.Collapsed;
        if (_ugcStockFilter is not null)
            _ugcStockFilter.Visibility = scope == "UGC" ? Visibility.Visible : Visibility.Collapsed;

        if (_liveDropSearch is not null)
        {
            _liveDropSearch.Text = saved.Search;
            _liveDropSearch.ToolTip = scope == "Official"
                ? "Search Roblox-published Limited name or asset ID"
                : "Search UGC item or creator. Paste a Roblox listing link or ID and press Enter to check it.";
        }
        if (_liveDropTypeFilter is not null)
        {
            _liveDropTypeFilter.Items.Clear();
            var options = scope == "Official"
                ? new[] { "All Official", "Below RAP", "High liquidity", "Price drops" }
                : new[] { "All UGC", "Accessories", "Emotes", "Animation Packs", "Emissive / PBR" };
            foreach (var item in options) _liveDropTypeFilter.Items.Add(item);
            _liveDropTypeFilter.SelectedIndex = Math.Clamp(saved.Category, 0, options.Length - 1);
        }
        if (_liveDropGrid is not null)
        {
            _liveDropGrid.Columns.Clear();
            _liveDropGrid.Columns.Add(CreateLiveDropAssetColumn());
            if (scope == "Official")
            {
                _liveDropGrid.Columns.Add(LiveDropColumn("Resale floor", nameof(LiveDropRow.ResaleAsk), 1.1, nameof(LiveDropRow.SortPriceLow)));
                _liveDropGrid.Columns.Add(LiveDropColumn("RAP", nameof(LiveDropRow.Rap), 0.9, nameof(LiveDropRow.SortRapLow)));
                _liveDropGrid.Columns.Add(LiveDropColumn("7d sales", nameof(LiveDropRow.Sales7d), 0.85, nameof(LiveDropRow.SortSalesLow)));
            }
            else
            {
                _liveDropGrid.Columns.Add(LiveDropColumn("Price", nameof(LiveDropRow.OriginalPrice), 1.12, nameof(LiveDropRow.SortPriceLow)));
                _liveDropGrid.Columns.Add(CreateLiveDropStockColumn());
            }

            if (saved.ColumnWidths is { } widths)
                for (var i = 0; i < Math.Min(widths.Length, _liveDropGrid.Columns.Count); i++)
                    if (double.IsFinite(widths[i]) && widths[i] >= _liveDropGrid.Columns[i].MinWidth && widths[i] <= 1600)
                        _liveDropGrid.Columns[i].Width = new DataGridLength(widths[i]);
            _liveDropGrid.SelectedItem = null;
        }
        _restoringLiveDropFilters = false;
        ApplyLiveDropSort();
        UpdateLiveDropVisibleRows();
        if (_liveDropGrid is not null)
            _liveDropGrid.SelectedItem = _liveDropView?.Cast<object>().FirstOrDefault();
        UpdateLiveDropInspector();
        UpdateLiveDropScopeStatus();
    }

    private void UpdateLiveDropScopeStatus()
    {
        if (_liveDropStatus is null) return;
        UpdateLiveDropActivityText();
        if (_liveDropScope == "Official")
        {
            _liveDropStatus.Text = _officialLastRefreshUtc is { } last
                ? $"Roblox-published Limiteds · Updated {last.ToLocalTime():h:mm tt} · " +
                  $"{_officialRows.Count:N0} items · " +
                  $"RAP {_officialRows.Count(x => !x.IsStale && x.Rap is > 0):N0} · " +
                  $"7D {_officialRows.Count(x => !x.IsStale && x.HasRecentSalesCoverage):N0} verified" +
                  (_officialRows.Any(x => x.IsStale) ? $" · {_officialRows.Count(x => x.IsStale):N0} stale" : "")
                : "Roblox-published Limiteds · Refresh to load resale prices, RAP and sales";
        }
        else
        {
            var now = DateTimeOffset.UtcNow;
            var packs = _liveDropTypeFilter?.SelectedItem?.ToString() == "Animation Packs";
            if (packs)
            {
                var verifiedPacks = _liveBundles.Count(x => UgcActiveStockPolicy.IsActiveSnapshot(
                    x.PrimaryMarketVerified, x.OriginalUnitsAvailable, x.VerifiedOriginalPrice,
                    x.VerifiedAtUtc, now));
                _liveDropStatus.Text = !string.IsNullOrWhiteSpace(_liveBundleScanError)
                    ? $"Animation packs unavailable · {verifiedPacks:N0} still verified · retry later"
                    : _liveBundleScanUtc is { } bundleLast
                        ? $"Verified animation packs: {verifiedPacks:N0} · Last scan {bundleLast.ToLocalTime():h:mm tt}"
                        : "Animation packs · Refresh to verify original stock";
                return;
            }

            _liveDropStatus.Text = _hunterRefreshInProgress
                ? "Checking creator stock…"
                : _hunterLastRefreshUtc is { } last
                    ? $"Last scan {last.ToLocalTime():h:mm tt}" +
                      (_hunterRefreshFailed ? " · Refresh failed; retrying" :
                       _hunterScanPartial ? " · Partial scan" : "")
                    : _hunterRefreshFailed ? "Scan unavailable · Retrying automatically"
                    : "Waiting for first scan";
        }
    }

    private Grid BuildLiveDropPage()
    {
        var root = new Grid
        {
            Visibility = Visibility.Collapsed,
            Margin = new Thickness(17, 13, 17, 16),
            Background = Brushes.Transparent
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

        _liveDropStatus = new TextBlock
        {
            Text = "Waiting for first scan",
            Foreground = TerminalMuted,
            FontSize = 10,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8)
        };
        var scanHeader = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        _liveDropStatus.FontSize = 12;
        _liveDropStatus.Margin = new Thickness(0, 0, 0, 3);
        scanHeader.Children.Add(_liveDropStatus);
        _liveDropActivityText = new TextBlock { Foreground = TerminalMuted, FontSize = 11,
            TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 3) };
        scanHeader.Children.Add(_liveDropActivityText);
        root.Children.Add(scanHeader);

        var toolbar = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 0, 0, 12),
            VerticalAlignment = VerticalAlignment.Center
        };
        Grid.SetRow(toolbar, 1);
        root.Children.Add(toolbar);

        _liveDropSearch = new TextBox
        {
            Width = 244,
            Height = 34,
            VerticalContentAlignment = VerticalAlignment.Center,
            ToolTip = "Search item name or creator, or paste a Roblox catalog link to check"
        };
        _liveDropSearch.TextChanged += (_, _) => UpdateLiveDropVisibleRows();
        System.Windows.Automation.AutomationProperties.SetName(_liveDropSearch, "Search items or Roblox link");
        toolbar.Children.Add(_liveDropSearch);
        _ugcCheckLink = new Button
        {
            Content = "Check link",
            Style = (Style)FindResource("SecondaryButtonStyle"),
            ToolTip = "Paste a Roblox catalog link or asset ID in Search, then click here or press Enter",
            IsEnabled = false,
            Margin = new Thickness(5, 0, 0, 0),
            Padding = new Thickness(8, 5, 8, 5)
        };
        _ugcCheckLink.Click += async (_, _) => await CheckUgcLinkAsync();
        _liveDropSearch.KeyDown += async (_, e) =>
        {
            if (e.Key != System.Windows.Input.Key.Enter || _ugcCheckLink?.IsEnabled != true) return;
            e.Handled = true;
            await CheckUgcLinkAsync();
        };
        toolbar.Children.Add(_ugcCheckLink);

        // Keep scanning controls simple. Advanced category/price/stock filters
        // expand only when requested, instead of filling the toolbar.
        var filters = new Expander
        {
            Header = "Filters",
            IsExpanded = false,
            Foreground = TerminalText,
            Background = TerminalPanel,
            BorderBrush = TerminalBorder,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(8, 3, 8, 3),
            Margin = new Thickness(8, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Top
        };
        var filterPanel = new WrapPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 8, 0, 3)
        };
        filters.Content = filterPanel;
        toolbar.Children.Add(filters);

        _liveDropTypeFilter = new ComboBox
        {
            Width = 172,
            Height = 30,
            Margin = new Thickness(8, 0, 0, 0),
            SelectedIndex = 0
        };
        // Source-specific options are set by SetLiveDropScope. Official and UGC
        // products must never appear in the same result list.
        _liveDropTypeFilter.SelectionChanged += async (_, _) =>
        {
            if (_restoringLiveDropFilters) return;
            QueueLiveDropPreferenceSave();
            UpdateLiveDropVisibleRows();
            UpdateLiveDropScopeStatus();
            if (_liveDropScope == "UGC" && _liveDropPage?.IsVisible == true)
                await RefreshLiveDropsAsync(force: false);
        };
        filterPanel.Children.Add(_liveDropTypeFilter);
        _liveDropSort = new ComboBox
        {
            Width = 138, Height = 30,
            Margin = new Thickness(8, 0, 0, 0),
            ToolTip = "Price uses verified creator price or Official resale ask. Stock uses remaining original units, not percentage."
        };
        foreach (var option in LiveDropBaseSorts)
            _liveDropSort.Items.Add(option);
        _liveDropSort.SelectedIndex = 0;
        _liveDropSort.SelectionChanged += (_, _) => ApplyLiveDropSort();
        filterPanel.Children.Add(_liveDropSort);
        _ugcMaximumPrice = new ComboBox
        {
            Width = 140, Height = 30,
            Margin = new Thickness(8, 0, 0, 0),
            ToolTip = "Maximum verified creator price. Category limits and historical price protection always apply."
        };
        foreach (var option in new[]
        {
            "≤ 500 R$", "≤ 1,000 R$", "≤ 2,500 R$",
            "≤ 5,000 R$", "Any verified price"
        })
            _ugcMaximumPrice.Items.Add(option);
        _ugcMaximumPrice.SelectedIndex = 0;
        _ugcMaximumPrice.SelectionChanged += (_, _) => { QueueLiveDropPreferenceSave(); UpdateLiveDropVisibleRows(); };
        filterPanel.Children.Add(_ugcMaximumPrice);

        _ugcStockFilter = new ComboBox
        {
            Width = 123, Height = 30,
            Margin = new Thickness(8, 0, 0, 0),
            ToolTip = "Remaining ORIGINAL creator units only; not resellers"
        };
        foreach (var option in new[] { "All in stock", "≤ 10 left", "≤ 50 left", "≤ 100 left" })
            _ugcStockFilter.Items.Add(option);
        _ugcStockFilter.SelectedIndex = 0;
        _ugcStockFilter.SelectionChanged += (_, _) => { QueueLiveDropPreferenceSave(); UpdateLiveDropVisibleRows(); };
        filterPanel.Children.Add(_ugcStockFilter);

        _ugcShowEarlier = new CheckBox
        {
            Content = "Include under 50% sold",
            IsChecked = false,
            Foreground = TerminalText,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
            ToolTip = "Show more affordable listings with verified creator stock. Price, age, and anti-repricing rules still apply."
        };
        _ugcShowEarlier.Checked += (_, _) => { QueueLiveDropPreferenceSave(); UpdateLiveDropVisibleRows(); };
        _ugcShowEarlier.Unchecked += (_, _) => { QueueLiveDropPreferenceSave(); UpdateLiveDropVisibleRows(); };
        filterPanel.Children.Add(_ugcShowEarlier);

        _ugcCategoryMultiplier = new ComboBox
        {
            Width = 166, Height = 30, Margin = new Thickness(8, 0, 0, 0),
            ToolTip = "Spend more of the same six search pages on individual categories. Does not raise the search or verification budget or change the buying rules."
        };
        System.Windows.Automation.AutomationProperties.SetName(_ugcCategoryMultiplier, "Category search multiplier");
        foreach (var option in new[] { "Category search ×1", "Category search ×1.5", "Category search ×2" })
            _ugcCategoryMultiplier.Items.Add(option);
        var categorySlots = UgcDiscoverySelectionPolicy.CategorySlots(_services.Settings.UgcCategorySearchSlots);
        _services.UgcHunterService.SetCategorySearchSlots(categorySlots);
        _ugcCategoryMultiplier.SelectedIndex = categorySlots - 2;
        _ugcCategoryMultiplier.SelectionChanged += async (_, _) =>
        {
            if (_ugcCategoryMultiplier.SelectedIndex is < 0 or > 2) return;
            var slots = 2 + _ugcCategoryMultiplier.SelectedIndex;
            _services.Settings.UgcCategorySearchSlots = slots;
            _services.UgcHunterService.SetCategorySearchSlots(slots);
            try { await _services.SettingsStore.SaveAsync(_services.Settings); }
            catch (Exception ex) { _services.Logger.Error($"Unable to save UGC category search choice: {ex.Message}"); }
        };
        filterPanel.Children.Add(_ugcCategoryMultiplier);




        _liveDropOnlyOpportunities = new CheckBox
        {
            Content = "Opportunities only",
            IsChecked = false,
            Foreground = TerminalText,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0),
            ToolTip = "Requires independent investment evidence. Research-only bundles are excluded."
        };
        _liveDropOnlyOpportunities.Checked += (_, _) => { QueueLiveDropPreferenceSave(); UpdateLiveDropVisibleRows(); };
        _liveDropOnlyOpportunities.Unchecked += (_, _) => { QueueLiveDropPreferenceSave(); UpdateLiveDropVisibleRows(); };
        filterPanel.Children.Add(_liveDropOnlyOpportunities);

        var refresh = new Button
        {
            Content = "Refresh",
            Style = (Style)FindResource("SecondaryButtonStyle"),
            Margin = new Thickness(12, 0, 0, 0),
            Padding = new Thickness(12, 5, 12, 5)
        };
        refresh.Click += async (_, _) => await RefreshLiveDropsFromButtonAsync();
        toolbar.Children.Add(refresh);

        _liveDropCount = new TextBlock
        {
            Text = "0 items",
            Foreground = TerminalMuted,
            FontSize = 10,
            TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(12, 0, 0, 0)
        };
        toolbar.Children.Add(_liveDropCount);
        _liveDropDetailsToggle = new Button
        {
            Content = "Hide details", Style = (Style)FindResource("SecondaryButtonStyle"),
            Margin = new Thickness(8, 0, 0, 0), Padding = new Thickness(10, 5, 10, 5)
        };
        _liveDropDetailsToggle.Click += (_, _) =>
        {
            if (_liveDropDetailsVisible && _liveDropDetailsColumn is not null)
                _liveDropDetailsWidth = ValidLiveDropDimension(_liveDropDetailsColumn.ActualWidth, 240, 440, 300);
            _liveDropDetailsVisible = !_liveDropDetailsVisible;
            ApplyLiveDropDetailsVisibility();
            QueueLiveDropPreferenceSave();
        };
        toolbar.Children.Add(_liveDropDetailsToggle);

        _ugcCheckFeedback = new TextBlock
        {
            Foreground = TerminalText, FontSize = 11, TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 0, 8), Visibility = Visibility.Collapsed
        };
        Grid.SetRow(_ugcCheckFeedback, 2);
        root.Children.Add(_ugcCheckFeedback);

        var body = new Grid();
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        _liveDropSplitterColumn = new ColumnDefinition { Width = new GridLength(8) };
        _liveDropDetailsColumn = new ColumnDefinition { Width = new GridLength(_liveDropDetailsWidth), MinWidth = 240, MaxWidth = 440 };
        body.ColumnDefinitions.Add(_liveDropSplitterColumn);
        body.ColumnDefinitions.Add(_liveDropDetailsColumn);
        _liveDropSplitter = new GridSplitter { Width = 8, HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch, Background = Brushes.Transparent,
            ResizeDirection = GridResizeDirection.Columns, ResizeBehavior = GridResizeBehavior.PreviousAndNext };
        Grid.SetColumn(_liveDropSplitter, 1);
        body.Children.Add(_liveDropSplitter);
        _liveDropSplitter.DragCompleted += (_, _) =>
        {
            _liveDropDetailsWidth = ValidLiveDropDimension(_liveDropDetailsColumn.ActualWidth, 240, 440, 300);
            QueueLiveDropPreferenceSave();
        };
        Grid.SetRow(body, 3);
        root.Children.Add(body);

        var tableBorder = MakePanel();
        body.Children.Add(tableBorder);
        _liveDropGrid = CreateLiveDropGrid();
        // Columns are configured separately for each market by SetLiveDropScope.
        _liveDropGrid.SelectionChanged += (_, _) => UpdateLiveDropInspector();
        _liveDropGrid.MouseDoubleClick += (_, e) =>
        {
            if (e.ChangedButton != MouseButton.Left ||
                GetLiveDropItemClickTarget(_liveDropGrid, e.OriginalSource as DependencyObject) is not { } row)
                return;
            e.Handled = true;
            OpenLiveDropOnRoblox(row);
        };
        _liveDropGrid.Sorting += (_, e) =>
        {
            var option = LiveDropHeaderSortOption(e.Column.SortMemberPath,
                e.Column.SortDirection == ListSortDirection.Ascending);
            if (option is null) { e.Handled = true; return; }
            e.Handled = true;
            // Keep the dropdown and column arrow in sync across refreshes and tab changes.
            if (_liveDropSort is not null && !Equals(_liveDropSort.SelectedItem, option))
                _liveDropSort.SelectedItem = option;
            else
                ApplyLiveDropSort();
        };
        tableBorder.Child = _liveDropGrid;
        _liveDropGrid.ContextMenu = BuildLiveDropContextMenu(_liveDropGrid);

        var inspector = MakePanel();
        _liveDropInspector = inspector;
        Grid.SetColumn(inspector, 2);
        body.Children.Add(inspector);
        var scroll = new ScrollViewer
        {
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        inspector.Child = scroll;
        var details = new StackPanel { Margin = new Thickness(15) };
        scroll.Content = details;
        details.Children.Add(new TextBlock
        {
            Text = "Item details",
            Foreground = TerminalMuted,
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Margin = new Thickness(0, 0, 0, 10)
        });
        var imageFrame = new Border
        {
            Width = 156, Height = 156,
            Background = TerminalPanel,
            BorderBrush = TerminalBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            HorizontalAlignment = HorizontalAlignment.Left,
            Margin = new Thickness(0, 4, 0, 12),
            ClipToBounds = true
        };
        var imageLayer = new Grid();
        _liveDropPreviewPlaceholder = new TextBlock
        {
            Text = "NO IMAGE",
            FontSize = 10,
            Foreground = TerminalMuted,
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center
        };
        imageLayer.Children.Add(_liveDropPreviewPlaceholder);
        _liveDropPreviewImage = new Image { Stretch = Stretch.Uniform };
        _liveDropPreviewImage.SetBinding(Image.SourceProperty,
            new Binding("SelectedItem.ThumbnailUrl") { Source = _liveDropGrid });
        imageLayer.Children.Add(_liveDropPreviewImage);
        imageFrame.Child = imageLayer;
        details.Children.Add(imageFrame);

        _liveDropInspectorTitle = LiveDropDetail(details, 15, true);
        _liveDropInspectorTitle.Text = "Select an item";
        _liveDropInspectorMeta = LiveDropDetail(details, 12);
        _liveDropInspectorPrices = LiveDropDetail(details, 13);
        _liveDropInspectorEvidence = LiveDropDetail(details, 12);
        _liveDropRecheckButton = new Button
        {
            Content = "Recheck stock", Style = (Style)FindResource("SecondaryButtonStyle"),
            IsEnabled = false, Margin = new Thickness(0, 12, 0, 0)
        };
        _liveDropRecheckButton.Click += async (_, _) =>
        {
            if (_liveDropGrid?.SelectedItem is LiveDropRow { Ugc: not null } row)
                await RequestLiveDropStockCheckAsync(row.Id, fromLink: false);
        };
        details.Children.Add(_liveDropRecheckButton);

        _liveDropOpenButton = new Button
        {
            Content = "Open on Roblox",
            Style = (Style)FindResource("SecondaryButtonStyle"),
            IsEnabled = false,
            Margin = new Thickness(0, 16, 0, 0)
        };
        _liveDropOpenButton.Click += (_, _) => OpenLiveDropOnRoblox();
        details.Children.Add(_liveDropOpenButton);

        _liveDropTrackButton = new Button
        {
            Content = "Track resale price",
            ToolTip = "Set a resale price alert in My Items.",
            Style = (Style)FindResource("SecondaryButtonStyle"),
            IsEnabled = false,
            Margin = new Thickness(0, 8, 0, 0)
        };
        _liveDropTrackButton.Click += async (_, _) =>
        {
            if (_liveDropGrid?.SelectedItem is LiveDropRow { IsBundle: false } row)
                await TrackAssetAsync(row.Id.ToString(CultureInfo.InvariantCulture));
        };
        details.Children.Add(_liveDropTrackButton);

        return root;
    }

    private static DataGridTemplateColumn CreateLiveDropAssetColumn()
    {
        var root = new FrameworkElementFactory(typeof(StackPanel));
        root.SetValue(StackPanel.OrientationProperty, Orientation.Horizontal);
        root.SetValue(FrameworkElement.MarginProperty, new Thickness(3, 2, 3, 2));

        var frame = new FrameworkElementFactory(typeof(Border));
        frame.SetValue(FrameworkElement.WidthProperty, 42d);
        frame.SetValue(FrameworkElement.HeightProperty, 42d);
        frame.SetValue(Border.BorderBrushProperty, TerminalBorder);
        frame.SetValue(Border.BorderThicknessProperty, new Thickness(1));
        frame.SetValue(Border.BackgroundProperty, TerminalPanel);
        frame.SetValue(Border.CornerRadiusProperty, new CornerRadius(5));

        var image = new FrameworkElementFactory(typeof(Image));
        image.SetValue(FrameworkElement.WidthProperty, 40d);
        image.SetValue(FrameworkElement.HeightProperty, 40d);
        image.SetValue(Image.StretchProperty, Stretch.Uniform);
        image.SetBinding(Image.SourceProperty, new Binding(nameof(LiveDropRow.ThumbnailUrl)));
        frame.AppendChild(image);
        root.AppendChild(frame);

        var identity = new FrameworkElementFactory(typeof(StackPanel));
        identity.SetValue(FrameworkElement.MarginProperty, new Thickness(10, 0, 0, 0));
        identity.SetValue(FrameworkElement.VerticalAlignmentProperty, VerticalAlignment.Center);

        var name = new FrameworkElementFactory(typeof(TextBlock));
        name.SetBinding(TextBlock.TextProperty, new Binding(nameof(LiveDropRow.Name)));
        name.SetValue(TextBlock.ForegroundProperty, TerminalText);
        name.SetValue(TextBlock.FontWeightProperty, FontWeights.SemiBold);
        name.SetValue(TextBlock.FontSizeProperty, 12d);
        name.SetValue(TextBlock.TextTrimmingProperty, TextTrimming.CharacterEllipsis);
        name.SetValue(FrameworkElement.MaxWidthProperty, 240d);
        identity.AppendChild(name);

        var subtitle = new FrameworkElementFactory(typeof(TextBlock));
        subtitle.SetBinding(TextBlock.TextProperty, new Binding(nameof(LiveDropRow.Category)));
        subtitle.SetValue(TextBlock.ForegroundProperty, TerminalMuted);
        subtitle.SetValue(TextBlock.FontSizeProperty, 11d);
        subtitle.SetValue(FrameworkElement.MarginProperty, new Thickness(0, 4, 0, 0));
        identity.AppendChild(subtitle);
        root.AppendChild(identity);

        return new DataGridTemplateColumn
        {
            Header = "Item",
            SortMemberPath = nameof(LiveDropRow.Name),
            CanUserSort = true,
            CellTemplate = new DataTemplate { VisualTree = root },
            Width = new DataGridLength(2.5, DataGridLengthUnitType.Star),
            MinWidth = 195
        };
    }

    public static DataGrid CreateLiveDropGrid()
    {
        var grid = new DataGrid
        {
            AutoGenerateColumns = false,
            IsReadOnly = true,
            EnableRowVirtualization = true,
            RowHeight = 54,
            FontSize = 12,
            Background = Brushes.Transparent,
            Foreground = TerminalText,
            HeadersVisibility = DataGridHeadersVisibility.Column,
            GridLinesVisibility = DataGridGridLinesVisibility.Horizontal,
            SelectionMode = DataGridSelectionMode.Single
        };
        ScrollViewer.SetVerticalScrollBarVisibility(grid, ScrollBarVisibility.Auto);
        ScrollViewer.SetCanContentScroll(grid, true);
        VirtualizingPanel.SetVirtualizationMode(grid, VirtualizationMode.Recycling);
        return grid;
    }

    internal static DataGridTextColumn CreateLiveDropStockColumn()
    {
        var column = LiveDropColumn("Stock left", nameof(LiveDropRow.StockLeft), 1.08);
        var text = new Style(typeof(TextBlock));
        text.Setters.Add(new Setter(TextBlock.VerticalAlignmentProperty, VerticalAlignment.Center));
        text.Setters.Add(new Setter(FrameworkElement.ToolTipProperty, new Binding(nameof(LiveDropRow.StockFreshness))));
        var urgent = new DataTrigger { Binding = new Binding(nameof(LiveDropRow.HasUrgentStock)), Value = true };
        urgent.Setters.Add(new Setter(TextBlock.ForegroundProperty, TerminalAmber));
        text.Triggers.Add(urgent);
        column.ElementStyle = text;
        column.SortMemberPath = nameof(LiveDropRow.SortStockLow);
        column.CanUserSort = true;
        return column;
    }

    private static bool IsLiveDropStockColumn(DataGridColumn column) =>
        column.SortMemberPath == nameof(LiveDropRow.SortStockLow);

    // MouseDoubleClick on the entire DataGrid also receives header and
    // scrollbar gestures. Only an actual ITEM cell can open its own listing.
    internal static LiveDropRow? GetLiveDropItemClickTarget(DataGrid? grid, DependencyObject? origin)
    {
        if (grid is null || grid.Columns.Count == 0) return null;
        for (var current = origin; current is not null && !ReferenceEquals(current, grid);)
        {
            if (current is DataGridCell cell)
                return ReferenceEquals(cell.Column, grid.Columns[0]) &&
                    ItemsControl.ContainerFromElement(grid, cell) is DataGridRow { Item: LiveDropRow row }
                    ? row : null;
            if (current is System.Windows.Controls.Primitives.DataGridColumnHeader or
                System.Windows.Controls.Primitives.ScrollBar or System.Windows.Controls.Primitives.Thumb)
                return null;
            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current)
                : current is FrameworkContentElement content ? content.Parent : null;
        }
        return null;
    }

    internal static void ApplyLiveDropStockSort(ICollectionView view, DataGrid? grid, bool descending)
    {
        using (view.DeferRefresh())
        {
            view.SortDescriptions.Clear();
            view.SortDescriptions.Add(new SortDescription(
                descending ? nameof(LiveDropRow.SortStockHigh) : nameof(LiveDropRow.SortStockLow),
                ListSortDirection.Ascending));
            view.SortDescriptions.Add(new SortDescription(nameof(LiveDropRow.Id), ListSortDirection.Ascending));
        }
        if (grid is not null)
            foreach (var column in grid.Columns)
                column.SortDirection = IsLiveDropStockColumn(column)
                    ? descending ? ListSortDirection.Descending : ListSortDirection.Ascending
                    : null;
    }

    private static DataGridTextColumn LiveDropColumn(string title, string path, double proportion, string? sort = null) => new()
    {
        Header = title,
        Binding = new Binding(path),
        SortMemberPath = sort ?? path,
        Width = new DataGridLength(proportion, DataGridLengthUnitType.Star),
        MinWidth = title == "ITEM" ? 170 : 65
    };

    private static TextBlock LiveDropDetail(Panel panel, double size, bool bold = false)
    {
        var block = new TextBlock
        {
            Text = "—",
            Foreground = TerminalText,
            FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal,
            FontSize = size,
            LineHeight = Math.Max(size + 5, 16),
            Margin = new Thickness(0, 8, 0, 0),
            TextWrapping = TextWrapping.Wrap
        };
        panel.Children.Add(block);
        return block;
    }

    private void QueueLiveDropRebuild()
    {
        if (_liveDropRebuildQueued) return;
        _liveDropRebuildQueued = true;
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            _liveDropRebuildQueued = false;
            RebuildLiveDropRows();
        }));
    }

    private void RebuildLiveDropRows()
    {
        var prior = _liveDropGrid?.SelectedItem as LiveDropRow;
        var scroller = FindLiveDropScrollViewer(_liveDropGrid);
        var offset = scroller?.VerticalOffset ?? 0;
        var now = DateTimeOffset.UtcNow;
        var all = _hunterRows.Select(x => FromUgc(x, now))
            .Concat(_officialRows.Select(FromOfficial))
            .Concat(_liveBundles.Select(FromBundle))
            .ToArray();
        // Preserve the bound collection and unchanged rows; replacing the entire
        // grid on every scan also clears selection and restarts thumbnail layout.
        KeyedSnapshotReconciler.Apply(_liveDropRows, all, x => (x.Kind, x.Id),
            (old, next) => ReferenceEquals(old.Ugc, next.Ugc) &&
                           ReferenceEquals(old.Official, next.Official) &&
                           ReferenceEquals(old.Bundle, next.Bundle) &&
                           old.ThumbnailUrl == next.ThumbnailUrl &&
                           old.Status == next.Status && old.IsOpportunity == next.IsOpportunity &&
                           old.IsLastSeen == next.IsLastSeen);
        UpdateLiveDropVisibleRows();
        if (_liveDropGrid is not null)
        {
            if (prior is not null)
                _liveDropGrid.SelectedItem = _liveDropView?.Cast<LiveDropRow>().FirstOrDefault(x => x.Id == prior.Id && x.Kind == prior.Kind);
            if (_liveDropGrid.SelectedItem is null)
                _liveDropGrid.SelectedItem = _liveDropView?.Cast<object>().FirstOrDefault();
        }
        if (scroller is not null && offset > 0)
            scroller.ScrollToVerticalOffset(offset);
        UpdateLiveDropInspector();
    }

    internal static LiveDropRow FromUgc(UgcHunterItem item, DateTimeOffset now)
    {
        var lastSeen = item.PrimaryMarketVerified && (item.IsSavedOnly ||
            !UgcActiveStockPolicy.IsActiveSnapshot(true, item.UnitsAvailable, item.Price, item.ObservedAtUtc, now));
        var eligible = !lastSeen && IsUgcBoardCandidate(item);
        return new LiveDropRow
        {
            Id = item.AssetId, Name = item.Name, Creator = item.CreatorName,
            Kind = "UGC",
            Category = item.AssetType == 61 ? "Emote"
                : item.MaterialClass == UgcCategoryPrimaryPricePolicy.Emissive ? "Emissive"
                : item.MaterialClass == UgcCategoryPrimaryPricePolicy.Pbr ? "PBR"
                : item.Category,
            IsEmote = item.AssetType == 61,
            IsVerifiedSpecialMaterial = item.MaterialClass is
                UgcCategoryPrimaryPricePolicy.Emissive or UgcCategoryPrimaryPricePolicy.Pbr,
            ThumbnailUrl = item.ThumbnailUrl,
            OriginalPrice = item.PrimaryMarketVerified
                ? $"{item.Price:N0} R$" + (lastSeen ? " last seen" : "") : "—",
            CatalogQuote = item.PrimaryMarketVerified ? "—" : $"{item.Price:N0} R$",
            PriceDisplay = UgcScannerPriceVisibilityPolicy.DisplayQuote(
                item.PrimaryMarketVerified ? (int?)item.Price : null,
                item.PrimaryMarketVerified ? null : (int?)item.Price) + (lastSeen ? " last seen" : ""),
            QuotedPrice = item.Price, PrimaryVerified = item.PrimaryMarketVerified,
            ResaleAsk = !lastSeen && item.CurrentResaleFloor is > 0 ? item.CurrentResaleText : "Unavailable",
            Score = !lastSeen && item.PrimaryMarketVerified && item.Recommendation != "DATA REVIEW" &&
                    !item.IsExcludedPriceDistortion && item.IsGoodBuyingPrice ? item.ResalePotentialText : "—",
            Status = lastSeen ? "LAST SEEN · NOT LIVE" : item.IsExcludedPriceDistortion ? "EXCLUDED"
                : !item.PrimaryMarketVerified ? "CATALOG ONLY"
                : item.BuyingPriceClassification == UgcCategoryBuyingPricePolicy.Above ? item.BuyingPriceText
                : !item.IsGoodBuyingPrice ? "DATA REVIEW"
                : eligible ? "OPPORTUNITY"
                : item.Recommendation,
            Evidence = lastSeen
                ? $"Original stock last verified {item.ObservedAtUtc.ToLocalTime():g}. Current price and availability are unknown."
                : item.PrimaryMarketVerified ? item.StockOnlyRecheck
                    ? "Original stock rechecked · category metadata from previous scan"
                    : $"Purchasable original stock verified · {item.MaterialText}"
                : "Catalog price is only a quote; original stock not verified and no buy recommendation",
            Explanation = $"PRICE INTEGRITY {item.PriceIntegrityText}\n{item.PriceIntegrityExplanation}\n" +
                $"{item.BuyingPriceText}\n{item.BuyingPriceExplanation}\n" +
                string.Join("\n", item.Reasons.Take(2)),
            RobloxUrl = $"https://www.roblox.com/catalog/{item.AssetId}",
            Ugc = item, IsLastSeen = lastSeen, IsOpportunity = eligible,
            ScoreRank = eligible ? (int)item.ResalePotentialScore : 0
        };
    }

    private static LiveDropRow FromOfficial(OfficialLimitedRow item) => new()
    {
        Id = item.AssetId, Name = item.Name, Creator = "Roblox",
        Kind = "Official", Category = "Roblox Limited",
        ThumbnailUrl = item.ThumbnailUrl,
        OriginalPrice = "—", // Official resale floors must not become creator prices.
        PriceDisplay = item.FloorText,
        ResaleAsk = item.FloorText,
        Score = item.IsEnriched ? item.HuntText : "—",
        Status = item.IsHuntCandidate ? "OPPORTUNITY" : item.Status,
        Evidence = item.IsStale ? "Previous observation · stale; not a current deal"
            : item.IsEnriched
                ? $"Resale floor {item.FloorText} · RAP {item.RapText} · 7d sales {item.Sales7dText}"
                : "Resale data incomplete",
        Explanation = item.ReasonText,
        RobloxUrl = $"https://www.roblox.com/catalog/{item.AssetId}",
        Official = item,
        IsOpportunity = item.IsHuntCandidate && item.IsEnriched,
        ScoreRank = item.IsHuntCandidate ? item.HuntScore : 0
    };

    private LiveDropRow FromBundle(RobloxAnimationBundleOffer item) => new()
    {
        Id = item.BundleId, Name = item.Name, Creator = item.CreatorName,
        Kind = "Bundle", Category = "Animation Pack",
        ThumbnailUrl = _liveBundleImages.TryGetValue(item.BundleId, out var image) ? image : null,
        OriginalPrice = item.OriginalPriceText,
        CatalogQuote = !item.PrimaryMarketVerified && item.CatalogQuotedPrice is > 0
            ? $"{item.CatalogQuotedPrice:N0} R$" : "—",
        PriceDisplay = UgcScannerPriceVisibilityPolicy.DisplayQuote(
            item.PrimaryMarketVerified ? item.VerifiedOriginalPrice : null,
            !item.PrimaryMarketVerified ? item.CatalogQuotedPrice : null),
        QuotedPrice = item.PrimaryMarketVerified ? item.VerifiedOriginalPrice : item.CatalogQuotedPrice,
        PrimaryVerified = item.PrimaryMarketVerified,
        ResaleAsk = item.LowestResaleAsk is > 0 ? item.ResaleAskText : "Unavailable",
        Score = "—", Status = "RESEARCH ONLY",
        Evidence = item.VerificationStatus,
        Explanation = "Limited animation bundle. Creator original-stock prices require Marketplace verification. " +
            "No modeled resale score or paper trading until independent resale economics are validated.",
        RobloxUrl = item.RobloxUrl,
        Bundle = item, IsOpportunity = false
    };

    private bool IsLiveDropOriginalStockCurrent(LiveDropRow row)
    {
        if (row.Official is not null) return true;
        if (row.IsLastSeen) return false;
        var verifiedTime = row.Ugc?.ObservedAtUtc ?? row.Bundle?.VerifiedAtUtc;
        return UgcActiveStockPolicy.IsActiveSnapshot(
            row.PrimaryVerified, row.OriginalUnitsLeft, row.QuotedPrice,
            verifiedTime, DateTimeOffset.UtcNow);
    }

    private bool FilterLiveDropRow(object value) =>
        FilterLiveDropRowCore(value, _ugcShowEarlier?.IsChecked == true);

    private bool FilterLiveDropRowCore(object value, bool includeEarlier)
    {
        if (value is not LiveDropRow row ||
            !LiveDropScopePolicy.Accepts(_liveDropScope, row.Kind) ||
            (row.Ugc is null && !IsLiveDropOriginalStockCurrent(row))) return false;
        var query = _liveDropSearch?.Text.Trim() ?? "";
        if (!string.IsNullOrWhiteSpace(query) &&
            !row.Name.Contains(query, StringComparison.OrdinalIgnoreCase) &&
            !row.Creator.Contains(query, StringComparison.OrdinalIgnoreCase) &&
            !row.Id.ToString(CultureInfo.InvariantCulture).Contains(query, StringComparison.Ordinal))
            return false;

        if (_liveDropOnlyOpportunities?.IsChecked == true &&
            (!row.IsOpportunity || !IsLiveDropOriginalStockCurrent(row)))
            return false;

        var filter = _liveDropTypeFilter?.SelectedItem?.ToString();
        if (_liveDropScope == "Official")
        {
            return filter switch
            {
                "Below RAP" => row.Official is { IsStale: false, DiscountPct: > 0 },
                "High liquidity" => row.Official is { IsStale: false, HasRecentSalesCoverage: true, Sales7d: >= 14 },
                "Price drops" => row.Official is { IsStale: false, FloorChangePct: <= -0.10 },
                _ => true
            };
        }

        if (!UgcScannerPriceVisibilityPolicy.Include(
            row.QuotedPrice, row.PrimaryVerified, UgcViewMaximumPrice(), verifiedOnly: true))
            return false;
        var maximumLeft = UgcViewMaximumStock();
        if (row.OriginalUnitsLeft is not > 0 ||
            row.OriginalUnitsLeft > maximumLeft) return false;
        // No search, sort or maximum-price setting may bypass buying protection.
        // Unpriced animation bundles remain in their dedicated research filter.
        if (row.Ugc is { } ugc && (!UgcSavedIndexPolicy.IsRetained(ugc.ObservedAtUtc, DateTimeOffset.UtcNow) ||
            !row.IsAffordableListing || !ugc.CanShowStockAndAge(includeEarlier) ||
            !ugc.PassesSlowSalesFilter))
            return false;
        if (row.IsBundle && filter != "Animation Packs") return false;

        return filter switch
        {
            "Accessories" => row.Kind == "UGC" && !row.IsEmote,
            "Animation Packs" => row.IsBundle,
            "Emotes" => row.IsEmote,
            "Emissive / PBR" => row.IsVerifiedSpecialMaterial,
            _ => true
        };
    }

    private int? UgcViewMaximumPrice() => _ugcMaximumPrice?.SelectedIndex switch
    {
        0 => 500, 1 => 1000, 2 => 2500, 3 => 5000, 4 => null,
        _ => UgcScannerPriceVisibilityPolicy.DefaultMaximumRobux
    };

    private long UgcViewMaximumStock() => _ugcStockFilter?.SelectedIndex switch
    {
        1 => 10L, 2 => 50L, 3 => 100L, _ => long.MaxValue
    };

    private void ApplyLiveDropSort()
    {
        if (_restoringLiveDropFilters || _liveDropView is null) return;
        var option = _liveDropSort?.SelectedItem?.ToString() ?? "Best matches";
        QueueLiveDropPreferenceSave();
        if (_liveDropScope == "UGC" && option is "Least stock" or "Most stock")
        {
            // Explicit stock sorting is strictly by remaining count, even
            // for last-seen rows (their historical status stays visible).
            ApplyLiveDropStockSort(_liveDropView, _liveDropGrid, option == "Most stock");
            return;
        }
        if (TryApplyLiveDropExplicitSort(_liveDropView, _liveDropGrid, option)) return;
        if (_liveDropGrid is not null)
            foreach (var column in _liveDropGrid.Columns) column.SortDirection = null;
        _liveDropView.SortDescriptions.Clear();
        if (_liveDropScope == "UGC")
            _liveDropView.SortDescriptions.Add(new SortDescription(
                nameof(LiveDropRow.IsLastSeen), ListSortDirection.Ascending));
        switch (option)
        {
            case "Lowest price":
                _liveDropView.SortDescriptions.Add(new SortDescription(
                    nameof(LiveDropRow.SortPriceLow), ListSortDirection.Ascending));
                break;
            case "Highest price":
                _liveDropView.SortDescriptions.Add(new SortDescription(
                    nameof(LiveDropRow.SortPriceHigh), ListSortDirection.Ascending));
                break;
            case "Least stock":
                _liveDropView.SortDescriptions.Add(new SortDescription(
                    nameof(LiveDropRow.SortStockLow), ListSortDirection.Ascending));
                break;
            case "Name A–Z":
                _liveDropView.SortDescriptions.Add(new SortDescription(
                    nameof(LiveDropRow.Name), ListSortDirection.Ascending));
                break;
            default:
                _liveDropView.SortDescriptions.Add(new SortDescription(
                    nameof(LiveDropRow.OpportunityRank), ListSortDirection.Descending));
                if (_liveDropScope == "UGC")
                {
                    _liveDropView.SortDescriptions.Add(new SortDescription(
                        nameof(LiveDropRow.RemainingStockRatio), ListSortDirection.Ascending));
                    _liveDropView.SortDescriptions.Add(new SortDescription(
                        nameof(LiveDropRow.AffordableStockOrder), ListSortDirection.Ascending));
                    _liveDropView.SortDescriptions.Add(new SortDescription(
                        nameof(LiveDropRow.SortPriceLow), ListSortDirection.Ascending));
                }
                _liveDropView.SortDescriptions.Add(new SortDescription(
                    nameof(LiveDropRow.ScoreRank), ListSortDirection.Descending));
                break;
        }
    }

    private async Task LoadLiveBundleImagesAsync()
    {
        // Fetch at most the already-verified bounded bundle candidates and only
        // when the UGC scanner is active. Never block market results on image failure.
        var missing = _liveBundles.Select(x => x.BundleId)
            .Where(id => !_liveBundleImages.ContainsKey(id)).Distinct().ToArray();
        if (missing.Length == 0) return;
        try
        {
            var images = await _services.ThumbnailService.GetBundleThumbnailUrlsAsync(missing);
            foreach (var pair in images)
                _liveBundleImages[pair.Key] = pair.Value;
            foreach (var row in _liveDropRows.Where(x => x.IsBundle))
                if (images.TryGetValue(row.Id, out var url)) row.ThumbnailUrl = url;
            UpdateLiveDropInspector();
        }
        catch (Exception ex)
        {
            _services.Logger.Info($"Optional bundle thumbnails unavailable: {ex.Message}");
        }
    }

    private async Task CheckUgcLinkAsync()
    {
        if (_liveDropScope != "UGC" || _liveDropSearch is null ||
            !ItemInputParser.TryParseAsset(_liveDropSearch.Text, out var itemKey, out _)) return;
        await RequestLiveDropStockCheckAsync(itemKey.Id, fromLink: true);
    }

    private async Task RequestLiveDropStockCheckAsync(long assetId, bool fromLink)
    {
        if (_liveDropScope != "UGC" || assetId <= 0) return;
        _liveDropManualCheck = !fromLink;
        _lastRequestedUgcAsset = assetId;
        _lastUgcLinkRequestedAt = DateTimeOffset.UtcNow;
        _lastUgcDirectCheck = null;
        _lastUgcDirectCandidate = null;
        _services.UgcHunterService.PrioritizeAsset(assetId);
        if (fromLink && _liveDropSearch is not null)
            _liveDropSearch.Text = assetId.ToString(CultureInfo.InvariantCulture);
        UpdateLiveDropVisibleRows();
        // The shared schedule coalesces this with background work and honors cooldowns.
        await RefreshHunterAsync(silent: true);
    }

    private void UpdateLiveDropVisibleRows(bool preserveScroll = false)
    {
        if (_restoringLiveDropFilters) return;
        var scroller = preserveScroll ? FindLiveDropScrollViewer(_liveDropGrid) : null;
        var scrollOffset = scroller?.VerticalOffset ?? 0;
        if (_ugcCheckLink is not null)
            _ugcCheckLink.IsEnabled = _liveDropScope == "UGC" && _liveDropSearch is not null &&
                ItemInputParser.TryParseAsset(_liveDropSearch.Text, out _, out _);
        _liveDropView?.Refresh();
        if (_liveDropGrid is not null && _liveDropView is not null)
        {
            var visibleItems = _liveDropView.Cast<object>().ToArray();
            if (_liveDropGrid.SelectedItem is null ||
                !visibleItems.Contains(_liveDropGrid.SelectedItem))
                _liveDropGrid.SelectedItem = visibleItems.FirstOrDefault();
            UpdateLiveDropInspector();
        }
        if (scroller is not null && scrollOffset > 0)
            scroller.ScrollToVerticalOffset(scrollOffset);
        var checkingLink = _liveDropScope == "UGC" && _lastRequestedUgcAsset > 0 &&
            (_liveDropManualCheck || string.Equals(_liveDropSearch?.Text.Trim(), _lastRequestedUgcAsset.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal));
        if (_ugcCheckFeedback is not null)
        {
            _ugcCheckFeedback.Visibility = checkingLink ? Visibility.Visible : Visibility.Collapsed;
            _ugcCheckFeedback.Text = checkingLink ? (_liveDropManualCheck ? $"Item {_lastRequestedUgcAsset}: " : "") + ExplainUgcDirectCheck(_liveDropView?.Cast<LiveDropRow>().Any(x =>
                x.Ugc is not null && x.Id == _lastRequestedUgcAsset) == true) : "";
        }
        if (_liveDropCount is not null)
        {
            var shown = _liveDropView?.Cast<LiveDropRow>().ToArray() ?? [];
            var visible = shown.Length;
            var packs = _liveDropTypeFilter?.SelectedItem?.ToString() == "Animation Packs";
            var available = _liveDropRows.Count(x =>
                LiveDropScopePolicy.Accepts(_liveDropScope, x.Kind) &&
                (_liveDropScope != "UGC" || x.IsBundle == packs) &&
                (x.Ugc is not null || IsLiveDropOriginalStockCurrent(x)));
            var cached = shown.Count(x => x.IsLastSeen);
            _liveDropCount.Text = LiveDropScopePolicy.ListCountText(visible, available, cached);
            _liveDropCount.ToolTip = "Matches include rows below the fold. Filtered items are excluded, not hidden by scrolling.";
            // Show the likely recoverable result count without changing the
            // user's rules. Apply the current search, category and price too.
            if (_liveDropScope == "UGC" && !packs && _ugcShowEarlier?.IsChecked != true)
            {
                var earlier = _liveDropRows.Count(x => x.Ugc is { } item &&
                    !item.MeetsScannerStockAndAge && FilterLiveDropRowCore(x, includeEarlier: true));
                if (earlier > 0)
                {
                    _liveDropCount.Text += $" · {earlier:N0} under 50% sold";
                    _liveDropCount.ToolTip = "Use Filters → Include under 50% sold to see these affordable listings.";
                }
            }
            if (_liveDropScope == "UGC" && visible == 0 && !checkingLink)
                _liveDropCount.Text += available > 0
                    ? (_liveDropOnlyOpportunities?.IsChecked == true ? " · No qualified matches" : " · No affordable/filter matches")
                    : " · No current verified stock";
        }
    }

    private string ExplainUgcDirectCheck(bool visible)
    {
        if (_lastUgcDirectCheck is not { } check)
            return _ugcScanSchedule.IsRunning ? "Direct check queued · scan in progress." :
                _ugcScanSchedule.NextAttemptAtUtc > DateTimeOffset.UtcNow
                    ? $"Direct check queued · next scan after {_ugcScanSchedule.NextAttemptAtUtc.ToLocalTime():h:mm:ss tt}."
                    : "Direct check queued for the next scan.";
        if (_lastUgcDirectCandidate is not { } item)
            return check.Verification;
        if (!UgcActiveStockPolicy.IsActiveSnapshot(item.PrimaryMarketVerified, item.UnitsAvailable,
            item.Price, item.ObservedAtUtc, DateTimeOffset.UtcNow))
            return "Last checked stock has expired. Current price and availability are unknown.";
        var rule = UgcDirectCheckExplanation.ScannerFilterReason(item.Price, item.BuyingPriceCeiling,
            item.EarlierLowerVerifiedOriginalPrice, item.HasScannerBuyingPrice, item.UnitsAvailable,
            item.TotalSupply, _ugcShowEarlier?.IsChecked == true, item.CreatedAtUtc, DateTimeOffset.UtcNow,
            item.PassesSlowSalesFilter);
        if (rule is not null) return rule;
        if (!visible)
        {
            var row = FromUgc(item, DateTimeOffset.UtcNow);
            if (_liveDropOnlyOpportunities?.IsChecked == true && !row.IsOpportunity)
                return "Verified, but it doesn’t qualify for Opportunities only.";
            if (UgcViewMaximumPrice() is { } priceLimit && item.Price > priceLimit)
                return $"Verified, but over your {priceLimit:N0} R$ view filter.";
            if (item.UnitsAvailable > UgcViewMaximumStock())
                return "Verified, but above the remaining-stock filter.";
            var category = _liveDropTypeFilter?.SelectedItem?.ToString();
            if ((category == "Accessories" && row.IsEmote) || (category == "Emotes" && !row.IsEmote) ||
                category == "Animation Packs" || (category == "Emissive / PBR" && !row.IsVerifiedSpecialMaterial))
                return "Verified, but hidden by the selected category filter.";
            return "Verified and eligible. Updating the list.";
        }
        return check.InAutomaticSelection ? "Verified in the automatic scan." :
            "Found by Check Link; the automatic pass did not select it.";
    }

    private void UpdateLiveDropInspector()
    {
        var row = _liveDropGrid?.SelectedItem as LiveDropRow;
        if (_liveDropInspectorTitle is not null) _liveDropInspectorTitle.Text = row?.Name ?? "Select an item";
        if (_liveDropPreviewPlaceholder is not null)
            _liveDropPreviewPlaceholder.Text = row is null ? "SELECT AN ITEM"
                : string.IsNullOrWhiteSpace(row.ThumbnailUrl) ? "IMAGE UNAVAILABLE" : "";
        if (_liveDropInspectorMeta is not null)
            _liveDropInspectorMeta.Text = row is null ? "" : $"{row.Category} · {row.Identity}\nCreator: {row.Creator}";
        if (_liveDropInspectorPrices is not null)
            _liveDropInspectorPrices.Text = row is null ? ""
                : row.Official is not null
                    ? $"Resale: {row.ResaleAsk}\nRAP: {row.Rap}\n7-day sales: {row.Sales7d}"
                    : $"Creator price: {row.OriginalPrice}\nOriginal stock: {row.StockLeft}";
        if (_liveDropInspectorEvidence is not null)
            _liveDropInspectorEvidence.Text = row is null ? ""
                : row.IsLastSeen ? "Last seen. Current price and stock are not verified."
                : row.IsBundle ? "Research-only bundle. Cannot be tracked."
                : row.Ugc is { MeetsScannerStockAndAge: false } ? "Original stock verified · Under 50% sold."
                : row.PrimaryVerified ? "Original stock verified." : "";
        if (_liveDropInspectorEvidence is not null && row?.StockVerifiedAt is not null)
            _liveDropInspectorEvidence.Text += "\n" + row.StockFreshness;
        if (_liveDropRecheckButton is not null)
        {
            _liveDropRecheckButton.Visibility = row?.Ugc is not null ? Visibility.Visible : Visibility.Collapsed;
            _liveDropRecheckButton.IsEnabled = row?.Ugc is not null;
        }
        if (_liveDropOpenButton is not null) _liveDropOpenButton.IsEnabled = row is not null;
        if (_liveDropTrackButton is not null)
        {
            _liveDropTrackButton.Visibility = row?.IsBundle == true ? Visibility.Collapsed : Visibility.Visible;
            _liveDropTrackButton.IsEnabled = row is { IsBundle: false };
        }
    }

    internal static string? BuildRobloxListingUrl(long id, bool isBundle) =>
        id > 0 ? $"https://www.roblox.com/{(isBundle ? "bundles" : "catalog")}/{id.ToString(CultureInfo.InvariantCulture)}" : null;

    private void OpenLiveDropOnRoblox()
    {
        if (_liveDropGrid?.SelectedItem is LiveDropRow row) OpenLiveDropOnRoblox(row);
    }

    private void OpenLiveDropOnRoblox(LiveDropRow row)
    {
        if (BuildRobloxListingUrl(row.Id, row.IsBundle) is not { } url) return;
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Exception ex) { _services.Logger.Info($"Unable to open {row.Identity}: {ex.Message}"); }
    }

    private async Task OpenLiveDropTypeAsync(string filter)
    {
        // Existing Overview shortcuts lead to distinct screens, not a combined feed.
        await NavigateCleanAsync(filter == "Roblox Limiteds" ? "OfficialDrops" : "UgcDrops");
    }

    private async Task RefreshLiveDropsFromButtonAsync()
    {
        if (_liveDropScope == "UGC" && _liveDropTypeFilter?.SelectedItem?.ToString() != "Animation Packs" &&
            UgcScanWaitReason(_ugcScanSchedule, DateTimeOffset.UtcNow) is { } reason)
        {
            if (_liveDropStatus is not null) _liveDropStatus.Text = reason;
            return;
        }
        await RefreshLiveDropsAsync(force: true);
    }

    internal static string? UgcScanWaitReason(UgcContinuousScanSchedule schedule, DateTimeOffset now)
    {
        if (schedule.IsStopped) return "UGC scanning is stopped.";
        if (schedule.IsRunning) return "UGC scan is already running · results will update when it finishes.";
        var next = schedule.NextAttemptAtUtc;
        if (now >= next) return null;
        var seconds = Math.Max(1, (int)Math.Ceiling((next - now).TotalSeconds));
        return $"Next UGC scan at {next.ToLocalTime():h:mm:ss tt} (in {seconds}s) · " +
            "waiting keeps Roblox request limits safe.";
    }

    private async Task RefreshLiveDropsAsync(bool force)
    {
        if (_liveDropBusy)
        {
            // Switching tabs during a pending scan must still refresh the newly
            // selected source as soon as the previous request finishes.
            _liveDropSwitchPending = true;
            return;
        }
        _liveDropBusy = true;
        var scope = _liveDropScope;
        var packs = _liveDropTypeFilter?.SelectedItem?.ToString() == "Animation Packs";
        if (_liveDropStatus is not null)
            _liveDropStatus.Text = scope == "Official"
                ? "Refreshing Roblox Official Limiteds…"
                : packs ? "Refreshing animation packs…" : "Refreshing UGC Limiteds…";
        var errors = new List<string>();
        try
        {
            var now = DateTimeOffset.UtcNow;
            var plan = LiveDropScopePolicy.DueVisibleSources(scope, packs, force, now,
                _officialLastRefreshUtc, _hunterLastRefreshUtc, _liveBundleScanUtc);
            var scanUgc = plan.Ugc;
            var scanOfficial = plan.Official;
            var scanBundles = plan.Bundles;

            if (scanUgc)
            {
                var last = _hunterLastRefreshUtc;
                await RefreshHunterAsync(silent: true);
                if (_hunterRefreshFailed) errors.Add("UGC refresh failed; last-seen listings kept");
                else if (_hunterScanPartial) errors.Add("UGC verification incomplete");
                else if (last == _hunterLastRefreshUtc && _hunterRefreshInProgress) errors.Add("UGC refresh in progress");
            }

            if (scanOfficial)
            {
                var last = _officialLastRefreshUtc;
                await RefreshOfficialLimitedAsync(silent: true);
                if (last == _officialLastRefreshUtc) errors.Add("Official data may be stale");
            }

            if (scanBundles && _liveBundleResearch is not null)
            {
                try
                {
                    if (scanUgc) await Task.Delay(350);
                    var found = await _liveBundleResearch.DiscoverAsync();
                    _liveBundles.Clear();
                    _liveBundles.AddRange(found.Where(x =>
                        x.LimitedVerified && x.PrimaryMarketVerified &&
                        x.OriginalUnitsAvailable is > 0 && x.VerifiedOriginalPrice is > 0));
                    _liveBundleScanUtc = DateTimeOffset.UtcNow;
                    _liveBundleScanError = null;
                }
                catch (Exception ex)
                {
                    _liveBundleScanError = ex.Message;
                    _services.Logger.Info($"Animation pack scan incomplete; retaining cached bundles: {ex.Message}");
                }
            }

            if (scanUgc || scanOfficial || scanBundles) RebuildLiveDropRows();
            if (scanBundles && _liveDropScope == "UGC" &&
                _liveDropTypeFilter?.SelectedItem?.ToString() == "Animation Packs")
                await LoadLiveBundleImagesAsync();
            if (_liveDropScope == scope)
            {
                UpdateLiveDropScopeStatus();
                if (scope == "Official" && errors.Count > 0 && _liveDropStatus is not null)
                    _liveDropStatus.Text += " · Official refresh incomplete";
            }
        }
        catch (Exception ex)
        {
            _services.Logger.Error($"Live drop refresh failed: {ex}");
            if (_liveDropScope == scope && _liveDropStatus is not null)
                _liveDropStatus.Text = $"Refresh interrupted; showing cached {scope} results. {ex.Message}";
        }
        finally
        {
            _liveDropBusy = false;
            if (_liveDropSwitchPending)
            {
                _liveDropSwitchPending = false;
                if (_liveDropPage?.IsVisible == true)
                    _ = Dispatcher.BeginInvoke(DispatcherPriority.Background,
                        new Action(async () => await RefreshLiveDropsAsync(force: false)));
            }
        }
    }
}
