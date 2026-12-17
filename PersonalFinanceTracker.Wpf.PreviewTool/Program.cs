using PersonalFinanceTracker.Core;

if (args.Length != 3 || !string.Equals(args[0], "--prepare", StringComparison.OrdinalIgnoreCase))
{
    Console.Error.WriteLine("Kullanım: PersonalFinanceTracker.Wpf.PreviewTool --prepare <geçici-db-yolu> <izinli-geçici-klasör>");
    return 2;
}

try
{
    UiPreviewDatabaseBuilder.Create(args[1], args[2], includeInvestments: true);
    Console.WriteLine("Örnek verili şema 4 önizleme veritabanı hazırlandı.");
    return 0;
}
catch (Exception ex)
{
    Console.Error.WriteLine("Önizleme veritabanı hazırlanamadı. Gerçek veritabanına dokunulmadı.");
    Console.Error.WriteLine(ex);
    return 3;
}
