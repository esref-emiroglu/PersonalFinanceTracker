using System.Globalization;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker
{
    internal sealed class TransactionRepository
    {
        private readonly string appDataFolder;
        private readonly string databasePath;
        private readonly string connectionString;

        public TransactionRepository()
        {
            string appDataFolder = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "PersonalFinanceTracker");
            this.appDataFolder = appDataFolder;
            databasePath = Path.Combine(appDataFolder, "transactions.db");
            connectionString = new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Mode = SqliteOpenMode.ReadWriteCreate
            }.ToString();
        }

        public void Initialize()
        {
            Directory.CreateDirectory(appDataFolder);
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS Transactions (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Type TEXT NOT NULL CHECK (Type IN ('Gelir', 'Gider')),
                    Description TEXT NOT NULL,
                    Amount TEXT NOT NULL,
                    Category TEXT NOT NULL,
                    TransactionDate TEXT NOT NULL
                );
                CREATE INDEX IF NOT EXISTS IX_Transactions_TransactionDate
                    ON Transactions (TransactionDate);
                CREATE TABLE IF NOT EXISTS MonthlyBudgets (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Category TEXT NOT NULL,
                    Year INTEGER NOT NULL,
                    Month INTEGER NOT NULL CHECK (Month BETWEEN 1 AND 12),
                    LimitAmount TEXT NOT NULL,
                    UNIQUE (Category, Year, Month)
                );
                CREATE TABLE IF NOT EXISTS SavingsGoals (
                    Id INTEGER PRIMARY KEY AUTOINCREMENT,
                    Name TEXT NOT NULL,
                    TargetAmount TEXT NOT NULL,
                    SavedAmount TEXT NOT NULL,
                    CreatedAt TEXT NOT NULL DEFAULT CURRENT_TIMESTAMP
                );
                """;
            command.ExecuteNonQuery();
        }

        public List<TransactionRecord> GetAll()
        {
            var records = new List<TransactionRecord>();
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT Id, Type, Description, Amount, Category, TransactionDate
                FROM Transactions
                ORDER BY TransactionDate DESC, Id DESC;
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                records.Add(new TransactionRecord
                {
                    Id = reader.GetInt32(0),
                    Type = reader.GetString(1),
                    Description = reader.GetString(2),
                    Amount = decimal.Parse(reader.GetString(3), CultureInfo.InvariantCulture),
                    Category = reader.GetString(4),
                    Date = DateTime.ParseExact(reader.GetString(5), "yyyy-MM-dd", CultureInfo.InvariantCulture)
                });
            }

            return records;
        }

        public List<TransactionRecord> GetBetween(DateTime startInclusive, DateTime endExclusive)
        {
            var records = new List<TransactionRecord>();
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT Id, Type, Description, Amount, Category, TransactionDate
                FROM Transactions
                WHERE TransactionDate >= $start AND TransactionDate < $end
                ORDER BY TransactionDate, Id;
                """;
            command.Parameters.AddWithValue("$start", startInclusive.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$end", endExclusive.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                records.Add(new TransactionRecord
                {
                    Id = reader.GetInt32(0),
                    Type = reader.GetString(1),
                    Description = reader.GetString(2),
                    Amount = decimal.Parse(reader.GetString(3), CultureInfo.InvariantCulture),
                    Category = reader.GetString(4),
                    Date = DateTime.ParseExact(reader.GetString(5), "yyyy-MM-dd", CultureInfo.InvariantCulture)
                });
            }

            return records;
        }

        public List<BudgetRecord> GetBudgets(int year, int month)
        {
            var budgets = new List<BudgetRecord>();
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT Id, Category, Year, Month, LimitAmount
                FROM MonthlyBudgets
                WHERE Year = $year AND Month = $month
                ORDER BY Category COLLATE NOCASE;
                """;
            command.Parameters.AddWithValue("$year", year);
            command.Parameters.AddWithValue("$month", month);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                budgets.Add(new BudgetRecord
                {
                    Id = reader.GetInt32(0),
                    Category = reader.GetString(1),
                    Year = reader.GetInt32(2),
                    Month = reader.GetInt32(3),
                    LimitAmount = decimal.Parse(reader.GetString(4), CultureInfo.InvariantCulture)
                });
            }
            return budgets;
        }

        public int AddBudget(BudgetRecord budget)
        {
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO MonthlyBudgets (Category, Year, Month, LimitAmount)
                VALUES ($category, $year, $month, $limit);
                SELECT last_insert_rowid();
                """;
            AddBudgetParameters(command, budget);
            return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        public void UpdateBudget(BudgetRecord budget)
        {
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE MonthlyBudgets
                SET Category = $category, Year = $year, Month = $month, LimitAmount = $limit
                WHERE Id = $id;
                """;
            AddBudgetParameters(command, budget);
            command.Parameters.AddWithValue("$id", budget.Id);
            if (command.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("Düzenlenecek bütçe bulunamadı.");
        }

        public void DeleteBudget(int id)
        {
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM MonthlyBudgets WHERE Id = $id;";
            command.Parameters.AddWithValue("$id", id);
            if (command.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("Silinecek bütçe bulunamadı.");
        }

        public List<SavingsGoalRecord> GetSavingsGoals()
        {
            var goals = new List<SavingsGoalRecord>();
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT Id, Name, TargetAmount, SavedAmount
                FROM SavingsGoals
                ORDER BY Id DESC;
                """;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                goals.Add(new SavingsGoalRecord
                {
                    Id = reader.GetInt32(0),
                    Name = reader.GetString(1),
                    TargetAmount = decimal.Parse(reader.GetString(2), CultureInfo.InvariantCulture),
                    SavedAmount = decimal.Parse(reader.GetString(3), CultureInfo.InvariantCulture)
                });
            }
            return goals;
        }

        public int AddSavingsGoal(SavingsGoalRecord goal)
        {
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO SavingsGoals (Name, TargetAmount, SavedAmount)
                VALUES ($name, $target, $saved);
                SELECT last_insert_rowid();
                """;
            AddGoalParameters(command, goal);
            return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        public void UpdateSavingsGoal(SavingsGoalRecord goal)
        {
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE SavingsGoals
                SET Name = $name, TargetAmount = $target, SavedAmount = $saved
                WHERE Id = $id;
                """;
            AddGoalParameters(command, goal);
            command.Parameters.AddWithValue("$id", goal.Id);
            if (command.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("Düzenlenecek birikim hedefi bulunamadı.");
        }

        public void DeleteSavingsGoal(int id)
        {
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM SavingsGoals WHERE Id = $id;";
            command.Parameters.AddWithValue("$id", id);
            if (command.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("Silinecek birikim hedefi bulunamadı.");
        }

        private static void AddBudgetParameters(SqliteCommand command, BudgetRecord budget)
        {
            command.Parameters.AddWithValue("$category", budget.Category);
            command.Parameters.AddWithValue("$year", budget.Year);
            command.Parameters.AddWithValue("$month", budget.Month);
            command.Parameters.AddWithValue("$limit", budget.LimitAmount.ToString(CultureInfo.InvariantCulture));
        }

        private static void AddGoalParameters(SqliteCommand command, SavingsGoalRecord goal)
        {
            command.Parameters.AddWithValue("$name", goal.Name);
            command.Parameters.AddWithValue("$target", goal.TargetAmount.ToString(CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$saved", goal.SavedAmount.ToString(CultureInfo.InvariantCulture));
        }

        public int Add(TransactionRecord record)
        {
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO Transactions (Type, Description, Amount, Category, TransactionDate)
                VALUES ($type, $description, $amount, $category, $date);
                SELECT last_insert_rowid();
                """;
            command.Parameters.AddWithValue("$type", record.Type);
            command.Parameters.AddWithValue("$description", record.Description);
            command.Parameters.AddWithValue("$amount", record.Amount.ToString(CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$category", record.Category);
            command.Parameters.AddWithValue("$date", record.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
            return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        }

        public void Delete(int id)
        {
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM Transactions WHERE Id = $id;";
            command.Parameters.AddWithValue("$id", id);
            if (command.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("Seçilen kayıt veritabanında bulunamadı.");
        }

        public void Update(TransactionRecord record)
        {
            using var connection = new SqliteConnection(connectionString);
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE Transactions
                SET Type = $type,
                    Description = $description,
                    Amount = $amount,
                    Category = $category,
                    TransactionDate = $date
                WHERE Id = $id;
                """;
            command.Parameters.AddWithValue("$id", record.Id);
            command.Parameters.AddWithValue("$type", record.Type);
            command.Parameters.AddWithValue("$description", record.Description);
            command.Parameters.AddWithValue("$amount", record.Amount.ToString(CultureInfo.InvariantCulture));
            command.Parameters.AddWithValue("$category", record.Category);
            command.Parameters.AddWithValue("$date", record.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));

            if (command.ExecuteNonQuery() != 1)
                throw new InvalidOperationException("Düzenlenecek kayıt veritabanında bulunamadı.");
        }
    }
}
