namespace RobloxPriceTracker.Gui;

public partial class MainWindow
{
    private static LiveDropFilters FromSavedLiveDropFilters(LiveDropScopePreferences saved) =>
        new("", saved.Category, saved.Sort, saved.Opportunities, saved.ShowEarlier,
            saved.MaximumPrice, saved.MaximumStock, saved.ColumnWidths);

    private void CaptureLiveDropFilters()
    {
        if (!_liveDropScopeInitialized || _restoringLiveDropFilters) return;
        // Leave default star columns flexible; only user-resized pixel columns persist.
        var widths = _liveDropGrid?.Columns.Select(x => x.Width.IsAbsolute ? x.Width.Value : 0d).ToArray();
        _liveDropFilters[_liveDropScope] = new(_liveDropSearch?.Text ?? "",
            _liveDropTypeFilter?.SelectedIndex ?? 0, _liveDropSort?.SelectedIndex ?? 0,
            _liveDropOnlyOpportunities?.IsChecked == true, _ugcShowEarlier?.IsChecked == true,
            _ugcMaximumPrice?.SelectedIndex ?? 0, _ugcStockFilter?.SelectedIndex ?? 0, widths);
    }

    internal static double ValidLiveDropDimension(double value, double min, double max, double fallback) =>
        double.IsFinite(value) ? Math.Clamp(value, min, Math.Max(min, max)) : fallback;

    private void RestoreLiveDropWindowPreferences()
    {
        if (_services.Settings.LiveDropUi is { } saved)
        {
            Width = ValidLiveDropDimension(saved.WindowWidth, MinWidth, Math.Max(MinWidth, SystemParameters.WorkArea.Width), 1440);
            Height = ValidLiveDropDimension(saved.WindowHeight, MinHeight, Math.Max(MinHeight, SystemParameters.WorkArea.Height), 900);
            if (saved.Maximized) WindowState = WindowState.Maximized;
        }
        SizeChanged += (_, _) => QueueLiveDropPreferenceSave();
        StateChanged += (_, _) => QueueLiveDropPreferenceSave();
        // Column widths are captured at close and after resize gestures.
        if (_liveDropGrid is not null)
            _liveDropGrid.AddHandler(System.Windows.Controls.Primitives.Thumb.DragCompletedEvent,
                new System.Windows.Controls.Primitives.DragCompletedEventHandler((_, _) => QueueLiveDropPreferenceSave()));
    }

    private void QueueLiveDropPreferenceSave()
    {
        if (!_liveDropPreferencesReady || _restoringLiveDropFilters || !IsLoaded) return;
        if (_liveDropPreferenceTimer is null)
        {
            _liveDropPreferenceTimer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(750) };
            _liveDropPreferenceTimer.Tick += async (_, _) =>
            {
                _liveDropPreferenceTimer.Stop();
                CaptureLiveDropPreferences();
                try { await _services.SettingsStore.SaveAsync(_services.Settings); }
                catch (Exception ex) { _services.Logger.Info($"Interface preferences could not be saved: {ex.Message}"); }
            };
        }
        _liveDropPreferenceTimer.Stop();
        _liveDropPreferenceTimer.Start();
    }

    private void CaptureLiveDropPreferences()
    {
        CaptureLiveDropFilters();
        LiveDropScopePreferences? Saved(string scope) => _liveDropFilters.TryGetValue(scope, out var row)
            ? new(row.Category, row.Sort, row.Opportunities, row.ShowEarlier, row.MaximumPrice, row.MaximumStock,
                row.ColumnWidths?.Select(x => double.IsFinite(x) ? Math.Clamp(x, 0, 1600) : 0).ToArray()) : null;
        var bounds = RestoreBounds;
        var previous = _services.Settings.LiveDropUi;
        var maximized = WindowState == WindowState.Maximized ||
            (WindowState == WindowState.Minimized && previous?.Maximized == true);
        _services.Settings.LiveDropUi = new(Saved("UGC"), Saved("Official"), _liveDropDetailsVisible,
            _liveDropDetailsWidth, ValidLiveDropDimension(bounds.Width, MinWidth, 10000, 1440),
            ValidLiveDropDimension(bounds.Height, MinHeight, 10000, 900), maximized);
    }

    private void SaveLiveDropPreferencesOnClose()
    {
        if (!_liveDropPreferencesReady) return;
        _liveDropPreferenceTimer?.Stop();
        CaptureLiveDropPreferences();
        // Store methods do not capture the dispatcher. Flush before shutdown or
        // minimize-to-tray so a quick close cannot lose the last preference.
        try { _services.SettingsStore.SaveAsync(_services.Settings).GetAwaiter().GetResult(); }
        catch (Exception ex) { _services.Logger.Info($"Interface preferences could not be saved: {ex.Message}"); }
    }

    private void ApplyLiveDropDetailsVisibility()
    {
        if (_liveDropDetailsColumn is null || _liveDropSplitterColumn is null) return;
        _liveDropDetailsColumn.MinWidth = _liveDropDetailsVisible ? 240 : 0;
        _liveDropDetailsColumn.Width = new GridLength(_liveDropDetailsVisible ? _liveDropDetailsWidth : 0);
        _liveDropSplitterColumn.Width = new GridLength(_liveDropDetailsVisible ? 8 : 0);
        if (_liveDropInspector is not null) _liveDropInspector.Visibility = _liveDropDetailsVisible ? Visibility.Visible : Visibility.Collapsed;
        if (_liveDropSplitter is not null) _liveDropSplitter.Visibility = _liveDropDetailsVisible ? Visibility.Visible : Visibility.Collapsed;
        if (_liveDropDetailsToggle is not null) _liveDropDetailsToggle.Content = _liveDropDetailsVisible ? "Hide details" : "Show details";
    }

    private void UpdateLiveDropActivityText()
    {
        if (_liveDropActivityText is null) return;
        var show = _liveDropScope == "UGC" && _liveDropTypeFilter?.SelectedItem?.ToString() != "Animation Packs";
        _liveDropActivityText.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        if (!show) return;
        var next = _ugcScanSchedule.NextAttemptAtUtc;
        var state = _ugcScanSchedule.IsStopped ? "Stopped" :
            _hunterRefreshInProgress ? "Scanning" : _lastLiveDropRateLimited ? "Roblox rate limit" :
            _hunterRefreshFailed ? "Retry scheduled" : _hunterScanPartial ? "Partial scan" : "Automatic scan";
        var wait = !_hunterRefreshInProgress && !_ugcScanSchedule.IsStopped && next > DateTimeOffset.UtcNow
            ? $" · next attempt {next.ToLocalTime():h:mm:ss tt}" : "";
        var stats = _lastLiveDropActivity;
        _liveDropActivityText.Text = state + wait + (stats is null ? "" :
            stats.SavedStockPass ? $" · Last pass: {stats.VerifiedStock}/{stats.Candidates} saved stock verified" :
            $" · Last pass: {stats.NewIds} new IDs, {stats.VerifiedStock}/{stats.Candidates} stock verified, " +
            $"{stats.SuppressedHits} repeat hits skipped, {stats.Pages} pages" + (stats.UsedCache ? " (cached discovery)" : ""));
    }

    internal static string? LiveDropHeaderSortOption(string path, bool descending) => path switch
    {
        nameof(LiveDropRow.SortStockLow) => descending ? "Most stock" : "Least stock",
        nameof(LiveDropRow.SortPriceLow) => descending ? "Highest price" : "Lowest price",
        nameof(LiveDropRow.SortRapLow) => descending ? "Highest RAP" : "Lowest RAP",
        nameof(LiveDropRow.SortSalesLow) => descending ? "Most sales" : "Fewest sales",
        nameof(LiveDropRow.Name) => descending ? "Name Z–A" : "Name A–Z",
        _ => null
    };

    internal static bool TryApplyLiveDropExplicitSort(ICollectionView view, DataGrid? grid, string option)
    {
        var (key, header, descending) = option switch
        {
            "Lowest price" => (nameof(LiveDropRow.SortPriceLow), nameof(LiveDropRow.SortPriceLow), false),
            "Highest price" => (nameof(LiveDropRow.SortPriceHigh), nameof(LiveDropRow.SortPriceLow), true),
            "Lowest RAP" => (nameof(LiveDropRow.SortRapLow), nameof(LiveDropRow.SortRapLow), false),
            "Highest RAP" => (nameof(LiveDropRow.SortRapHigh), nameof(LiveDropRow.SortRapLow), true),
            "Fewest sales" => (nameof(LiveDropRow.SortSalesLow), nameof(LiveDropRow.SortSalesLow), false),
            "Most sales" => (nameof(LiveDropRow.SortSalesHigh), nameof(LiveDropRow.SortSalesLow), true),
            "Name A–Z" => (nameof(LiveDropRow.Name), nameof(LiveDropRow.Name), false),
            "Name Z–A" => (nameof(LiveDropRow.Name), nameof(LiveDropRow.Name), true),
            _ => ("", "", false)
        };
        if (key.Length == 0) return false;
        using (view.DeferRefresh())
        {
            view.SortDescriptions.Clear();
            view.SortDescriptions.Add(new SortDescription(key, key == nameof(LiveDropRow.Name) && descending
                ? ListSortDirection.Descending : ListSortDirection.Ascending));
            view.SortDescriptions.Add(new SortDescription(nameof(LiveDropRow.Id), ListSortDirection.Ascending));
        }
        if (grid is not null)
            foreach (var column in grid.Columns)
                column.SortDirection = column.SortMemberPath == header
                    ? descending ? ListSortDirection.Descending : ListSortDirection.Ascending : null;
        return true;
    }

    private static ScrollViewer? FindLiveDropScrollViewer(DependencyObject? root)
    {
        if (root is null) return null;
        if (root is ScrollViewer { Name: "DG_ScrollViewer" } scroll) return scroll;
        for (var i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
            if (FindLiveDropScrollViewer(VisualTreeHelper.GetChild(root, i)) is { } child) return child;
        return null;
    }

    private ContextMenu BuildLiveDropContextMenu(DataGrid grid)
    {
        var menu = new ContextMenu { Background = TerminalPanel, Foreground = TerminalText, BorderBrush = TerminalBorder };
        menu.Resources[SystemColors.MenuBrushKey] = TerminalPanel;
        menu.Resources[SystemColors.MenuTextBrushKey] = TerminalText;
        menu.Resources[SystemColors.HighlightBrushKey] = TerminalBorder;
        menu.Resources[SystemColors.HighlightTextBrushKey] = TerminalText;
        var open = new MenuItem { Header = "Open on Roblox" };
        var copy = new MenuItem { Header = "Copy Roblox link" };
        var recheck = new MenuItem { Header = "Recheck stock" };
        var track = new MenuItem { Header = "Track resale price" };
        LiveDropRow? target = null;
        grid.PreviewMouseRightButtonDown += (_, e) =>
        {
            target = ItemsControl.ContainerFromElement(grid, e.OriginalSource as DependencyObject) is DataGridRow { Item: LiveDropRow row }
                ? row : null;
            if (target is not null) grid.SelectedItem = target;
        };
        grid.ContextMenuOpening += (_, e) =>
        {
            if (target is null) { e.Handled = true; return; }
            recheck.IsEnabled = target.Ugc is not null;
            track.IsEnabled = !target.IsBundle;
        };
        // The popup can close before its Click event; retain the selected
        // target until the next right-click or keyboard invocation.
        grid.PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.Apps || (e.Key == Key.F10 && (Keyboard.Modifiers & ModifierKeys.Shift) != 0))
                target = grid.SelectedItem as LiveDropRow;
        };
        open.Click += (_, _) => { if (target is { } row) OpenLiveDropOnRoblox(row); };
        copy.Click += (_, _) =>
        {
            if (target is not { } row || BuildRobloxListingUrl(row.Id, row.IsBundle) is not { } url) return;
            try { Clipboard.SetText(url); }
            catch (Exception ex) { _services.Logger.Info($"Could not copy Roblox link: {ex.Message}"); }
        };
        recheck.Click += async (_, _) =>
        {
            if (target is { Ugc: not null } row) await RequestLiveDropStockCheckAsync(row.Id, fromLink: false);
        };
        track.Click += async (_, _) =>
        {
            if (target is { IsBundle: false } row) await TrackAssetAsync(row.Id.ToString(CultureInfo.InvariantCulture));
        };
        menu.Items.Add(open); menu.Items.Add(copy); menu.Items.Add(recheck); menu.Items.Add(track);
        return menu;
    }
}
