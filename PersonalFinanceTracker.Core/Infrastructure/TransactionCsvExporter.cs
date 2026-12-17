using System.IO;
using System.Globalization;
using System.Text;

namespace PersonalFinanceTracker.Core;

internal static class TransactionCsvExporter
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");

    internal static void Export(string path, IEnumerable<FinanceTransaction> transactions)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(transactions);

        var lines = new List<string>
        {
            string.Join(';', new[] { "Tarih", "Tür", "Açıklama", "Kategori", "Tutar (TL)", "Hesap Kimliği" }.Select(Escape))
        };

        foreach (var transaction in transactions)
        {
            lines.Add(string.Join(';', new[]
            {
                transaction.Date.ToString("dd.MM.yyyy", Turkish),
                transaction.Type,
                transaction.Description,
                transaction.Category,
                transaction.Amount.ToString("N2", Turkish),
                transaction.AccountId?.ToString(CultureInfo.InvariantCulture) ?? string.Empty
            }.Select(Escape)));
        }

        File.WriteAllText(path, string.Join(Environment.NewLine, lines) + Environment.NewLine, new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    private static string Escape(string? value)
    {
        value ??= string.Empty;
        var firstMeaningful = value.AsSpan().TrimStart();
        if (value.Length > 0 && (value[0] is '\t' or '\r' or '\n'
            || (firstMeaningful.Length > 0 && firstMeaningful[0] is '=' or '+' or '-' or '@')))
            value = "'" + value;
        return $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
    }
}
