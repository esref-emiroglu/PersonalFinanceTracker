using System.Globalization;
using System.IO;

namespace PersonalFinanceTracker.Core;

internal enum CommandPaletteItemKind
{
    Navigation,
    Action,
    Transaction,
    Account,
    Investment,
    SavingsGoal,
    RecurringPlan,
    Tag,
    Loan,
    PersonalDebt
}

internal sealed record CommandPaletteItem(
    string Id,
    CommandPaletteItemKind Kind,
    string Badge,
    string Title,
    string Subtitle,
    string TargetPage,
    string? DetailValue = null,
    string? ActionKey = null);

/// <summary>Provides instant cross-module global search across screens, quick actions, and SQLite records.</summary>
internal sealed class GlobalSearchService
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private readonly IFinanceServices _services;

    private static readonly IReadOnlyList<CommandPaletteItem> BuiltInShortcuts =
    [
        new("nav:overview", CommandPaletteItemKind.Navigation, "EKRAN", "Genel Bakış", "Finansal kontrol paneli ve özet kartlar", "overview"),
        new("nav:transactions", CommandPaletteItemKind.Navigation, "EKRAN", "İşlemler", "Gelir/gider ekle, ara, CSV aktar", "transactions"),
        new("nav:accounts", CommandPaletteItemKind.Navigation, "EKRAN", "Hesaplar", "Banka, nakit ve kredi kartı yönetimi", "accounts"),
        new("nav:loans", CommandPaletteItemKind.Navigation, "EKRAN", "Krediler & Borç/Alacak", "Kredi amortismanı, erken kapama ve kişi borç/alacak defteri", "loans"),
        new("nav:investments", CommandPaletteItemKind.Navigation, "EKRAN", "Yatırımlar", "Canlı piyasa portföyü ve işlem defteri", "investments"),
        new("nav:budgets", CommandPaletteItemKind.Navigation, "EKRAN", "Bütçeler", "Aylık kategori limitleri ve harcama takibi", "budgets"),
        new("nav:savings-goals", CommandPaletteItemKind.Navigation, "EKRAN", "Birikim Hedefleri", "Hedef birikim ilerlemesi ve katkılar", "savings-goals"),
        new("nav:reports", CommandPaletteItemKind.Navigation, "EKRAN", "Raporlar & Projeksiyon", "Net varlık trendi, 6 aylık tahmin ve HTML/PDF rapor", "reports"),
        new("nav:recurring", CommandPaletteItemKind.Navigation, "EKRAN", "Düzenli İşlemler", "Tekrarlayan gelir ve fatura planları", "recurring"),
        new("nav:calendar", CommandPaletteItemKind.Navigation, "EKRAN", "Ödeme Takvimi", "Yaklaşan ve gecikmiş ödeme takvimi", "calendar"),
        new("nav:settings", CommandPaletteItemKind.Navigation, "EKRAN", "Ayarlar & Yedekler", "Baz para birimi, kategori kuralları ve tek tıkla yedek geri yükleme", "settings"),
        new("act:backup", CommandPaletteItemKind.Action, "KOMUT", "Şimdi Doğrulanmış Yedek Al", "Backups/ altında integrity_check doğrulamalı SQLite yedeği üretir", "settings", "Anlık", "action:backup"),
        new("act:export-report", CommandPaletteItemKind.Action, "KOMUT", "Yönetici Finans Raporunu Dışa Aktar (HTML/PDF)", "Raporlar ekranına geçer ve A4 yazdırma uyumlu rapor üretir", "reports", "HTML/PDF", "action:export-report"),
        new("act:refresh-prices", CommandPaletteItemKind.Action, "KOMUT", "Canlı Piyasa Fiyatlarını Güncelle", "Yatırımlar ekranına geçer ve fiyat/döviz kurlarını yeniler", "investments", "Piyasa", "action:refresh-prices"),
        new("act:import-csv", CommandPaletteItemKind.Action, "KOMUT", "Banka Ekstresi (CSV) İçe Aktar", "İşlemler ekranında CSV içe aktarım sihirbazını açar", "transactions", "CSV", "action:import-csv")
    ];

    internal GlobalSearchService(IFinanceServices services)
    {
        _services = services ?? throw new ArgumentNullException(nameof(services));
    }

    internal IReadOnlyList<CommandPaletteItem> Search(string? query, int maxResults = 24)
    {
        if (maxResults <= 0) throw new ArgumentOutOfRangeException(nameof(maxResults));
        var normalized = (query ?? string.Empty).Trim();

        if (normalized.Length == 0)
            return BuiltInShortcuts.Take(maxResults).ToList();

        var scored = new List<(int Score, CommandPaletteItem Item)>();

        foreach (var shortcut in BuiltInShortcuts)
        {
            var score = ScoreMatch(normalized, shortcut.Title, shortcut.Subtitle, shortcut.Badge);
            if (score > 0)
                scored.Add((score + (shortcut.Kind == CommandPaletteItemKind.Action ? 10 : 5), shortcut));
        }

        LoadWorkspaceMatches(normalized, scored);

        return scored
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Item.Kind)
            .ThenBy(x => x.Item.Title, StringComparer.CurrentCultureIgnoreCase)
            .Take(maxResults)
            .Select(x => x.Item)
            .ToList();
    }

    private void LoadWorkspaceMatches(string query, List<(int Score, CommandPaletteItem Item)> scored)
    {
        if (!File.Exists(_services.Database.PathName))
            return;

        try
        {
            var dashboard = _services.CreateReadOnlyStore().Load();
            var tagStore = _services.CreateTransactionTagStore();
            var tagsByTx = tagStore.LoadAllTagsByTransaction();

            if (tagsByTx.Count > 0)
            {
                foreach (var tagSummary in tagStore.BuildTagCostSummaries(dashboard.Transactions))
                {
                    var tagScore = ScoreMatch(query, tagSummary.Tag, tagSummary.Tag.TrimStart('#'));
                    if (tagScore <= 0) continue;
                    scored.Add((tagScore + 6, new CommandPaletteItem(
                        $"tag:{tagSummary.Tag}",
                        CommandPaletteItemKind.Tag,
                        "ETİKET",
                        tagSummary.Tag,
                        $"{tagSummary.TransactionCount} işlem · Gider {tagSummary.ExpenseTotal.ToString("C2", Turkish)}",
                        "transactions",
                        $"{tagSummary.ExpenseTotal.ToString("C2", Turkish)}",
                        $"tag:{tagSummary.Tag}")));
                }
            }

            foreach (var tx in dashboard.Transactions.Take(250))
            {
                var txTags = tagsByTx.GetValueOrDefault(tx.Id) ?? [];
                var tagsJoined = txTags.Count > 0 ? string.Join(' ', txTags) : null;
                var score = ScoreMatch(query, tx.Description, tx.Category, tx.Type, tagsJoined);
                if (score <= 0) continue;

                var sign = tx.Type == "Gelir" ? "+" : "-";
                var tagSuffix = txTags.Count > 0 ? $" · {string.Join(" ", txTags.Take(3))}" : string.Empty;
                scored.Add((score, new CommandPaletteItem(
                    $"tx:{tx.Id}",
                    CommandPaletteItemKind.Transaction,
                    tx.Type.ToUpper(Turkish),
                    tx.Description,
                    $"{tx.Category} · {tx.Date:dd.MM.yyyy}{tagSuffix}",
                    "transactions",
                    $"{sign}{tx.Amount.ToString("C2", Turkish)}")));
            }

            foreach (var goal in dashboard.Goals)
            {
                var score = ScoreMatch(query, goal.Name);
                if (score <= 0) continue;
                scored.Add((score, new CommandPaletteItem(
                    $"goal:{goal.Id}",
                    CommandPaletteItemKind.SavingsGoal,
                    "HEDEF",
                    goal.Name,
                    $"Hedef: {goal.Target.ToString("C2", Turkish)} · Biriken: {goal.Saved.ToString("C2", Turkish)}",
                    "savings-goals",
                    $"{goal.Saved.ToString("C2", Turkish)}")));
            }

            if (_services.Database.SupportsAccountsSchema())
            {
                foreach (var account in _services.CreateAccountStore().Load(includeArchived: true))
                {
                    var score = ScoreMatch(query, account.Name, account.BankName, account.CurrencyCode, account.TypeLabel);
                    if (score <= 0) continue;
                    scored.Add((score + 2, new CommandPaletteItem(
                        $"acc:{account.Id}",
                        CommandPaletteItemKind.Account,
                        "HESAP",
                        account.Name,
                        $"{account.TypeLabel}{(string.IsNullOrWhiteSpace(account.BankName) ? string.Empty : $" · {account.BankName}")} · {account.CurrencyCode}",
                        "accounts",
                        account.PrimaryValue)));
                }
            }

            foreach (var holding in _services.CreateInvestmentStore().Load())
            {
                var score = ScoreMatch(query, holding.Symbol, holding.Name, holding.AssetTypeLabel, holding.CurrencyCode);
                if (score <= 0) continue;
                var valueText = holding.CurrencyCode.Equals("TRY", StringComparison.OrdinalIgnoreCase)
                    ? holding.MarketValue.ToString("C2", Turkish)
                    : $"{holding.MarketValue.ToString("N2", Turkish)} {holding.CurrencyCode}";
                scored.Add((score + 3, new CommandPaletteItem(
                    $"inv:{holding.Id}",
                    CommandPaletteItemKind.Investment,
                    "YATIRIM",
                    $"{holding.Symbol} · {holding.Name}",
                    $"{holding.AssetTypeLabel} · {holding.Quantity.ToString("0.######", Turkish)} adet · {holding.CurrencyCode}",
                    "investments",
                    valueText)));
            }

            if (_services.Database.SupportsRecurringSchema())
            {
                foreach (var plan in _services.CreateRecurringPlanStore().LoadPlans())
                {
                    var score = ScoreMatch(query, plan.Name, plan.Category, plan.Type);
                    if (score <= 0) continue;
                    scored.Add((score, new CommandPaletteItem(
                        $"rec:{plan.Id}",
                        CommandPaletteItemKind.RecurringPlan,
                        "PLAN",
                        plan.Name,
                        $"{plan.Category} · {plan.Type}",
                        "recurring",
                        plan.Amount.ToString("C2", Turkish))));
                }
            }

            var loanStore = _services.CreateLoanAndDebtStore();
            foreach (var loanItem in loanStore.LoadLoansWithSchedules(includeClosed: true))
            {
                var score = ScoreMatch(query, loanItem.Loan.Name, loanItem.Loan.LenderName, loanItem.Loan.LoanType);
                if (score <= 0) continue;
                scored.Add((score + 2, new CommandPaletteItem(
                    $"loan:{loanItem.Loan.Id}",
                    CommandPaletteItemKind.Loan,
                    "KREDİ",
                    loanItem.Loan.Name,
                    $"{loanItem.Loan.LenderName} · {loanItem.Loan.LoanType} · {loanItem.Summary.RemainingInstallments} taksit",
                    "loans",
                    $"{loanItem.Summary.RemainingPrincipal.ToString("N2", Turkish)} {loanItem.Loan.CurrencyCode}")));
            }

            foreach (var debt in loanStore.LoadDebts(includeSettled: false))
            {
                var score = ScoreMatch(query, debt.Counterparty, debt.Description, debt.DirectionLabel);
                if (score <= 0) continue;
                scored.Add((score + 2, new CommandPaletteItem(
                    $"debt:{debt.Id}",
                    CommandPaletteItemKind.PersonalDebt,
                    debt.Direction == PersonalDebtDirection.Receivable ? "ALACAK" : "BORÇ",
                    debt.Counterparty,
                    debt.Description,
                    "loans",
                    $"{debt.RemainingAmount.ToString("N2", Turkish)} {debt.CurrencyCode}")));
            }
        }
        catch
        {
            // Keep built-in shortcuts responsive even if a workspace read fails.
        }
    }

    private static int ScoreMatch(string query, params string?[] fields)
    {
        var best = 0;
        for (var i = 0; i < fields.Length; i++)
        {
            var field = fields[i];
            if (string.IsNullOrWhiteSpace(field))
                continue;

            var lowerField = field.Trim().ToLower(Turkish);
            var lowerQuery = query.ToLower(Turkish);

            if (lowerField == lowerQuery)
                best = Math.Max(best, 100 - i * 5);
            else if (lowerField.StartsWith(lowerQuery, StringComparison.Ordinal))
                best = Math.Max(best, 80 - i * 5);
            else if (lowerField.Contains(lowerQuery, StringComparison.Ordinal))
                best = Math.Max(best, 55 - i * 5);
        }

        return best;
    }
}
