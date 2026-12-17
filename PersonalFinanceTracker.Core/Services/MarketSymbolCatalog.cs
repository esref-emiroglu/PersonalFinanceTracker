namespace PersonalFinanceTracker.Core;

internal sealed record MarketCatalogEntry(
    string Symbol,
    string DisplayName,
    InvestmentAssetType AssetType,
    string DefaultCurrency,
    string MarketGroup)
{
    public string DisplayLabel => $"{Symbol} — {DisplayName}";
}

/// <summary>
/// Built-in asset catalog grouped by InvestmentAssetType so users can pick
/// BIST 30, popular US equities/ETFs, TEFAS funds, top cryptos, metals,
/// currencies, and fixed-income instruments without memorizing ticker codes.
/// </summary>
internal static class MarketSymbolCatalog
{
    internal static IReadOnlyList<string> SupportedCurrencies { get; } =
    [
        "TRY",
        "USD",
        "EUR",
        "GBP",
        "CHF"
    ];

    internal static IReadOnlyList<MarketCatalogEntry> All { get; } =
    [
        // BIST 30 (30 hisseler — varsayılan TRY)
        new("THYAO", "Türk Hava Yolları", InvestmentAssetType.Stock, "TRY", "BIST 30"),
        new("ASELS", "Aselsan", InvestmentAssetType.Stock, "TRY", "BIST 30"),
        new("TUPRS", "Tüpraş", InvestmentAssetType.Stock, "TRY", "BIST 30"),
        new("BIMAS", "BİM Birleşik Mağazalar", InvestmentAssetType.Stock, "TRY", "BIST 30"),
        new("KCHOL", "Koç Holding", InvestmentAssetType.Stock, "TRY", "BIST 30"),
        new("GARAN", "Garanti BBVA", InvestmentAssetType.Stock, "TRY", "BIST 30"),
        new("AKBNK", "Akbank", InvestmentAssetType.Stock, "TRY", "BIST 30"),
        new("EREGL", "Ereğli Demir Çelik", InvestmentAssetType.Stock, "TRY", "BIST 30"),
        new("FROTO", "Ford Otosan", InvestmentAssetType.Stock, "TRY", "BIST 30"),
        new("SASA", "Sasa Polyester", InvestmentAssetType.Stock, "TRY", "BIST 30"),
        new("SISE", "Şişecam", InvestmentAssetType.Stock, "TRY", "BIST 30"),
        new("YKBNK", "Yapı Kredi", InvestmentAssetType.Stock, "TRY", "BIST 30"),
        new("ISCTR", "İş Bankası (C)", InvestmentAssetType.Stock, "TRY", "BIST 30"),
        new("TCELL", "Turkcell", InvestmentAssetType.Stock, "TRY", "BIST 30"),
        new("MGROS", "Migros", InvestmentAssetType.Stock, "TRY", "BIST 30"),
        new("PGSUS", "Pegasus", InvestmentAssetType.Stock, "TRY", "BIST 30"),
        new("SAHOL", "Sabancı Holding", InvestmentAssetType.Stock, "TRY", "BIST 30"),
        new("TOASO", "Tofaş Oto. Fab.", InvestmentAssetType.Stock, "TRY", "BIST 30"),
        new("ENKAI", "Enka İnşaat", InvestmentAssetType.Stock, "TRY", "BIST 30"),
        new("ASTOR", "Astor Enerji", InvestmentAssetType.Stock, "TRY", "BIST 30"),
        new("HEKTS", "Hektaş", InvestmentAssetType.Stock, "TRY", "BIST 30"),
        new("KOZAL", "Koza Altın", InvestmentAssetType.Stock, "TRY", "BIST 30"),
        new("PETKM", "Petkim", InvestmentAssetType.Stock, "TRY", "BIST 30"),
        new("TAVHL", "TAV Havalimanları", InvestmentAssetType.Stock, "TRY", "BIST 30"),
        new("ARCLK", "Arçelik", InvestmentAssetType.Stock, "TRY", "BIST 30"),
        new("EKGYO", "Emlak Konut GYO", InvestmentAssetType.Stock, "TRY", "BIST 30"),
        new("GUBRF", "Gübre Fabrikaları", InvestmentAssetType.Stock, "TRY", "BIST 30"),
        new("KONTR", "Kontrolmatik Teknoloji", InvestmentAssetType.Stock, "TRY", "BIST 30"),
        new("ULKER", "Ülker Bisküvi", InvestmentAssetType.Stock, "TRY", "BIST 30"),
        new("TTKOM", "Türk Telekom", InvestmentAssetType.Stock, "TRY", "BIST 30"),

        // ABD Hisse & ETF (varsayılan USD)
        new("AAPL", "Apple Inc.", InvestmentAssetType.Stock, "USD", "ABD Hisse / ETF"),
        new("MSFT", "Microsoft", InvestmentAssetType.Stock, "USD", "ABD Hisse / ETF"),
        new("NVDA", "NVIDIA", InvestmentAssetType.Stock, "USD", "ABD Hisse / ETF"),
        new("GOOGL", "Alphabet (Google)", InvestmentAssetType.Stock, "USD", "ABD Hisse / ETF"),
        new("AMZN", "Amazon", InvestmentAssetType.Stock, "USD", "ABD Hisse / ETF"),
        new("TSLA", "Tesla", InvestmentAssetType.Stock, "USD", "ABD Hisse / ETF"),
        new("META", "Meta Platforms", InvestmentAssetType.Stock, "USD", "ABD Hisse / ETF"),
        new("VOO", "Vanguard S&P 500 ETF", InvestmentAssetType.Stock, "USD", "ABD Hisse / ETF"),
        new("QQQ", "Invesco Nasdaq-100 ETF", InvestmentAssetType.Stock, "USD", "ABD Hisse / ETF"),
        new("SCHD", "Schwab US Dividend ETF", InvestmentAssetType.Stock, "USD", "ABD Hisse / ETF"),

        // Yatırım Fonu — TEFAS (20 popüler fon — TRY)
        new("AFT", "Ak Portföy Yeni Teknolojiler", InvestmentAssetType.Fund, "TRY", "TEFAS"),
        new("YAY", "Yapı Kredi Yabancı Teknoloji", InvestmentAssetType.Fund, "TRY", "TEFAS"),
        new("MAC", "Marmara Capital Hisse Senedi", InvestmentAssetType.Fund, "TRY", "TEFAS"),
        new("TI2", "İş Portföy Hisse Senedi", InvestmentAssetType.Fund, "TRY", "TEFAS"),
        new("IPJ", "İş Portföy Elektrikli Araçlar", InvestmentAssetType.Fund, "TRY", "TEFAS"),
        new("AFA", "Ak Portföy Amerika Yabancı Hisse", InvestmentAssetType.Fund, "TRY", "TEFAS"),
        new("TCD", "Tacirler Portföy Değişken", InvestmentAssetType.Fund, "TRY", "TEFAS"),
        new("NNF", "Hedef Portföy Birinci Hisse", InvestmentAssetType.Fund, "TRY", "TEFAS"),
        new("IIH", "İstanbul Portföy Üçüncü Hisse", InvestmentAssetType.Fund, "TRY", "TEFAS"),
        new("KZL", "Kuveyt Türk Altın Katılım", InvestmentAssetType.Fund, "TRY", "TEFAS"),
        new("TTA", "İş Portföy Altın Fonu", InvestmentAssetType.Fund, "TRY", "TEFAS"),
        new("OJT", "QNB Finans Portföy Teknoloji", InvestmentAssetType.Fund, "TRY", "TEFAS"),
        new("PPN", "Nurol Portföy Para Piyasası", InvestmentAssetType.Fund, "TRY", "TEFAS"),
        new("PRY", "QNB Portföy Para Piyasası", InvestmentAssetType.Fund, "TRY", "TEFAS"),
        new("IDH", "İş Portföy BIST 100 Dışı", InvestmentAssetType.Fund, "TRY", "TEFAS"),
        new("ST1", "Strateji Portföy Birinci Hisse", InvestmentAssetType.Fund, "TRY", "TEFAS"),
        new("RPD", "Re-Pie Portföy Değişken", InvestmentAssetType.Fund, "TRY", "TEFAS"),
        new("GMR", "Inveo Portföy İkinci Hisse", InvestmentAssetType.Fund, "TRY", "TEFAS"),
        new("DFI", "Atlas Portföy Serbest", InvestmentAssetType.Fund, "TRY", "TEFAS"),
        new("DBH", "Deniz Portföy Eurobond", InvestmentAssetType.Fund, "TRY", "TEFAS"),

        // Kripto (20 popüler varlık — USD)
        new("BTC", "Bitcoin", InvestmentAssetType.Crypto, "USD", "Kripto"),
        new("ETH", "Ethereum", InvestmentAssetType.Crypto, "USD", "Kripto"),
        new("SOL", "Solana", InvestmentAssetType.Crypto, "USD", "Kripto"),
        new("BNB", "BNB", InvestmentAssetType.Crypto, "USD", "Kripto"),
        new("XRP", "Ripple", InvestmentAssetType.Crypto, "USD", "Kripto"),
        new("AVAX", "Avalanche", InvestmentAssetType.Crypto, "USD", "Kripto"),
        new("ADA", "Cardano", InvestmentAssetType.Crypto, "USD", "Kripto"),
        new("DOGE", "Dogecoin", InvestmentAssetType.Crypto, "USD", "Kripto"),
        new("LINK", "Chainlink", InvestmentAssetType.Crypto, "USD", "Kripto"),
        new("DOT", "Polkadot", InvestmentAssetType.Crypto, "USD", "Kripto"),
        new("TON", "Toncoin", InvestmentAssetType.Crypto, "USD", "Kripto"),
        new("SUI", "Sui", InvestmentAssetType.Crypto, "USD", "Kripto"),
        new("ARB", "Arbitrum", InvestmentAssetType.Crypto, "USD", "Kripto"),
        new("POL", "Polygon", InvestmentAssetType.Crypto, "USD", "Kripto"),
        new("LTC", "Litecoin", InvestmentAssetType.Crypto, "USD", "Kripto"),
        new("UNI", "Uniswap", InvestmentAssetType.Crypto, "USD", "Kripto"),
        new("ATOM", "Cosmos", InvestmentAssetType.Crypto, "USD", "Kripto"),
        new("NEAR", "NEAR Protocol", InvestmentAssetType.Crypto, "USD", "Kripto"),
        new("APT", "Aptos", InvestmentAssetType.Crypto, "USD", "Kripto"),
        new("USDT", "Tether", InvestmentAssetType.Crypto, "USD", "Kripto"),

        // Altın / Emtia
        new("GAU", "Gram Altın (TRY)", InvestmentAssetType.GoldCommodity, "TRY", "Altın / Emtia"),
        new("XAG_TRY", "Gram Gümüş (TRY)", InvestmentAssetType.GoldCommodity, "TRY", "Altın / Emtia"),
        new("GC=F", "Ons Altın (USD)", InvestmentAssetType.GoldCommodity, "USD", "Altın / Emtia"),
        new("SI=F", "Ons Gümüş (USD)", InvestmentAssetType.GoldCommodity, "USD", "Altın / Emtia"),

        // Döviz
        new("USD", "Amerikan Doları", InvestmentAssetType.Currency, "TRY", "Döviz"),
        new("EUR", "Euro", InvestmentAssetType.Currency, "TRY", "Döviz"),
        new("GBP", "İngiliz Sterlini", InvestmentAssetType.Currency, "TRY", "Döviz"),
        new("CHF", "İsviçre Frangı", InvestmentAssetType.Currency, "TRY", "Döviz"),
        new("JPY", "Japon Yeni", InvestmentAssetType.Currency, "TRY", "Döviz"),

        // Nakit / Mevduat / Tahvil
        new("TRY_MEVDUAT", "TL Vadeli Mevduat", InvestmentAssetType.FixedIncome, "TRY", "Nakit / Tahvil"),
        new("USD_MEVDUAT", "USD Vadeli Mevduat", InvestmentAssetType.FixedIncome, "USD", "Nakit / Tahvil"),
        new("EUR_MEVDUAT", "EUR Vadeli Mevduat", InvestmentAssetType.FixedIncome, "EUR", "Nakit / Tahvil"),
        new("EUROBOND", "Eurobond (USD)", InvestmentAssetType.FixedIncome, "USD", "Nakit / Tahvil")
    ];

    internal static IReadOnlyList<MarketCatalogEntry> GetByAssetType(InvestmentAssetType assetType)
        => All.Where(e => e.AssetType == assetType).ToList();

    internal static MarketCatalogEntry? Find(string? symbol, InvestmentAssetType? assetType = null)
    {
        var clean = (symbol ?? string.Empty).Trim();
        if (clean.Length == 0)
            return null;

        if (assetType.HasValue)
        {
            var exact = All.FirstOrDefault(e =>
                e.AssetType == assetType.Value
                && e.Symbol.Equals(clean, StringComparison.OrdinalIgnoreCase));
            if (exact is not null)
                return exact;
        }

        return All.FirstOrDefault(e => e.Symbol.Equals(clean, StringComparison.OrdinalIgnoreCase));
    }

    internal static bool IsSupportedCurrency(string? currencyCode)
        => !string.IsNullOrWhiteSpace(currencyCode)
           && SupportedCurrencies.Contains(currencyCode.Trim(), StringComparer.OrdinalIgnoreCase);
}
