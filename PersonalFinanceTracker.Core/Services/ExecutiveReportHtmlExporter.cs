using System.Globalization;
using System.IO;
using System.Text;

namespace PersonalFinanceTracker.Core;

internal sealed record ExecutiveReportData(
    string WorkspaceName,
    FinancialReportResult Report,
    AdvancedFinancialAnalysis Analysis,
    FinancialForecastReport Forecast,
    IReadOnlyList<NetWorthSnapshot> Snapshots,
    IReadOnlyList<InvestmentHolding> Investments,
    DateTime GeneratedAtLocal,
    PortfolioBaseValuation? PortfolioValuation = null,
    FinancialHealthScoreBreakdown? HealthScore = null,
    IReadOnlyList<CreditCardStatementSummary>? CardStatements = null);

/// <summary>Generates a self-contained, print-ready HTML/PDF executive financial report with an inline vector SVG net worth chart.</summary>
internal static class ExecutiveReportHtmlExporter
{
    private static readonly CultureInfo Turkish = CultureInfo.GetCultureInfo("tr-TR");
    private static readonly CultureInfo Invariant = CultureInfo.InvariantCulture;

    internal static void Export(string path, ExecutiveReportData data)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        ArgumentNullException.ThrowIfNull(data);

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrWhiteSpace(directory))
            Directory.CreateDirectory(directory);

        File.WriteAllText(path, BuildHtml(data), new UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
    }

    internal static string BuildHtml(ExecutiveReportData data)
    {
        ArgumentNullException.ThrowIfNull(data);
        ArgumentNullException.ThrowIfNull(data.Report);
        ArgumentNullException.ThrowIfNull(data.Analysis);
        ArgumentNullException.ThrowIfNull(data.Forecast);

        var sb = new StringBuilder(16384);
        var workspace = Encode(string.IsNullOrWhiteSpace(data.WorkspaceName) ? "Kişisel Finanslarım" : data.WorkspaceName);
        var period = $"{data.Report.StartDate:dd.MM.yyyy} – {data.Report.EndDate:dd.MM.yyyy}";
        var generated = data.GeneratedAtLocal.ToString("dd.MM.yyyy HH:mm", Turkish);

        sb.AppendLine("<!DOCTYPE html>");
        sb.AppendLine("<html lang=\"tr\">");
        sb.AppendLine("<head>");
        sb.AppendLine("<meta charset=\"utf-8\">");
        sb.AppendLine("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">");
        sb.AppendLine($"<title>Yönetici Finans Raporu · {workspace}</title>");
        AppendStyles(sb);
        sb.AppendLine("</head>");
        sb.AppendLine("<body>");
        sb.AppendLine("<div class=\"container\">");

        // 1. Executive Header Banner
        sb.AppendLine("<header class=\"hero\">");
        sb.AppendLine("  <div class=\"hero-top\">");
        sb.AppendLine("    <div>");
        sb.AppendLine("      <div class=\"eyebrow\">PERSONAL FINANCE TRACKER · YÖNETİCİ ÖZETİ</div>");
        sb.AppendLine("      <h1>Yönetici Finans Raporu</h1>");
        sb.AppendLine($"      <div class=\"hero-sub\">Çalışma Alanı: <strong>{workspace}</strong> · Dönem: <strong>{Encode(period)}</strong></div>");
        sb.AppendLine("    </div>");
        sb.AppendLine("    <div class=\"hero-meta\">");
        sb.AppendLine($"      <div>Oluşturulma: <strong>{Encode(generated)}</strong></div>");
        sb.AppendLine("      <div class=\"print-hint\">Tarayıcıda Ctrl+P / Yazdır → PDF olarak kaydet</div>");
        sb.AppendLine("    </div>");
        sb.AppendLine("  </div>");
        sb.AppendLine("</header>");

        // 2. KPI Grid
        AppendKpiSection(sb, data);

        // 3. Net Worth & Account Position
        AppendNetWorthSection(sb, data.Analysis);

        // 4. Net Worth History Inline SVG
        AppendNetWorthTrendSection(sb, data.Snapshots);

        // 5. Category Performance
        AppendCategorySection(sb, data.Analysis.Categories);

        // 6. 6-Month Cashflow Projection
        AppendProjectionSection(sb, data.Forecast);

        // 7. Financial Health Insights & Score
        if (data.HealthScore is not null)
            AppendHealthScoreSection(sb, data.HealthScore);
        AppendInsightsSection(sb, data.Forecast.Insights);

        // 8. Credit Card Statement & Future Installment Load
        if (data.CardStatements is { Count: > 0 })
            AppendCreditCardStatementsSection(sb, data.CardStatements);

        // 9. Portfolio v2 Valuation + Active Investment Portfolio
        if (data.PortfolioValuation is not null)
            AppendPortfolioV2Section(sb, data.PortfolioValuation);
        AppendInvestmentsSection(sb, data.Investments);

        // 9. Footer Disclaimer
        sb.AppendLine("<footer class=\"footer\">");
        sb.AppendLine("  Bu rapor nakit akışı temelli kişisel finans özetidir; resmi muhasebe bilançosu veya yatırım tavsiyesi değildir.");
        sb.AppendLine("</footer>");
        sb.AppendLine("</div>");
        sb.AppendLine("</body>");
        sb.AppendLine("</html>");

        return sb.ToString();
    }

    private static void AppendStyles(StringBuilder sb)
    {
        sb.AppendLine("""
<style>
  @page { size: A4; margin: 14mm; }
  * { box-sizing: border-box; }
  body {
    margin: 0; padding: 24px; background: #f1f5f9; color: #0f172a;
    font-family: 'Segoe UI Variable', 'Segoe UI', -apple-system, BlinkMacSystemFont, sans-serif;
    font-size: 13px; line-height: 1.5;
    -webkit-print-color-adjust: exact; print-color-adjust: exact;
  }
  .container { max-width: 980px; margin: 0 auto; }
  .hero {
    background: linear-gradient(135deg, #0b1324 0%, #15284d 65%, #1d3b75 100%);
    color: #f8faff; border-radius: 16px; padding: 22px 26px; margin-bottom: 18px;
    border: 1px solid #243c6b;
  }
  .hero-top { display: flex; justify-content: space-between; align-items: flex-start; gap: 16px; flex-wrap: wrap; }
  .eyebrow { font-size: 10px; font-weight: 700; letter-spacing: 0.1em; color: #60a5fa; margin-bottom: 4px; }
  h1 { margin: 0; font-size: 22px; font-weight: 700; color: #ffffff; }
  .hero-sub { margin-top: 6px; font-size: 12.5px; color: #cbd5e1; }
  .hero-meta { text-align: right; font-size: 11.5px; color: #cbd5e1; }
  .print-hint {
    margin-top: 6px; display: inline-block; padding: 4px 10px; border-radius: 999px;
    background: rgba(56, 189, 248, 0.14); border: 1px solid rgba(56, 189, 248, 0.35);
    color: #bae6fd; font-size: 10.5px; font-weight: 600;
  }
  .section {
    background: #ffffff; border: 1px solid #e2e8f0; border-radius: 14px;
    padding: 18px 20px; margin-bottom: 16px; break-inside: avoid;
  }
  .section-title { font-size: 15px; font-weight: 700; color: #0b1324; margin: 0 0 4px 0; }
  .section-sub { font-size: 11.5px; color: #64748b; margin: 0 0 12px 0; }
  .kpi-grid { display: grid; grid-template-columns: repeat(3, 1fr); gap: 10px; }
  .kpi-card {
    background: #f8fafc; border: 1px solid #e2e8f0; border-radius: 10px; padding: 12px 14px;
  }
  .kpi-label { font-size: 10px; font-weight: 700; text-transform: uppercase; letter-spacing: 0.05em; color: #64748b; }
  .kpi-val { font-size: 18px; font-weight: 700; margin-top: 4px; color: #0f172a; }
  .pos { color: #059669; }
  .neg { color: #dc2626; }
  .cobalt { color: #1d4ed8; }
  .badge-consolidated {
    display: inline-block; margin-top: 10px; padding: 8px 14px; border-radius: 10px;
    background: #eff6ff; border: 1px solid #bfdbfe; color: #1e3a8a; font-weight: 700; font-size: 13px;
  }
  table { width: 100%; border-collapse: collapse; font-size: 12px; }
  th {
    text-align: left; font-size: 10.5px; font-weight: 700; text-transform: uppercase;
    letter-spacing: 0.04em; color: #475569; background: #f8fafc;
    padding: 9px 10px; border-bottom: 1px solid #cbd5e1;
  }
  td { padding: 8px 10px; border-bottom: 1px solid #f1f5f9; color: #1e293b; }
  th.num, td.num { text-align: right; font-variant-numeric: tabular-nums; }
  tr:last-child td { border-bottom: none; }
  .insights-grid { display: grid; grid-template-columns: repeat(2, 1fr); gap: 10px; }
  .insight {
    border-radius: 10px; padding: 11px 13px; border: 1px solid #e2e8f0; border-left-width: 4px;
    background: #f8fafc; break-inside: avoid;
  }
  .sev-positive { border-left-color: #10b981; background: #ecfdf5; }
  .sev-info { border-left-color: #3b82f6; background: #eff6ff; }
  .sev-warning { border-left-color: #f59e0b; background: #fffbeb; }
  .sev-critical { border-left-color: #ef4444; background: #fef2f2; }
  .insight-title { font-weight: 700; font-size: 12.5px; margin-bottom: 3px; color: #0f172a; }
  .insight-detail { font-size: 11.5px; color: #334155; }
  .svg-wrap { background: #f8fafc; border: 1px solid #e2e8f0; border-radius: 10px; padding: 10px; }
  .empty-note { color: #64748b; font-size: 12px; margin: 4px 0 0 0; }
  .footer { text-align: center; font-size: 11px; color: #64748b; margin-top: 14px; padding-bottom: 8px; }
  @media print {
    body { background: #ffffff; padding: 0; }
    .print-hint { display: none; }
    .section { box-shadow: none; }
  }
</style>
""");
    }

    private static void AppendKpiSection(StringBuilder sb, ExecutiveReportData data)
    {
        var r = data.Report;
        var netClass = r.NetCashFlow >= 0m ? "pos" : "neg";
        var savingsText = data.Forecast.SavingsRatePercent is { } sr
            ? $"%{sr.ToString("0.#", Turkish)}"
            : "—";
        var runwayText = data.Forecast.AverageMonthlyExpense > 0m
            ? $"{data.Forecast.EmergencyRunwayMonths.ToString("0.#", Turkish)} ay"
            : "—";

        sb.AppendLine("<section class=\"section\">");
        sb.AppendLine("  <h2 class=\"section-title\">Dönem Özeti</h2>");
        sb.AppendLine("  <p class=\"section-sub\">Seçili dönem nakit akışı ve temel finansal göstergeler</p>");
        sb.AppendLine("  <div class=\"kpi-grid\">");
        AppendKpiCard(sb, "Dönem Geliri", FormatTry(r.Income), "pos");
        AppendKpiCard(sb, "Dönem Gideri", FormatTry(r.Expense), "neg");
        AppendKpiCard(sb, "Net Nakit Akışı", FormatTry(r.NetCashFlow), netClass);
        AppendKpiCard(sb, "İşlem Sayısı", r.TransactionCount.ToString("N0", Turkish), string.Empty);
        AppendKpiCard(sb, "Tasarruf Oranı (Son 3 Ay Ort.)", savingsText, "cobalt");
        AppendKpiCard(sb, "Acil Durum Fonu Kapsamı", runwayText, "cobalt");
        sb.AppendLine("  </div>");
        sb.AppendLine("</section>");
    }

    private static void AppendKpiCard(StringBuilder sb, string label, string value, string valueClass)
    {
        var cls = string.IsNullOrEmpty(valueClass) ? "kpi-val" : $"kpi-val {valueClass}";
        sb.AppendLine($"    <div class=\"kpi-card\"><div class=\"kpi-label\">{Encode(label)}</div><div class=\"{cls}\">{Encode(value)}</div></div>");
    }

    private static void AppendNetWorthSection(StringBuilder sb, AdvancedFinancialAnalysis analysis)
    {
        sb.AppendLine("<section class=\"section\">");
        sb.AppendLine("  <h2 class=\"section-title\">Net Varlık &amp; Hesap Pozisyonu</h2>");
        sb.AppendLine("  <p class=\"section-sub\">Para birimi bazında nakit/banka, yatırım varlıkları ve kredi kartı borçları</p>");

        var currencies = analysis.TotalNetWorth.Keys
            .OrderByDescending(c => c.Equals("TRY", StringComparison.OrdinalIgnoreCase))
            .ThenBy(c => c, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (currencies.Count == 0)
        {
            sb.AppendLine("  <p class=\"empty-note\">Kayıtlı hesap veya yatırım pozisyonu bulunmuyor.</p>");
        }
        else
        {
            sb.AppendLine("  <table><thead><tr><th>Para Birimi</th><th class=\"num\">Nakit / Banka</th><th class=\"num\">Yatırım Portföyü</th><th class=\"num\">Kart Borcu</th><th class=\"num\">Net Varlık</th></tr></thead><tbody>");
            foreach (var cur in currencies)
            {
                var cash = analysis.CashAndBankAssets.GetValueOrDefault(cur);
                var inv = analysis.InvestmentAssets.GetValueOrDefault(cur);
                var debt = analysis.CreditCardDebt.GetValueOrDefault(cur);
                var net = analysis.TotalNetWorth.GetValueOrDefault(cur);
                var netCls = net >= 0m ? "num pos" : "num neg";
                sb.AppendLine($"    <tr><td><strong>{Encode(cur)}</strong></td><td class=\"num\">{Encode(FormatCurrency(cash, cur))}</td><td class=\"num\">{Encode(FormatCurrency(inv, cur))}</td><td class=\"num\">{Encode(FormatCurrency(debt, cur))}</td><td class=\"{netCls}\"><strong>{Encode(FormatCurrency(net, cur))}</strong></td></tr>");
            }
            sb.AppendLine("  </tbody></table>");

            if (analysis.ConsolidatedNetWorth is { } consolidated && consolidated.ConvertedCurrencyCount > 0)
            {
                var missing = consolidated.MissingRateCurrencies.Count == 0
                    ? string.Empty
                    : $" (Kur eksik: {string.Join(", ", consolidated.MissingRateCurrencies)})";
                sb.AppendLine($"  <div class=\"badge-consolidated\">Konsolide Net Varlık (TRY): ≈ {Encode(FormatTry(consolidated.ConsolidatedAmount))}{Encode(missing)}</div>");
            }
        }
        sb.AppendLine("</section>");
    }

    private static void AppendNetWorthTrendSection(StringBuilder sb, IReadOnlyList<NetWorthSnapshot> snapshots)
    {
        sb.AppendLine("<section class=\"section\">");
        sb.AppendLine("  <h2 class=\"section-title\">Net Varlık Tarihçesi</h2>");
        sb.AppendLine("  <p class=\"section-sub\">Konsolide TRY net varlık gelişim eğrisi</p>");

        if (snapshots.Count < 2)
        {
            var note = snapshots.Count == 1
                ? $"Tek tarihçe kaydı mevcut ({snapshots[0].SnapshotDate:dd.MM.yyyy}: {FormatTry(snapshots[0].ConsolidatedTryNetWorth)}). Trend grafiği için en az 2 kayıt gerekir."
                : "Henüz net varlık anlık görüntüsü kaydedilmedi.";
            sb.AppendLine($"  <p class=\"empty-note\">{Encode(note)}</p>");
            sb.AppendLine("</section>");
            return;
        }

        const double width = 760d;
        const double height = 220d;
        const double left = 72d;
        const double right = 24d;
        const double top = 22d;
        const double bottom = 36d;
        var plotW = width - left - right;
        var plotH = height - top - bottom;

        var values = snapshots.Select(s => (double)s.ConsolidatedTryNetWorth).ToList();
        var rawMin = values.Min();
        var rawMax = values.Max();
        var span = rawMax - rawMin;
        double minY, maxY;
        if (span < 1d)
        {
            var pad = Math.Max(1000d, Math.Abs(rawMax) * 0.1d);
            minY = rawMin - pad;
            maxY = rawMax + pad;
        }
        else
        {
            minY = rawMin - span * 0.12d;
            maxY = rawMax + span * 0.15d;
        }
        var yRange = Math.Max(1d, maxY - minY);

        var linePoints = new StringBuilder();
        var areaPoints = new StringBuilder();
        var coords = new List<(double X, double Y, NetWorthSnapshot Snap)>(snapshots.Count);

        for (var i = 0; i < snapshots.Count; i++)
        {
            var x = left + (snapshots.Count == 1 ? plotW / 2d : plotW * i / (snapshots.Count - 1));
            var ratio = ((double)snapshots[i].ConsolidatedTryNetWorth - minY) / yRange;
            var y = top + plotH - ratio * plotH;
            coords.Add((x, y, snapshots[i]));
            var pt = $"{x.ToString("0.##", Invariant)},{y.ToString("0.##", Invariant)}";
            if (i > 0) linePoints.Append(' ');
            linePoints.Append(pt);
        }

        var baselineY = (top + plotH).ToString("0.##", Invariant);
        areaPoints.Append($"{coords[0].X.ToString("0.##", Invariant)},{baselineY} {linePoints} {coords[^1].X.ToString("0.##", Invariant)},{baselineY}");

        sb.AppendLine("  <div class=\"svg-wrap\">");
        sb.AppendLine($"    <svg viewBox=\"0 0 {width.ToString("0", Invariant)} {height.ToString("0", Invariant)}\" width=\"100%\" height=\"auto\" role=\"img\" aria-label=\"Net Varlık Tarihçesi Grafiği\">");
        sb.AppendLine("      <defs><linearGradient id=\"nwGrad\" x1=\"0\" y1=\"0\" x2=\"0\" y2=\"1\"><stop offset=\"0%\" stop-color=\"#2563eb\" stop-opacity=\"0.28\"/><stop offset=\"100%\" stop-color=\"#2563eb\" stop-opacity=\"0.02\"/></linearGradient></defs>");

        for (var i = 0; i <= 4; i++)
        {
            var gy = top + plotH * i / 4d;
            var tickVal = (decimal)(maxY - yRange * i / 4d);
            var dash = i < 4 ? " stroke-dasharray=\"4 4\"" : string.Empty;
            sb.AppendLine($"      <line x1=\"{left.ToString("0.##", Invariant)}\" y1=\"{gy.ToString("0.##", Invariant)}\" x2=\"{(width - right).ToString("0.##", Invariant)}\" y2=\"{gy.ToString("0.##", Invariant)}\" stroke=\"#cbd5e1\" stroke-width=\"1\"{dash}/>");
            sb.AppendLine($"      <text x=\"{(left - 8).ToString("0.##", Invariant)}\" y=\"{(gy + 4).ToString("0.##", Invariant)}\" text-anchor=\"end\" font-size=\"10.5\" fill=\"#64748b\" font-family=\"Segoe UI, sans-serif\">{Encode(ShortAxisAmount(tickVal))}</text>");
        }

        sb.AppendLine($"      <polygon points=\"{areaPoints}\" fill=\"url(#nwGrad)\"/>");
        sb.AppendLine($"      <polyline points=\"{linePoints}\" fill=\"none\" stroke=\"#2563eb\" stroke-width=\"2.6\" stroke-linecap=\"round\" stroke-linejoin=\"round\"/>");

        for (var i = 0; i < coords.Count; i++)
        {
            var (cx, cy, snap) = coords[i];
            sb.AppendLine($"      <circle cx=\"{cx.ToString("0.##", Invariant)}\" cy=\"{cy.ToString("0.##", Invariant)}\" r=\"4.2\" fill=\"#2563eb\" stroke=\"#ffffff\" stroke-width=\"1.8\"/>");

            if (i == 0 || i == coords.Count - 1 || coords.Count <= 6 || i % 2 == 0)
            {
                sb.AppendLine($"      <text x=\"{cx.ToString("0.##", Invariant)}\" y=\"{(height - 10).ToString("0.##", Invariant)}\" text-anchor=\"middle\" font-size=\"10\" fill=\"#475569\" font-family=\"Segoe UI, sans-serif\">{Encode(snap.SnapshotDate.ToString("dd.MM.yy", Turkish))}</text>");
            }

            if (i == 0 || i == coords.Count - 1)
            {
                var anchor = i == 0 ? "start" : "end";
                var lx = i == 0 ? cx + 6 : cx - 6;
                var ly = Math.Max(14d, cy - 9d);
                sb.AppendLine($"      <text x=\"{lx.ToString("0.##", Invariant)}\" y=\"{ly.ToString("0.##", Invariant)}\" text-anchor=\"{anchor}\" font-size=\"10.5\" font-weight=\"700\" fill=\"#1e3a8a\" font-family=\"Segoe UI, sans-serif\">{Encode(ShortAxisAmount(snap.ConsolidatedTryNetWorth))}</text>");
            }
        }

        sb.AppendLine("    </svg>");
        sb.AppendLine("  </div>");
        sb.AppendLine("</section>");
    }

    private static void AppendCategorySection(StringBuilder sb, IReadOnlyList<AdvancedCategoryComparison> categories)
    {
        sb.AppendLine("<section class=\"section\">");
        sb.AppendLine("  <h2 class=\"section-title\">Kategori Performansı</h2>");
        sb.AppendLine("  <p class=\"section-sub\">Dönem giderlerinin önceki dönemle karşılaştırması</p>");

        if (categories.Count == 0)
        {
            sb.AppendLine("  <p class=\"empty-note\">Seçilen dönemde kategori gideri bulunmuyor.</p>");
        }
        else
        {
            sb.AppendLine("  <table><thead><tr><th>Kategori</th><th class=\"num\">Bu Dönem</th><th class=\"num\">Önceki Dönem</th><th class=\"num\">Fark</th><th class=\"num\">İşlem Adedi</th></tr></thead><tbody>");
            foreach (var row in categories)
            {
                var diffPrefix = row.Change > 0m ? "+" : string.Empty;
                var diffCls = row.Change > 0m ? "num neg" : row.Change < 0m ? "num pos" : "num";
                sb.AppendLine($"    <tr><td>{Encode(row.Category)}</td><td class=\"num\">{Encode(FormatTry(row.CurrentExpense))}</td><td class=\"num\">{Encode(FormatTry(row.PreviousExpense))}</td><td class=\"{diffCls}\">{Encode(diffPrefix + FormatTry(row.Change))}</td><td class=\"num\">{row.CurrentCount}</td></tr>");
            }
            sb.AppendLine("  </tbody></table>");
        }
        sb.AppendLine("</section>");
    }

    private static void AppendProjectionSection(StringBuilder sb, FinancialForecastReport forecast)
    {
        sb.AppendLine("<section class=\"section\">");
        sb.AppendLine("  <h2 class=\"section-title\">6 Aylık Nakit Akışı Projeksiyonu</h2>");
        sb.AppendLine("  <p class=\"section-sub\">Aktif düzenli planlar ve son dönem nakit akışı ortalamasına dayalı tahmin</p>");

        if (forecast.Months.Count == 0)
        {
            sb.AppendLine("  <p class=\"empty-note\">Projeksiyon verisi bulunmuyor.</p>");
        }
        else
        {
            sb.AppendLine("  <table><thead><tr><th>Ay</th><th class=\"num\">Tahmini Gelir</th><th class=\"num\">Tahmini Gider</th><th class=\"num\">Net</th><th class=\"num\">Kümülatif Bakiye</th></tr></thead><tbody>");
            foreach (var m in forecast.Months)
            {
                var netPrefix = m.ProjectedNet > 0m ? "+" : string.Empty;
                var netCls = m.ProjectedNet >= 0m ? "num pos" : "num neg";
                sb.AppendLine($"    <tr><td>{Encode(m.Month.ToString("MMMM yyyy", Turkish))}</td><td class=\"num\">{Encode(FormatTry(m.ProjectedIncome))}</td><td class=\"num\">{Encode(FormatTry(m.ProjectedExpense))}</td><td class=\"{netCls}\">{Encode(netPrefix + FormatTry(m.ProjectedNet))}</td><td class=\"num\"><strong>{Encode(FormatTry(m.CumulativeBalance))}</strong></td></tr>");
            }
            sb.AppendLine("  </tbody></table>");
        }
        sb.AppendLine("</section>");
    }

    private static void AppendInsightsSection(StringBuilder sb, IReadOnlyList<FinancialInsight> insights)
    {
        sb.AppendLine("<section class=\"section\">");
        sb.AppendLine("  <h2 class=\"section-title\">Finansal Sağlık İçgörüleri</h2>");
        sb.AppendLine("  <p class=\"section-sub\">Otomatik tasarruf, acil durum fonu, bütçe ve portföy risk analizleri</p>");

        if (insights.Count == 0)
        {
            sb.AppendLine("  <p class=\"empty-note\">İçgörü üretmek için yeterli veri bulunmuyor.</p>");
        }
        else
        {
            sb.AppendLine("  <div class=\"insights-grid\">");
            foreach (var insight in insights)
            {
                var sevClass = insight.Severity switch
                {
                    FinancialInsightSeverity.Positive => "sev-positive",
                    FinancialInsightSeverity.Warning => "sev-warning",
                    FinancialInsightSeverity.Critical => "sev-critical",
                    _ => "sev-info"
                };
                sb.AppendLine($"    <div class=\"insight {sevClass}\"><div class=\"insight-title\">{Encode(insight.Title)}</div><div class=\"insight-detail\">{Encode(insight.Detail)}</div></div>");
            }
            sb.AppendLine("  </div>");
        }
        sb.AppendLine("</section>");
    }

    private static void AppendInvestmentsSection(StringBuilder sb, IReadOnlyList<InvestmentHolding> investments)
    {
        if (investments.Count == 0)
            return;

        sb.AppendLine("<section class=\"section\">");
        sb.AppendLine("  <h2 class=\"section-title\">Aktif Yatırım Portföyü</h2>");
        sb.AppendLine("  <p class=\"section-sub\">Güncel piyasa değerleri ve kâr/zarar durumu</p>");
        sb.AppendLine("  <table><thead><tr><th>Sembol</th><th>Varlık Adı</th><th>Tür</th><th class=\"num\">Adet</th><th class=\"num\">Ort. Maliyet</th><th class=\"num\">Güncel Fiyat</th><th class=\"num\">Piyasa Değeri</th><th class=\"num\">Kâr / Zarar</th></tr></thead><tbody>");

        foreach (var h in investments)
        {
            var pnlCls = h.ProfitLoss >= 0m ? "num pos" : "num neg";
            var pnlPrefix = h.ProfitLoss > 0m ? "+" : string.Empty;
            sb.AppendLine($"    <tr><td><strong>{Encode(h.Symbol)}</strong></td><td>{Encode(h.Name)}</td><td>{Encode(InvestmentAssetTypes.ToLabel(h.AssetType))}</td><td class=\"num\">{Encode(h.Quantity.ToString("N4", Turkish))}</td><td class=\"num\">{Encode(FormatCurrency(h.AverageCost, h.CurrencyCode))}</td><td class=\"num\">{Encode(FormatCurrency(h.CurrentPrice, h.CurrencyCode))}</td><td class=\"num\"><strong>{Encode(FormatCurrency(h.MarketValue, h.CurrencyCode))}</strong></td><td class=\"{pnlCls}\">{Encode(pnlPrefix + FormatCurrency(h.ProfitLoss, h.CurrencyCode))}</td></tr>");
        }

        sb.AppendLine("  </tbody></table>");
        sb.AppendLine("</section>");
    }

    private static void AppendHealthScoreSection(StringBuilder sb, FinancialHealthScoreBreakdown health)
    {
        var scoreCls = health.OverallScore >= 70 ? "pos" : health.OverallScore >= 50 ? "cobalt" : "neg";
        sb.AppendLine("<section class=\"section\">");
        sb.AppendLine("  <h2 class=\"section-title\">Finansal Sağlık Skoru (v1.2)</h2>");
        sb.AppendLine($"  <p class=\"section-sub\">100 üzerinden ağırlıklı finansal dayanıklılık değerlendirmesi · Derece: <strong>{Encode(health.GradeLabel)}</strong></p>");
        sb.AppendLine("  <div class=\"kpi-grid\">");
        AppendKpiCard(sb, "Finansal Sağlık Skoru", $"{health.OverallScore} / 100 ({health.GradeLabel})", scoreCls);
        AppendKpiCard(sb, $"Tasarruf Oranı ({health.SavingsScore}/30)", $"%{health.SavingsRatePercent.ToString("0.#", Turkish)}", "cobalt");
        AppendKpiCard(sb, $"Acil Durum Fonu Ömrü ({health.RunwayScore}/30)", $"{health.EmergencyRunwayMonths.ToString("0.#", Turkish)} ay", "cobalt");
        AppendKpiCard(sb, $"Borç / Varlık Oranı ({health.DebtScore}/25)", $"%{health.DebtToAssetRatioPercent.ToString("0.#", Turkish)}", health.DebtToAssetRatioPercent > 40m ? "neg" : "pos");
        AppendKpiCard(sb, $"Yatırım Payı ({health.InvestmentScore}/15)", $"%{health.InvestmentRatioPercent.ToString("0.#", Turkish)}", "cobalt");
        AppendKpiCard(sb, $"Gelecek Taksit Yükü ({health.BaseCurrency})", FormatCurrency(health.FutureInstallmentObligation, health.BaseCurrency), health.FutureInstallmentObligation > 0m ? "neg" : "pos");
        sb.AppendLine("  </div>");
        sb.AppendLine("</section>");
    }

    private static void AppendCreditCardStatementsSection(StringBuilder sb, IReadOnlyList<CreditCardStatementSummary> cards)
    {
        sb.AppendLine("<section class=\"section\">");
        sb.AppendLine("  <h2 class=\"section-title\">Kredi Kartı Ekstre &amp; Gelecek Taksit Yükü</h2>");
        sb.AppendLine("  <p class=\"section-sub\">Hesap kesim/son ödeme döngüsü, dönem ekstre borcu ve taksit dağılımı</p>");
        sb.AppendLine("  <table><thead><tr><th>Kart</th><th>Kesim / Son Ödeme</th><th class=\"num\">Kesilmiş Ekstre</th><th class=\"num\">Güncel Dönem</th><th class=\"num\">Gelecek Taksit</th><th class=\"num\">Kullanılabilir Limit</th></tr></thead><tbody>");
        foreach (var card in cards)
        {
            sb.AppendLine($"    <tr><td><strong>{Encode(card.AccountName)}</strong></td><td>{card.Cycle.LastStatementDate:dd.MM} / {card.Cycle.ClosedDueDate:dd.MM.yyyy}</td><td class=\"num neg\">{Encode(FormatCurrency(card.ClosedStatementDebt, card.CurrencyCode))}</td><td class=\"num\">{Encode(FormatCurrency(card.CurrentPeriodDebt, card.CurrencyCode))}</td><td class=\"num\">{Encode(FormatCurrency(card.FutureInstallmentDebt, card.CurrencyCode))}</td><td class=\"num pos\"><strong>{Encode(FormatCurrency(card.AvailableCredit, card.CurrencyCode))}</strong></td></tr>");
        }
        sb.AppendLine("  </tbody></table>");
        sb.AppendLine("</section>");
    }

    private static void AppendPortfolioV2Section(StringBuilder sb, PortfolioBaseValuation pv)
    {
        sb.AppendLine("<section class=\"section\">");
        sb.AppendLine($"  <h2 class=\"section-title\">Portföy v2 Performans Özeti ({Encode(pv.BaseCurrency)})</h2>");
        sb.AppendLine("  <p class=\"section-sub\">Seçili baz para biriminde gerçekleşen/gerçekleşmemiş kâr-zarar ve temettü ayrımı</p>");
        sb.AppendLine("  <div class=\"kpi-grid\">");
        AppendKpiCard(sb, "Toplam Portföy Değeri", FormatCurrency(pv.TotalMarketValue, pv.BaseCurrency), "cobalt");
        AppendKpiCard(sb, "Gerçekleşmemiş Kâr / Zarar", (pv.UnrealizedProfitLoss > 0m ? "+" : string.Empty) + FormatCurrency(pv.UnrealizedProfitLoss, pv.BaseCurrency), pv.UnrealizedProfitLoss >= 0m ? "pos" : "neg");
        AppendKpiCard(sb, "Gerçekleşen Kâr / Zarar", (pv.RealizedProfitLoss > 0m ? "+" : string.Empty) + FormatCurrency(pv.RealizedProfitLoss, pv.BaseCurrency), pv.RealizedProfitLoss >= 0m ? "pos" : "neg");
        AppendKpiCard(sb, "Toplam Temettü / Kupon", FormatCurrency(pv.TotalDividends, pv.BaseCurrency), "pos");
        AppendKpiCard(sb, "Toplam Net Getiri", (pv.TotalNetReturn > 0m ? "+" : string.Empty) + FormatCurrency(pv.TotalNetReturn, pv.BaseCurrency), pv.TotalNetReturn >= 0m ? "pos" : "neg");
        AppendKpiCard(sb, "Toplam Getiri Oranı", $"%{pv.TotalReturnPercent.ToString("0.##", Turkish)}", pv.TotalReturnPercent >= 0m ? "pos" : "neg");
        sb.AppendLine("  </div>");
        sb.AppendLine("</section>");
    }

    private static string Encode(string? value)
    {
        if (string.IsNullOrEmpty(value))
            return string.Empty;

        return value
            .Replace("&", "&amp;", StringComparison.Ordinal)
            .Replace("<", "&lt;", StringComparison.Ordinal)
            .Replace(">", "&gt;", StringComparison.Ordinal)
            .Replace("\"", "&quot;", StringComparison.Ordinal)
            .Replace("'", "&#39;", StringComparison.Ordinal);
    }

    private static string FormatTry(decimal amount) => amount.ToString("C2", Turkish);

    private static string FormatCurrency(decimal amount, string currencyCode)
    {
        var code = string.IsNullOrWhiteSpace(currencyCode) ? "TRY" : currencyCode.Trim().ToUpperInvariant();
        return code.Equals("TRY", StringComparison.OrdinalIgnoreCase)
            ? amount.ToString("C2", Turkish)
            : $"{amount.ToString("N2", Turkish)} {code}";
    }

    private static string ShortAxisAmount(decimal value)
    {
        if (value == 0m) return "₺0";
        var sign = value < 0m ? "-" : string.Empty;
        var abs = Math.Abs(value);
        if (abs >= 1_000_000_000m) return $"{sign}₺{(abs / 1_000_000_000m).ToString("0.#", Turkish)} mlr";
        if (abs >= 1_000_000m) return $"{sign}₺{(abs / 1_000_000m).ToString("0.#", Turkish)} mn";
        if (abs >= 1_000m) return $"{sign}₺{(abs / 1_000m).ToString("0.#", Turkish)} bin";
        return $"{sign}₺{abs.ToString("N0", Turkish)}";
    }
}
