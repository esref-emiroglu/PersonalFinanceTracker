using System.Globalization;
using System.IO;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Core;

internal sealed class WorkspaceStore
{
    private readonly FinanceDatabase _database;
    private readonly TransactionWriteStore _backupProvider;

    internal WorkspaceStore() : this(FinanceDatabase.ForApplication()) { }

    internal WorkspaceStore(FinanceDatabase database)
    {
        _database = database ?? throw new ArgumentNullException(nameof(database));
        _backupProvider = new TransactionWriteStore(database);
    }

    internal WorkspaceCatalog LoadCatalog()
    {
        if (!_database.SupportsWorkspaceSchema())
        {
            var legacyWorkspace = new WorkspaceRecord(1, "Kişisel Finanslarım", WorkspaceType.Personal, DateTime.UtcNow);
            return new WorkspaceCatalog(false, [legacyWorkspace],
                "Çalışma alanlarını etkinleştirmek için veritabanı geçişi gerekir. Mevcut kişisel verileriniz eski düzenle kullanılmaya devam ediyor.");
        }

        using var connection = _database.OpenReadOnly();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id, Name, Type, CreatedAt FROM Workspaces ORDER BY Id;";
        using var reader = command.ExecuteReader();
        var workspaces = new List<WorkspaceRecord>();
        while (reader.Read())
        {
            if (!Enum.TryParse<WorkspaceType>(reader.GetString(2), ignoreCase: false, out var type))
                throw new InvalidDataException($"'{reader.GetString(2)}' geçerli bir çalışma alanı türü değil.");
            workspaces.Add(new WorkspaceRecord(reader.GetInt32(0), reader.GetString(1), type,
                DateTime.Parse(reader.GetString(3), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind)));
        }

        if (workspaces.Count == 0)
            throw new InvalidDataException("Çalışma alanı şeması var ancak kullanılabilir çalışma alanı bulunamadı.");
        return new WorkspaceCatalog(true, workspaces, "Kayıtlar seçili çalışma alanına göre gösteriliyor.");
    }

    internal WorkspaceRecord? FindById(int id)
    {
        if (id <= 0 || !_database.SupportsWorkspaceSchema()) return null;
        using var connection = _database.OpenReadOnly();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT Id, Name, Type, CreatedAt FROM Workspaces WHERE Id = $id;";
        command.Parameters.AddWithValue("$id", id);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadWorkspace(reader) : null;
    }

    internal int Create(string name, WorkspaceType type)
    {
        Validate(name, type);
        EnsureWorkspaceFeature();
        _backupProvider.CreateVerifiedBackupForWrite();
        using var connection = _database.OpenReadWrite();
        using var command = connection.CreateCommand();
        command.CommandText = "INSERT INTO Workspaces (Name, Type, CreatedAt) VALUES ($name, $type, $createdAt); SELECT last_insert_rowid();";
        command.Parameters.AddWithValue("$name", name.Trim());
        command.Parameters.AddWithValue("$type", type.ToString());
        command.Parameters.AddWithValue("$createdAt", DateTime.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    internal void UpdateName(int id, string name)
    {
        if (id <= 0) throw new ArgumentOutOfRangeException(nameof(id), "Çalışma alanı kimliği geçersiz.");
        ValidateName(name);
        EnsureWorkspaceFeature();
        _backupProvider.CreateVerifiedBackupForWrite();
        using var connection = _database.OpenReadWrite();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE Workspaces SET Name = $name WHERE Id = $id;";
        command.Parameters.AddWithValue("$name", name.Trim());
        command.Parameters.AddWithValue("$id", id);
        if (command.ExecuteNonQuery() != 1)
            throw new InvalidOperationException("Düzenlenecek çalışma alanı bulunamadı.");
    }

    private void EnsureWorkspaceFeature()
    {
        if (!_database.SupportsWorkspaceSchema())
            throw new InvalidOperationException("Çalışma alanı yönetimi veritabanı geçişinden sonra kullanılabilir.");
    }

    private static WorkspaceRecord ReadWorkspace(SqliteDataReader reader)
    {
        if (!Enum.TryParse<WorkspaceType>(reader.GetString(2), out var type))
            throw new InvalidDataException("Veritabanındaki çalışma alanı türü geçersiz.");
        return new WorkspaceRecord(reader.GetInt32(0), reader.GetString(1), type,
            DateTime.Parse(reader.GetString(3), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind));
    }

    private static void Validate(string name, WorkspaceType type)
    {
        ValidateName(name);
        if (type is not WorkspaceType.Personal and not WorkspaceType.Business)
            throw new ArgumentOutOfRangeException(nameof(type), "Çalışma alanı türü Kişisel veya İşletme olmalıdır.");
    }

    private static void ValidateName(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("Çalışma alanı adı boş olamaz.", nameof(name));
        if (name.Trim().Length > 100) throw new ArgumentException("Çalışma alanı adı en fazla 100 karakter olabilir.", nameof(name));
    }
}
