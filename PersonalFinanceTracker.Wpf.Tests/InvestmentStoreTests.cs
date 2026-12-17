using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

[Collection(WpfUiTestCollection.Name)]
public sealed class InvestmentStoreTests(WpfApplicationFixture wpf)
{
    [Fact]
    public void Load_OnSchemaFourDatabaseWithoutInvestmentsTable_ReturnsEmptyWithoutModifyingFile()
    {
        var root = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker.InvReadOnly", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root);
            var hashBefore = HashFile(path);

            var database = FinanceDatabase.ForTest(path, root);
            var holdings = new InvestmentStore(database, 1).Load();

            Assert.Empty(holdings);
            Assert.Equal(hashBefore, HashFile(path));
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void CrudAndQuickPriceUpdate_PersistCorrectly_CreateBackups_AndIsolateWorkspaces()
    {
        var root = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker.InvCrud", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root);
            var database = FinanceDatabase.ForTest(path, root);
            var businessId = new WorkspaceStore(database).Create("Yatırım Şirketi", WorkspaceType.Business);

            var personalStore = new InvestmentStore(database, 1);
            var businessStore = new InvestmentStore(database, businessId);

            var id = personalStore.Create(new InvestmentHoldingInput(
                "thyao", "Türk Hava Yolları", InvestmentAssetType.Stock, 100m, 250m, 310m, "try",
                new DateTime(2026, 6, 15), "Uzun vade"));

            businessStore.Create(new InvestmentHoldingInput(
                "GAU", "Gram Altın", InvestmentAssetType.GoldCommodity, 10m, 2800m, 3050m, "TRY",
                new DateTime(2026, 7, 1), string.Empty));

            var personalList = personalStore.Load();
            var businessList = businessStore.Load();

            var item = Assert.Single(personalList);
            Assert.Equal(id, item.Id);
            Assert.Equal("THYAO", item.Symbol);
            Assert.Equal("TRY", item.CurrencyCode);
            Assert.Equal(25000m, item.TotalCost);
            Assert.Equal(31000m, item.MarketValue);
            Assert.Equal(6000m, item.ProfitLoss);
            Assert.Equal(24m, item.ReturnPercent);

            Assert.Single(businessList);
            Assert.Equal("GAU", businessList[0].Symbol);

            personalStore.UpdateCurrentPrice(id, 325m);
            var repriced = Assert.Single(personalStore.Load());
            Assert.Equal(32500m, repriced.MarketValue);

            personalStore.Update(id, new InvestmentHoldingInput(
                "THYAO", "Türk Hava Yolları A.O.", InvestmentAssetType.Stock, 120m, 260m, 330m, "TRY",
                new DateTime(2026, 6, 15), "Ek alım"));
            var updated = Assert.Single(personalStore.Load());
            Assert.Equal("Türk Hava Yolları A.O.", updated.Name);
            Assert.Equal(120m, updated.Quantity);
            Assert.Equal(39600m, updated.MarketValue);

            personalStore.Delete(id);
            Assert.Empty(personalStore.Load());
            Assert.Single(businessStore.Load());

            var backups = Directory.GetFiles(Path.Combine(root, "Backups"), "transactions-*.db");
            Assert.True(backups.Length >= 4, "Every investment write should create a verified backup.");
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void Store_RejectsInvalidInputs()
    {
        var root = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker.InvVal", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root);
            var store = new InvestmentStore(FinanceDatabase.ForTest(path, root), 1);

            Assert.Throws<ArgumentException>(() => store.Create(new InvestmentHoldingInput(
                "   ", "Ad", InvestmentAssetType.Stock, 1m, 10m, 10m, "TRY", DateTime.Today, "")));
            Assert.Throws<ArgumentException>(() => store.Create(new InvestmentHoldingInput(
                "THYAO", "", InvestmentAssetType.Stock, 1m, 10m, 10m, "TRY", DateTime.Today, "")));
            Assert.Throws<ArgumentOutOfRangeException>(() => store.Create(new InvestmentHoldingInput(
                "THYAO", "Ad", InvestmentAssetType.Stock, 0m, 10m, 10m, "TRY", DateTime.Today, "")));
            Assert.Throws<ArgumentOutOfRangeException>(() => store.Create(new InvestmentHoldingInput(
                "THYAO", "Ad", InvestmentAssetType.Stock, 1m, 0m, 10m, "TRY", DateTime.Today, "")));
            Assert.Throws<ArgumentOutOfRangeException>(() => store.Create(new InvestmentHoldingInput(
                "THYAO", "Ad", InvestmentAssetType.Stock, 1m, 10m, -1m, "TRY", DateTime.Today, "")));
            Assert.Throws<ArgumentException>(() => store.Create(new InvestmentHoldingInput(
                "THYAO", "Ad", InvestmentAssetType.Stock, 1m, 10m, 10m, "TR1", DateTime.Today, "")));
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void PortfolioAnalyticsService_CalculatesTotalsProfitLossAllocationsAndBestPerformers()
    {
        var holdings = new[]
        {
            new InvestmentHolding(1, 1, "THYAO", "THY", InvestmentAssetType.Stock, 100m, 200m, 260m, "TRY", DateTime.Today, "", DateTime.UtcNow),
            new InvestmentHolding(2, 1, "GAU", "Gram Altın", InvestmentAssetType.GoldCommodity, 10m, 3000m, 2850m, "TRY", DateTime.Today, "", DateTime.UtcNow)
        };

        var summary = PortfolioAnalyticsService.Calculate(holdings);

        Assert.Equal(54500m, summary.TotalMarketValue);
        Assert.Equal(50000m, summary.TotalCost);
        Assert.Equal(4500m, summary.TotalProfitLoss);
        Assert.Equal(9m, summary.TotalReturnPercent);
        Assert.Equal(1, summary.ProfitableCount);
        Assert.Equal(1, summary.LossCount);
        Assert.Equal("THYAO", summary.BestPerformer?.Symbol);
        Assert.Equal("GAU", summary.WorstPerformer?.Symbol);
        Assert.Equal(2, summary.Allocations.Count);
        Assert.Equal(InvestmentAssetType.GoldCommodity, summary.Allocations[0].AssetType);
    }

    [Fact]
    public void InvestmentCsvExporter_FormatsTurkishCsvAndSanitizesFormulas()
    {
        var dir = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker.InvCsv", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var csvPath = Path.Combine(dir, "portfolio.csv");
        try
        {
            var holding = new InvestmentHolding(
                1, 1, "THYAO", "=HYPERLINK(\"http://evil\")", InvestmentAssetType.Stock,
                10m, 100m, 120m, "TRY", new DateTime(2026, 10, 1), "+SUM(A1)", DateTime.UtcNow);

            InvestmentCsvExporter.Export(csvPath, [holding]);
            var content = File.ReadAllText(csvPath);

            Assert.Contains("Sembol", content);
            Assert.Contains("\"'=HYPERLINK", content);
            Assert.Contains("\"'+SUM(A1)\"", content);
            Assert.Contains("1.200,00", content);
        }
        finally
        {
            if (Directory.Exists(dir)) Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void InvestmentsView_AndEntryDialog_RenderWithSamplePortfolio_AndCaptureVisualReview()
    {
        var root = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker.InvUi", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root);
            var database = FinanceDatabase.ForTest(path, root);
            var store = new InvestmentStore(database, 1);
            store.Create(new InvestmentHoldingInput("THYAO", "Türk Hava Yolları", InvestmentAssetType.Stock, 120m, 265m, 318m, "TRY", DateTime.Today.AddMonths(-4), "BIST30 ana pozisyon"));
            store.Create(new InvestmentHoldingInput("GAU", "Gram Altın", InvestmentAssetType.GoldCommodity, 18m, 2750m, 3120m, "TRY", DateTime.Today.AddMonths(-6), "Fiziki karşılık"));
            store.Create(new InvestmentHoldingInput("AFT", "Ak Portföy Yeni Teknolojiler Fonu", InvestmentAssetType.Fund, 4500m, 0.58m, 0.71m, "TRY", DateTime.Today.AddMonths(-2), "TEFAS"));
            store.Create(new InvestmentHoldingInput("USD", "Amerikan Doları", InvestmentAssetType.Currency, 1250m, 32.80m, 35.10m, "TRY", DateTime.Today.AddMonths(-3), "Nakit döviz"));
            store.Create(new InvestmentHoldingInput("BTC", "Bitcoin", InvestmentAssetType.Crypto, 0.015m, 3100000m, 2920000m, "TRY", DateTime.Today.AddDays(-20), "Soğuk cüzdan"));

            wpf.Invoke(() =>
            {
                var main = new MainWindow(database) { Width = 1920, Height = 1080 };
                try
                {
                    main.Show();
                    main.UpdateLayout();

                    var navButton = Assert.IsType<Button>(main.FindName("InvestmentsNavButton"));
                    navButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, navButton));
                    main.UpdateLayout();

                    var page = Assert.IsType<ContentControl>(main.FindName("InvestmentsPage"));
                    Assert.Equal(Visibility.Visible, page.Visibility);
                    var view = Assert.IsType<InvestmentsView>(page.Content);
                    view.UpdateLayout();

                    Assert.Contains("Yatırımlar", main.Title, StringComparison.Ordinal);
                    Assert.Equal(5, Assert.IsType<DataGrid>(view.FindName("HoldingsGrid")).Items.Count);
                    Assert.Equal("5 varlık", Assert.IsType<TextBlock>(view.FindName("HoldingCountLabel")).Text);
                    Assert.NotEqual("₺0,00", Assert.IsType<TextBlock>(view.FindName("TotalValueText")).Text);
                    Assert.Contains("4 kârda · 1 zararda", Assert.IsType<TextBlock>(view.FindName("HoldingBreakdownText")).Text);

                    CaptureWindow(main, "investments-1920x1080.png");
                    main.Width = 1366;
                    main.Height = 768;
                    main.UpdateLayout();
                    CaptureWindow(main, "investments-1366x768.png");

                    var dialog = new InvestmentEntryWindow { Owner = main };
                    try
                    {
                        dialog.Show();
                        dialog.UpdateLayout();
                        Assert.IsType<TextBox>(dialog.FindName("SymbolBox")).Text = "ASELS";
                        Assert.IsType<TextBox>(dialog.FindName("NameBox")).Text = "Aselsan";
                        Assert.IsType<TextBox>(dialog.FindName("QuantityBox")).Text = "50";
                        Assert.IsType<TextBox>(dialog.FindName("AverageCostBox")).Text = "60";
                        Assert.IsType<TextBox>(dialog.FindName("CurrentPriceBox")).Text = "75";
                        dialog.UpdateLayout();

                        var previewProfit = Assert.IsType<TextBlock>(dialog.FindName("PreviewProfitText")).Text;
                        Assert.Contains("+25%", previewProfit);
                    }
                    finally { dialog.Close(); }
                }
                finally { main.Close(); }
            });
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void PortfolioAnalyticsService_SeparatesCurrenciesWithoutCrossCurrencySumming()
    {
        var mixed = new[]
        {
            new InvestmentHolding(1, 1, "THYAO", "THY", InvestmentAssetType.Stock, 10m, 200m, 250m, "TRY", DateTime.Today, "", DateTime.UtcNow),
            new InvestmentHolding(2, 1, "AAPL", "Apple", InvestmentAssetType.Stock, 5m, 100m, 140m, "USD", DateTime.Today, "", DateTime.UtcNow),
            new InvestmentHolding(3, 1, "MSFT", "Microsoft", InvestmentAssetType.Stock, 2m, 400m, 350m, "USD", DateTime.Today, "", DateTime.UtcNow)
        };

        var defaultSummary = PortfolioAnalyticsService.Calculate(mixed);
        Assert.Equal("TRY", defaultSummary.ActiveCurrency);
        Assert.Equal(["TRY", "USD"], defaultSummary.Currencies);
        Assert.Equal(2, defaultSummary.ByCurrency.Count);
        Assert.Equal(2500m, defaultSummary.TotalMarketValue);
        Assert.Equal(2000m, defaultSummary.TotalCost);
        Assert.Equal(500m, defaultSummary.TotalProfitLoss);
        Assert.Equal(1, defaultSummary.HoldingCount);
        Assert.Equal(1, defaultSummary.ProfitableCount);
        Assert.Equal(0, defaultSummary.LossCount);
        Assert.Equal("THYAO", defaultSummary.BestPerformer?.Symbol);
        Assert.Single(defaultSummary.Allocations);

        var usdSummary = PortfolioAnalyticsService.Calculate(mixed, "usd");
        Assert.Equal("USD", usdSummary.ActiveCurrency);
        Assert.Equal(1400m, usdSummary.TotalMarketValue);
        Assert.Equal(1300m, usdSummary.TotalCost);
        Assert.Equal(100m, usdSummary.TotalProfitLoss);
        Assert.Equal(2, usdSummary.HoldingCount);
        Assert.Equal(1, usdSummary.ProfitableCount);
        Assert.Equal(1, usdSummary.LossCount);
        Assert.Equal("AAPL", usdSummary.BestPerformer?.Symbol);
        Assert.Equal("MSFT", usdSummary.WorstPerformer?.Symbol);

        var foreignOnly = new[]
        {
            new InvestmentHolding(10, 1, "AAPL", "Apple", InvestmentAssetType.Stock, 2m, 100m, 120m, "USD", DateTime.Today, "", DateTime.UtcNow),
            new InvestmentHolding(11, 1, "SAP", "SAP", InvestmentAssetType.Stock, 3m, 200m, 210m, "EUR", DateTime.Today, "", DateTime.UtcNow)
        };
        var foreignSummary = PortfolioAnalyticsService.Calculate(foreignOnly);
        Assert.Equal("EUR", foreignSummary.ActiveCurrency);
        Assert.Equal(630m, foreignSummary.TotalMarketValue);
        Assert.Equal(2, foreignSummary.ByCurrency.Count);
        Assert.Equal(240m, PortfolioAnalyticsService.Calculate(foreignOnly, "USD").TotalMarketValue);
    }

    [Fact]
    public void InvestmentsView_MultiCurrencyFilter_SwitchesKpisAndGridCleanly()
    {
        var root = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker.InvMultiUi", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: true);
            var database = FinanceDatabase.ForTest(path, root);

            wpf.Invoke(() =>
            {
                var view = new InvestmentsView(new WorkspaceContext(), database);
                view.UpdateLayout();

                Assert.Equal(4, Assert.IsType<DataGrid>(view.FindName("HoldingsGrid")).Items.Count);
                Assert.Contains("USD", Assert.IsType<TextBlock>(view.FindName("CurrencySubtitleText")).Text, StringComparison.Ordinal);

                var currencyFilter = Assert.IsType<ComboBox>(view.FindName("CurrencyFilter"));
                var usdIndex = Enumerable.Range(0, currencyFilter.Items.Count)
                    .First(i => string.Equals(currencyFilter.Items[i]?.ToString(), "USD", StringComparison.OrdinalIgnoreCase));
                currencyFilter.SelectedIndex = usdIndex;
                view.UpdateLayout();

                Assert.Single(Assert.IsType<DataGrid>(view.FindName("HoldingsGrid")).Items);
                Assert.Contains("USD", Assert.IsType<TextBlock>(view.FindName("TotalValueText")).Text, StringComparison.Ordinal);
                Assert.Contains("USD", Assert.IsType<TextBlock>(view.FindName("AllocationSubtitleText")).Text, StringComparison.Ordinal);
            });
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    [Fact]
    public void OverviewAndReports_IntegrateInvestmentsIntoDashboardAndNetWorth()
    {
        var root = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker.InvIntegrationUi", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: true);
            var database = FinanceDatabase.ForTest(path, root);

            wpf.Invoke(() =>
            {
                var main = new MainWindow(database) { Width = 1440, Height = 900 };
                try
                {
                    main.Show();
                    main.UpdateLayout();

                    var invContent = Assert.IsType<Grid>(main.FindName("InvestmentSummaryContent"));
                    Assert.Equal(Visibility.Visible, invContent.Visibility);
                    var invValue = Assert.IsType<TextBlock>(main.FindName("OverviewInvestmentValueText")).Text;
                    Assert.NotEqual("₺0,00", invValue);
                    Assert.Contains("USD", Assert.IsType<TextBlock>(main.FindName("OverviewInvestmentCurrencyNote")).Text, StringComparison.Ordinal);

                    var reportsButton = Assert.IsType<Button>(main.FindName("ReportsNavButton"));
                    reportsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, reportsButton));
                    main.UpdateLayout();

                    var reportsPage = Assert.IsType<ContentControl>(main.FindName("ReportsPage"));
                    var reportsView = Assert.IsType<ReportsView>(reportsPage.Content);
                    reportsView.UpdateLayout();

                    var positionText = Assert.IsType<TextBlock>(reportsView.FindName("AccountPositionText")).Text;
                    Assert.Contains("TRY:", positionText, StringComparison.Ordinal);
                    Assert.Contains("USD:", positionText, StringComparison.Ordinal);
                    Assert.Contains("Yatırım", positionText, StringComparison.Ordinal);
                    Assert.Contains("Net varlık", positionText, StringComparison.Ordinal);
                }
                finally { main.Close(); }
            });
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }

    private static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static void CaptureWindow(Window window, string fileName)
    {
        window.UpdateLayout();
        var width = Math.Max(1, (int)Math.Ceiling(window.ActualWidth));
        var height = Math.Max(1, (int)Math.Ceiling(window.ActualHeight));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        var outputDirectory = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker-VisualReview");
        Directory.CreateDirectory(outputDirectory);
        using var output = File.Create(Path.Combine(outputDirectory, fileName));
        encoder.Save(output);
    }
}
