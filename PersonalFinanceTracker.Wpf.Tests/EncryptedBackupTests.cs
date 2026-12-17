using System.Buffers.Binary;
using System.IO;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

[Collection(WpfUiTestCollection.Name)]
public sealed class EncryptedBackupTests(WpfApplicationFixture wpf)
{
    private const string StrongPassword = "SüperGüçlüParola!2026";

    [Fact]
    public void EncryptedBackup_RoundTrip_ExportDecryptAndAtomicRestore_Succeeds()
    {
        var root = CreateTempRoot("EncRoundTrip");
        var dbPath = Path.Combine(root, "transactions-preview.db");
        var packagePath = Path.Combine(root, "portable", "backup.pftbak");
        try
        {
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: true);
            var database = FinanceDatabase.ForTest(dbPath, root);
            var backupRestore = new BackupRestoreService(database);
            var encryptedService = new EncryptedBackupService(database, backupRestore);
            var readStore = new ReadOnlyFinanceStore(database, 1);
            var writeStore = new TransactionWriteStore(database, 1);

            var baselineTxCount = readStore.Load().Transactions.Count;

            var exportResult = encryptedService.ExportEncryptedBackup(packagePath, StrongPassword);
            Assert.True(File.Exists(packagePath));
            Assert.True(exportResult.PackageBytes > EncryptedBackupService.HeaderTotalLength);
            Assert.Equal(600_000, exportResult.Iterations);

            // Inspect raw binary header: "PFTB" | version=2 | big-endian iterations=600_000
            var rawHeader = File.ReadAllBytes(packagePath);
            Assert.Equal("PFTB"u8.ToArray(), rawHeader[..4]);
            Assert.Equal(EncryptedBackupService.FormatVersion, rawHeader[4]);
            Assert.Equal(600_000, BinaryPrimitives.ReadInt32BigEndian(rawHeader.AsSpan(5, 4)));

            // Mutate live database after export.
            writeStore.Add(new FinanceTransaction(0, "Gider", "Silinecek Geçici Kayıt", 12_345m, "Market", DateTime.Today));
            Assert.Equal(baselineTxCount + 1, readStore.Load().Transactions.Count);

            // Import & atomic restore.
            var importResult = encryptedService.ImportEncryptedBackup(packagePath, StrongPassword);
            Assert.True(File.Exists(importResult.PreRestoreBackupPath));
            Assert.Equal(baselineTxCount, readStore.Load().Transactions.Count);
            Assert.DoesNotContain(readStore.Load().Transactions, t => t.Description == "Silinecek Geçici Kayıt");

            // Ensure no staging temporary file was left inside Backups/.
            Assert.Empty(Directory.GetFiles(backupRestore.BackupDirectory, "import-stage-*.db"));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void EncryptedBackup_WrongPassword_IsRejected_AndLeavesLiveDatabaseUntouched()
    {
        var root = CreateTempRoot("EncWrongPwd");
        var dbPath = Path.Combine(root, "transactions-preview.db");
        var packagePath = Path.Combine(root, "backup.pftbak");
        try
        {
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: true);
            var database = FinanceDatabase.ForTest(dbPath, root);
            var backupRestore = new BackupRestoreService(database);
            var encryptedService = new EncryptedBackupService(database, backupRestore);

            encryptedService.ExportEncryptedBackup(packagePath, StrongPassword);
            var dbHashBefore = HashFile(dbPath);

            var ex = Assert.Throws<CryptographicException>(() =>
                encryptedService.ImportEncryptedBackup(packagePath, "YanlışParola!2026"));

            Assert.Contains("Parola hatalı", ex.Message, StringComparison.Ordinal);
            Assert.Equal(dbHashBefore, HashFile(dbPath));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void EncryptedBackup_TamperedHeaderOrCiphertextByte_FailsGcmAuthentication_AndLeavesLiveDbUntouched()
    {
        var root = CreateTempRoot("EncTamper");
        var dbPath = Path.Combine(root, "transactions-preview.db");
        var packagePath = Path.Combine(root, "backup.pftbak");
        var tamperedHeaderPath = Path.Combine(root, "tampered-header.pftbak");
        var tamperedBodyPath = Path.Combine(root, "tampered-body.pftbak");
        try
        {
            UiPreviewDatabaseBuilder.Create(dbPath, root);
            var database = FinanceDatabase.ForTest(dbPath, root);
            var encryptedService = new EncryptedBackupService(database, new BackupRestoreService(database));

            encryptedService.ExportEncryptedBackup(packagePath, StrongPassword);
            var dbHashBefore = HashFile(dbPath);
            var originalBytes = File.ReadAllBytes(packagePath);

            // Flip 1 bit inside salt (authenticated header AAD).
            var headerTampered = (byte[])originalBytes.Clone();
            headerTampered[12] ^= 0x01;
            File.WriteAllBytes(tamperedHeaderPath, headerTampered);
            Assert.Throws<CryptographicException>(() =>
                encryptedService.ImportEncryptedBackup(tamperedHeaderPath, StrongPassword));

            // Flip 1 bit inside ciphertext payload.
            var bodyTampered = (byte[])originalBytes.Clone();
            bodyTampered[^1] ^= 0xFF;
            File.WriteAllBytes(tamperedBodyPath, bodyTampered);
            Assert.Throws<CryptographicException>(() =>
                encryptedService.ImportEncryptedBackup(tamperedBodyPath, StrongPassword));

            Assert.Equal(dbHashBefore, HashFile(dbPath));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void EncryptedBackup_ValidCiphertextWithCorruptSqlitePayload_IsRejected_AndLeavesLiveDbUntouched()
    {
        var root = CreateTempRoot("EncCorruptSqlite");
        var dbPath = Path.Combine(root, "transactions-preview.db");
        var corruptPackagePath = Path.Combine(root, "corrupt-sqlite.pftbak");
        try
        {
            UiPreviewDatabaseBuilder.Create(dbPath, root);
            var database = FinanceDatabase.ForTest(dbPath, root);
            var encryptedService = new EncryptedBackupService(database, new BackupRestoreService(database));
            var dbHashBefore = HashFile(dbPath);

            var maliciousPackage = EncryptedBackupService.EncryptPayload(
                "bu geçerli bir sqlite veritabanı dosyası değildir"u8,
                StrongPassword);
            File.WriteAllBytes(corruptPackagePath, maliciousPackage);

            Assert.Throws<InvalidDataException>(() =>
                encryptedService.ImportEncryptedBackup(corruptPackagePath, StrongPassword));
            Assert.Equal(dbHashBefore, HashFile(dbPath));
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public async Task SettingsViewModel_HeadlessEncryptedBackupExportAndImport_TriggersDatabaseRestored()
    {
        var root = CreateTempRoot("EncSettingsVm");
        var dbPath = Path.Combine(root, "transactions-preview.db");
        var packagePath = Path.Combine(root, "vm-backup.pftbak");
        try
        {
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: true);
            var container = FinanceServiceContainer.CreateForDatabase(FinanceDatabase.ForTest(dbPath, root));
            var vm = container.GetRequiredService<SettingsViewModel>();
            var restoredFired = false;
            vm.DatabaseRestored += () => restoredFired = true;

            var exportResult = await vm.ExportEncryptedBackupAsync(packagePath, StrongPassword);
            Assert.False(vm.IsEncryptedBackupBusy);
            Assert.True(File.Exists(exportResult.OutputPath));
            Assert.Contains("Şifreli taşınabilir yedek kaydedildi", vm.StatusMessage, StringComparison.Ordinal);

            container.CreateTransactionWriteStore().Add(
                new FinanceTransaction(0, "Gelir", "Geri Alınacak VM Geliri", 5_000m, "Maaş", DateTime.Today));

            await vm.ImportEncryptedBackupAsync(packagePath, StrongPassword);
            Assert.False(vm.IsEncryptedBackupBusy);
            Assert.True(restoredFired);
            Assert.Contains("Şifreli yedek başarıyla geri yüklendi", vm.StatusMessage, StringComparison.Ordinal);
            Assert.DoesNotContain(container.CreateReadOnlyStore().Load().Transactions, t => t.Description == "Geri Alınacak VM Geliri");
        }
        finally
        {
            Cleanup(root);
        }
    }

    [Fact]
    public void SettingsView_AndPasswordDialog_RenderCleanly_AndCaptureVisualReview()
    {
        var root = CreateTempRoot("EncSettingsUi");
        var dbPath = Path.Combine(root, "transactions-preview.db");
        try
        {
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: true);
            var database = FinanceDatabase.ForTest(dbPath, root);
            new BackupRestoreService(database).CreateManualBackup();

            wpf.Invoke(() =>
            {
                var main = new MainWindow(database) { Width = 1920, Height = 1080 };
                try
                {
                    main.Show();
                    main.UpdateLayout();

                    var settingsButton = Assert.IsType<Button>(main.FindName("SettingsNavButton"));
                    settingsButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, settingsButton));
                    main.UpdateLayout();

                    var settingsPage = Assert.IsType<ContentControl>(main.FindName("SettingsPage"));
                    var settingsView = Assert.IsType<SettingsView>(settingsPage.Content);
                    settingsView.UpdateLayout();

                    Assert.NotNull(Assert.IsType<Button>(settingsView.FindName("ExportEncryptedBackupButton")));
                    Assert.NotNull(Assert.IsType<Button>(settingsView.FindName("ImportEncryptedBackupButton")));

                    CaptureWindow(main, "settings-1920x1080.png");

                    var dialog = new PasswordDialogWindow(PasswordDialogMode.Export) { Owner = main };
                    try
                    {
                        dialog.Show();
                        dialog.UpdateLayout();
                        CaptureWindow(dialog, "password-dialog-1920x1080.png");
                    }
                    finally
                    {
                        dialog.Close();
                    }
                }
                finally
                {
                    main.Close();
                }
            });
        }
        finally
        {
            Cleanup(root);
        }
    }

    private static string HashFile(string path)
    {
        using var stream = File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }

    private static void CaptureWindow(Window window, string fileName)
    {
        window.UpdateLayout();
        var width = Math.Max(1, (int)Math.Ceiling(window.ActualWidth));
        var height = Math.Max(1, (int)Math.Ceiling(window.ActualHeight));
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(window);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        var outputDirectory = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker-VisualReview");
        Directory.CreateDirectory(outputDirectory);
        using var output = File.Create(Path.Combine(outputDirectory, fileName));
        encoder.Save(output);
    }

    private static string CreateTempRoot(string prefix)
    {
        var root = Path.Combine(Path.GetTempPath(), $"PersonalFinanceTracker.{prefix}", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        return root;
    }

    private static void Cleanup(string root)
    {
        try
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
        catch (IOException) { }
    }
}
