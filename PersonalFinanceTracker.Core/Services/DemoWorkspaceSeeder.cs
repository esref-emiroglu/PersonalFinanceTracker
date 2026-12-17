using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

/// <summary>
/// Creates and cleanly removes an isolated "Demo Portföyü" showcase workspace without ever modifying
/// the user's personal workspace (WorkspaceId = 1).
/// </summary>
internal sealed class DemoWorkspaceSeeder
{
    internal const string DemoWorkspaceName = "Demo Portföyü";
    private readonly FinanceDatabase _database;

    internal DemoWorkspaceSeeder(FinanceDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
    }

    internal bool HasDemoWorkspace() => FindDemoWorkspaceId().HasValue;

    internal int? FindDemoWorkspaceId()
    {
        if (!File.Exists(_database.PathName) || !_database.SupportsWorkspaceSchema())
            return null;

        var catalog = new WorkspaceStore(_database).LoadCatalog();
        var match = catalog.Workspaces.FirstOrDefault(w =>
            w.Id != WorkspaceSchemaMigrator.DefaultWorkspaceId
            && string.Equals(w.Name, DemoWorkspaceName, StringComparison.OrdinalIgnoreCase));
        return match?.Id;
    }

    internal bool IsWorkspaceEmpty(int workspaceId)
    {
        if (workspaceId <= 0 || !File.Exists(_database.PathName))
            return false;

        var readStore = new ReadOnlyFinanceStore(_database, workspaceId);
        var snapshot = readStore.Load();
        if (snapshot.Transactions.Count > 0 || snapshot.Goals.Count > 0)
            return false;

        if (_database.SupportsAccountsSchema() && new FinancialAccountStore(_database, workspaceId).Load(includeArchived: true).Count > 0)
            return false;

        if (new InvestmentStore(_database, workspaceId).Load(includeClosed: true).Count > 0)
            return false;

        return true;
    }

    internal int SeedOrResetDemoWorkspace(DateTime? referenceDate = null)
    {
        if (!_database.SupportsWorkspaceSchema())
            throw new InvalidOperationException("Demo çalışma alanı oluşturmak için çalışma alanı şeması etkin olmalıdır.");

        var today = (referenceDate ?? DateTime.Today).Date;
        RemoveDemoWorkspace();

        var demoId = new WorkspaceStore(_database).Create(DemoWorkspaceName, WorkspaceType.Personal);
        if (demoId <= WorkspaceSchemaMigrator.DefaultWorkspaceId)
            throw new InvalidOperationException("Güvenlik ihlali: Demo kimliği varsayılan çalışma alanına atanamaz.");

        // 1. Accounts (checking, cash wallet, USD broker account, credit card with statement & due day)
        var accountStore = new FinancialAccountStore(_database, demoId);
        var bankId = accountStore.Create(new FinancialAccountInput(
            "Vadesiz Maaş Hesabı", FinancialAccountType.Bank, "Garanti BBVA", "TRY", 48_500m, 0m, 0m));
        _ = accountStore.Create(new FinancialAccountInput(
            "Nakit Cüzdan", FinancialAccountType.Cash, null, "TRY", 4_250m, 0m, 0m));
        _ = accountStore.Create(new FinancialAccountInput(
            "ABD Broker Hesabı", FinancialAccountType.Bank, "IBKR", "USD", 2_400m, 0m, 0m));
        var cardId = accountStore.Create(new FinancialAccountInput(
            "Miles & Bonus Kart", FinancialAccountType.CreditCard, "Garanti BBVA", "TRY", 0m, 120_000m, 0m,
            StatementDay: 15, DueDay: 25));

        // 2. Credit card installment purchase (18.000 TL / 6 installments)
        new CreditCardStatementService(_database, demoId).CreateInstallmentPurchase(new InstallmentPlanInput(
            cardId, "MacBook Aksesuar Seti", "Alışveriş", 18_000m, 6, today.AddDays(-12)));

        // 3. Six months of realistic income/expense + hidden recurring subscriptions + spending anomaly
        var txStore = new TransactionWriteStore(_database, demoId);
        var transactions = new List<FinanceTransaction>();
        var currentMonthStart = new DateTime(today.Year, today.Month, 1);

        for (var offset = 5; offset >= 1; offset--)
        {
            var mStart = currentMonthStart.AddMonths(-offset);
            var payDay = mStart.AddDays(Math.Min(1, DateTime.DaysInMonth(mStart.Year, mStart.Month) - 1));
            transactions.Add(new FinanceTransaction(0, "Gelir", "Aylık Maaş", 72_000m, "Maaş", payDay, bankId));
            transactions.Add(new FinanceTransaction(0, "Gider", "Ev Kirası", 21_500m, "Kira", mStart.AddDays(4), bankId));
            transactions.Add(new FinanceTransaction(0, "Gider", "Migros Market Alışverişi", 6_200m, "Market", mStart.AddDays(9), cardId));
            transactions.Add(new FinanceTransaction(0, "Gider", "Elektrik & Doğalgaz Faturası", 1_850m, "Faturalar", mStart.AddDays(13), bankId));
            transactions.Add(new FinanceTransaction(0, "Gider", "Dışarıda Yemek & Kahve", 2_400m, "Dışarıda Yemek", mStart.AddDays(17), cardId));
            transactions.Add(new FinanceTransaction(0, "Gider", "Ulaşım & Akaryakıt", 2_100m, "Ulaşım", mStart.AddDays(21), cardId));
        }

        // Hidden subscriptions repeating every ~30 days (not added to RecurringPlans yet)
        for (var offset = 3; offset >= 1; offset--)
        {
            var subDate = today.AddDays(-offset * 30);
            transactions.Add(new FinanceTransaction(0, "Gider", "Netflix Premium Abonelik", 299.99m, "Eğlence", subDate, cardId));
            transactions.Add(new FinanceTransaction(0, "Gider", "Spotify Duo", 99.99m, "Eğlence", subDate.AddDays(2), cardId));
        }

        // Current month data including deliberate Dining anomaly (~3x average)
        transactions.Add(new FinanceTransaction(0, "Gelir", "Aylık Maaş", 74_500m, "Maaş", currentMonthStart.AddDays(Math.Min(1, today.Day - 1)), bankId));
        transactions.Add(new FinanceTransaction(0, "Gider", "Ev Kirası", 21_500m, "Kira", today.AddDays(-Math.Min(today.Day - 1, 3)), bankId));
        transactions.Add(new FinanceTransaction(0, "Gider", "Migros Market Alışverişi", 5_900m, "Market", today, cardId));
        transactions.Add(new FinanceTransaction(0, "Gider", "Dışarıda Yemek & Özel Kutlama", 6_850m, "Dışarıda Yemek", today, cardId));
        txStore.AddBatch(transactions);

        // Demo cross-category #etiket tags so tag summary & search showcase works immediately
        var seededTxs = new ReadOnlyFinanceStore(_database, demoId).Load().Transactions;
        var tagStore = new TransactionTagStore(_database, demoId);
        foreach (var tx in seededTxs)
        {
            if (tx.Description.Contains("Netflix", StringComparison.OrdinalIgnoreCase)
                || tx.Description.Contains("Spotify", StringComparison.OrdinalIgnoreCase))
            {
                tagStore.SetTagsForTransaction(tx.Id, ["#abonelik", "#egitim-eglence"]);
            }
            else if (tx.Description.Contains("Kutlama", StringComparison.OrdinalIgnoreCase))
            {
                tagStore.SetTagsForTransaction(tx.Id, ["#tatil2026", "#kutlama"]);
            }
            else if (tx.Category.Equals("Kira", StringComparison.OrdinalIgnoreCase))
            {
                tagStore.SetTagsForTransaction(tx.Id, ["#sabit-gider"]);
            }
        }

        // 4. Exchange rates + Multi-currency Investments + Portfolio Snapshots + Target Allocations
        new ExchangeRateStore(_database).UpsertRates(
        [
            new ExchangeRateQuote("USD", "TRY", 35.40m, "Demo", DateTime.UtcNow),
            new ExchangeRateQuote("EUR", "TRY", 38.20m, "Demo", DateTime.UtcNow),
            new ExchangeRateQuote("GBP", "TRY", 44.80m, "Demo", DateTime.UtcNow)
        ]);

        var invStore = new InvestmentStore(_database, demoId);
        var thyaoId = invStore.Create(new InvestmentHoldingInput("THYAO", "Türk Hava Yolları", InvestmentAssetType.Stock, 250m, 278m, 332m, "TRY", today.AddMonths(-5), "Demo BIST pozisyonu"));
        var aaplId = invStore.Create(new InvestmentHoldingInput("AAPL", "Apple Inc.", InvestmentAssetType.Stock, 12m, 185m, 228m, "USD", today.AddMonths(-4), "Demo ABD hisse"));
        _ = invStore.Create(new InvestmentHoldingInput("GAUTRY", "Gram Altın", InvestmentAssetType.GoldCommodity, 35m, 2_480m, 2_980m, "TRY", today.AddMonths(-6), "Demo altın varlığı"));
        _ = invStore.Create(new InvestmentHoldingInput("AFT", "Ak Portföy Yeni Teknolojiler Fonu", InvestmentAssetType.Fund, 4_500m, 0.58m, 0.71m, "TRY", today.AddMonths(-3), "Demo TEFAS fonu"));
        _ = invStore.Create(new InvestmentHoldingInput("BTC", "Bitcoin", InvestmentAssetType.Crypto, 0.035m, 64_000m, 88_500m, "USD", today.AddMonths(-3), "Demo kripto pozisyonu"));

        SeedMarketHistoriesForHoldings(_database, invStore.Load(), today);

        var invTxStore = new InvestmentTransactionStore(_database, demoId);
        invTxStore.Record(new InvestmentTransactionInput(thyaoId, InvestmentTransactionType.Dividend, 0m, 0m, 0m, null, today.AddMonths(-1), "Yıllık temettü geliri", GrossDividendAmount: 2_450m));
        invTxStore.Record(new InvestmentTransactionInput(aaplId, InvestmentTransactionType.Dividend, 0m, 0m, 0m, null, today.AddDays(-20), "Çeyreklik temettü", GrossDividendAmount: 24m));

        var snapshotStore = new PortfolioSnapshotStore(_database, demoId);
        for (var i = 4; i >= 0; i--)
        {
            var snapDate = today.AddDays(-i * 7);
            var factor = 0.88m + (4 - i) * 0.03m;
            var mv = Math.Round(395_000m * factor, 2);
            snapshotStore.UpsertSnapshot(new PortfolioSnapshot(demoId, snapDate, "TRY", mv, 315_000m, mv - 315_000m, 0m, 3_300m, DateTime.UtcNow));
        }

        new TargetAllocationStore(_database, demoId).SaveTargets(
        [
            new(PortfolioStrategyClass.Stock, 40m),
            new(PortfolioStrategyClass.GoldCommodity, 25m),
            new(PortfolioStrategyClass.Cash, 15m),
            new(PortfolioStrategyClass.Fund, 10m),
            new(PortfolioStrategyClass.Currency, 5m),
            new(PortfolioStrategyClass.Crypto, 5m)
        ]);

        // 5. Budgets, Savings Goals, Recurring Plans (explicitly excludes Netflix/Spotify so SmartInsights discovers them!)
        var budgetStore = new BudgetWriteStore(_database, demoId);
        budgetStore.Add(new BudgetWriteRecord(0, "Market", today.Year, today.Month, 7_500m));
        budgetStore.Add(new BudgetWriteRecord(0, "Dışarıda Yemek", today.Year, today.Month, 3_500m));
        budgetStore.Add(new BudgetWriteRecord(0, "Faturalar", today.Year, today.Month, 2_500m));

        var goalStore = new SavingsGoalWriteStore(_database, demoId);
        goalStore.Add(new SavingsGoalWriteRecord(0, "Acil Durum Fonu (6 Ay)", 180_000m, 112_500m));
        goalStore.Add(new SavingsGoalWriteRecord(0, "Yaz Tatili & Seyahat", 65_000m, 34_000m));

        var recurringStore = new RecurringPlanStore(_database, demoId);
        recurringStore.Create(new RecurringPlanInput("Aylık Maaş", "Gelir", 74_500m, "Maaş", bankId, currentMonthStart.AddMonths(1), RecurrenceFrequency.Monthly, null, "Demo düzenli gelir"));
        recurringStore.Create(new RecurringPlanInput("Ev Kirası", "Gider", 21_500m, "Kira", bankId, currentMonthStart.AddMonths(1).AddDays(4), RecurrenceFrequency.Monthly, null, "Demo düzenli kira"));

        return demoId;
    }

    internal bool RemoveDemoWorkspace()
    {
        var demoId = FindDemoWorkspaceId();
        if (!demoId.HasValue)
            return false;

        if (demoId.Value == WorkspaceSchemaMigrator.DefaultWorkspaceId)
            throw new InvalidOperationException("Varsayılan kişisel çalışma alanı silinemez.");

        // Clean physical attachment files before deleting DB rows
        new AttachmentService(_database, demoId.Value).DeleteAllForWorkspace();

        // Safety backup before destructive workspace cleanup
        new TransactionWriteStore(_database, WorkspaceSchemaMigrator.DefaultWorkspaceId).CreateVerifiedBackupForWrite();

        string[] candidateTables =
        [
            "MarketWatchlist",
            "TransactionAttachments",
            "TransactionTags",
            "TransactionSplits",
            "FxAccountTransfers",
            "PersonalDebtPayments",
            "PersonalDebts",
            "Loans",
            "AlertStates",
            "TargetAllocations",
            "InstallmentSchedules",
            "InstallmentPlans",
            "AccountMovements",
            "InvestmentTransactions",
            "PortfolioSnapshots",
            "NetWorthSnapshots",
            "RecurringOccurrences",
            "RecurringPlans",
            "CategoryRules",
            "Investments",
            "MonthlyBudgets",
            "SavingsGoals",
            "Transactions",
            "FinancialAccounts"
        ];

        using var connection = _database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            foreach (var table in candidateTables)
            {
                if (!TableHasWorkspaceIdColumn(connection, transaction, table))
                    continue;

                using var del = connection.CreateCommand();
                del.Transaction = transaction;
                del.CommandText = $"DELETE FROM {table} WHERE WorkspaceId = $workspaceId;";
                del.Parameters.AddWithValue("$workspaceId", demoId.Value);
                del.ExecuteNonQuery();
            }

            using var delWorkspace = connection.CreateCommand();
            delWorkspace.Transaction = transaction;
            delWorkspace.CommandText = "DELETE FROM Workspaces WHERE Id = $workspaceId AND Id <> $defaultId;";
            delWorkspace.Parameters.AddWithValue("$workspaceId", demoId.Value);
            delWorkspace.Parameters.AddWithValue("$defaultId", WorkspaceSchemaMigrator.DefaultWorkspaceId);
            delWorkspace.ExecuteNonQuery();

            transaction.Commit();
            return true;
        }
        catch
        {
            try { transaction.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    internal static void SeedMarketHistoriesForHoldings(
        FinanceDatabase database,
        IReadOnlyList<InvestmentHolding> holdings,
        DateTime today)
    {
        if (holdings.Count == 0)
            return;

        var utcNow = DateTime.UtcNow;
        var batch = new List<(InvestmentAssetType AssetType, MarketAssetSnapshot Snapshot)>(holdings.Count);
        var endDate = today.Date;
        var extraItems = new[]
        {
            new InvestmentHolding(0, 1, "ETH", "Ethereum", InvestmentAssetType.Crypto, 1m, 2_800m, 3_420m, "USD", today.AddMonths(-2), "", utcNow),
            new InvestmentHolding(0, 1, "BTC", "Bitcoin", InvestmentAssetType.Crypto, 1m, 64_000m, 88_500m, "USD", today.AddMonths(-2), "", utcNow),
            new InvestmentHolding(0, 1, "USD", "ABD Doları", InvestmentAssetType.Currency, 1m, 33.5m, 35.40m, "TRY", today.AddMonths(-2), "", utcNow)
        };
        var existingKeys = new HashSet<string>(
            holdings.Select(h => MarketPriceHistoryStore.BuildAssetKey(h.Symbol, h.AssetType, h.CurrencyCode)),
            StringComparer.OrdinalIgnoreCase);

        foreach (var holding in holdings.Concat(extraItems.Where(e => !existingKeys.Contains(MarketPriceHistoryStore.BuildAssetKey(e.Symbol, e.AssetType, e.CurrencyCode)))))
        {
            if (holding.CurrentPrice <= 0m)
                continue;

            var seed = Math.Abs(StringComparer.OrdinalIgnoreCase.GetHashCode(holding.Symbol));
            var startRatio = holding.AssetType switch
            {
                InvestmentAssetType.Crypto => 0.78m,
                InvestmentAssetType.Fund => 0.87m,
                InvestmentAssetType.GoldCommodity => 0.89m,
                InvestmentAssetType.Currency => 0.94m,
                _ => holding.CurrentPrice >= holding.AverageCost ? 0.84m : 1.08m
            };

            var startPrice = Math.Max(0.0001m, holding.CurrentPrice * startRatio);
            var points = new List<MarketPricePoint>(90);
            var decimals = holding.CurrentPrice < 10m ? 6 : 2;
            var supportsOhlc = holding.AssetType != InvestmentAssetType.Fund;
            decimal? prevBarClose = null;

            for (var i = 89; i >= 0; i--)
            {
                var date = endDate.AddDays(-i);
                var t = (89m - i) / 89m;
                var trend = startPrice + (holding.CurrentPrice - startPrice) * t;
                var phase = (89 - i + (seed % 11)) * 0.34d;
                var amp = holding.AssetType == InvestmentAssetType.Crypto ? 0.042d
                    : holding.AssetType == InvestmentAssetType.Fund ? 0.014d
                    : holding.AssetType == InvestmentAssetType.Currency ? 0.006d
                    : 0.024d;
                var wave = (decimal)(Math.Sin(phase) * amp + Math.Cos(phase * 0.57d) * (amp * 0.55d));
                var close = i == 0
                    ? decimal.Round(holding.CurrentPrice, decimals)
                    : decimal.Round(Math.Max(0.0001m, trend * (1m + wave)), decimals);

                if (supportsOhlc)
                {
                    var openJitter = (decimal)(Math.Cos(phase * 1.15d) * amp * 0.35d);
                    var open = prevBarClose ?? decimal.Round(Math.Max(0.0001m, close * (1m - openJitter)), decimals);
                    var wickPad = Math.Max(0.0001m, Math.Abs(close - open) * 0.45m + close * (holding.AssetType == InvestmentAssetType.Crypto ? 0.014m : 0.008m));
                    var high = decimal.Round(Math.Max(open, close) + wickPad, decimals);
                    var low = decimal.Round(Math.Max(0.0001m, Math.Min(open, close) - wickPad * 0.85m), decimals);
                    var baseVol = holding.AssetType switch
                    {
                        InvestmentAssetType.Crypto => 45_000m,
                        InvestmentAssetType.Stock => holding.CurrencyCode == "USD" ? 38_000_000m : 14_500_000m,
                        InvestmentAssetType.GoldCommodity => 185_000m,
                        _ => 95_000m
                    };
                    var volWave = (decimal)(0.75d + 0.5d * Math.Abs(Math.Sin(phase * 1.7d)) + (double)(Math.Abs(close - open) / Math.Max(0.0001m, close)) * 8d);
                    var volume = decimal.Round(baseVol * volWave, 0);
                    points.Add(new MarketPricePoint(date, close, open, high, low, volume));
                    prevBarClose = close;
                }
                else
                {
                    points.Add(new MarketPricePoint(date, close));
                }
            }

            var latest = points[^1];
            var prev = points.Count >= 2 ? points[^2].ClosePrice : latest.ClosePrice;
            var pct = prev > 0m ? decimal.Round(((latest.ClosePrice - prev) / prev) * 100m, 2) : 0m;

            var (source, delay) = holding.AssetType switch
            {
                InvestmentAssetType.Fund => ("TEFAS", "TEFAS Günlük"),
                InvestmentAssetType.Crypto => ("Binance", "Canlı"),
                InvestmentAssetType.GoldCommodity => ("TCMB+Yahoo", "15 dk gecikmeli"),
                InvestmentAssetType.Currency => ("TCMB", "Canlı"),
                _ => ("Yahoo", "15 dk gecikmeli")
            };

            var quote = new MarketPriceQuote(
                holding.Symbol,
                holding.CurrencyCode,
                latest.ClosePrice,
                source,
                utcNow,
                prev,
                pct,
                delay,
                holding.Name);

            batch.Add((holding.AssetType, new MarketAssetSnapshot(quote, points, HasOhlc: supportsOhlc, IsIntraday: false)));
        }

        if (batch.Count > 0)
            new MarketPriceHistoryStore(database).UpsertSnapshotBatch(batch);
    }

    private static bool TableHasWorkspaceIdColumn(SqliteConnection connection, SqliteTransaction transaction, string tableName)
    {
        using var existsCmd = connection.CreateCommand();
        existsCmd.Transaction = transaction;
        existsCmd.CommandText = "SELECT 1 FROM sqlite_master WHERE type='table' AND name=$name LIMIT 1;";
        existsCmd.Parameters.AddWithValue("$name", tableName);
        if (existsCmd.ExecuteScalar() is null)
            return false;

        using var colCmd = connection.CreateCommand();
        colCmd.Transaction = transaction;
        colCmd.CommandText = $"PRAGMA table_info({tableName});";
        using var reader = colCmd.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), "WorkspaceId", StringComparison.OrdinalIgnoreCase))
                return true;
        }

        return false;
    }
}
