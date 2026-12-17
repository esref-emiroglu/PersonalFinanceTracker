using System.Globalization;

namespace PersonalFinanceTracker.Core;

internal sealed class TransactionImportService
{
    internal TransactionImportPreview BuildPreview(
        CsvParsedTable table,
        CsvColumnMapping mapping,
        IReadOnlyList<FinanceTransaction> existingTransactions,
        IReadOnlyList<CategoryRule> customRules) =>
        new SmartCsvImportService().BuildSmartPreview(table, mapping, existingTransactions, customRules);

    internal int CommitImport(
        FinanceDatabase database,
        int workspaceId,
        IEnumerable<TransactionImportRow> selectedRows,
        int? accountId)
    {
        ArgumentNullException.ThrowIfNull(database);
        ArgumentNullException.ThrowIfNull(selectedRows);

        var readyRows = selectedRows
            .Where(r => r.Status == ImportRowStatus.Ready && r.Date.HasValue && r.Amount > 0m)
            .ToList();

        var toInsert = readyRows
            .Select(r => new FinanceTransaction(
                0,
                r.Type,
                r.Description.Trim(),
                r.Amount,
                string.IsNullOrWhiteSpace(r.Category) ? "Diğer" : r.Category.Trim(),
                r.Date!.Value.Date,
                accountId))
            .ToList();

        var ids = new TransactionWriteStore(database, workspaceId).AddBatchWithIds(toInsert);

        var tagsByTx = new Dictionary<int, IReadOnlyList<string>>();
        for (var i = 0; i < readyRows.Count && i < ids.Count; i++)
        {
            var tag = readyRows[i].SuggestedTag;
            if (!string.IsNullOrWhiteSpace(tag))
                tagsByTx[ids[i]] = [tag];
        }

        if (tagsByTx.Count > 0)
        {
            new TransactionTagStore(database, workspaceId).BulkAddTagMap(tagsByTx);
        }

        return ids.Count;
    }

    internal static string Fingerprint(DateTime date, string type, decimal amount, string description)
    {
        var normDesc = string.Join(' ', (description ?? string.Empty).Trim().ToLowerInvariant()
            .Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return $"{date:yyyy-MM-dd}|{type}|{amount.ToString("0.00", CultureInfo.InvariantCulture)}|{normDesc}";
    }
}
