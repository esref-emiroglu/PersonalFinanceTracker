using System.IO;
using System.Windows;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker.Wpf;

/// <summary>
/// Interaction logic for App.xaml
/// </summary>
public partial class App : Application
{
    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        if (e.Args.Contains("--validate-test-db", StringComparer.OrdinalIgnoreCase))
        {
            var exitCode = ValidateTestDatabase();
            Shutdown(exitCode);
            return;
        }

        if (e.Args.Length > 0 && string.Equals(e.Args[0], "--prepare-ui-preview-db", StringComparison.OrdinalIgnoreCase))
        {
            var exitCode = PrepareUiPreviewDatabase(e.Args);
            Shutdown(exitCode);
            return;
        }

        var services = FinanceServiceContainer.CreateDefault();
        try
        {
            DatabaseSchemaUpgradeService.EnsureUpToDate(services.Database);
            if (File.Exists(services.Database.PathName))
                services.DatabaseMaintenanceService.EnsureRecommendedIndexes();
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show(
                $"Yerel veritabanı şeması v{WorkspaceSchemaMigrator.CurrentVersion} sürümüne yükseltilemedi. Mevcut verileriniz Backups/ ön-yedeğiyle korunmuştur.\n\n{ex.Message}",
                "Veritabanı Şema Yükseltme",
                MessageBoxButton.OK,
                MessageBoxImage.Warning);
        }

        try
        {
            var prefs = services.AppPreferenceStore.Load();
            ThemeManager.ApplyTheme(prefs.ThemeMode);
            LocalizationManager.ApplyLanguage(prefs.LanguageCode, services.LocalizationService);
        }
        catch
        {
            ThemeManager.ApplyTheme(AppThemeMode.Dark);
            LocalizationManager.ApplyLanguage(LocalizationService.TurkishLanguageCode, services.LocalizationService);
        }
        var window = new MainWindow(services);
        MainWindow = window;
        window.Show();
    }

    private static int PrepareUiPreviewDatabase(string[] args)
    {
        try
        {
            if (args.Length != 3)
                throw new ArgumentException("Önizleme veritabanı hazırlamak için dosya yolu ve izinli geçici klasör gerekir.");
            UiPreviewDatabaseBuilder.Create(args[1], args[2], includeInvestments: true);
            return 0;
        }
        catch (Exception ex)
        {
            try
            {
                var root = Path.GetFullPath(args[2]);
                var tempRoot = Path.GetFullPath(Path.GetTempPath()).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
                if (args.Length == 3 && root.StartsWith(tempRoot, StringComparison.OrdinalIgnoreCase) && Directory.Exists(root))
                    File.WriteAllText(Path.Combine(root, "preview-prepare-error.txt"), ex.ToString());
            }
            catch (Exception) { }
            ThemedMessageDialog.Show($"Güvenli görsel test veritabanı hazırlanamadı. Gerçek veritabanına dokunulmadı.\n\n{ex.Message}",
                "Görsel Test Hazırlığı", MessageBoxButton.OK, MessageBoxImage.Error);
            return 3;
        }
    }

    private static int ValidateTestDatabase()
    {
        try
        {
            var database = FinanceDatabase.ForApplication();
            if (!database.IsTestDatabase)
                throw new InvalidOperationException("Doğrulama modu yalnızca açıkça tanımlanmış test veritabanında çalışabilir.");
            if (!database.SupportsWorkspaceSchema())
                throw new InvalidDataException("Test veritabanı çalışma alanı destekli şema sürümünde değil.");

            using var connection = database.OpenReadOnly();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA integrity_check;";
            var integrity = Convert.ToString(command.ExecuteScalar(), System.Globalization.CultureInfo.InvariantCulture);
            if (!string.Equals(integrity, "ok", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException($"Test veritabanı bütünlük kontrolü başarısız: {integrity}");

            return 0;
        }
        catch (Exception ex)
        {
            ThemedMessageDialog.Show($"Test veritabanı doğrulanamadı. Gerçek veritabanına geçiş yapılmadı.\n\n{ex.Message}",
                "Test Veritabanı", MessageBoxButton.OK, MessageBoxImage.Error);
            return 2;
        }
    }
}
