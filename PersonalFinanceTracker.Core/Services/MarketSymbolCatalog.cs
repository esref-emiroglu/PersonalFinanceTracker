namespace PersonalFinanceTracker.Core;

internal enum MarketCatalogCategory
{
    BistStock,
    UsStockAndEtf,
    Crypto,
    TefasFund,
    GoldAndCommodity,
    CurrencyAndPair,
    GlobalIndex,
    FixedIncome
}

internal sealed record MarketCatalogEntry(
    string Symbol,
    string DisplayName,
    InvestmentAssetType AssetType,
    string DefaultCurrency,
    string MarketGroup,
    MarketCatalogCategory Category = MarketCatalogCategory.BistStock,
    string SearchKeywords = "")
{
    public string DisplayLabel => $"{Symbol} — {DisplayName}";
    public bool IsIndex => Category == MarketCatalogCategory.GlobalIndex;
}

/// <summary>
/// Built-in 195+ asset catalog across 7 discovery categories (BIST, US Stocks/ETFs,
/// Crypto, TEFAS Funds, Gold/Commodities, FX/Pairs, Global/Local Indices) plus
/// Fixed Income instruments, preserving InvestmentAssetType compatibility with SQLite v4.
/// </summary>
internal static class MarketSymbolCatalog
{
    internal static IReadOnlyList<string> SupportedCurrencies { get; } =
    [
        "TRY",
        "USD",
        "EUR",
        "GBP",
        "CHF",
        "JPY"
    ];

    internal static IReadOnlyList<MarketCatalogEntry> All { get; } =
    [
        // 1. BIST Hisseleri (45) — Stock / TRY / BistStock
        new("THYAO", "Türk Hava Yolları", InvestmentAssetType.Stock, "TRY", "BIST 30", MarketCatalogCategory.BistStock, "thy airlines ucak turkish"),
        new("ASELS", "Aselsan", InvestmentAssetType.Stock, "TRY", "BIST 30", MarketCatalogCategory.BistStock, "savunma radar elektronik"),
        new("TUPRS", "Tüpraş", InvestmentAssetType.Stock, "TRY", "BIST 30", MarketCatalogCategory.BistStock, "tupras rafineri petrol enerji"),
        new("GARAN", "Garanti BBVA", InvestmentAssetType.Stock, "TRY", "BIST 30", MarketCatalogCategory.BistStock, "banka garanti"),
        new("AKBNK", "Akbank", InvestmentAssetType.Stock, "TRY", "BIST 30", MarketCatalogCategory.BistStock, "banka sabanci"),
        new("YKBNK", "Yapı Kredi", InvestmentAssetType.Stock, "TRY", "BIST 30", MarketCatalogCategory.BistStock, "banka yapi kredi"),
        new("ISCTR", "İş Bankası (C)", InvestmentAssetType.Stock, "TRY", "BIST 30", MarketCatalogCategory.BistStock, "banka is bankasi"),
        new("KCHOL", "Koç Holding", InvestmentAssetType.Stock, "TRY", "BIST 30", MarketCatalogCategory.BistStock, "koc holding"),
        new("SAHOL", "Sabancı Holding", InvestmentAssetType.Stock, "TRY", "BIST 30", MarketCatalogCategory.BistStock, "sabanci holding"),
        new("BIMAS", "BİM Birleşik Mağazalar", InvestmentAssetType.Stock, "TRY", "BIST 30", MarketCatalogCategory.BistStock, "bim perakende market"),
        new("MGROS", "Migros", InvestmentAssetType.Stock, "TRY", "BIST 30", MarketCatalogCategory.BistStock, "perakende market gida"),
        new("FROTO", "Ford Otosan", InvestmentAssetType.Stock, "TRY", "BIST 30", MarketCatalogCategory.BistStock, "otomotiv ford"),
        new("TOASO", "Tofaş Oto. Fab.", InvestmentAssetType.Stock, "TRY", "BIST 30", MarketCatalogCategory.BistStock, "otomotiv tofas fiat"),
        new("TTRAK", "Türk Traktör", InvestmentAssetType.Stock, "TRY", "BIST 100", MarketCatalogCategory.BistStock, "traktor tarim otomotiv"),
        new("SISE", "Şişecam", InvestmentAssetType.Stock, "TRY", "BIST 30", MarketCatalogCategory.BistStock, "sisecam cam soda"),
        new("EREGL", "Ereğli Demir Çelik", InvestmentAssetType.Stock, "TRY", "BIST 30", MarketCatalogCategory.BistStock, "erdemir demir celik"),
        new("KRDMD", "Kardemir (D)", InvestmentAssetType.Stock, "TRY", "BIST 100", MarketCatalogCategory.BistStock, "kardemir demir celik"),
        new("SASA", "Sasa Polyester", InvestmentAssetType.Stock, "TRY", "BIST 30", MarketCatalogCategory.BistStock, "polyester kimya"),
        new("HEKTS", "Hektaş", InvestmentAssetType.Stock, "TRY", "BIST 30", MarketCatalogCategory.BistStock, "tarim ilac tohum"),
        new("TCELL", "Turkcell", InvestmentAssetType.Stock, "TRY", "BIST 30", MarketCatalogCategory.BistStock, "telekom gsm iletisim"),
        new("TTKOM", "Türk Telekom", InvestmentAssetType.Stock, "TRY", "BIST 30", MarketCatalogCategory.BistStock, "telekom internet"),
        new("PGSUS", "Pegasus", InvestmentAssetType.Stock, "TRY", "BIST 30", MarketCatalogCategory.BistStock, "havayolu ucak"),
        new("TAVHL", "TAV Havalimanları", InvestmentAssetType.Stock, "TRY", "BIST 30", MarketCatalogCategory.BistStock, "havalimani airport"),
        new("ENKAI", "Enka İnşaat", InvestmentAssetType.Stock, "TRY", "BIST 30", MarketCatalogCategory.BistStock, "insaat enerji taahhut"),
        new("ASTOR", "Astor Enerji", InvestmentAssetType.Stock, "TRY", "BIST 30", MarketCatalogCategory.BistStock, "trafo enerji elektrik"),
        new("KONTR", "Kontrolmatik Teknoloji", InvestmentAssetType.Stock, "TRY", "BIST 30", MarketCatalogCategory.BistStock, "enerji teknoloji batarya"),
        new("GUBRF", "Gübre Fabrikaları", InvestmentAssetType.Stock, "TRY", "BIST 30", MarketCatalogCategory.BistStock, "gubre tarim maden"),
        new("PETKM", "Petkim", InvestmentAssetType.Stock, "TRY", "BIST 30", MarketCatalogCategory.BistStock, "petrokimya socar"),
        new("KOZAL", "Koza Altın", InvestmentAssetType.Stock, "TRY", "BIST 30", MarketCatalogCategory.BistStock, "altin madencilik"),
        new("KOZAA", "Koza Anadolu Metal", InvestmentAssetType.Stock, "TRY", "BIST 100", MarketCatalogCategory.BistStock, "maden metal altin"),
        new("EKGYO", "Emlak Konut GYO", InvestmentAssetType.Stock, "TRY", "BIST 30", MarketCatalogCategory.BistStock, "gyo gayrimenkul konut"),
        new("ARCLK", "Arçelik", InvestmentAssetType.Stock, "TRY", "BIST 30", MarketCatalogCategory.BistStock, "beyaz esya dayanikli tuketim"),
        new("VESTL", "Vestel Elektronik", InvestmentAssetType.Stock, "TRY", "BIST 100", MarketCatalogCategory.BistStock, "elektronik beyaz esya tv"),
        new("ULKER", "Ülker Bisküvi", InvestmentAssetType.Stock, "TRY", "BIST 30", MarketCatalogCategory.BistStock, "gida biskuvi yildiz"),
        new("CCOLA", "Coca-Cola İçecek", InvestmentAssetType.Stock, "TRY", "BIST 100", MarketCatalogCategory.BistStock, "icecek mesrubat cola"),
        new("AEFES", "Anadolu Efes", InvestmentAssetType.Stock, "TRY", "BIST 100", MarketCatalogCategory.BistStock, "icecek holding"),
        new("DOAS", "Doğuş Otomotiv", InvestmentAssetType.Stock, "TRY", "BIST 100", MarketCatalogCategory.BistStock, "otomotiv dogus vw"),
        new("OTKAR", "Otokar", InvestmentAssetType.Stock, "TRY", "BIST 100", MarketCatalogCategory.BistStock, "savunma otomotiv otobus"),
        new("BRSAN", "Borusan Boru", InvestmentAssetType.Stock, "TRY", "BIST 100", MarketCatalogCategory.BistStock, "boru celik sanayi"),
        new("OYAKC", "OYAK Çimento", InvestmentAssetType.Stock, "TRY", "BIST 100", MarketCatalogCategory.BistStock, "cimento insaat"),
        new("CIMSA", "Çimsa", InvestmentAssetType.Stock, "TRY", "BIST 100", MarketCatalogCategory.BistStock, "cimento sabanci insaat"),
        new("ALARK", "Alarko Holding", InvestmentAssetType.Stock, "TRY", "BIST 100", MarketCatalogCategory.BistStock, "holding enerji"),
        new("ENJSA", "Enerjisa Enerji", InvestmentAssetType.Stock, "TRY", "BIST 100", MarketCatalogCategory.BistStock, "elektrik dagitim enerji"),
        new("ODAS", "Odaş Elektrik", InvestmentAssetType.Stock, "TRY", "BIST 100", MarketCatalogCategory.BistStock, "elektrik enerji uretim"),
        new("MIATK", "MIA Teknoloji", InvestmentAssetType.Stock, "TRY", "BIST 100", MarketCatalogCategory.BistStock, "yazilim teknoloji"),

        // 2. ABD Hisse & ETF'leri (37) — Stock / USD / UsStockAndEtf
        new("AAPL", "Apple Inc.", InvestmentAssetType.Stock, "USD", "ABD Hisse", MarketCatalogCategory.UsStockAndEtf, "iphone mac teknoloji"),
        new("MSFT", "Microsoft", InvestmentAssetType.Stock, "USD", "ABD Hisse", MarketCatalogCategory.UsStockAndEtf, "windows azure ai yazilim"),
        new("NVDA", "NVIDIA", InvestmentAssetType.Stock, "USD", "ABD Hisse", MarketCatalogCategory.UsStockAndEtf, "gpu ai chip yapay zeka"),
        new("AMZN", "Amazon", InvestmentAssetType.Stock, "USD", "ABD Hisse", MarketCatalogCategory.UsStockAndEtf, "aws e-ticaret cloud"),
        new("GOOGL", "Alphabet (Google)", InvestmentAssetType.Stock, "USD", "ABD Hisse", MarketCatalogCategory.UsStockAndEtf, "google youtube ai"),
        new("META", "Meta Platforms", InvestmentAssetType.Stock, "USD", "ABD Hisse", MarketCatalogCategory.UsStockAndEtf, "facebook instagram whatsapp"),
        new("TSLA", "Tesla", InvestmentAssetType.Stock, "USD", "ABD Hisse", MarketCatalogCategory.UsStockAndEtf, "ev elektrikli arac otomotiv"),
        new("AMD", "Advanced Micro Devices", InvestmentAssetType.Stock, "USD", "ABD Hisse", MarketCatalogCategory.UsStockAndEtf, "cpu gpu chip yari iletken"),
        new("NFLX", "Netflix", InvestmentAssetType.Stock, "USD", "ABD Hisse", MarketCatalogCategory.UsStockAndEtf, "streaming medya dizi film"),
        new("AVGO", "Broadcom", InvestmentAssetType.Stock, "USD", "ABD Hisse", MarketCatalogCategory.UsStockAndEtf, "chip yari iletken network"),
        new("ORCL", "Oracle", InvestmentAssetType.Stock, "USD", "ABD Hisse", MarketCatalogCategory.UsStockAndEtf, "cloud veritabani yazilim"),
        new("PLTR", "Palantir Technologies", InvestmentAssetType.Stock, "USD", "ABD Hisse", MarketCatalogCategory.UsStockAndEtf, "ai veri savunma yazilim"),
        new("COIN", "Coinbase Global", InvestmentAssetType.Stock, "USD", "ABD Hisse", MarketCatalogCategory.UsStockAndEtf, "kripto borsa crypto exchange"),
        new("JPM", "JPMorgan Chase", InvestmentAssetType.Stock, "USD", "ABD Hisse", MarketCatalogCategory.UsStockAndEtf, "banka finans abd"),
        new("V", "Visa Inc.", InvestmentAssetType.Stock, "USD", "ABD Hisse", MarketCatalogCategory.UsStockAndEtf, "odeme kart finans"),
        new("MA", "Mastercard", InvestmentAssetType.Stock, "USD", "ABD Hisse", MarketCatalogCategory.UsStockAndEtf, "odeme kart finans"),
        new("BRK-B", "Berkshire Hathaway (B)", InvestmentAssetType.Stock, "USD", "ABD Hisse", MarketCatalogCategory.UsStockAndEtf, "warren buffett holding"),
        new("COST", "Costco Wholesale", InvestmentAssetType.Stock, "USD", "ABD Hisse", MarketCatalogCategory.UsStockAndEtf, "perakende market"),
        new("WMT", "Walmart", InvestmentAssetType.Stock, "USD", "ABD Hisse", MarketCatalogCategory.UsStockAndEtf, "perakende market"),
        new("KO", "Coca-Cola Co.", InvestmentAssetType.Stock, "USD", "ABD Hisse", MarketCatalogCategory.UsStockAndEtf, "temettu icecek dividend"),
        new("MCD", "McDonald's", InvestmentAssetType.Stock, "USD", "ABD Hisse", MarketCatalogCategory.UsStockAndEtf, "fast food temettu dividend"),
        new("NKE", "Nike Inc.", InvestmentAssetType.Stock, "USD", "ABD Hisse", MarketCatalogCategory.UsStockAndEtf, "spor giyim ayakkabi"),
        new("DIS", "Walt Disney", InvestmentAssetType.Stock, "USD", "ABD Hisse", MarketCatalogCategory.UsStockAndEtf, "medya eglence"),
        new("UBER", "Uber Technologies", InvestmentAssetType.Stock, "USD", "ABD Hisse", MarketCatalogCategory.UsStockAndEtf, "ulasim mobilite"),
        new("ARM", "Arm Holdings", InvestmentAssetType.Stock, "USD", "ABD Hisse", MarketCatalogCategory.UsStockAndEtf, "chip cpu yari iletken"),
        new("TSM", "TSMC (Taiwan Semi)", InvestmentAssetType.Stock, "USD", "ABD Hisse", MarketCatalogCategory.UsStockAndEtf, "chip foundry yari iletken"),
        new("ASML", "ASML Holding", InvestmentAssetType.Stock, "USD", "ABD Hisse", MarketCatalogCategory.UsStockAndEtf, "litografi chip avrupa"),
        new("SPY", "SPDR S&P 500 ETF", InvestmentAssetType.Stock, "USD", "ABD ETF", MarketCatalogCategory.UsStockAndEtf, "etf sp500 s&p500 endeks"),
        new("QQQ", "Invesco Nasdaq-100 ETF", InvestmentAssetType.Stock, "USD", "ABD ETF", MarketCatalogCategory.UsStockAndEtf, "etf nasdaq teknoloji"),
        new("VOO", "Vanguard S&P 500 ETF", InvestmentAssetType.Stock, "USD", "ABD ETF", MarketCatalogCategory.UsStockAndEtf, "etf vanguard sp500 s&p"),
        new("VTI", "Vanguard Total Stock ETF", InvestmentAssetType.Stock, "USD", "ABD ETF", MarketCatalogCategory.UsStockAndEtf, "etf vanguard total market"),
        new("SCHD", "Schwab US Dividend ETF", InvestmentAssetType.Stock, "USD", "ABD ETF", MarketCatalogCategory.UsStockAndEtf, "etf temettu dividend"),
        new("GLD", "SPDR Gold Shares ETF", InvestmentAssetType.Stock, "USD", "ABD ETF", MarketCatalogCategory.UsStockAndEtf, "etf altin gold"),
        new("SLV", "iShares Silver Trust ETF", InvestmentAssetType.Stock, "USD", "ABD ETF", MarketCatalogCategory.UsStockAndEtf, "etf gumus silver"),
        new("IBIT", "iShares Bitcoin Trust ETF", InvestmentAssetType.Stock, "USD", "ABD ETF", MarketCatalogCategory.UsStockAndEtf, "etf bitcoin btc blackrock"),
        new("TQQQ", "ProShares UltraPro QQQ", InvestmentAssetType.Stock, "USD", "ABD ETF", MarketCatalogCategory.UsStockAndEtf, "etf nasdaq kaldiracli 3x"),
        new("SMH", "VanEck Semiconductor ETF", InvestmentAssetType.Stock, "USD", "ABD ETF", MarketCatalogCategory.UsStockAndEtf, "etf yari iletken chip"),

        // 3. Kripto (41) — Crypto / USD / Crypto
        new("BTC", "Bitcoin", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "bitcoin kripto crypto"),
        new("ETH", "Ethereum", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "ethereum ether smart contract"),
        new("SOL", "Solana", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "solana"),
        new("BNB", "BNB", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "binance coin"),
        new("XRP", "Ripple (XRP)", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "ripple"),
        new("ADA", "Cardano", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "cardano"),
        new("DOGE", "Dogecoin", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "doge meme"),
        new("AVAX", "Avalanche", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "avalanche"),
        new("TRX", "TRON", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "tron"),
        new("TON", "Toncoin", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "telegram ton"),
        new("SHIB", "Shiba Inu", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "shiba meme"),
        new("LINK", "Chainlink", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "oracle chainlink"),
        new("DOT", "Polkadot", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "polkadot"),
        new("SUI", "Sui", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "sui network"),
        new("LTC", "Litecoin", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "litecoin"),
        new("BCH", "Bitcoin Cash", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "bitcoin cash"),
        new("NEAR", "NEAR Protocol", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "near ai"),
        new("UNI", "Uniswap", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "defi dex"),
        new("APT", "Aptos", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "aptos"),
        new("ARB", "Arbitrum", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "layer2 ethereum"),
        new("OP", "Optimism", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "layer2 ethereum"),
        new("POL", "Polygon", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "matic polygon"),
        new("ATOM", "Cosmos", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "cosmos ibc"),
        new("FIL", "Filecoin", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "depolama storage"),
        new("RENDER", "Render", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "gpu ai rndr"),
        new("FET", "Artificial Superintelligence", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "fetch ai yapay zeka"),
        new("INJ", "Injective", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "defi injective"),
        new("AAVE", "Aave", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "defi lending"),
        new("MKR", "Maker", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "defi dai sky"),
        new("PEPE", "Pepe", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "pepe meme"),
        new("WIF", "dogwifhat", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "solana meme"),
        new("BONK", "Bonk", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "solana meme"),
        new("XLM", "Stellar", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "stellar odeme"),
        new("HBAR", "Hedera", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "hedera hashgraph"),
        new("ALGO", "Algorand", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "algorand"),
        new("VET", "VeChain", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "vechain tedarik"),
        new("ICP", "Internet Computer", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "dfinity icp"),
        new("ETC", "Ethereum Classic", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "ethereum classic"),
        new("RUNE", "THORChain", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "defi swap"),
        new("SEI", "Sei", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "sei layer1"),
        new("USDT", "Tether", InvestmentAssetType.Crypto, "USD", "Kripto", MarketCatalogCategory.Crypto, "stablecoin dolar"),

        // 4. TEFAS Fonları (32) — Fund / TRY / TefasFund
        new("AFT", "Ak Portföy Yeni Teknolojiler", InvestmentAssetType.Fund, "TRY", "TEFAS", MarketCatalogCategory.TefasFund, "teknoloji yabanci fon"),
        new("YAY", "Yapı Kredi Yabancı Teknoloji", InvestmentAssetType.Fund, "TRY", "TEFAS", MarketCatalogCategory.TefasFund, "teknoloji yabanci fon"),
        new("AFA", "Ak Portföy Amerika Yabancı Hisse", InvestmentAssetType.Fund, "TRY", "TEFAS", MarketCatalogCategory.TefasFund, "amerika abd yabanci hisse"),
        new("IPJ", "İş Portföy Elektrikli Araçlar", InvestmentAssetType.Fund, "TRY", "TEFAS", MarketCatalogCategory.TefasFund, "elektrikli arac ev karma"),
        new("MAC", "Marmara Capital Hisse Senedi", InvestmentAssetType.Fund, "TRY", "TEFAS", MarketCatalogCategory.TefasFund, "yerli hisse fon"),
        new("NNF", "Hedef Portföy Birinci Hisse", InvestmentAssetType.Fund, "TRY", "TEFAS", MarketCatalogCategory.TefasFund, "yerli hisse fon"),
        new("IIH", "İstanbul Portföy Üçüncü Hisse", InvestmentAssetType.Fund, "TRY", "TEFAS", MarketCatalogCategory.TefasFund, "yerli hisse fon"),
        new("TTE", "İş Portföy BIST Teknoloji Ağırlıklı", InvestmentAssetType.Fund, "TRY", "TEFAS", MarketCatalogCategory.TefasFund, "teknoloji bist hisse"),
        new("TCD", "Tacirler Portföy Değişken", InvestmentAssetType.Fund, "TRY", "TEFAS", MarketCatalogCategory.TefasFund, "degisken fon"),
        new("TI2", "İş Portföy Hisse Senedi", InvestmentAssetType.Fund, "TRY", "TEFAS", MarketCatalogCategory.TefasFund, "yerli hisse fon"),
        new("GAF", "Garanti Portföy Altın Fonu", InvestmentAssetType.Fund, "TRY", "TEFAS", MarketCatalogCategory.TefasFund, "altin emtia fon"),
        new("OJT", "QNB Finans Portföy Teknoloji", InvestmentAssetType.Fund, "TRY", "TEFAS", MarketCatalogCategory.TefasFund, "teknoloji yabanci fon"),
        new("KZL", "Kuveyt Türk Altın Katılım", InvestmentAssetType.Fund, "TRY", "TEFAS", MarketCatalogCategory.TefasFund, "altin katilim fon"),
        new("TTA", "İş Portföy Altın Fonu", InvestmentAssetType.Fund, "TRY", "TEFAS", MarketCatalogCategory.TefasFund, "altin emtia fon"),
        new("TCA", "Ziraat Portföy Altın Katılım", InvestmentAssetType.Fund, "TRY", "TEFAS", MarketCatalogCategory.TefasFund, "altin katilim ziraat"),
        new("GMR", "Inveo Portföy İkinci Hisse", InvestmentAssetType.Fund, "TRY", "TEFAS", MarketCatalogCategory.TefasFund, "yerli hisse fon"),
        new("ST1", "Strateji Portföy Birinci Hisse", InvestmentAssetType.Fund, "TRY", "TEFAS", MarketCatalogCategory.TefasFund, "yerli hisse fon"),
        new("YAS", "Yapı Kredi Koç Holding İştirak", InvestmentAssetType.Fund, "TRY", "TEFAS", MarketCatalogCategory.TefasFund, "koc istirak hisse"),
        new("IDH", "İş Portföy BIST 100 Dışı", InvestmentAssetType.Fund, "TRY", "TEFAS", MarketCatalogCategory.TefasFund, "bist100 disi hisse"),
        new("BGP", "Ak Portföy Birinci Para Piyasası", InvestmentAssetType.Fund, "TRY", "TEFAS", MarketCatalogCategory.TefasFund, "para piyasasi likit ppf"),
        new("PPN", "Nurol Portföy Para Piyasası", InvestmentAssetType.Fund, "TRY", "TEFAS", MarketCatalogCategory.TefasFund, "para piyasasi likit ppf"),
        new("NRG", "Neo Portföy Para Piyasası", InvestmentAssetType.Fund, "TRY", "TEFAS", MarketCatalogCategory.TefasFund, "para piyasasi likit ppf"),
        new("RPD", "Re-Pie Portföy Değişken", InvestmentAssetType.Fund, "TRY", "TEFAS", MarketCatalogCategory.TefasFund, "degisken fon"),
        new("KUB", "Kuveyt Türk Kira Sertifikaları", InvestmentAssetType.Fund, "TRY", "TEFAS", MarketCatalogCategory.TefasFund, "katilim kira sukuk"),
        new("TMG", "İş Portföy Yabancı Hisse", InvestmentAssetType.Fund, "TRY", "TEFAS", MarketCatalogCategory.TefasFund, "yabanci hisse fon"),
        new("YTD", "Yapı Kredi Yabancı Temettü", InvestmentAssetType.Fund, "TRY", "TEFAS", MarketCatalogCategory.TefasFund, "yabanci temettu fon"),
        new("AFS", "Ak Portföy Sağlık Sektörü", InvestmentAssetType.Fund, "TRY", "TEFAS", MarketCatalogCategory.TefasFund, "saglik yabanci fon"),
        new("GBG", "Inveo Portföy G-20 Yabancı", InvestmentAssetType.Fund, "TRY", "TEFAS", MarketCatalogCategory.TefasFund, "g20 yabanci hisse"),
        new("DFI", "Atlas Portföy Serbest", InvestmentAssetType.Fund, "TRY", "TEFAS", MarketCatalogCategory.TefasFund, "serbest fon"),
        new("HKH", "Hedef Portföy Katılım Hisse", InvestmentAssetType.Fund, "TRY", "TEFAS", MarketCatalogCategory.TefasFund, "katilim hisse fon"),
        new("PRY", "QNB Portföy Para Piyasası", InvestmentAssetType.Fund, "TRY", "TEFAS", MarketCatalogCategory.TefasFund, "para piyasasi likit ppf"),
        new("DBH", "Deniz Portföy Eurobond", InvestmentAssetType.Fund, "TRY", "TEFAS", MarketCatalogCategory.TefasFund, "eurobond borclanma doviz"),

        // 5. Altın, Kıymetli Maden & Emtia (14) — GoldCommodity / GoldAndCommodity
        new("GAU", "Gram Altın (TRY)", InvestmentAssetType.GoldCommodity, "TRY", "Altın / Emtia", MarketCatalogCategory.GoldAndCommodity, "gram altin gold xau"),
        new("CEYREK_ALTIN", "Çeyrek Altın (TRY)", InvestmentAssetType.GoldCommodity, "TRY", "Altın / Emtia", MarketCatalogCategory.GoldAndCommodity, "ceyrek altin gold"),
        new("YARIM_ALTIN", "Yarım Altın (TRY)", InvestmentAssetType.GoldCommodity, "TRY", "Altın / Emtia", MarketCatalogCategory.GoldAndCommodity, "yarim altin gold"),
        new("TAM_ALTIN", "Tam Altın (TRY)", InvestmentAssetType.GoldCommodity, "TRY", "Altın / Emtia", MarketCatalogCategory.GoldAndCommodity, "tam ziynet altin gold"),
        new("CUMHURIYET_ALTINI", "Cumhuriyet Altını (TRY)", InvestmentAssetType.GoldCommodity, "TRY", "Altın / Emtia", MarketCatalogCategory.GoldAndCommodity, "cumhuriyet ata altin gold"),
        new("GC=F", "Ons Altın (USD)", InvestmentAssetType.GoldCommodity, "USD", "Emtia (USD)", MarketCatalogCategory.GoldAndCommodity, "ons altin ounce gold xau"),
        new("XAG_TRY", "Gram Gümüş (TRY)", InvestmentAssetType.GoldCommodity, "TRY", "Altın / Emtia", MarketCatalogCategory.GoldAndCommodity, "gram gumus silver xag"),
        new("SI=F", "Ons Gümüş (USD)", InvestmentAssetType.GoldCommodity, "USD", "Emtia (USD)", MarketCatalogCategory.GoldAndCommodity, "ons gumus ounce silver xag"),
        new("PL=F", "Platin (USD)", InvestmentAssetType.GoldCommodity, "USD", "Emtia (USD)", MarketCatalogCategory.GoldAndCommodity, "platin platinum"),
        new("PA=F", "Paladyum (USD)", InvestmentAssetType.GoldCommodity, "USD", "Emtia (USD)", MarketCatalogCategory.GoldAndCommodity, "paladyum palladium"),
        new("BZ=F", "Brent Petrol (USD)", InvestmentAssetType.GoldCommodity, "USD", "Emtia (USD)", MarketCatalogCategory.GoldAndCommodity, "brent petrol oil crude"),
        new("CL=F", "WTI Petrol (USD)", InvestmentAssetType.GoldCommodity, "USD", "Emtia (USD)", MarketCatalogCategory.GoldAndCommodity, "wti ham petrol oil"),
        new("NG=F", "Doğalgaz (USD)", InvestmentAssetType.GoldCommodity, "USD", "Emtia (USD)", MarketCatalogCategory.GoldAndCommodity, "dogalgaz natural gas"),
        new("HG=F", "Bakır (USD)", InvestmentAssetType.GoldCommodity, "USD", "Emtia (USD)", MarketCatalogCategory.GoldAndCommodity, "bakir copper"),

        // 6. Döviz & Pariteler (16) — Currency / CurrencyAndPair
        new("USD", "Amerikan Doları", InvestmentAssetType.Currency, "TRY", "Döviz", MarketCatalogCategory.CurrencyAndPair, "dolar usdtry fx"),
        new("EUR", "Euro", InvestmentAssetType.Currency, "TRY", "Döviz", MarketCatalogCategory.CurrencyAndPair, "euro eurtry fx"),
        new("GBP", "İngiliz Sterlini", InvestmentAssetType.Currency, "TRY", "Döviz", MarketCatalogCategory.CurrencyAndPair, "sterlin pound gbptry"),
        new("CHF", "İsviçre Frangı", InvestmentAssetType.Currency, "TRY", "Döviz", MarketCatalogCategory.CurrencyAndPair, "frank chftry"),
        new("JPY", "Japon Yeni", InvestmentAssetType.Currency, "TRY", "Döviz", MarketCatalogCategory.CurrencyAndPair, "yen japon jpytry"),
        new("CAD", "Kanada Doları", InvestmentAssetType.Currency, "TRY", "Döviz", MarketCatalogCategory.CurrencyAndPair, "kanada dolari cadtry"),
        new("AUD", "Avustralya Doları", InvestmentAssetType.Currency, "TRY", "Döviz", MarketCatalogCategory.CurrencyAndPair, "avustralya dolari audtry"),
        new("SAR", "Suudi Arabistan Riyali", InvestmentAssetType.Currency, "TRY", "Döviz", MarketCatalogCategory.CurrencyAndPair, "riyal arabistan sartry"),
        new("AED", "BAE Dirhemi", InvestmentAssetType.Currency, "TRY", "Döviz", MarketCatalogCategory.CurrencyAndPair, "dirhem dubai aedtry"),
        new("NOK", "Norveç Kronu", InvestmentAssetType.Currency, "TRY", "Döviz", MarketCatalogCategory.CurrencyAndPair, "norvec kronu noktry"),
        new("SEK", "İsveç Kronu", InvestmentAssetType.Currency, "TRY", "Döviz", MarketCatalogCategory.CurrencyAndPair, "isvec kronu sektry"),
        new("DKK", "Danimarka Kronu", InvestmentAssetType.Currency, "TRY", "Döviz", MarketCatalogCategory.CurrencyAndPair, "danimarka kronu dkktry"),
        new("CNY", "Çin Yuanı", InvestmentAssetType.Currency, "TRY", "Döviz", MarketCatalogCategory.CurrencyAndPair, "yuan cin cnytry"),
        new("EUR/USD", "Euro / ABD Doları Paritesi", InvestmentAssetType.Currency, "USD", "Parite", MarketCatalogCategory.CurrencyAndPair, "eurusd parite parity"),
        new("GBP/USD", "Sterlin / ABD Doları Paritesi", InvestmentAssetType.Currency, "USD", "Parite", MarketCatalogCategory.CurrencyAndPair, "gbpusd parite parity"),
        new("DXY", "ABD Dolar Endeksi (DXY)", InvestmentAssetType.Currency, "USD", "Parite", MarketCatalogCategory.CurrencyAndPair, "dolar endeksi dollar index"),

        // 7. Küresel & Yerel Endeksler (9) — stored as AssetType=Stock for SQLite v4 CHECK compatibility
        new("XU100.IS", "BIST 100 Endeksi", InvestmentAssetType.Stock, "TRY", "Endeks", MarketCatalogCategory.GlobalIndex, "bist100 xu100 borsa istanbul endeks"),
        new("XU030.IS", "BIST 30 Endeksi", InvestmentAssetType.Stock, "TRY", "Endeks", MarketCatalogCategory.GlobalIndex, "bist30 xu030 borsa istanbul endeks"),
        new("^GSPC", "S&P 500 Endeksi", InvestmentAssetType.Stock, "USD", "Endeks", MarketCatalogCategory.GlobalIndex, "sp500 s&p500 s&p 500 abd endeks"),
        new("^NDX", "NASDAQ 100 Endeksi", InvestmentAssetType.Stock, "USD", "Endeks", MarketCatalogCategory.GlobalIndex, "nasdaq100 teknoloji abd endeks"),
        new("^DJI", "Dow Jones Industrial Average", InvestmentAssetType.Stock, "USD", "Endeks", MarketCatalogCategory.GlobalIndex, "dow jones abd endeks"),
        new("^GDAXI", "DAX 40 Endeksi", InvestmentAssetType.Stock, "EUR", "Endeks", MarketCatalogCategory.GlobalIndex, "dax almanya avrupa endeks"),
        new("^FTSE", "FTSE 100 Endeksi", InvestmentAssetType.Stock, "GBP", "Endeks", MarketCatalogCategory.GlobalIndex, "ftse ingiltere londra endeks"),
        new("^N225", "Nikkei 225 Endeksi", InvestmentAssetType.Stock, "JPY", "Endeks", MarketCatalogCategory.GlobalIndex, "nikkei japonya endeks"),
        new("^VIX", "VIX Volatilite Endeksi", InvestmentAssetType.Stock, "USD", "Endeks", MarketCatalogCategory.GlobalIndex, "vix korku volatilite endeks"),

        // 8. Nakit / Mevduat / Tahvil (4) — FixedIncome / FixedIncome
        new("TRY_MEVDUAT", "TL Vadeli Mevduat", InvestmentAssetType.FixedIncome, "TRY", "Nakit / Tahvil", MarketCatalogCategory.FixedIncome, "mevduat faiz tl"),
        new("USD_MEVDUAT", "USD Vadeli Mevduat", InvestmentAssetType.FixedIncome, "USD", "Nakit / Tahvil", MarketCatalogCategory.FixedIncome, "mevduat faiz dolar"),
        new("EUR_MEVDUAT", "EUR Vadeli Mevduat", InvestmentAssetType.FixedIncome, "EUR", "Nakit / Tahvil", MarketCatalogCategory.FixedIncome, "mevduat faiz euro"),
        new("EUROBOND", "Eurobond (USD)", InvestmentAssetType.FixedIncome, "USD", "Nakit / Tahvil", MarketCatalogCategory.FixedIncome, "tahvil bono eurobond")
    ];

    internal static IReadOnlyList<MarketCatalogEntry> GetByAssetType(InvestmentAssetType assetType)
        => assetType == InvestmentAssetType.Stock
            ? All.Where(e => e.AssetType == InvestmentAssetType.Stock && !e.IsIndex).ToList()
            : All.Where(e => e.AssetType == assetType).ToList();

    internal static IReadOnlyList<MarketCatalogEntry> GetByCategory(MarketCatalogCategory category)
        => All.Where(e => e.Category == category).ToList();

    internal static IReadOnlyList<MarketCatalogEntry> GetIndices()
        => All.Where(e => e.Category == MarketCatalogCategory.GlobalIndex).ToList();

    internal static bool IsIndexSymbol(string? symbol)
    {
        var clean = (symbol ?? string.Empty).Trim().ToUpperInvariant();
        if (clean.Length == 0)
            return false;

        if (clean.StartsWith('^') || clean is "XU100.IS" or "XU030.IS" or "XU100" or "XU030")
            return true;

        return All.Any(e => e.IsIndex && e.Symbol.Equals(clean, StringComparison.OrdinalIgnoreCase));
    }

    internal static IReadOnlyList<MarketCatalogEntry> Search(string? query, int limit = 25)
    {
        var max = Math.Clamp(limit, 1, 200);
        var clean = (query ?? string.Empty).Trim();
        if (clean.Length == 0)
            return All.Take(max).ToList();

        var normalized = NormalizeSearch(clean);
        return All
            .Select(entry => (Entry: entry, Score: ComputeMatchScore(entry, clean, normalized)))
            .Where(x => x.Score > 0)
            .OrderByDescending(x => x.Score)
            .ThenBy(x => x.Entry.Symbol, StringComparer.OrdinalIgnoreCase)
            .Take(max)
            .Select(x => x.Entry)
            .ToList();
    }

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

    private static int ComputeMatchScore(MarketCatalogEntry entry, string rawQuery, string normalizedQuery)
    {
        var sym = entry.Symbol;
        var normSym = NormalizeSearch(sym);
        var normName = NormalizeSearch(entry.DisplayName);
        var normGroup = NormalizeSearch(entry.MarketGroup);
        var normKeys = NormalizeSearch(entry.SearchKeywords);

        if (sym.Equals(rawQuery, StringComparison.OrdinalIgnoreCase) || normSym == normalizedQuery)
            return 1000;
        if (normSym.StartsWith(normalizedQuery, StringComparison.Ordinal))
            return 800 - normSym.Length;
        if (normName.StartsWith(normalizedQuery, StringComparison.Ordinal))
            return 600 - normName.Length;
        if (normSym.Contains(normalizedQuery, StringComparison.Ordinal))
            return 500;
        if (normName.Contains(normalizedQuery, StringComparison.Ordinal))
            return 400;
        if (normKeys.Contains(normalizedQuery, StringComparison.Ordinal))
            return 300;
        if (normGroup.Contains(normalizedQuery, StringComparison.Ordinal))
            return 150;
        return 0;
    }

    private static string NormalizeSearch(string value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return string.Empty;

        return value
            .Trim()
            .ToLowerInvariant()
            .Replace('ı', 'i')
            .Replace('ğ', 'g')
            .Replace('ü', 'u')
            .Replace('ş', 's')
            .Replace('ö', 'o')
            .Replace('ç', 'c')
            .Replace(" ", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal);
    }
}
