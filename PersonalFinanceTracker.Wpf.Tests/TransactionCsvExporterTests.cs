using System.IO;
using System.Text;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

public sealed class TransactionCsvExporterTests
{
    [Fact]
    public void Export_UsesExcelFriendlyTurkishCsvAndEscapesText()
    {
        var root = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker-CsvTest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "transactions.csv");

        try
        {
            TransactionCsvExporter.Export(path,
            [ new FinanceTransaction(1, "Gider", "Kafe; öğle \"menüsü\"", 1250.50m, "Yeme içme", new DateTime(2026, 11, 10), 3) ]);

            var bytes = File.ReadAllBytes(path);
            Assert.True(bytes.Take(Encoding.UTF8.GetPreamble().Length).SequenceEqual(Encoding.UTF8.GetPreamble()));
            var csv = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true).GetString(bytes);
            Assert.Contains("\"Tarih\";\"Tür\";\"Açıklama\";\"Kategori\";\"Tutar (TL)\";\"Hesap Kimliği\"", csv);
            Assert.Contains("\"10.11.2026\";\"Gider\";\"Kafe; öğle \"\"menüsü\"\"\";\"Yeme içme\";\"1.250,50\";\"3\"", csv);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void Export_ContainsOnlyTheFilteredRowsProvidedByTheCaller()
    {
        var root = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker-CsvFilterTest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "filtered.csv");
        try
        {
            var visibleRows = new[]
            {
                new FinanceTransaction(1, "Gider", "Market A", 125m, "Market", new DateTime(2026, 11, 1)),
                new FinanceTransaction(2, "Gider", "Kira", 1000m, "Kira", new DateTime(2026, 11, 2))
            }.Where(x => x.Category == "Market").ToList();

            TransactionCsvExporter.Export(path, visibleRows);
            var csv = File.ReadAllText(path, Encoding.UTF8);
            Assert.Contains("Market A", csv);
            Assert.DoesNotContain("Kira", csv);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }

    [Theory]
    [InlineData("=HYPERLINK(\"https://example.invalid\")", "'=HYPERLINK")]
    [InlineData("  +SUM(1,2)", "'  +SUM")]
    [InlineData("@SUM(1,2)", "'@SUM")]
    [InlineData("\t=1+1", "'\t=1+1")]
    public void Export_PrefixesFormulaLikeUserText(string description, string expectedPrefix)
    {
        var root = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker-CsvFormulaTest-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        var path = Path.Combine(root, "safe.csv");
        try
        {
            TransactionCsvExporter.Export(path,
            [ new FinanceTransaction(1, "Gider", description, 10m, "Diğer", new DateTime(2026, 11, 1)) ]);
            var csv = new UTF8Encoding(encoderShouldEmitUTF8Identifier: true).GetString(File.ReadAllBytes(path));
            Assert.Contains(expectedPrefix, csv);
        }
        finally
        {
            if (Directory.Exists(root)) Directory.Delete(root, recursive: true);
        }
    }
}
