using System.Globalization;

namespace PersonalFinanceTracker.Core;

internal sealed class LocalizationService
{
    public const string TurkishLanguageCode = "tr-TR";
    public const string EnglishLanguageCode = "en-US";

    private static readonly IReadOnlyDictionary<string, string> TrStrings = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Alert.CardOverdueTitle"] = "Gecikmiş Kredi Kartı Ekstresi",
        ["Alert.CardUpcomingTitle"] = "Yaklaşan Kart Son Ödeme",
        ["Alert.CardAction"] = "Ekstre Öde",
        ["Alert.RecurringDueTitle"] = "Vadesi Gelen Düzenli Plan",
        ["Alert.RecurringAction"] = "Planları İşle",
        ["Alert.BudgetExceededTitle"] = "Bütçe Limiti Aşıldı",
        ["Alert.BudgetWarningTitle"] = "Bütçe Uyarı Sınırı (%80+)",
        ["Alert.BudgetAction"] = "Bütçeleri Gör",
        ["Alert.PortfolioDriftTitle"] = "Portföy Ağırlık Sapması",
        ["Alert.PortfolioAction"] = "Stratejiye Git",
        ["Alert.BackupStaleTitle"] = "Yedekleme Hatırlatıcısı",
        ["Alert.BackupAction"] = "Şimdi Yedek Al",
        ["Alert.AnomalyTitle"] = "Harcama Anomalisi: {0}",
        ["Alert.SubscriptionTitle"] = "Gizli Abonelik Keşfi: {0}",
        ["Alert.ReportsAction"] = "Raporlara Git",
        ["Alert.LoanDueTitle"] = "Yaklaşan Kredi Taksiti",
        ["Alert.DebtDueTitle"] = "Vadesi Gelen Alacak / Borç",
        ["Alert.LoansAction"] = "Kredilere Git",

        ["Insight.Tag.Anomaly"] = "Anomali",
        ["Insight.Tag.Cashflow"] = "Nakit Akışı",
        ["Insight.Tag.Investment"] = "Yatırım",
        ["Insight.AnomalyCategoryTitle"] = "{0} harcamasında %{1:0} sıçrama",
        ["Insight.AnomalyCategoryDetail"] = "Bu ay {0}, önceki {1} aylık ortalamanın ({2}) %{3:0} üzerinde ({4}).",
        ["Insight.AnomalyOutlierTitle"] = "{0} kaleminde tekil yüksek harcama",
        ["Insight.AnomalyOutlierDetail"] = "'{0}' ({1}) bu kategorideki tipik ortalamanın ({2}) {3:0.#} katı.",
        ["Insight.FastestGrowingTitle"] = "En hızlı artan gider kalemi: {0}",
        ["Insight.FastestGrowingDetail"] = "Son aya göre {0} (+%{1:0}) artış göstererek {2} seviyesine çıktı.",
        ["Insight.PositiveFreeCashTitle"] = "Serbest nakit akışı pozitif seyrediyor",
        ["Insight.PositiveFreeCashDetail"] = "Son dönemde ortalama aylık {0} net nakit fazlası üretildi; hedef varlık sınıflarına dağıtabilirsiniz.",
        ["Insight.NegativeFreeCashTitle"] = "Son dönemde negatif nakit akışı",
        ["Insight.NegativeFreeCashDetail"] = "Ortalama aylık {0} açık verildi. Değişken gider ve gizli abonelikleri gözden geçirin.",
        ["Insight.BestAssetClassTitle"] = "En verimli varlık sınıfı: {0}",
        ["Insight.BestAssetClassDetail"] = "Seçili portföyde toplam getiri %{0:0.#} ({1}) ile lider konumda.",

        ["Pdf.Ready"] = "PDF tarandı",
        ["Pdf.Encrypted"] = "Şifreli (/Encrypt) PDF dosyaları otomatik taranamıyor.",
        ["Pdf.NoTextLayer"] = "PDF içinde okunabilir metin katmanı bulunamadı (taranmış görsel veya salt vektör olabilir).",

        ["Update.UpToDate"] = "Uygulamanız güncel (v{0}).",
        ["Update.Available"] = "Yeni sürüm mevcut: v{0} (Mevcut: v{1})",
        ["Update.Offline"] = "Güncelleme kontrolü yapılamadı (çevrimdışı veya ağ erişimi yok).",

        ["Report.ExecutiveSummarySheet"] = "Yönetici Özeti",
        ["Report.TransactionsSheet"] = "İşlemler",
        ["Report.InvestmentsSheet"] = "Yatırımlar & Portföy",
        ["Report.CreditCardsSheet"] = "Kredi Kartları & Taksitler",
        ["Report.BudgetsSheet"] = "Bütçeler & Hedefler",
        ["Report.AnnualTaxSheet"] = "Yıllık Mali Özet"
    };

    private static readonly IReadOnlyDictionary<string, string> EnStrings = new Dictionary<string, string>(StringComparer.Ordinal)
    {
        ["Alert.CardOverdueTitle"] = "Overdue Credit Card Statement",
        ["Alert.CardUpcomingTitle"] = "Upcoming Card Due Date",
        ["Alert.CardAction"] = "Pay Statement",
        ["Alert.RecurringDueTitle"] = "Recurring Plan Due",
        ["Alert.RecurringAction"] = "Process Plans",
        ["Alert.BudgetExceededTitle"] = "Budget Limit Exceeded",
        ["Alert.BudgetWarningTitle"] = "Budget Warning Threshold (80%+)",
        ["Alert.BudgetAction"] = "View Budgets",
        ["Alert.PortfolioDriftTitle"] = "Portfolio Allocation Drift",
        ["Alert.PortfolioAction"] = "Go to Strategy",
        ["Alert.BackupStaleTitle"] = "Backup Reminder",
        ["Alert.BackupAction"] = "Backup Now",
        ["Alert.AnomalyTitle"] = "Spending Anomaly: {0}",
        ["Alert.SubscriptionTitle"] = "Hidden Subscription Found: {0}",
        ["Alert.ReportsAction"] = "Open Reports",
        ["Alert.LoanDueTitle"] = "Upcoming Loan Installment",
        ["Alert.DebtDueTitle"] = "Receivable / Payable Due",
        ["Alert.LoansAction"] = "Go to Loans",

        ["Insight.Tag.Anomaly"] = "Anomaly",
        ["Insight.Tag.Cashflow"] = "Cash Flow",
        ["Insight.Tag.Investment"] = "Investment",
        ["Insight.AnomalyCategoryTitle"] = "{1:0}% spending spike in {0}",
        ["Insight.AnomalyCategoryDetail"] = "This month {0} is {3:0}% above its prior {1}-month average ({2}), totaling {4}.",
        ["Insight.AnomalyOutlierTitle"] = "Large single expense in {0}",
        ["Insight.AnomalyOutlierDetail"] = "'{0}' ({1}) is {3:0.#}x the typical category average ({2}).",
        ["Insight.FastestGrowingTitle"] = "Fastest growing expense: {0}",
        ["Insight.FastestGrowingDetail"] = "Increased by {0} (+{1:0}%) vs. prior month, reaching {2}.",
        ["Insight.PositiveFreeCashTitle"] = "Positive monthly free cash flow",
        ["Insight.PositiveFreeCashDetail"] = "Generated {0} average monthly surplus; consider allocating into target asset classes.",
        ["Insight.NegativeFreeCashTitle"] = "Negative recent cash flow",
        ["Insight.NegativeFreeCashDetail"] = "Averaged {0} monthly deficit. Review discretionary spending and recurring subscriptions.",
        ["Insight.BestAssetClassTitle"] = "Top-performing asset class: {0}",
        ["Insight.BestAssetClassDetail"] = "Leads portfolio return at {0:0.#}% ({1}).",

        ["Pdf.Ready"] = "PDF scanned",
        ["Pdf.Encrypted"] = "Encrypted (/Encrypt) PDF files cannot be parsed automatically.",
        ["Pdf.NoTextLayer"] = "No selectable text layer was found inside the PDF (it may be a scanned image).",

        ["Update.UpToDate"] = "Your application is up to date (v{0}).",
        ["Update.Available"] = "New release available: v{0} (Current: v{1})",
        ["Update.Offline"] = "Unable to check updates (offline or network unavailable).",

        ["Report.ExecutiveSummarySheet"] = "Executive Summary",
        ["Report.TransactionsSheet"] = "Transactions",
        ["Report.InvestmentsSheet"] = "Investments & Portfolio",
        ["Report.CreditCardsSheet"] = "Credit Cards & Installments",
        ["Report.BudgetsSheet"] = "Budgets & Goals",
        ["Report.AnnualTaxSheet"] = "Annual Tax Summary"
    };

    private string _currentLanguageCode = TurkishLanguageCode;

    public string CurrentLanguageCode => _currentLanguageCode;
    public bool IsEnglish => string.Equals(_currentLanguageCode, EnglishLanguageCode, StringComparison.OrdinalIgnoreCase);

    public event EventHandler<string>? LanguageChanged;

    public static string NormalizeLanguageCode(string? languageCode)
        => string.Equals(languageCode?.Trim(), EnglishLanguageCode, StringComparison.OrdinalIgnoreCase)
            ? EnglishLanguageCode
            : TurkishLanguageCode;

    public void SetLanguage(string? languageCode)
    {
        var normalized = NormalizeLanguageCode(languageCode);
        if (string.Equals(_currentLanguageCode, normalized, StringComparison.Ordinal))
            return;

        _currentLanguageCode = normalized;
        LanguageChanged?.Invoke(this, normalized);
    }

    public string Get(string key, string? languageCode = null)
    {
        var lang = string.IsNullOrWhiteSpace(languageCode) ? _currentLanguageCode : NormalizeLanguageCode(languageCode);
        var dict = string.Equals(lang, EnglishLanguageCode, StringComparison.Ordinal) ? EnStrings : TrStrings;
        if (dict.TryGetValue(key, out var val))
            return val;

        return TrStrings.TryGetValue(key, out var fallback) ? fallback : key;
    }

    public string Format(string key, params object[] args)
    {
        var template = Get(key);
        var culture = IsEnglish ? CultureInfo.GetCultureInfo("en-US") : CultureInfo.GetCultureInfo("tr-TR");
        return string.Format(culture, template, args);
    }

    public IReadOnlyCollection<string> GetAllKeys(string languageCode)
    {
        var lang = NormalizeLanguageCode(languageCode);
        return string.Equals(lang, EnglishLanguageCode, StringComparison.Ordinal)
            ? EnStrings.Keys.ToList()
            : TrStrings.Keys.ToList();
    }
}
