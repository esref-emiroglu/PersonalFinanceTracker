using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

/// <summary>Creates a disposable, synthetic UI-preview database. Never reads or copies user data.</summary>
internal static class UiPreviewDatabaseBuilder
{
    internal static void Create(string databasePath, string permittedRoot, bool includeInvestments = false)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(permittedRoot);

        var root = Path.GetFullPath(permittedRoot).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        var path = Path.GetFullPath(databasePath);
        var realPath = Path.GetFullPath(FinanceDatabase.DefaultPath);
        var tempRoot = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            + Path.DirectorySeparatorChar;
        if (!root.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase)
            || !path.StartsWith(root, StringComparison.OrdinalIgnoreCase)
            || string.Equals(path, realPath, StringComparison.OrdinalIgnoreCase)
            || Path.GetFileName(path) != "transactions-preview.db")
            throw new InvalidOperationException("Önizleme veritabanı yalnızca gerçek veritabanından ayrı, geçici bir klasörde oluşturulabilir.");
        if (Directory.Exists(root) && (File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
            throw new InvalidOperationException("Önizleme klasörü bir bağlantı noktası olamaz.");
        if (File.Exists(path))
            throw new IOException("Bu önizleme dosyası zaten var. Var olan dosyanın üzerine yazılmadı.");

        Directory.CreateDirectory(root);
        var database = FinanceDatabase.ForTest(path, root);
        using (database.CreateTestDatabase()) { }
        while (ReadVersion(database) < WorkspaceSchemaMigrator.CurrentVersion)
            new WorkspaceSchemaMigrator(database).MigrateForTest();
        Seed(database, includeInvestments);
        Validate(database);
    }

    private static int ReadVersion(FinanceDatabase database)
    {
        using var connection = database.OpenReadOnly();
        using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static void Seed(FinanceDatabase database, bool includeInvestments)
    {
        using var connection = database.OpenReadWrite();
        using var transaction = connection.BeginTransaction(deferred: false);
        try
        {
            var now = DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture);
            var today = DateTime.Today;
            var bank = checked((int)Insert(connection, transaction, """
                INSERT INTO FinancialAccounts(WorkspaceId,Name,AccountType,BankName,CurrencyCode,OpeningBalance,CreditLimit,OpeningDebt,CreatedAt,UpdatedAt,IsArchived)
                VALUES(1,'Maaş Hesabı','Bank','Örnek Banka','TRY','18000','0','0',$now,$now,0);
                SELECT last_insert_rowid();
                """, ("$now", now)));
            var cash = checked((int)Insert(connection, transaction, """
                INSERT INTO FinancialAccounts(WorkspaceId,Name,AccountType,BankName,CurrencyCode,OpeningBalance,CreditLimit,OpeningDebt,CreatedAt,UpdatedAt,IsArchived)
                VALUES(1,'Günlük Cüzdan','Cash',NULL,'TRY','2500','0','0',$now,$now,0);
                SELECT last_insert_rowid();
                """, ("$now", now)));
            var card = checked((int)Insert(connection, transaction, """
                INSERT INTO FinancialAccounts(WorkspaceId,Name,AccountType,BankName,CurrencyCode,OpeningBalance,CreditLimit,OpeningDebt,CreatedAt,UpdatedAt,IsArchived)
                VALUES(1,'Seyahat Kartı','CreditCard','Örnek Banka','TRY','0','50000','4200',$now,$now,0);
                SELECT last_insert_rowid();
                """, ("$now", now)));

            var sampleTransactions = new (string Type, string Description, decimal Amount, string Category, DateTime Date, int Account)[]
            {
                ("Gelir", "Aylık maaş", 42000m, "Maaş", today.AddMonths(-5).AddDays(-Math.Min(today.Day - 1, 2)), bank),
                ("Gider", "Ev kirası", 14500m, "Kira", today.AddMonths(-4), bank),
                ("Gelir", "Proje ödemesi", 8500m, "Ek Gelir", today.AddMonths(-3).AddDays(3), bank),
                ("Gider", "Market alışverişi", 3250.75m, "Market", today.AddMonths(-2).AddDays(2), cash),
                ("Gider", "Kart ile ulaşım", 980m, "Ulaşım", today.AddMonths(-1).AddDays(4), card),
                ("Gelir", "Aylık maaş", 42000m, "Maaş", today.AddDays(-4), bank),
                ("Gider", "Elektrik ve su faturası", 1875.40m, "Faturalar", today.AddDays(-2), bank),
                ("Gider", "Kahve ve öğle yemeği", 465.50m, "Yeme İçme", today, cash)
            };
            foreach (var item in sampleTransactions)
                Insert(connection, transaction, """
                    INSERT INTO Transactions(Type,Description,Amount,Category,TransactionDate,WorkspaceId,AccountId)
                    VALUES($type,$description,$amount,$category,$date,1,$account);
                    """, ("$type", item.Type), ("$description", item.Description), ("$amount", Amount(item.Amount)),
                    ("$category", item.Category), ("$date", DateKey(item.Date)), ("$account", item.Account));

            Insert(connection, transaction, """
                INSERT INTO MonthlyBudgets(Category,Year,Month,LimitAmount,WorkspaceId) VALUES('Market',$year,$month,'8000',1);
                """, ("$year", today.Year), ("$month", today.Month));
            Insert(connection, transaction, """
                INSERT INTO MonthlyBudgets(Category,Year,Month,LimitAmount,WorkspaceId) VALUES('Yeme İçme',$year,$month,'3500',1);
                """, ("$year", today.Year), ("$month", today.Month));
            Insert(connection, transaction, """
                INSERT INTO SavingsGoals(Name,TargetAmount,SavedAmount,WorkspaceId) VALUES('Acil Durum Fonu','100000','27500',1);
                """);

            Insert(connection, transaction, """
                INSERT INTO AccountMovements(WorkspaceId,MovementType,SourceAccountId,TargetAccountId,Amount,CurrencyCode,MovementDate,Description,IdempotencyKey,IsCancelled,CreatedAt,UpdatedAt)
                VALUES(1,'Transfer',$bank,$cash,'1500','TRY',$date,'Cüzdana nakit aktarımı',$key,0,$now,$now);
                """, ("$bank", bank), ("$cash", cash), ("$date", DateKey(today.AddDays(-3))), ("$key", Guid.NewGuid().ToString()), ("$now", now));
            Insert(connection, transaction, """
                INSERT INTO AccountMovements(WorkspaceId,MovementType,SourceAccountId,TargetAccountId,Amount,CurrencyCode,MovementDate,Description,IdempotencyKey,IsCancelled,CreatedAt,UpdatedAt)
                VALUES(1,'CreditCardPayment',$bank,$card,'1200','TRY',$date,'Kart borcu ödemesi',$key,0,$now,$now);
                """, ("$bank", bank), ("$card", card), ("$date", DateKey(today.AddDays(-1))), ("$key", Guid.NewGuid().ToString()), ("$now", now));

            var overdue = today.AddDays(-10);
            var upcoming = today.AddDays(2);
            Insert(connection, transaction, """
                INSERT INTO RecurringPlans(WorkspaceId,Name,Type,Amount,Category,AccountId,StartDate,Frequency,EndDate,Description,IsActive,IsCancelled,CreatedAt,UpdatedAt)
                VALUES(1,'İnternet faturası','Gider','650','Faturalar',$account,$start,'Monthly',NULL,'Aylık internet ödemesi',1,0,$now,$now);
                """, ("$account", bank), ("$start", DateKey(overdue)), ("$now", now));
            Insert(connection, transaction, """
                INSERT INTO RecurringPlans(WorkspaceId,Name,Type,Amount,Category,AccountId,StartDate,Frequency,EndDate,Description,IsActive,IsCancelled,CreatedAt,UpdatedAt)
                VALUES(1,'Abonelik yenileme','Gider','249.90','Abonelik',$account,$start,'Monthly',NULL,'Yaklaşan dijital abonelik',1,0,$now,$now);
                """, ("$account", card), ("$start", DateKey(upcoming)), ("$now", now));

            if (includeInvestments)
            {
                Insert(connection, transaction, """
                    CREATE TABLE IF NOT EXISTS Investments (
                        Id INTEGER PRIMARY KEY AUTOINCREMENT,
                        WorkspaceId INTEGER NOT NULL DEFAULT 1 CHECK (WorkspaceId > 0),
                        Symbol TEXT NOT NULL CHECK (length(trim(Symbol)) BETWEEN 1 AND 24),
                        Name TEXT NOT NULL CHECK (length(trim(Name)) BETWEEN 1 AND 120),
                        AssetType TEXT NOT NULL CHECK (AssetType IN ('Stock', 'Fund', 'GoldCommodity', 'Currency', 'Crypto', 'FixedIncome')),
                        Quantity TEXT NOT NULL,
                        AverageCost TEXT NOT NULL,
                        CurrentPrice TEXT NOT NULL,
                        CurrencyCode TEXT NOT NULL DEFAULT 'TRY' CHECK (length(CurrencyCode) = 3),
                        PurchaseDate TEXT NOT NULL,
                        Notes TEXT NOT NULL DEFAULT '',
                        CreatedAt TEXT NOT NULL,
                        UpdatedAt TEXT NOT NULL
                    );
                    CREATE INDEX IF NOT EXISTS IX_Investments_Workspace_Type
                        ON Investments (WorkspaceId, AssetType, Symbol);
                    """);

                var sampleInvestments = new (string Symbol, string Name, string AssetType, decimal Quantity, decimal AverageCost, decimal CurrentPrice, string Currency, DateTime PurchaseDate, string Notes)[]
                {
                    ("THYAO", "Türk Hava Yolları", "Stock", 100m, 265m, 318m, "TRY", today.AddMonths(-4), "BIST30 ana pozisyon"),
                    ("GAU", "Gram Altın", "GoldCommodity", 15m, 2750m, 3120m, "TRY", today.AddMonths(-6), "Fiziki altın karşılığı"),
                    ("AFT", "Ak Portföy Yeni Teknolojiler Fonu", "Fund", 4000m, 0.58m, 0.71m, "TRY", today.AddMonths(-2), "TEFAS teknoloji fonu"),
                    ("AAPL", "Apple Inc.", "Stock", 8m, 195m, 224m, "USD", today.AddMonths(-5), "ABD teknoloji hissesi")
                };

                foreach (var inv in sampleInvestments)
                {
                    Insert(connection, transaction, """
                        INSERT INTO Investments (
                            WorkspaceId, Symbol, Name, AssetType, Quantity, AverageCost, CurrentPrice,
                            CurrencyCode, PurchaseDate, Notes, CreatedAt, UpdatedAt
                        )
                        VALUES (
                            1, $symbol, $name, $assetType, $quantity, $averageCost, $currentPrice,
                            $currency, $purchaseDate, $notes, $now, $now
                        );
                        """,
                        ("$symbol", inv.Symbol),
                        ("$name", inv.Name),
                        ("$assetType", inv.AssetType),
                        ("$quantity", Amount(inv.Quantity)),
                        ("$averageCost", Amount(inv.AverageCost)),
                        ("$currentPrice", Amount(inv.CurrentPrice)),
                        ("$currency", inv.Currency),
                        ("$purchaseDate", DateKey(inv.PurchaseDate)),
                        ("$notes", inv.Notes),
                        ("$now", now));
                }

                Insert(connection, transaction, """
                    CREATE TABLE IF NOT EXISTS ExchangeRates (
                        BaseCurrency TEXT NOT NULL CHECK (length(BaseCurrency) = 3),
                        TargetCurrency TEXT NOT NULL CHECK (length(TargetCurrency) = 3),
                        Rate TEXT NOT NULL,
                        Source TEXT NOT NULL DEFAULT 'Manual',
                        UpdatedAt TEXT NOT NULL,
                        PRIMARY KEY (BaseCurrency, TargetCurrency)
                    );
                    INSERT INTO ExchangeRates (BaseCurrency, TargetCurrency, Rate, Source, UpdatedAt)
                    VALUES ('USD', 'TRY', '35.40', 'Önizleme', $now)
                    ON CONFLICT(BaseCurrency, TargetCurrency) DO UPDATE SET Rate = excluded.Rate, Source = excluded.Source, UpdatedAt = excluded.UpdatedAt;
                    INSERT INTO ExchangeRates (BaseCurrency, TargetCurrency, Rate, Source, UpdatedAt)
                    VALUES ('EUR', 'TRY', '38.20', 'Önizleme', $now)
                    ON CONFLICT(BaseCurrency, TargetCurrency) DO UPDATE SET Rate = excluded.Rate, Source = excluded.Source, UpdatedAt = excluded.UpdatedAt;

                    CREATE TABLE IF NOT EXISTS NetWorthSnapshots (
                        WorkspaceId INTEGER NOT NULL CHECK (WorkspaceId > 0),
                        SnapshotDate TEXT NOT NULL,
                        CashAndBankTry TEXT NOT NULL,
                        InvestmentsTry TEXT NOT NULL,
                        CreditCardDebtTry TEXT NOT NULL,
                        ConsolidatedTryNetWorth TEXT NOT NULL,
                        UpdatedAt TEXT NOT NULL,
                        PRIMARY KEY (WorkspaceId, SnapshotDate)
                    );
                    """, ("$now", now));

                var sampleSnapshots = new (DateTime Date, decimal Cash, decimal Inv, decimal Debt)[]
                {
                    (today.AddMonths(-3), 58_000m, 118_000m, 6_500m),
                    (today.AddMonths(-2), 64_500m, 129_000m, 5_100m),
                    (today.AddMonths(-1), 79_200m, 146_000m, 4_400m),
                    (today, 91_708.35m, 144_884.80m, 3_980m)
                };
                foreach (var snap in sampleSnapshots)
                {
                    Insert(connection, transaction, """
                        INSERT INTO NetWorthSnapshots (
                            WorkspaceId, SnapshotDate, CashAndBankTry, InvestmentsTry, CreditCardDebtTry, ConsolidatedTryNetWorth, UpdatedAt
                        )
                        VALUES (
                            1, $date, $cash, $inv, $debt, $net, $now
                        )
                        ON CONFLICT(WorkspaceId, SnapshotDate) DO UPDATE SET
                            CashAndBankTry = excluded.CashAndBankTry,
                            InvestmentsTry = excluded.InvestmentsTry,
                            CreditCardDebtTry = excluded.CreditCardDebtTry,
                            ConsolidatedTryNetWorth = excluded.ConsolidatedTryNetWorth,
                            UpdatedAt = excluded.UpdatedAt;
                        """,
                        ("$date", DateKey(snap.Date)),
                        ("$cash", Amount(snap.Cash)),
                        ("$inv", Amount(snap.Inv)),
                        ("$debt", Amount(snap.Debt)),
                        ("$net", Amount(snap.Cash + snap.Inv - snap.Debt)),
                        ("$now", now));
                }
            }

            transaction.Commit();

            if (includeInvestments)
            {
                var seededHoldings = new InvestmentStore(database, WorkspaceSchemaMigrator.DefaultWorkspaceId).Load();
                DemoWorkspaceSeeder.SeedMarketHistoriesForHoldings(database, seededHoldings, today);

                var portfolioSnaps = new PortfolioSnapshotStore(database, WorkspaceSchemaMigrator.DefaultWorkspaceId);
                for (var i = 4; i >= 0; i--)
                {
                    var snapDate = today.AddDays(-i * 7);
                    var factor = 0.89m + (4 - i) * 0.0275m;
                    var mv = decimal.Round(144_884.80m * factor, 2);
                    portfolioSnaps.UpsertSnapshot(new PortfolioSnapshot(
                        WorkspaceSchemaMigrator.DefaultWorkspaceId,
                        snapDate,
                        "TRY",
                        mv,
                        121_500m,
                        mv - 121_500m,
                        0m,
                        1_850m,
                        DateTime.UtcNow));
                }
            }
        }
        catch
        {
            try { transaction.Rollback(); } catch (SqliteException) { }
            throw;
        }
    }

    private static long Insert(SqliteConnection connection, SqliteTransaction transaction, string sql, params (string Name, object Value)[] values)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        foreach (var (name, value) in values) command.Parameters.AddWithValue(name, value);
        return sql.Contains("SELECT last_insert_rowid()", StringComparison.OrdinalIgnoreCase)
            ? Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture)
            : command.ExecuteNonQuery();
    }

    private static void Validate(FinanceDatabase database)
    {
        if (ReadVersion(database) != WorkspaceSchemaMigrator.CurrentVersion)
            throw new InvalidDataException("Önizleme veritabanı şema 4 doğrulamasından geçemedi.");
        using var connection = database.OpenReadOnly();
        using var integrity = connection.CreateCommand();
        integrity.CommandText = "PRAGMA integrity_check;";
        if (!string.Equals(Convert.ToString(integrity.ExecuteScalar(), CultureInfo.InvariantCulture), "ok", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Önizleme veritabanı bütünlük kontrolünden geçemedi.");
        using var foreignKeys = connection.CreateCommand();
        foreignKeys.CommandText = "PRAGMA foreign_key_check;";
        using var violations = foreignKeys.ExecuteReader();
        if (violations.Read()) throw new InvalidDataException("Önizleme veritabanında foreign key ihlali var.");
    }

    private static string Amount(decimal value) => value.ToString(CultureInfo.InvariantCulture);
    private static string DateKey(DateTime value) => value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
}
