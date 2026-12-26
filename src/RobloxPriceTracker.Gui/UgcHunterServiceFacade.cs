namespace RobloxPriceTracker.Gui;

/// <summary>
/// Coalesces UGC Hunter refreshes into one asynchronous scan. Callers await the
/// completed result instead of receiving a stale snapshot while a detached scan runs.
/// The bounded verified index survives restarts, without treating restored stock as live.
/// </summary>
public sealed class UgcHunterServiceFacade : IDisposable
{
    private static readonly TimeSpan MinimumLiveRefreshInterval = TimeSpan.FromSeconds(45);
    private readonly Dictionary<long, DateTimeOffset> _indexRecheckAttempts = new();
    private bool _preferSavedStock = true;
    private bool _manualCheckQueued;
    private bool _manualDeferredStockPass;

    private static readonly JsonSerializerOptions SnapshotJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        WriteIndented = false,
        IgnoreReadOnlyProperties = true
    };

    private readonly UgcHunterService _inner;
    private readonly AppLogger _logger;
    private readonly string _snapshotPath;
    private readonly SemaphoreSlim _initializeGate = new(1, 1);
    private readonly object _stateGate = new();
    private readonly object _lifecycleGate = new();

    private UgcHunterMarketSnapshot? _cachedSnapshot;
    private Task<UgcHunterMarketSnapshot>? _refreshTask;
    private DateTimeOffset _lastLiveRefreshStartedUtc = DateTimeOffset.MinValue;
    private bool _initialized;
    private int _initializeUsers;
    private volatile bool _disposed;

    public UgcHunterServiceFacade(UgcHunterService inner, AppLogger logger, string dataDirectory)
    {
        _inner = inner;
        _logger = logger;
        _snapshotPath = Path.Combine(dataDirectory, "ugc-hunter-snapshot.json");
    }

    public async Task InitializeAsync(CancellationToken cancellationToken = default)
    {
        if (_initialized) return;
        lock (_lifecycleGate)
        {
            ThrowIfDisposed();
            _initializeUsers++;
        }
        try
        {
            await _initializeGate.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                if (_initialized) return;
                await InitializeCoreAsync(cancellationToken).ConfigureAwait(false);
                _initialized = true;
            }
            finally
            {
                _initializeGate.Release();
            }
        }
        finally
        {
            ReleaseInitializationUse();
        }
    }

    private async Task InitializeCoreAsync(CancellationToken cancellationToken)
    {
        await _inner.InitializeAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var persisted = await SafeJsonStore.LoadWithRecoveryAsync<UgcHunterMarketSnapshot>(
                _snapshotPath,
                SnapshotJsonOptions,
                _logger,
                cancellationToken).ConfigureAwait(false);

            if (persisted is not null && persisted.PriceIntegrityPolicyVersion == 7)
            {
                var rows = UgcSavedIndexPolicy.Merge([], persisted.Items, persisted.InvalidatedAssetIds,
                    x => x.AssetId, x => x.ObservedAtUtc, CanIndex, DateTimeOffset.UtcNow)
                    .Select(x => x with { IsSavedOnly = true }).ToArray();
                _inner.SeedResaleEvidence(rows);
                _cachedSnapshot = persisted with { Items = rows, IsIndexView = true };
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error($"UGC Hunter snapshot cache could not be loaded: {ex.Message}");
        }
    }

    private void ReleaseInitializationUse()
    {
        lock (_lifecycleGate)
        {
            if (--_initializeUsers == 0 && _disposed)
                _initializeGate.Dispose();
        }
    }

    public async Task<UgcHunterMarketSnapshot?> LoadIndexAsync(CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        await InitializeAsync(cancellationToken).ConfigureAwait(false);
        lock (_stateGate) return _cachedSnapshot;
    }

    public void SetCategorySearchSlots(int slots) => _inner.SetCategorySearchSlots(slots);

    public void PrioritizeAsset(long assetId)
    {
        if (assetId <= 0) return;
        _inner.PrioritizeAsset(assetId);
        lock (_stateGate) _manualCheckQueued = true;
    }

    public async Task<UgcHunterMarketSnapshot> RefreshAsync(CancellationToken cancellationToken = default,
        IProgress<UgcHunterMarketSnapshot>? progress = null)
    {
        ThrowIfDisposed();
        await InitializeAsync(cancellationToken).ConfigureAwait(false);

        Task<UgcHunterMarketSnapshot> refresh;
        lock (_stateGate)
        {
            if (_refreshTask is null ||
                (_refreshTask.IsCompleted &&
                 DateTimeOffset.UtcNow - _lastLiveRefreshStartedUtc >= MinimumLiveRefreshInterval))
            {
                _lastLiveRefreshStartedUtc = DateTimeOffset.UtcNow;
                // One caller cancelling its wait must not cancel the scan shared
                // by another view. Errors flow to every awaiting caller.
                _refreshTask = RefreshLiveAndCacheAsync(CancellationToken.None, progress);
            }
            refresh = _refreshTask;
        }
        return await refresh.WaitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<UgcHunterMarketSnapshot> RefreshLiveAndCacheAsync(CancellationToken cancellationToken,
        IProgress<UgcHunterMarketSnapshot>? progress)
    {
        var now = DateTimeOffset.UtcNow;
        long[] rechecks;
        RobloxUgcCatalogCandidate[] savedStock = [];
        lock (_stateGate)
        {
            var rows = _cachedSnapshot?.Items ?? [];
            var ids = rows.Select(x => x.AssetId).ToHashSet();
            foreach (var id in _indexRecheckAttempts.Keys.Where(id => !ids.Contains(id)).ToArray())
                _indexRecheckAttempts.Remove(id);
            rechecks = UgcSavedIndexPolicy.SelectRechecks(
                rows.Where(CanIndex).Select(x => new UgcSavedIndexPolicy.Recheck(
                    x.AssetId, x.AssetType, x.UnitsAvailable, x.ObservedAtUtc,
                    _indexRecheckAttempts.GetValueOrDefault(x.AssetId), x.IsSavedOnly)), now);
            // Alternate a dedicated saved-stock pass with ordinary discovery.
            // Catalog cooldown cannot starve a known collectible's stock check.
            var deferSaved = _preferSavedStock && rechecks.Length > 0 &&
                _manualCheckQueued && !_manualDeferredStockPass;
            if (_preferSavedStock && rechecks.Length > 0 && !deferSaved)
            {
                var selected = rechecks.ToHashSet();
                savedStock = rows.Where(x => selected.Contains(x.AssetId) &&
                    !string.IsNullOrWhiteSpace(x.CollectibleItemId))
                    .Select(x => new RobloxUgcCatalogCandidate(x.AssetId, x.Name, x.CreatorName,
                        x.CreatorId, x.AssetType, x.Category, x.Price, x.PurchaseCount,
                        x.UnitsAvailable, x.TotalSupply, x.FavoriteCount, x.CollectibleItemId,
                        PrimaryMarketVerified: x.PrimaryMarketVerified,
                        IsEmissive: x.IsEmissive, IsPbr: x.IsPbr)
                    { VerifiedAtUtc = x.ObservedAtUtc, CreatedAtUtc = x.CreatedAtUtc }).ToArray();
            }
            _preferSavedStock = savedStock.Length == 0;
            if (savedStock.Length > 0)
            {
                _manualDeferredStockPass = false;
                rechecks = savedStock.Select(x => x.AssetId).ToArray();
            }
            else
            {
                _manualCheckQueued = false;
                _manualDeferredStockPass = deferSaved;
            }
            foreach (var id in rechecks) _indexRecheckAttempts[id] = now;
        }

        var snapshot = await _inner.RefreshAsync(cancellationToken, progress, rechecks, savedStock).ConfigureAwait(false);
        UgcHunterMarketSnapshot index;
        lock (_stateGate)
        {
            // Each returned item has its own Marketplace evidence. Partial
            // responses can add such rows but omission never means sold out.
            var previous = (_cachedSnapshot?.Items ?? []).ToDictionary(x => x.AssetId);
            var incoming = snapshot.Items.Select(x => string.IsNullOrWhiteSpace(x.ThumbnailUrl) &&
                previous.TryGetValue(x.AssetId, out var prior) ? x with { ThumbnailUrl = prior.ThumbnailUrl } : x);
            var rows = UgcSavedIndexPolicy.Merge(previous.Values, incoming,
                snapshot.InvalidatedAssetIds, x => x.AssetId, x => x.ObservedAtUtc,
                CanIndex, DateTimeOffset.UtcNow);
            // The index drops rejected candidates; the direct-check inspector
            // still needs their price and stock evidence to explain rejection.
            index = snapshot with { Items = rows, IsIndexView = true, InvalidatedAssetIds = [],
                DirectCheckCandidates = snapshot.Items.Where(x => snapshot.DirectChecks.ContainsKey(x.AssetId))
                    .ToDictionary(x => x.AssetId) };
            if (snapshot.Items.Count == 0 && snapshot.InvalidatedAssetIds.Count == 0 &&
                rows.SequenceEqual(_cachedSnapshot?.Items ?? []))
                return index;
            _cachedSnapshot = index;
        }

        try
        {
            await SafeJsonStore.SaveWithBackupAsync(
                _snapshotPath,
                index,
                SnapshotJsonOptions,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.Error($"UGC Hunter snapshot cache could not be saved: {ex.Message}");
        }

        return index;
    }

    private static bool CanIndex(UgcHunterItem item) =>
        item.HasScannerBuyingPrice && item.CanShowStockAndAge(includeEarlier: true) &&
        item.PriceIntegrityClassification is UgcPriceIntegrityPolicy.Passed or UgcPriceIntegrityPolicy.Insufficient;

    private void ThrowIfDisposed()
    {
        if (_disposed) throw new ObjectDisposedException(nameof(UgcHunterServiceFacade));
    }

    public void Dispose()
    {
        lock (_lifecycleGate)
        {
            if (_disposed) return;
            _disposed = true;
            // An in-flight InitializeAsync releases this gate after it finishes.
            // Dispose it only when nobody can still wait on or release it.
            if (_initializeUsers == 0)
                _initializeGate.Dispose();
        }
    }
}
