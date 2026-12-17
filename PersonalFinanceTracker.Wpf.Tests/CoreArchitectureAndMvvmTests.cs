using System.ComponentModel;
using System.IO;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

public sealed class CoreArchitectureAndMvvmTests
{
    [Fact]
    public void CoreAssembly_HasZeroWpfOrWindowsUiDependencies()
    {
        var referencedNames = typeof(FinanceDatabase).Assembly
            .GetReferencedAssemblies()
            .Select(a => a.Name ?? string.Empty)
            .ToList();

        Assert.NotEmpty(referencedNames);
        foreach (var name in referencedNames)
        {
            Assert.False(name.StartsWith("Presentation", StringComparison.OrdinalIgnoreCase), $"Unexpected WPF dependency: {name}");
            Assert.False(name.StartsWith("WindowsBase", StringComparison.OrdinalIgnoreCase), $"Unexpected WPF dependency: {name}");
            Assert.False(name.StartsWith("System.Windows.Forms", StringComparison.OrdinalIgnoreCase), $"Unexpected WinForms dependency: {name}");
            Assert.False(name.StartsWith("System.Xaml", StringComparison.OrdinalIgnoreCase), $"Unexpected XAML dependency: {name}");
        }
    }

    [Fact]
    public void FinanceServiceContainer_ResolvesCoreServices_SupportsIServiceProvider_AndIsolatesDatabase()
    {
        var root = CreateTempRoot("DiContainer");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            var database = FinanceDatabase.ForTest(path, root);
            var container = FinanceServiceContainer.CreateForDatabase(database);
            IServiceProvider provider = container;

            Assert.Same(container, provider.GetService(typeof(IFinanceServices)));
            Assert.Same(database, container.GetRequiredService<FinanceDatabase>());
            Assert.Same(container.WorkspaceContext, container.GetRequiredService<WorkspaceContext>());
            Assert.NotNull(container.GetRequiredService<FinancialReportService>());
            Assert.NotNull(container.GetRequiredService<AdvancedFinancialAnalysisService>());
            Assert.NotNull(container.GetRequiredService<FinancialProjectionService>());
            Assert.NotNull(container.GetRequiredService<ReportsViewModel>());
            Assert.NotNull(container.GetRequiredService<InvestmentsViewModel>());
            Assert.True(container.Database.IsTestDatabase);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task ObservableObject_AndCommands_NotifyPropertyChanges_AndBlockReentrantAsyncExecution()
    {
        var sample = new SampleObservable();
        var notifications = new List<string?>();
        sample.PropertyChanged += (_, e) => notifications.Add(e.PropertyName);

        sample.Title = "İlk";
        sample.Title = "İlk"; // Same value should not notify again
        sample.Title = "İkinci";
        Assert.Equal(["Title", "Title"], notifications);

        var gate = false;
        var executed = 0;
        var relay = new RelayCommand(() => executed++, () => gate);
        Assert.False(relay.CanExecute(null));
        relay.Execute(null);
        Assert.Equal(0, executed);

        gate = true;
        relay.RaiseCanExecuteChanged();
        Assert.True(relay.CanExecute(null));
        relay.Execute(null);
        Assert.Equal(1, executed);

        var tcs = new TaskCompletionSource();
        var asyncRuns = 0;
        var asyncCommand = new AsyncRelayCommand(async () =>
        {
            asyncRuns++;
            await tcs.Task;
        });

        var firstRun = asyncCommand.ExecuteAsync();
        Assert.True(asyncCommand.IsExecuting);
        Assert.False(asyncCommand.CanExecute(null));

        await asyncCommand.ExecuteAsync(); // Re-entrant call must be ignored while executing
        Assert.Equal(1, asyncRuns);

        tcs.SetResult();
        await firstRun;
        Assert.False(asyncCommand.IsExecuting);
        Assert.True(asyncCommand.CanExecute(null));
    }

    [Fact]
    public void ReportsViewModel_RunsHeadlessWithoutWpf_ValidatesDates_ComputesForecast_AndSavesSnapshot()
    {
        var root = CreateTempRoot("HeadlessReportsVm");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: true);
            var container = FinanceServiceContainer.CreateForDatabase(FinanceDatabase.ForTest(path, root));
            var vm = container.GetRequiredService<ReportsViewModel>();

            vm.Refresh();
            Assert.Null(vm.RangeError);
            Assert.NotNull(vm.CurrentReport);
            Assert.NotNull(vm.LastAnalysis);
            Assert.NotNull(vm.LastForecast);
            Assert.Equal(6, vm.LastForecast!.Months.Count);
            Assert.True(vm.Snapshots.Count >= 4);
            Assert.True(vm.ShowNetWorthTrendChart);

            vm.SetRange(DateTime.Today.AddDays(5), DateTime.Today);
            Assert.NotNull(vm.RangeError);

            vm.ThisMonthCommand.Execute(null);
            Assert.Null(vm.RangeError);

            vm.SaveSnapshotCommand.Execute(null);
            Assert.Contains("Bugünkü konsolide TRY net varlık", vm.StatusMessage, StringComparison.Ordinal);

            var html = ExecutiveReportHtmlExporter.BuildHtml(vm.BuildExecutiveReportData());
            Assert.Contains("<svg", html, StringComparison.Ordinal);
            Assert.Contains("Yönetici Finans Raporu", html, StringComparison.Ordinal);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task InvestmentsViewModel_RunsHeadlessWithoutWpf_FiltersByCurrency_AndRefreshesPricesViaCommand()
    {
        var root = CreateTempRoot("HeadlessInvestmentsVm");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: true);
            var stubProvider = new StubMarketDataProvider(
                new Dictionary<string, MarketPriceQuote>(StringComparer.OrdinalIgnoreCase)
                {
                    ["THYAO"] = new("THYAO", "TRY", 412.50m, "TestProvider", DateTime.UtcNow)
                },
                [new ExchangeRateQuote("USD", "TRY", 36.25m, "TestFx", DateTime.UtcNow)]);

            var container = FinanceServiceContainer.CreateForDatabase(
                FinanceDatabase.ForTest(path, root),
                marketDataProvider: stubProvider);

            var vm = container.GetRequiredService<InvestmentsViewModel>();
            var changedProperties = new List<string?>();
            vm.PropertyChanged += (_, e) => changedProperties.Add(e.PropertyName);

            vm.Refresh();
            Assert.True(vm.AllHoldings.Count >= 2);
            Assert.Contains(nameof(InvestmentsViewModel.AllHoldings), changedProperties);

            vm.SelectedCurrency = "USD";
            Assert.All(vm.FilteredHoldings, h => Assert.Equal("USD", h.CurrencyCode));
            vm.SelectedCurrency = null;

            await vm.RefreshMarketDataCommand.ExecuteAsync();
            Assert.False(vm.IsRefreshingPrices);
            Assert.Contains("güncellendi", vm.StatusMessage, StringComparison.Ordinal);
            Assert.Equal(412.50m, vm.AllHoldings.First(h => h.Symbol == "THYAO").CurrentPrice);
        }
        finally
        {
            Cleanup(root);
        }
    }

    private sealed class SampleObservable : ObservableObject
    {
        private string _title = string.Empty;
        public string Title
        {
            get => _title;
            set => SetProperty(ref _title, value);
        }
    }

    private sealed class StubMarketDataProvider(
        IReadOnlyDictionary<string, MarketPriceQuote> prices,
        IReadOnlyList<ExchangeRateQuote> rates) : IMarketDataProvider
    {
        public Task<IReadOnlyList<ExchangeRateQuote>> FetchExchangeRatesAsync(
            IReadOnlyCollection<string> currencies,
            string targetCurrency = "TRY",
            CancellationToken cancellationToken = default)
            => Task.FromResult(rates);

        public Task<MarketPriceQuote?> FetchAssetPriceAsync(
            InvestmentHolding holding,
            IReadOnlyList<ExchangeRateQuote> knownRates,
            CancellationToken cancellationToken = default)
            => Task.FromResult(prices.TryGetValue(holding.Symbol, out var quote) ? quote : null);
    }

    private static string CreateTempRoot(string prefix)
    {
        var root = Path.Combine(Path.GetTempPath(), $"PersonalFinanceTracker.{prefix}", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void Cleanup(string root)
    {
        try
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
        catch (IOException) { }
    }
}
