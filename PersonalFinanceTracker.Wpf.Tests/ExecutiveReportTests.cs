using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

[Collection(WpfUiTestCollection.Name)]
public sealed class ExecutiveReportTests(WpfApplicationFixture wpf)
{
    [Fact]
    public void ExecutiveReportHtmlExporter_GeneratesCompleteReportWithInlineSvgAndEscapesHtml()
    {
        var today = new DateTime(2026, 12, 8);
        var start = new DateTime(2026, 12, 1);
        var report = new FinancialReportResult(
            start,
            today,
            85_000m,
            32_000m,
            53_000m,
            14,
            8_357.14m,
            [new MonthlyFinancialReport(start, 85_000m, 32_000m)],
            [new CategoryFinancialReport("<script>alert(1)</script>", 12_000m, 37.5m, 5)]);

        var analysis = new AdvancedFinancialAnalysis(
            start.AddMonths(-1),
            start.AddDays(-1),
            80_000m,
            30_000m,
            50_000m,
            new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase) { ["TRY"] = 180_000m, ["USD"] = 2_500m },
            new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase) { ["TRY"] = 12_000m },
            new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase) { ["TRY"] = 168_000m, ["USD"] = 2_500m },
            85_000m,
            25_000m,
            25_000m,
            32_000m,
            8_500m,
            [new AdvancedCategoryComparison("<script>alert(1)</script>", 12_000m, 9_500m, 2_500m, 5)],
            new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase) { ["TRY"] = 220_000m, ["USD"] = 5_000m },
            new Dictionary<string, decimal>(StringComparer.OrdinalIgnoreCase) { ["TRY"] = 388_000m, ["USD"] = 7_500m },
            new ConsolidatedNetWorthSummary("TRY", 650_500m, 2, [], today.AddHours(-1)));

        var forecast = new FinancialForecastReport(
            [
                new CashflowProjectionMonth(new DateTime(2027, 1, 1), 85_000m, 30_000m, 55_000m, 223_000m),
                new CashflowProjectionMonth(new DateTime(2027, 2, 1), 85_000m, 31_000m, 54_000m, 277_000m),
                new CashflowProjectionMonth(new DateTime(2027, 3, 1), 85_000m, 30_000m, 55_000m, 332_000m),
                new CashflowProjectionMonth(new DateTime(2027, 4, 1), 85_000m, 30_500m, 54_500m, 386_500m),
                new CashflowProjectionMonth(new DateTime(2027, 5, 1), 85_000m, 30_000m, 55_000m, 441_500m),
                new CashflowProjectionMonth(new DateTime(2027, 6, 1), 85_000m, 32_000m, 53_000m, 494_500m)
            ],
            [
                new FinancialInsight("Güçlü Tasarruf Oranı (%62)", "Son 3 ayda gelirinizin %62'sini korudunuz.", FinancialInsightSeverity.Positive),
                new FinancialInsight("Acil Durum Fonu Sağlam", "Likit nakdiniz yaklaşık 5,6 aylık giderinizi karşılıyor.", FinancialInsightSeverity.Info)
            ],
            31_000m,
            5.6m,
            62m);

        var snapshots = new List<NetWorthSnapshot>
        {
            new(1, new DateTime(2026, 9, 1), 120_000m, 180_000m, 15_000m, 285_000m, today),
            new(1, new DateTime(2026, 10, 1), 140_000m, 220_000m, 14_000m, 346_000m, today),
            new(1, new DateTime(2026, 11, 1), 160_000m, 310_000m, 12_000m, 458_000m, today),
            new(1, new DateTime(2026, 12, 1), 180_000m, 482_500m, 12_000m, 650_500m, today)
        };

        var investments = new List<InvestmentHolding>
        {
            new(1, 1, "THYAO", "Türk Hava Yolları", InvestmentAssetType.Stock, 500m, 240m, 315m, "TRY", start, "", today),
            new(2, 1, "AAPL", "Apple Inc.", InvestmentAssetType.Stock, 20m, 210m, 250m, "USD", start, "", today)
        };

        var data = new ExecutiveReportData(
            "Ana Alan <script>alert(1)</script>",
            report,
            analysis,
            forecast,
            snapshots,
            investments,
            new DateTime(2026, 12, 8, 21, 15, 0));

        var html = ExecutiveReportHtmlExporter.BuildHtml(data);

        Assert.Contains("<!DOCTYPE html>", html, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("@media print", html, StringComparison.Ordinal);
        Assert.Contains("<svg", html, StringComparison.Ordinal);
        Assert.Contains("<polyline", html, StringComparison.Ordinal);
        Assert.Contains("Yönetici Finans Raporu", html, StringComparison.Ordinal);
        Assert.Contains("6 Aylık Nakit Akışı Projeksiyonu", html, StringComparison.Ordinal);
        Assert.Contains("Aktif Yatırım Portföyü", html, StringComparison.Ordinal);
        Assert.Contains("THYAO", html, StringComparison.Ordinal);
        Assert.Contains("AAPL", html, StringComparison.Ordinal);
        Assert.Contains("Konsolide Net Varlık (TRY)", html, StringComparison.Ordinal);
        Assert.Contains("&lt;script&gt;alert(1)&lt;/script&gt;", html, StringComparison.Ordinal);
        Assert.DoesNotContain("<script>", html, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ExecutiveReportHtmlExporter_WritesValidUtf8HtmlFileToDisk()
    {
        var root = CreateTempRoot("ExportHtml");
        var htmlPath = Path.Combine(root, "sub", "rapor.html");
        try
        {
            var today = new DateTime(2026, 12, 8);
            var report = new FinancialReportResult(
                new DateTime(2026, 12, 1),
                today,
                50_000m,
                20_000m,
                30_000m,
                4,
                17_500m,
                [new MonthlyFinancialReport(new DateTime(2026, 12, 1), 50_000m, 20_000m)],
                []);
            var analysis = new AdvancedFinancialAnalysis(
                new DateTime(2026, 11, 1),
                new DateTime(2026, 11, 30),
                45_000m,
                18_000m,
                27_000m,
                new Dictionary<string, decimal> { ["TRY"] = 100_000m },
                new Dictionary<string, decimal>(),
                new Dictionary<string, decimal> { ["TRY"] = 100_000m },
                50_000m,
                20_000m,
                20_000m,
                20_000m,
                0m,
                [],
                new Dictionary<string, decimal>(),
                new Dictionary<string, decimal> { ["TRY"] = 100_000m },
                new ConsolidatedNetWorthSummary("TRY", 100_000m, 1, [], null));
            var forecast = new FinancialForecastReport([], [], 20_000m, 5m, 60m);
            var data = new ExecutiveReportData("Türkçe Çalışma Alanı", report, analysis, forecast, [], [], today);

            ExecutiveReportHtmlExporter.Export(htmlPath, data);

            Assert.True(File.Exists(htmlPath));
            var content = File.ReadAllText(htmlPath, Encoding.UTF8);
            Assert.Contains("Yönetici Finans Raporu", content, StringComparison.Ordinal);
            Assert.Contains("Tasarruf Oranı", content, StringComparison.Ordinal);
            Assert.Contains("₺", content, StringComparison.Ordinal);
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void ReportsView_RendersInteractiveCharts_BuildsExecutiveReport_AndCapturesVisualReview()
    {
        var root = CreateTempRoot("ReportsChartUi");
        var path = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(path, root, includeInvestments: true);
            var database = FinanceDatabase.ForTest(path, root);

            wpf.Invoke(() =>
            {
                var main = new MainWindow(database) { Width = 1920, Height = 1080 };
                try
                {
                    main.Show();
                    main.UpdateLayout();

                    var reportsButton = Assert.IsType<Button>(main.FindName("ReportsNavButton"));
                    reportsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, reportsButton));
                    main.UpdateLayout();

                    var reportsPage = Assert.IsType<ContentControl>(main.FindName("ReportsPage"));
                    Assert.Equal(Visibility.Visible, reportsPage.Visibility);
                    var reportsView = Assert.IsType<ReportsView>(reportsPage.Content);
                    reportsView.UpdateLayout();

                    var forecastCanvas = Assert.IsType<Canvas>(reportsView.FindName("ForecastChartCanvas"));
                    Assert.True(forecastCanvas.Children.Count > 0, "Net Worth Trend chart should render elements.");

                    CaptureWindow(main, "reports-1920x1080.png");

                    var scroller = FindVisualChild<ScrollViewer>(reportsView);
                    if (scroller is not null)
                    {
                        scroller.ScrollToEnd();
                        reportsView.UpdateLayout();
                        main.UpdateLayout();
                    }

                    CaptureWindow(main, "reports-forecast-networth-1920x1080.png");

                    reportsView.SelectForecastChartMode(showNetWorthTrend: false);
                    reportsView.UpdateLayout();
                    main.UpdateLayout();

                    Assert.True(forecastCanvas.Children.Count > 0, "6-Month Projection chart should render elements.");
                    CaptureWindow(main, "reports-forecast-projection-1920x1080.png");

                    var html = ExecutiveReportHtmlExporter.BuildHtml(reportsView.BuildExecutiveReportData());
                    Assert.Contains("<svg", html, StringComparison.Ordinal);
                    Assert.Contains("Konsolide Net Varlık (TRY)", html, StringComparison.Ordinal);
                }
                finally
                {
                    main.Close();
                }
            });
        }
        finally
        {
            Cleanup(root);
        }
    }

    private static T? FindVisualChild<T>(DependencyObject root) where T : DependencyObject
    {
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T typed)
                return typed;
            var nested = FindVisualChild<T>(child);
            if (nested is not null)
                return nested;
        }
        return null;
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
