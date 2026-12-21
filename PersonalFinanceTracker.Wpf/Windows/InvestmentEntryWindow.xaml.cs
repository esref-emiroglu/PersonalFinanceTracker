using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace PersonalFinanceTracker.Wpf;

public partial class InvestmentEntryWindow : Window
{
    private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
    private readonly bool _focusPriceOnly;
    private readonly bool _isEditMode;
    private readonly IFinanceServices? _services;
    private CancellationTokenSource? _lookupCts;
    private CancellationTokenSource? _searchCts;
    private System.Windows.Threading.DispatcherTimer? _searchDebounceTimer;
    private long _modalSearchSeq;
    private bool _syncingModalSearch;
    private long _modalChartRequestSeq;
    private string? _lastModalAssetKey;
    private SuggestedAssetTypeHint? _currentSuggestion;

    private string _modalRangeKey = "3A";
    private bool _isCustomSymbolMode;
    private bool _syncingUi;
    private bool _programmaticNumericUpdate;
    private bool _userEditedAverageCost;

    internal InvestmentHoldingInput? Result { get; private set; }

    internal InvestmentEntryWindow(
        InvestmentHolding? existing = null,
        bool focusPriceOnly = false,
        IFinanceServices? services = null,
        WatchlistItem? prefillFromWatchlist = null,
        decimal? prefillPrice = null)
    {
        InitializeComponent();
        _focusPriceOnly = focusPriceOnly;
        _isEditMode = existing is not null;
        _services = services;

        foreach (var type in InvestmentAssetTypes.All)
        {
            AssetTypeBox.Items.Add(new AssetTypeItem(type, InvestmentAssetTypes.ToLabel(type)));
        }
        AssetTypeBox.SelectedValuePath = nameof(AssetTypeItem.Type);

        foreach (var code in MarketSymbolCatalog.SupportedCurrencies)
        {
            CurrencyBox.Items.Add(code);
        }

        ModalProChart.TimeframeRequested += ModalProChart_TimeframeRequested;
        PurchaseDateBox.SelectedDate = existing?.PurchaseDate ?? DateTime.Today;

        if (existing is not null)
        {
            Title = focusPriceOnly ? "Güncel Fiyatı Güncelle" : "Yatırım Varlığını Düzenle";
            DialogTitle.Text = focusPriceOnly ? "Güncel fiyatı güncelle" : "Yatırım varlığını düzenle";
            DialogSubtitle.Text = focusPriceOnly
                ? $"{existing.Symbol} ({existing.Name}) için güncel piyasa birim fiyatını girin"
                : "Pozisyon miktarı, maliyet ve canlı piyasa grafiğini güncelleyin";
            SaveButton.Content = focusPriceOnly ? "Fiyatı Güncelle" : "Değişiklikleri Kaydet";

            _syncingUi = true;
            try
            {
                AssetTypeBox.SelectedValue = existing.AssetType;
                PopulateCatalogForAssetType(existing.AssetType);

                var catalogMatch = MarketSymbolCatalog.Find(existing.Symbol, existing.AssetType);
                if (catalogMatch is not null)
                {
                    CatalogSymbolCombo.SelectedItem = CatalogSymbolCombo.Items.OfType<CatalogComboItem>()
                        .FirstOrDefault(c => c.Entry?.Symbol.Equals(catalogMatch.Symbol, StringComparison.OrdinalIgnoreCase) == true);
                    SetCustomSymbolMode(false, focusBox: false);
                }
                else
                {
                    SelectCustomSentinelInCombo();
                    SetCustomSymbolMode(true, focusBox: false);
                }

                SymbolBox.Text = existing.Symbol;
                NameBox.Text = existing.Name;
                SetSelectedCurrency(existing.CurrencyCode);

                _programmaticNumericUpdate = true;
                try
                {
                    QuantityBox.Text = existing.Quantity.ToString("0.######", Tr);
                    AverageCostBox.Text = existing.AverageCost.ToString("0.####", Tr);
                    CurrentPriceBox.Text = existing.CurrentPrice.ToString("0.####", Tr);
                }
                finally
                {
                    _programmaticNumericUpdate = false;
                }
                NotesBox.Text = existing.Notes;
            }
            finally
            {
                _syncingUi = false;
            }

            if (focusPriceOnly)
            {
                AssetTypeBox.IsEnabled = false;
                CatalogSymbolCombo.IsEnabled = false;
                CustomSymbolToggleButton.IsEnabled = false;
                SymbolBox.IsEnabled = false;
                NameBox.IsEnabled = false;
                CurrencyBox.IsEnabled = false;
                QuantityBox.IsEnabled = false;
                AverageCostBox.IsEnabled = false;
                UseCurrentPriceButton.IsEnabled = false;
                PurchaseDateBox.IsEnabled = false;
                LookupSymbolButton.IsEnabled = false;
            }

            UpdateModalHeaderVisuals(existing.Symbol, existing.Name, existing.AssetType, existing.CurrencyCode, existing.CurrentPrice, null);
            _ = LoadChartAndQuoteAsync(applyFetchedPriceToForm: false, forceLiveRefresh: false);
        }
        else if (prefillFromWatchlist is not null)
        {
            SelectCatalogOrCustom(
                prefillFromWatchlist.AssetType,
                prefillFromWatchlist.Symbol,
                prefillFromWatchlist.Name,
                prefillFromWatchlist.CurrencyCode,
                prefillPrice);
        }
        else
        {
            _syncingUi = true;
            try
            {
                AssetTypeBox.SelectedValue = InvestmentAssetType.Stock;
                PopulateCatalogForAssetType(InvestmentAssetType.Stock);
                var first = CatalogSymbolCombo.Items.OfType<CatalogComboItem>().FirstOrDefault(i => i.Entry is not null);
                if (first?.Entry is { } entry)
                {
                    CatalogSymbolCombo.SelectedItem = first;
                    ApplyCatalogEntryFields(entry);
                }
            }
            finally
            {
                _syncingUi = false;
            }

            if (CatalogSymbolCombo.SelectedItem is CatalogComboItem { Entry: { } initial })
            {
                UpdateModalHeaderVisuals(initial.Symbol, initial.DisplayName, initial.AssetType, initial.DefaultCurrency, null, null);
                if (_services is not null)
                    _ = LoadChartAndQuoteAsync(applyFetchedPriceToForm: true, forceLiveRefresh: false);
            }
        }

        UpdateLivePreview();
        UpdateSmartTypeSuggestion();

        var workArea = SystemParameters.WorkArea;
        MaxWidth = Math.Max(MinWidth, workArea.Width - 24d);
        MaxHeight = Math.Max(MinHeight, workArea.Height - 24d);
        Width = Math.Clamp(980d, MinWidth, Math.Min(1040d, workArea.Width - 36d));
        Height = Math.Clamp(664d, MinHeight, Math.Min(680d, workArea.Height - 36d));

        if (_services is null)
        {
            LookupSymbolButton.IsEnabled = false;
            ModalRefreshChartButton.IsEnabled = false;
        }

        Closed += OnWindowClosed;
        Loaded += OnWindowLoaded;
        _searchDebounceTimer = new System.Windows.Threading.DispatcherTimer { Interval = TimeSpan.FromMilliseconds(250) };
        _searchDebounceTimer.Tick += OnModalSearchTimerTick;
    }

    private void OnWindowClosed(object? sender, EventArgs e)
    {
        Closed -= OnWindowClosed;
        Loaded -= OnWindowLoaded;
        ModalProChart.TimeframeRequested -= ModalProChart_TimeframeRequested;
        ModalProChart.DetachEvents();
        if (_searchDebounceTimer is not null)
        {
            _searchDebounceTimer.Stop();
            _searchDebounceTimer.Tick -= OnModalSearchTimerTick;
            _searchDebounceTimer = null;
        }
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        _searchCts = null;
        _lookupCts?.Cancel();
        _lookupCts?.Dispose();
        _lookupCts = null;
    }

    private void ModalUniversalSearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_services is null || _syncingModalSearch || ModalSearchResultsPanel is null)
            return;

        var q = (ModalUniversalSearchBox.Text ?? string.Empty).Trim();
        _searchDebounceTimer?.Stop();
        _searchCts?.Cancel();

        if (q.Length == 0)
        {
            ModalSearchResultsList.ItemsSource = null;
            ModalSearchResultsPanel.Visibility = Visibility.Collapsed;
            return;
        }

        var local = _services.MarketDiscoveryService.SearchLocal(q, 10);
        BindModalSearchResults(local);

        if (!_services.Database.IsTestDatabase && q.Length >= 2)
            _searchDebounceTimer?.Start();
    }

    private async void OnModalSearchTimerTick(object? sender, EventArgs e)
    {
        _searchDebounceTimer?.Stop();
        if (_services is null)
            return;

        var q = (ModalUniversalSearchBox.Text ?? string.Empty).Trim();
        if (q.Length < 2)
            return;

        _searchCts?.Cancel();
        _searchCts?.Dispose();
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        var seq = ++_modalSearchSeq;

        try
        {
            var results = await _services.MarketDiscoveryService.SearchAsync(q, cts.Token, limit: 15);
            if (cts.IsCancellationRequested || seq != _modalSearchSeq)
                return;
            BindModalSearchResults(results);
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
        }
    }

    private void BindModalSearchResults(IReadOnlyList<MarketSearchResult> results)
    {
        if (ModalSearchResultsList is null || ModalSearchResultsPanel is null)
            return;

        _syncingModalSearch = true;
        try
        {
            ModalSearchResultsList.ItemsSource = results;
            ModalSearchResultsPanel.Visibility = results.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
        finally
        {
            _syncingModalSearch = false;
        }
    }

    private void ModalSearchResultsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingModalSearch || ModalSearchResultsList.SelectedItem is not MarketSearchResult hit)
            return;

        _syncingModalSearch = true;
        try
        {
            ModalSearchResultsList.SelectedItem = null;
            ModalSearchResultsPanel.Visibility = Visibility.Collapsed;
        }
        finally
        {
            _syncingModalSearch = false;
        }

        SelectCatalogOrCustom(hit.AssetType, hit.Symbol, hit.DisplayName, hit.CurrencyCode, hit.LivePrice);
    }

    private void OnWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (_focusPriceOnly)
        {
            CurrentPriceBox.Focus();
            CurrentPriceBox.SelectAll();
        }
        else if (!_isEditMode)
        {
            QuantityBox.Focus();
        }
    }

    internal void SelectCatalogSymbol(InvestmentAssetType assetType, string symbol)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(symbol);
        var match = MarketSymbolCatalog.Find(symbol, assetType);
        SelectCatalogOrCustom(
            assetType,
            match?.Symbol ?? symbol.Trim().ToUpperInvariant(),
            match?.DisplayName ?? symbol.Trim().ToUpperInvariant(),
            match?.DefaultCurrency ?? GetSelectedCurrency(),
            prefillPrice: null);
    }

    private void SelectCatalogOrCustom(
        InvestmentAssetType assetType,
        string symbol,
        string name,
        string currencyCode,
        decimal? prefillPrice)
    {
        _syncingUi = true;
        try
        {
            AssetTypeBox.SelectedValue = assetType;
            PopulateCatalogForAssetType(assetType);

            var catalogMatch = MarketSymbolCatalog.Find(symbol, assetType);
            if (catalogMatch is not null)
            {
                CatalogSymbolCombo.SelectedItem = CatalogSymbolCombo.Items.OfType<CatalogComboItem>()
                    .FirstOrDefault(c => c.Entry?.Symbol.Equals(catalogMatch.Symbol, StringComparison.OrdinalIgnoreCase) == true);
                SetCustomSymbolMode(false, focusBox: false);
                ApplyCatalogEntryFields(catalogMatch);
            }
            else
            {
                SelectCustomSentinelInCombo();
                SetCustomSymbolMode(true, focusBox: false);
                SymbolBox.Text = symbol.Trim().ToUpperInvariant();
                NameBox.Text = name;
                SetSelectedCurrency(currencyCode);
            }

            if (prefillPrice is > 0m)
            {
                ApplyFetchedPrices(prefillPrice.Value, updateAverageCostIfAuto: true);
            }
            else
            {
                _userEditedAverageCost = false;
                _programmaticNumericUpdate = true;
                try
                {
                    CurrentPriceBox.Text = string.Empty;
                    AverageCostBox.Text = string.Empty;
                }
                finally
                {
                    _programmaticNumericUpdate = false;
                }
            }
        }
        finally
        {
            _syncingUi = false;
        }

        UpdateSmartTypeSuggestion();
        UpdateLivePreview();
        UpdateModalHeaderVisuals(GetActiveSymbol(), NameBox.Text, assetType, GetSelectedCurrency(), prefillPrice, null);
        if (_services is not null)
            _ = LoadChartAndQuoteAsync(applyFetchedPriceToForm: true, forceLiveRefresh: false);
    }

    private void PopulateCatalogForAssetType(InvestmentAssetType assetType)
    {
        CatalogSymbolCombo.Items.Clear();
        foreach (var entry in MarketSymbolCatalog.GetByAssetType(assetType))
        {
            CatalogSymbolCombo.Items.Add(new CatalogComboItem(entry, entry.DisplayLabel, IsCustomSentinel: false));
        }

        var customLabel = TryFindResource("Str.InvestmentDialog.CustomCodeOption")?.ToString()
            ?? "Listede yok / Özel kod gir...";
        CatalogSymbolCombo.Items.Add(new CatalogComboItem(null, customLabel, IsCustomSentinel: true));
    }

    private void SelectCustomSentinelInCombo()
    {
        CatalogSymbolCombo.SelectedItem = CatalogSymbolCombo.Items.OfType<CatalogComboItem>()
            .FirstOrDefault(c => c.IsCustomSentinel);
    }

    private void SetCustomSymbolMode(bool isCustom, bool focusBox = true)
    {
        _isCustomSymbolMode = isCustom;
        CustomSymbolPanel.Visibility = isCustom ? Visibility.Visible : Visibility.Collapsed;
        CustomSymbolToggleButton.Content = isCustom ? "Katalogdan seç" : "Özel kod gir";

        if (isCustom && focusBox)
        {
            SymbolBox.Focus();
            SymbolBox.SelectAll();
        }
    }

    private void CustomSymbolToggle_Click(object sender, RoutedEventArgs e)
    {
        if (_focusPriceOnly)
            return;

        if (_isCustomSymbolMode)
        {
            SetCustomSymbolMode(false, focusBox: false);
            var first = CatalogSymbolCombo.Items.OfType<CatalogComboItem>().FirstOrDefault(c => c.Entry is not null);
            if (first is not null)
                CatalogSymbolCombo.SelectedItem = first;
        }
        else
        {
            _syncingUi = true;
            try
            {
                SelectCustomSentinelInCombo();
            }
            finally
            {
                _syncingUi = false;
            }
            SetCustomSymbolMode(true, focusBox: true);
        }
    }

    private void AssetTypeBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingUi || !IsInitialized || AssetTypeBox.SelectedValue is not InvestmentAssetType selectedType)
            return;

        _syncingUi = true;
        try
        {
            PopulateCatalogForAssetType(selectedType);
            if (!_isCustomSymbolMode)
            {
                var first = CatalogSymbolCombo.Items.OfType<CatalogComboItem>().FirstOrDefault(i => i.Entry is not null);
                if (first?.Entry is { } entry)
                {
                    CatalogSymbolCombo.SelectedItem = first;
                    ApplyCatalogEntryFields(entry);
                }
            }
            else
            {
                SelectCustomSentinelInCombo();
            }
        }
        finally
        {
            _syncingUi = false;
        }

        if (!_isEditMode)
            ResetPriceAndCostForNewSelection();

        UpdateSmartTypeSuggestion();
        UpdateLivePreview();
        UpdateModalHeaderVisuals(GetActiveSymbol(), NameBox.Text, selectedType, GetSelectedCurrency(), null, null);
        if (_services is not null)
            _ = LoadChartAndQuoteAsync(applyFetchedPriceToForm: !_isEditMode, forceLiveRefresh: false);
    }

    private void CatalogSymbolCombo_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingUi || !IsInitialized || CatalogSymbolCombo.SelectedItem is not CatalogComboItem item)
            return;

        if (item.IsCustomSentinel)
        {
            SetCustomSymbolMode(true, focusBox: true);
            if (!_isEditMode)
                ResetPriceAndCostForNewSelection();
            return;
        }

        if (item.Entry is { } entry)
        {
            _syncingUi = true;
            try
            {
                SetCustomSymbolMode(false, focusBox: false);
                ApplyCatalogEntryFields(entry);
            }
            finally
            {
                _syncingUi = false;
            }

            if (!_isEditMode)
                ResetPriceAndCostForNewSelection();

            UpdateSmartTypeSuggestion();
            UpdateLivePreview();
            UpdateModalHeaderVisuals(entry.Symbol, entry.DisplayName, entry.AssetType, GetSelectedCurrency(), null, null);
            if (_services is not null)
                _ = LoadChartAndQuoteAsync(applyFetchedPriceToForm: !_isEditMode, forceLiveRefresh: false);
        }
    }

    private void CurrencyBox_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingUi || !IsInitialized)
            return;

        if (!_isEditMode)
            ResetPriceAndCostForNewSelection();

        UpdateLivePreview();
        var assetType = GetSelectedAssetType();
        var symbol = GetActiveSymbol();
        UpdateModalHeaderVisuals(symbol, NameBox.Text, assetType, GetSelectedCurrency(), null, null);
        if (_services is not null && symbol.Length > 0)
            _ = LoadChartAndQuoteAsync(applyFetchedPriceToForm: !_isEditMode, forceLiveRefresh: false);
    }

    private void ApplyCatalogEntryFields(MarketCatalogEntry entry)
    {
        SymbolBox.Text = entry.Symbol;
        NameBox.Text = entry.DisplayName;
        SetSelectedCurrency(entry.DefaultCurrency);
    }

    private void ResetPriceAndCostForNewSelection()
    {
        _userEditedAverageCost = false;
        _programmaticNumericUpdate = true;
        try
        {
            CurrentPriceBox.Text = string.Empty;
            AverageCostBox.Text = string.Empty;
        }
        finally
        {
            _programmaticNumericUpdate = false;
        }
        ModalProChart.UpdateAverageCost(null);
    }

    private void SetSelectedCurrency(string? currencyCode)
    {
        var code = string.IsNullOrWhiteSpace(currencyCode) ? "TRY" : currencyCode.Trim().ToUpperInvariant();
        if (!CurrencyBox.Items.OfType<string>().Any(c => c.Equals(code, StringComparison.OrdinalIgnoreCase)))
            CurrencyBox.Items.Add(code);

        CurrencyBox.SelectedItem = CurrencyBox.Items.OfType<string>()
            .FirstOrDefault(c => c.Equals(code, StringComparison.OrdinalIgnoreCase)) ?? "TRY";
    }

    private string GetSelectedCurrency()
        => (CurrencyBox.SelectedItem as string)?.Trim().ToUpperInvariant() is { Length: 3 } c ? c : "TRY";

    private InvestmentAssetType GetSelectedAssetType()
        => AssetTypeBox.SelectedValue is InvestmentAssetType t ? t : InvestmentAssetType.Stock;

    private string GetActiveSymbol()
        => (SymbolBox.Text ?? string.Empty).Trim().ToUpperInvariant();

    private void SymbolBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (_syncingUi || !IsInitialized)
            return;

        UpdateSmartTypeSuggestion();
        var sym = GetActiveSymbol();
        if (sym.Length > 0)
            ModalSymbolBadgeText.Text = sym;
    }

    private void AverageCostBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_programmaticNumericUpdate && AverageCostBox.IsKeyboardFocusWithin)
            _userEditedAverageCost = true;

        if (!IsInitialized)
            return;

        var parsed = TurkishAmountParser.TryParse(AverageCostBox.Text, out var cost) && cost > 0m ? cost : (decimal?)null;
        ModalProChart.UpdateAverageCost(parsed);
        UpdateLivePreview();
    }

    private void UseCurrentPrice_Click(object sender, RoutedEventArgs e)
    {
        if (_focusPriceOnly)
            return;

        if (TurkishAmountParser.TryParse(CurrentPriceBox.Text, out var currentPrice) && currentPrice > 0m)
        {
            _userEditedAverageCost = false;
            _programmaticNumericUpdate = true;
            try
            {
                AverageCostBox.Text = FormatPriceInput(currentPrice);
            }
            finally
            {
                _programmaticNumericUpdate = false;
            }
            ModalProChart.UpdateAverageCost(currentPrice);
            UpdateLivePreview();
        }
    }

    private void UpdateSmartTypeSuggestion()
    {
        if (_focusPriceOnly || SmartTypeSuggestionButton is null)
            return;

        var selectedType = GetSelectedAssetType();
        _currentSuggestion = MarketAnalyticsHelper.DetectSuggestedAssetType(SymbolBox.Text, selectedType);
        if (_currentSuggestion is not null && _isCustomSymbolMode)
        {
            SmartTypeSuggestionButton.Content = $"→ {_currentSuggestion.ActionText}";
            SmartTypeSuggestionButton.Visibility = Visibility.Visible;
        }
        else
        {
            SmartTypeSuggestionButton.Visibility = Visibility.Collapsed;
        }
    }

    private void SmartTypeSuggestion_Click(object sender, RoutedEventArgs e)
    {
        if (_currentSuggestion is null)
            return;

        var customSym = GetActiveSymbol();
        _syncingUi = true;
        try
        {
            AssetTypeBox.SelectedValue = _currentSuggestion.SuggestedType;
            PopulateCatalogForAssetType(_currentSuggestion.SuggestedType);
            var catalogMatch = MarketSymbolCatalog.Find(customSym, _currentSuggestion.SuggestedType);
            if (catalogMatch is not null)
            {
                CatalogSymbolCombo.SelectedItem = CatalogSymbolCombo.Items.OfType<CatalogComboItem>()
                    .FirstOrDefault(c => c.Entry?.Symbol.Equals(catalogMatch.Symbol, StringComparison.OrdinalIgnoreCase) == true);
                SetCustomSymbolMode(false, focusBox: false);
                ApplyCatalogEntryFields(catalogMatch);
            }
            else
            {
                SelectCustomSentinelInCombo();
                SetSelectedCurrency(_currentSuggestion.PreferredCurrency);
            }
        }
        finally
        {
            _syncingUi = false;
        }

        if (!_isEditMode)
            ResetPriceAndCostForNewSelection();

        SmartTypeSuggestionButton.Visibility = Visibility.Collapsed;
        _currentSuggestion = null;
        if (_services is not null)
            _ = LoadChartAndQuoteAsync(applyFetchedPriceToForm: !_isEditMode, forceLiveRefresh: true);
    }

    private void ModalProChart_TimeframeRequested(object? sender, string rangeKey)
    {
        _modalRangeKey = rangeKey;
        if (_services is not null)
            _ = LoadChartAndQuoteAsync(applyFetchedPriceToForm: false, forceLiveRefresh: false);
    }

    private void ModalRefreshChart_Click(object sender, RoutedEventArgs e)
    {
        if (_services is not null)
            _ = LoadChartAndQuoteAsync(applyFetchedPriceToForm: !_focusPriceOnly && !_isEditMode, forceLiveRefresh: true);
    }

    private async void LookupSymbol_Click(object sender, RoutedEventArgs e)
    {
        await LoadChartAndQuoteAsync(applyFetchedPriceToForm: !_isEditMode, forceLiveRefresh: true);
    }

    private async Task LoadChartAndQuoteAsync(bool applyFetchedPriceToForm, bool forceLiveRefresh)
    {
        if (_services is null)
            return;

        _lookupCts?.Cancel();
        _lookupCts?.Dispose();
        _lookupCts = null;
        var seq = ++_modalChartRequestSeq;
        var requestedRangeKey = _modalRangeKey;

        var symbol = GetActiveSymbol();
        if (symbol.Length is < 1 or > 24)
        {
            ModalProChart.SetLoading(false);
            if (forceLiveRefresh)
                ShowLookupStatus("Önce geçerli bir sembol girin (örn. THYAO, AAPL, BTC, AFT, GAU).", isError: true);
            return;
        }

        var currency = GetSelectedCurrency();
        var assetType = GetSelectedAssetType();
        var assetKey = MarketPriceHistoryStore.BuildAssetKey(symbol, assetType, currency);
        var isPrivacy = _services.AppSecurityService.IsPrivacyModeEnabled;
        var avgCost = TurkishAmountParser.TryParse(AverageCostBox.Text, out var parsedCost) && parsedCost > 0m
            ? parsedCost
            : (decimal?)null;

        // 0. Instant 0ms hit from 90s in-memory OHLCV cache
        if (!forceLiveRefresh && _services.ChartSeriesCache.TryGet(symbol, assetType, currency, requestedRangeKey, out var memCached)
            && memCached is not null)
        {
            var effectivePrice = memCached.Quote.Price > 0m ? memCached.Quote.Price : memCached.History[^1].ClosePrice;
            if (applyFetchedPriceToForm && effectivePrice > 0m)
            {
                ApplyFetchedPrices(effectivePrice, updateAverageCostIfAuto: !_isEditMode && !_userEditedAverageCost);
                avgCost = TurkishAmountParser.TryParse(AverageCostBox.Text, out var updatedCost) && updatedCost > 0m
                    ? updatedCost
                    : avgCost;
            }
            var memMeta = new MarketQuoteMetadata(
                memCached.Quote.Symbol, assetType, memCached.Quote.CurrencyCode, memCached.Quote.Price,
                memCached.Quote.PreviousClose, memCached.Quote.DailyChangePercent, memCached.Quote.Source,
                memCached.Quote.DelayBadge, memCached.Quote.UpdatedAtUtc, memCached.Quote.ResolvedName);
            _lastModalAssetKey = assetKey;
            ModalProChart.SetLoading(false);
            UpdateModalHeaderVisuals(symbol, NameBox.Text, assetType, currency, effectivePrice, memMeta);
            BindModalChartAndMetrics(memCached.History, currency, memCached.HasOhlc, memCached.IsIntraday, avgCost, isPrivacy, memCached.Quote.UpdatedAtUtc);
            ShowLookupStatus($"Önbellekten yüklendi ({memCached.Quote.Source} · {memCached.Quote.DelayBadge})", isError: false, isSuccess: true);
            return;
        }

        // 1. Immediate synchronous check against local SQLite cache (instant rendering in Demo / cached mode)
        var historyStore = _services.CreateMarketPriceHistoryStore();
        var days = requestedRangeKey switch
        {
            "1G" => 7,
            "1H" => 7,
            "1A" => 30,
            "3A" => 90,
            _ => 365
        };
        var cachedHistory = historyStore.LoadHistory(symbol, assetType, currency, days);
        var allQuotes = historyStore.LoadAllQuoteMetadata();
        allQuotes.TryGetValue(assetKey, out var cachedQuote);
        var hasCachedChart = cachedHistory.Count >= 2;
        if (hasCachedChart && requestedRangeKey != "1G")
        {
            var effectivePrice = cachedQuote?.Price ?? cachedHistory[^1].ClosePrice;
            if (applyFetchedPriceToForm && effectivePrice > 0m)
            {
                ApplyFetchedPrices(effectivePrice, updateAverageCostIfAuto: !_isEditMode && !_userEditedAverageCost);
                avgCost = TurkishAmountParser.TryParse(AverageCostBox.Text, out var updatedCost) && updatedCost > 0m
                    ? updatedCost
                    : avgCost;
            }

            var dbQuote = new MarketPriceQuote(
                symbol, currency, effectivePrice,
                cachedQuote?.SourceName ?? "Önbellek",
                cachedQuote?.LastUpdatedUtc ?? DateTime.UtcNow,
                cachedQuote?.PreviousClose,
                cachedQuote?.DailyChangePercent,
                cachedQuote?.DelayBadge ?? "Kayıtlı",
                cachedQuote?.ResolvedName);
            _services.ChartSeriesCache.Set(symbol, assetType, currency, requestedRangeKey,
                new MarketAssetSnapshot(dbQuote, cachedHistory, assetType != InvestmentAssetType.Fund, false));

            _lastModalAssetKey = assetKey;
            ModalProChart.SetLoading(false);
            UpdateModalHeaderVisuals(symbol, NameBox.Text, assetType, currency, effectivePrice, cachedQuote);
            BindModalChartAndMetrics(cachedHistory, currency, assetType != InvestmentAssetType.Fund, isIntraday: false, avgCost, isPrivacy, cachedQuote?.LastUpdatedUtc);

            if (!forceLiveRefresh)
            {
                ShowLookupStatus(cachedQuote is not null
                    ? $"Önbellekten yüklendi ({cachedQuote.SourceName} · {cachedQuote.DelayBadge})"
                    : "Kayıtlı fiyat tarihçesi yüklendi.", isError: false, isSuccess: true);
                return;
            }
        }
        else if (!string.Equals(_lastModalAssetKey, assetKey, StringComparison.OrdinalIgnoreCase))
        {
            ModalProChart.SetSeries([], currency, assetType != InvestmentAssetType.Fund, requestedRangeKey == "1G", avgCost, isPrivacy, requestedRangeKey);
            UpdateModalMetrics([], currency, null);
        }

        // FixedIncome / deposit items are manual valuation instruments without remote ticker lookup unless explicitly cached
        if (assetType == InvestmentAssetType.FixedIncome && !hasCachedChart)
        {
            ModalProChart.SetLoading(false);
            return;
        }

        var cts = new CancellationTokenSource();
        _lookupCts = cts;
        var token = cts.Token;

        SetLookupBusy(true, symbol);
        ModalProChart.SetLoading(true);

        try
        {
            var marketService = _services.CreateMarketDataService();
            var snapshot = requestedRangeKey == "1G"
                ? await marketService.FetchIntradayHistoryAsync(symbol, assetType, currency, token)
                : await marketService.LookupSymbolAsync(symbol, assetType, currency, token);

            if (token.IsCancellationRequested
                || seq != _modalChartRequestSeq
                || !symbol.Equals(GetActiveSymbol(), StringComparison.OrdinalIgnoreCase)
                || assetType != GetSelectedAssetType()
                || !string.Equals(requestedRangeKey, _modalRangeKey, StringComparison.OrdinalIgnoreCase))
                return;

            if (snapshot is null || snapshot.Quote.Price <= 0m)
            {
                if (!hasCachedChart)
                    ShowLookupStatus($"{symbol} için canlı fiyat alınamadı; tutarları elle girebilirsiniz.", isError: true);
                return;
            }

            historyStore.UpsertSnapshotBatch([(assetType, snapshot)]);
            var cutoff = DateTime.Today.AddDays(-days);
            var slicedHistory = snapshot.IsIntraday
                ? snapshot.History
                : (snapshot.History.Where(p => p.Date.Date >= cutoff).ToList() is { Count: >= 2 } sl ? sl : snapshot.History);
            var rangedSnapshot = new MarketAssetSnapshot(snapshot.Quote, slicedHistory, snapshot.HasOhlc, snapshot.IsIntraday);
            _services.ChartSeriesCache.Set(symbol, assetType, currency, requestedRangeKey, rangedSnapshot);
            _lastModalAssetKey = assetKey;

            var q = snapshot.Quote;
            if (applyFetchedPriceToForm && !_focusPriceOnly)
            {
                if (!string.IsNullOrWhiteSpace(q.CurrencyCode) && MarketSymbolCatalog.IsSupportedCurrency(q.CurrencyCode))
                {
                    _syncingUi = true;
                    try { SetSelectedCurrency(q.CurrencyCode); }
                    finally { _syncingUi = false; }
                    currency = GetSelectedCurrency();
                }

                if (_isCustomSymbolMode && string.IsNullOrWhiteSpace(NameBox.Text) && !string.IsNullOrWhiteSpace(q.ResolvedName))
                    NameBox.Text = q.ResolvedName.Length > 120 ? q.ResolvedName[..120] : q.ResolvedName;

                ApplyFetchedPrices(q.Price, updateAverageCostIfAuto: !_isEditMode && !_userEditedAverageCost);
                avgCost = TurkishAmountParser.TryParse(AverageCostBox.Text, out var refreshedCost) && refreshedCost > 0m
                    ? refreshedCost
                    : avgCost;
            }
            else if (applyFetchedPriceToForm && _focusPriceOnly)
            {
                ApplyFetchedPrices(q.Price, updateAverageCostIfAuto: false);
            }

            var liveMeta = new MarketQuoteMetadata(
                q.Symbol,
                assetType,
                q.CurrencyCode,
                q.Price,
                q.PreviousClose,
                q.DailyChangePercent,
                q.Source,
                q.DelayBadge,
                q.UpdatedAtUtc,
                q.ResolvedName);

            UpdateModalHeaderVisuals(symbol, NameBox.Text, assetType, currency, q.Price, liveMeta);
            BindModalChartAndMetrics(rangedSnapshot.History, currency, rangedSnapshot.HasOhlc, rangedSnapshot.IsIntraday, avgCost, isPrivacy, q.UpdatedAtUtc);

            var pctText = q.DailyChangePercent.HasValue
                ? $" · Günlük {(q.DailyChangePercent.Value > 0m ? "+" : string.Empty)}{q.DailyChangePercent.Value:0.##}%"
                : string.Empty;
            ShowLookupStatus($"Doğrulandı ({q.Source} · {q.DelayBadge}): {FormatPriceInput(q.Price)} {q.CurrencyCode}{pctText}", isError: false, isSuccess: true);
            UpdateLivePreview();
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer asset choice or window close
        }
        catch (Exception ex)
        {
            if (seq == _modalChartRequestSeq && !hasCachedChart)
                ShowLookupStatus($"Fiyat sorgusu başarısız: {ex.Message}", isError: true);
        }
        finally
        {
            if (seq == _modalChartRequestSeq)
            {
                ModalProChart.SetLoading(false);
                SetLookupBusy(false, symbol);
            }
        }
    }

    private void ApplyFetchedPrices(decimal price, bool updateAverageCostIfAuto)
    {
        var priceStr = FormatPriceInput(price);
        _programmaticNumericUpdate = true;
        try
        {
            CurrentPriceBox.Text = priceStr;
            if (updateAverageCostIfAuto)
                AverageCostBox.Text = priceStr;
        }
        finally
        {
            _programmaticNumericUpdate = false;
        }
    }

    private void SetLookupBusy(bool busy, string symbol)
    {
        if (ModalLookupProgressBar is not null)
            ModalLookupProgressBar.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
        if (ModalRefreshChartButton is not null)
            ModalRefreshChartButton.IsEnabled = !busy && _services is not null;
        if (LookupSymbolButton is not null)
        {
            LookupSymbolButton.IsEnabled = !busy && _services is not null;
            LookupSymbolButton.Content = busy
                ? TryFindResource("Str.InvestmentDialog.LookupBusy") ?? "Aranıyor..."
                : TryFindResource("Str.InvestmentDialog.LookupBtn") ?? "Fiyat Getir / Doğrula";
        }
        if (busy)
            ShowLookupStatus($"{symbol} için piyasa verisi yükleniyor...", isError: false);
    }

    private void BindModalChartAndMetrics(
        IReadOnlyList<MarketPricePoint> history,
        string currencyCode,
        bool hasOhlc,
        bool isIntraday,
        decimal? avgCost,
        bool isPrivacy,
        DateTime? updatedUtc)
    {
        ModalProChart.SetSeries(history, currencyCode, hasOhlc, isIntraday, avgCost, isPrivacy, _modalRangeKey);
        UpdateModalMetrics(history, currencyCode, updatedUtc);
    }

    private void UpdateModalHeaderVisuals(
        string symbol,
        string assetName,
        InvestmentAssetType assetType,
        string currencyCode,
        decimal? price,
        MarketQuoteMetadata? quote)
    {
        var cleanSymbol = string.IsNullOrWhiteSpace(symbol) ? "—" : symbol.Trim().ToUpperInvariant();
        ModalSymbolBadgeText.Text = cleanSymbol;
        ModalAssetNameText.Text = string.IsNullOrWhiteSpace(assetName)
            ? (quote?.ResolvedName ?? cleanSymbol)
            : assetName;

        var catalogEntry = MarketSymbolCatalog.Find(cleanSymbol, assetType);
        var groupLabel = catalogEntry?.MarketGroup ?? InvestmentAssetTypes.ToLabel(assetType);
        ModalSourceText.Text = quote is not null
            ? $"{groupLabel} · {quote.SourceName} · {quote.DelayBadge}"
            : $"{groupLabel} · {InvestmentAssetTypes.ToLabel(assetType)}";

        var isPrivacy = _services?.AppSecurityService.IsPrivacyModeEnabled ?? false;
        ModalHeroCurrencyText.Text = currencyCode;

        if (price is > 0m)
        {
            ModalHeroPriceText.Text = isPrivacy
                ? _services!.AppSecurityService.FormatMoney(price.Value, currencyCode)
                : FormatUnitMoney(price.Value, currencyCode);
        }
        else if (TurkishAmountParser.TryParse(CurrentPriceBox.Text, out var boxPrice) && boxPrice > 0m)
        {
            ModalHeroPriceText.Text = isPrivacy
                ? _services!.AppSecurityService.FormatMoney(boxPrice, currencyCode)
                : FormatUnitMoney(boxPrice, currencyCode);
        }
        else
        {
            ModalHeroPriceText.Text = "—";
        }

        if (quote?.DailyChangePercent is { } dailyPct)
        {
            var sign = dailyPct > 0m ? "+" : string.Empty;
            ModalHeroChangeText.Text = $"{sign}{dailyPct:0.##}%";
            ModalHeroChangeText.Foreground = dailyPct >= 0m
                ? (Brush)FindResource("Theme.Income")
                : (Brush)FindResource("Theme.Expense");
        }
        else
        {
            ModalHeroChangeText.Text = string.Empty;
        }
    }

    private void UpdateModalMetrics(IReadOnlyList<MarketPricePoint> history, string currencyCode, DateTime? updatedUtc)
    {
        var isPrivacy = _services?.AppSecurityService.IsPrivacyModeEnabled ?? false;
        var metrics = MarketAnalyticsHelper.CalculateRangeMetrics(history);
        if (metrics is not null)
        {
            ModalHighText.Text = isPrivacy ? "•••" : FormatUnitMoney(metrics.PeriodHigh, currencyCode);
            ModalLowText.Text = isPrivacy ? "•••" : FormatUnitMoney(metrics.PeriodLow, currencyCode);
            var sign = metrics.PeriodChangePercent > 0m ? "+" : string.Empty;
            ModalPeriodChangeText.Text = $"{sign}{metrics.PeriodChangePercent:0.##}%";
            ModalPeriodChangeText.Foreground = metrics.PeriodChangePercent >= 0m
                ? (Brush)FindResource("Theme.Income")
                : (Brush)FindResource("Theme.Expense");
        }
        else
        {
            ModalHighText.Text = "—";
            ModalLowText.Text = "—";
            ModalPeriodChangeText.Text = "—";
            ModalPeriodChangeText.Foreground = (Brush)FindResource("Theme.TextSecondary");
        }

        ModalLastUpdateText.Text = updatedUtc.HasValue
            ? updatedUtc.Value.ToLocalTime().ToString("dd.MM HH:mm", Tr)
            : "—";
    }

    private void ShowLookupStatus(string message, bool isError, bool isSuccess = false)
    {
        LookupStatusText.Text = message;
        LookupStatusText.Foreground = isError
            ? (Brush)FindResource("Theme.Expense")
            : isSuccess
                ? (Brush)FindResource("Theme.Income")
                : (Brush)FindResource("Theme.TextSecondary");
        LookupStatusText.Visibility = Visibility.Visible;
    }

    private void TitleBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left)
            DragMove();
    }

    private void NumericInput_Changed(object sender, TextChangedEventArgs e) => UpdateLivePreview();

    private void UpdateLivePreview()
    {
        if (!IsInitialized) return;

        var currency = GetSelectedCurrency();
        var isPrivacy = _services?.AppSecurityService.IsPrivacyModeEnabled ?? false;

        if (!TurkishAmountParser.TryParse(QuantityBox.Text, out var quantity) || quantity <= 0m
            || !TurkishAmountParser.TryParse(AverageCostBox.Text, out var cost) || cost <= 0m
            || !TurkishAmountParser.TryParse(CurrentPriceBox.Text, out var price) || price < 0m)
        {
            PreviewCostText.Text = "—";
            PreviewValueText.Text = "—";
            PreviewProfitText.Text = "—";
            PreviewProfitText.Foreground = (Brush)FindResource("Theme.TextSecondary");
            if (PreviewEmptyHintText is not null)
                PreviewEmptyHintText.Visibility = Visibility.Visible;
            return;
        }

        if (PreviewEmptyHintText is not null)
            PreviewEmptyHintText.Visibility = Visibility.Collapsed;

        var totalCost = quantity * cost;
        var marketValue = quantity * price;
        var profitLoss = marketValue - totalCost;
        var returnPct = totalCost > 0m ? (profitLoss / totalCost) * 100m : 0m;

        if (isPrivacy)
        {
            PreviewCostText.Text = _services!.AppSecurityService.FormatMoney(totalCost, currency);
            PreviewValueText.Text = _services!.AppSecurityService.FormatMoney(marketValue, currency);
            PreviewProfitText.Text = "•••";
        }
        else
        {
            PreviewCostText.Text = FormatMoney(totalCost, currency);
            PreviewValueText.Text = FormatMoney(marketValue, currency);
            var sign = profitLoss > 0m ? "+" : string.Empty;
            PreviewProfitText.Text = $"{sign}{FormatMoney(profitLoss, currency)} ({sign}{returnPct:0.##}%)";
        }

        PreviewProfitText.Foreground = profitLoss > 0m
            ? (Brush)FindResource("Theme.Income")
            : profitLoss < 0m
                ? (Brush)FindResource("Theme.Expense")
                : (Brush)FindResource("Theme.TextSecondary");
    }

    private void Save_Click(object sender, RoutedEventArgs e)
    {
        ErrorText.Visibility = Visibility.Collapsed;

        var symbol = GetActiveSymbol();
        if (symbol.Length is < 1 or > 24)
        {
            ShowError("1 ile 24 karakter arasında geçerli bir sembol seçin veya girin (örn. THYAO, GAU, BTC).");
            if (_isCustomSymbolMode) SymbolBox.Focus();
            else CatalogSymbolCombo.Focus();
            return;
        }

        var name = (NameBox.Text ?? string.Empty).Trim();
        if (name.Length is < 1 or > 120)
        {
            ShowError("Varlık adı boş bırakılamaz ve en fazla 120 karakter olabilir.");
            NameBox.Focus();
            return;
        }

        var currency = GetSelectedCurrency();
        if (currency.Length != 3 || !currency.All(c => c is >= 'A' and <= 'Z'))
        {
            ShowError("Para birimi 3 harfli kod olmalıdır (örn. TRY, USD, EUR).");
            CurrencyBox.Focus();
            return;
        }

        if (!TurkishAmountParser.TryParse(QuantityBox.Text, out var quantity) || quantity <= 0m)
        {
            ShowError("Sıfırdan büyük geçerli bir adet / miktar girin (örn. 100 veya 0,25).");
            QuantityBox.Focus();
            return;
        }

        if (!TurkishAmountParser.TryParse(AverageCostBox.Text, out var averageCost) || averageCost <= 0m)
        {
            ShowError("Sıfırdan büyük geçerli bir ortalama alış fiyatı girin (örn. 245,50).");
            AverageCostBox.Focus();
            return;
        }

        if (!TurkishAmountParser.TryParse(CurrentPriceBox.Text, out var currentPrice) || currentPrice < 0m)
        {
            ShowError("Geçerli bir güncel piyasa fiyatı girin (0 veya pozitif).");
            CurrentPriceBox.Focus();
            return;
        }

        var assetType = GetSelectedAssetType();
        var purchaseDate = PurchaseDateBox.SelectedDate?.Date ?? DateTime.Today;
        var notes = (NotesBox.Text ?? string.Empty).Trim();

        Result = new InvestmentHoldingInput(
            symbol,
            name,
            assetType,
            quantity,
            averageCost,
            currentPrice,
            currency,
            purchaseDate,
            notes);
        DialogResult = true;
    }

    private void Cancel_Click(object sender, RoutedEventArgs e)
    {
        Result = null;
        DialogResult = false;
    }

    private void ShowError(string message)
    {
        ErrorText.Text = message;
        ErrorText.Visibility = Visibility.Visible;
    }

    private static string FormatPriceInput(decimal price) => price < 10m
        ? price.ToString("0.######", Tr)
        : price.ToString("0.####", Tr);

    private static string FormatMoney(decimal amount, string currency) =>
        currency == "TRY" ? amount.ToString("C2", Tr) : $"{amount.ToString("N2", Tr)} {currency}";

    private static string FormatUnitMoney(decimal amount, string currency)
    {
        var decimals = amount is > 0m and < 1m ? 6 : amount is > 0m and < 10m ? 4 : 2;
        var fmt = "N" + decimals.ToString(CultureInfo.InvariantCulture);
        return currency.Equals("TRY", StringComparison.OrdinalIgnoreCase)
            ? (decimals == 2 ? amount.ToString("C2", Tr) : $"₺{amount.ToString(fmt, Tr)}")
            : $"{amount.ToString(fmt, Tr)} {currency}";
    }

    private sealed record AssetTypeItem(InvestmentAssetType Type, string Label)
    {
        public override string ToString() => Label;
    }

    private sealed record CatalogComboItem(MarketCatalogEntry? Entry, string DisplayLabel, bool IsCustomSentinel)
    {
        public override string ToString() => DisplayLabel;
    }
}
