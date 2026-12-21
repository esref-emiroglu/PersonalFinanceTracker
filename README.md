# Kişisel Finans Takip Uygulaması (Personal Finance Tracker)

C#, .NET 10, WPF ve SQLite ile geliştirilmiş; çoklu çalışma alanı, hesap ve kredi kartı yönetimi, çoklu para birimli yatırım portföyü ve işlem defteri, yerel PDF e-Fatura/Dekont tarayıcı, kural tabanlı oto-etiketleme, anlık TR ↔ EN çift dilli arayüz, interaktif grafik drill-down, toplu işlemler, canlı Açık/Koyu/Sistem tema desteği ve gelişmiş net varlık raporları sunan masaüstü finans yönetim uygulaması.

> **Kapsam Notu:** Bu proje, kurumsal kalitede masaüstü yazılım mimarisi, finansal veri bütünlüğü ve test edilebilirlik pratiklerini göstermek amacıyla hazırlanmış bir portföy çalışmasıdır. Profesyonel muhasebe veya yatırım danışmanlığı yazılımı değildir.

---

## Ekran Görüntüleri

### Finansal Kontrol Paneli (Genel Bakış — Hero Net Varlık & Bento)
![Genel Bakış Kontrol Paneli](docs/screenshots/dashboard.png)

### İşlemler (Canlı Özet Şeridi & Linear Tablo)
![İşlemler ve Akıllı Filtreleme](docs/screenshots/transactions.png)

### Yatırımlar & Portföy Yönetimi
![Yatırımlar ve Portföy](docs/screenshots/investments.png)

### Canlı Piyasa Terminali, Mum Grafiği & Takip Listesi (Watchlist)
![Canlı Piyasa Terminali ve Mum Grafiği](docs/screenshots/market-terminal.png)

### Yatırım Giriş Terminali (2 Sütunlu Emir Fişi & Canlı Grafik)
![Yatırım Giriş Terminali ve Katalog](docs/screenshots/investment-entry-modal.png)

### Hesaplar & Kredi Kartı Takibi
![Hesaplar ve Kartlar](docs/screenshots/accounts.png)

### Krediler, Amortisman & Borç / Alacak Defteri
![Krediler ve Borç Alacak](docs/screenshots/loans.png)

### Finansal Raporlar, Konsolide Servet, Yıllık Mali Özet & Projeksiyon
![Finansal Raporlar ve Projeksiyon](docs/screenshots/reports.png)

### Açık Tema Vitrini (Sıcak Taş — Light Mode)
![Genel Bakış Açık Tema](docs/screenshots/dashboard-light.png)

![Finansal Raporlar Açık Tema](docs/screenshots/reports-light.png)

### Ayarlar, Veritabanı Sağlığı & Yedek Geri Yükleme Merkezi
![Ayarlar ve Yedek Geri Yükleme Merkezi](docs/screenshots/settings.png)

---

## Temel Modüller

1. **Genel Bakış (`MainWindow`):** Kümülatif net durum, 3/6/12 aylık nakit akışı eğri grafiği, aktif hesap kartları, yatırım portföyü özeti, son işlemler, kategori harcama halkası, yaklaşan ödeme hatırlatıcıları, birikim hedefleri ve bütçe durumu.
2. **İşlemler, Yerel PDF Fatura Tarayıcı, Çapraz Etiketler, Bölünmüş İşlemler, Belge Ekleri & Toplu İşlemler (`TransactionsView`, `TransactionEntryWindow`, `PdfReceiptParserService`, `TransactionImportWindow`, `TransactionTagStore`, `TransactionSplitStore`, `AttachmentService`):** Gelir/gider ekleme, düzenleme, silme; **"PDF Fatura/Dekont Tara & Doldur"** ile yerel `.pdf` e-Fatura/e-Arşiv/banka dekontlarını (`FlateDecode` + `/ToUnicode` CMap destekli saf managed çıkarım, şifreli/bozuk PDF koruması) otomatik okuyup tutar/tarih/açıklama/kategori/`#etiket` doldurma ve PDF'i otomatik belge eki olarak bağlama; kategori, tür, tarih aralığı ve **`#etiket` bazlı filtreleme**; **`SelectionMode="Extended"` çoklu seçim & bağlamsal toplu işlem çubuğu** (tek atomik transaction ile toplu kategori atama, toplu `#etiket` ekleme ve onaylı toplu silme); tek bir harcamayı birden fazla kategoriye kuruşu kuruşuna bölen **Bölünmüş İşlemler (Split Transactions)** (bütçelere, kategori grafiklerine, raporlara ve Excel ihracına alt kategorilerinden dağılır); her işleme birden fazla serbest etiket (`#tatil2026`, `#ev-tadilati`) ve path traversal / uzantı / boyut korumalı **PDF, PNG, JPG fiş/fatura belgesi ekleme** (işlem silindiğinde yetim dosya otomatik temizlenir); kural bazlı **otomatik `#etiket` ataması (`CategoryRuleStore.AutoTag`)**; formül enjeksiyonuna karşı korumalı Türkçe CSV dışa aktarma (`TransactionCsvExporter`) ve **Banka Ekstresi (CSV) İçe Aktarım Sihirbazı**.
3. **Hesaplar, Hareketler & Çoklu Para Birimli FX Transferi (`AccountsView`, `AccountMovementsWindow`, `FxAccountTransferStore`):** Nakit, banka ve kredi kartı hesapları; limit kullanım oranı takibi; aynı ve **farklı para birimli hesaplar arası çapraz kur (FX) transferleri** (gelir/gider toplamlarını şişirmeden her iki hesap bakiyesini kendi para biriminde günceller) ve çift saymasız kredi kartı borç ödemesi.
4. **Krediler, Amortisman & Kişisel Borç/Alacak Defteri (`LoansAndDebtsView`, `LoanAmortizationService`, `LoanAndDebtStore`):** İhtiyaç/Taşıt/Konut kredileri için aylık/yıllık faiz destekli tam amortisman ödeme planı, tek tıkla taksit ödeme, **kısmi ve tam erken kapama faiz tasarrufu simülatörü** (`Vade Kısalt` / `Taksit Düşür`); kişi/kurum bazlı **"Alacaklıyım / Borçluyum"** defteri, kısmi tahsilat/ödeme takibi ve hesap bağlantılı gelir/gider entegrasyonu (Net Varlık, Ödeme Takvimi ve Bildirim Merkezi ile tam entegre).
4. **Yatırımlar, İşlem Defteri, Canlı Piyasa Verisi & Profesyonel Grafik Terminali (`InvestmentsView`, `MarketSymbolCatalog`, `MarketDiscoveryService`, `MarketChartSeriesCache`, `ProMarketChartControl`, `WatchlistStore`, `InvestmentEntryWindow`, `InvestmentTransactionEntryWindow`, `InvestmentHistoryWindow`):**
   - 7 keşif kategorisinde **198 Varlıklı Genişletilmiş Katalog (`MarketSymbolCatalog`)**: `45` BIST hissesi, `37` ABD hisse/ETF (`VOO`, `QQQ`, `SCHD` dahil), `41` kripto para, `32` TEFAS fonu (artı herhangi bir 3 harfli TEFAS fon kodu doğrudan sorgulanabilir), `14` altın/kıymetli maden/emtia (`GAU`, Çeyrek/Yarım/Tam/Cumhuriyet Altını, `XAG_TRY`, `GC=F`, `SI=F`, petrol/doğalgaz/bakır), `16` döviz/parite (`EUR/USD`, `GBP/USD`, `DXY` dahil) ve `9` küresel/yerel endeks (+ `4` mevduat/Eurobond).
   - Çoklu para birimi desteği: `PortfolioAnalyticsService` para birimlerini birbirine karıştırmadan ayrı özetler ve filtreler; **Çok Kaynaklı Canlı Piyasa & OHLCV Motoru** (`CompositeMarketDataProvider`: BIST `.IS` + global `YahooFinanceMarketProvider` 1Y/1G `15m` OHLCV, `BinanceMarketProvider` `1d`/`15m` kline + Yahoo 451 fallback, `TefasMarketProvider` `CookieContainer` + serileştirilmiş **20 dk toplu fiyat/günlük `%` önbelleği** + `primary/90/30/14` gün pencere kademeleri, `TcmbAndMetalsProvider` TCMB + **15 dk Frankfurter çok günlük günlük `%` aralığı** + Yahoo FX yedeği + bileşik Altın/Gümüş günlük `%`), **90 sn bellek içi OHLCV grafik önbelleği (`MarketChartSeriesCache`)**, `MarketPriceHistoryStore` (1Y tarihsel OHLCV + hacim önbelleği, sıfır veri kaybı), `WatchlistStore` (`MarketWatchlistMeta` ile boşaltılsa bile varsayılanları diriltmeyen kalıcı favori yönetimi) ve **30G Trend Sparkline** sütunu.
   - **198 Varlıklı Piyasa Tarayıcısı, Canlı Piyasa Nabzı, Piyasa Radarı & `ProMarketChartControl` Terminali:** `Portföyüm` (Birleşik Yatay KPI Ribbon + pozisyon tablosu önde), `Piyasa & Grafik Terminali` (üstte 8 göstergeli **Canlı Piyasa Nabzı** şeridi, sol panelde **`Piyasa (198) | Takip Listem (N)`** sanal tarayıcı + `4+4` kategori çipi + `×` temizlemeli **sınırsız canlı arama** + `☆/★` favori düğmesi, sağda Mum/Alan + `1G/1H/1A/3A/1Y` + `MA20/MA50/EMA20` + Hacim + **`52H ARALIK / Hacim / Önceki Kapanış`** istatistik şeridi, altta 24s Binance **Piyasa Radarı**: Yükselenler / Düşenler / Hacim Liderleri) ve `Strateji & Dengeleme` alt-sekmeleri; `InvestmentEntryWindow` içinde **2 sütunlu Brokerage Order Ticket + canlı grafik**.
   - **Alım / Satım / Temettü Defteri:** Komisyon/stopaj dahil ağırlıklı ortalama maliyet hesabı, gerçekleşen kâr/zarar, tam satışta pozisyon kapatma, atomik iptal (geri alma) ve aynı para birimindeki nakit/banka hesaplarıyla otomatik bakiye entegrasyonu.
5. **Bütçeler (`BudgetsView`):** Aylık kategori limitleri, harcanan/kalan tutarlar ve limit aşımı göstergeleri.
6. **Birikim Hedefleri (`SavingsGoalsView`):** Hedef oluşturma, ilerleme yüzdesi takibi ve güncelleme.
7. **Raporlar, Konsolide Servet, Yıllık Mali Özet, İnteraktif Grafikler & 6 Sekmeli Excel (.xlsx) (`ReportsView`, `ConsolidatedWealthService`, `AnnualTaxAndSummaryService`, `AdvancedFinancialAnalysisService`, `FinancialProjectionService`, `ExcelWorkbookExporter`, `ExecutiveReportHtmlExporter`):** Çoklu çalışma alanı (Demo hariç/dahil) **Konsolide Servet** tablosu, seçili mali yıl için 12 aylık nakit akışı + varlık sınıfı bazında **Gerçekleşen Yatırım Kâr/Zararı & Temettü** + ödenen kredi faizi + vergi etiketlerini (`#is-gideri`, `#egitim`, `#saglik`, `#bagis`, `#vergi`) özetleyen **Yıllık Mali & Vergi Özeti**, dönem karşılaştırması, aylık gelir/gider çubuk grafiği, kategori ve `#etiket` bazlı maliyet özeti tabloları, interaktif Net Varlık Trendi & Projeksiyon grafikleri, akıllı anomali & gizli abonelik keşfi, What-If simülatörü, **6 sekmeli saf OpenXML Excel (`.xlsx`) Dışa Aktarımı** ve HTML/PDF **Yönetici Raporu**.
8. **Düzenli İşlemler (`RecurringPlansView`):** Günlük, haftalık, aylık ve yıllık gelir/gider planları ve bekleyen ödeme üretimi.
9. **Ödeme Takvimi (`PaymentCalendarView`):** Gecikmiş ve yaklaşan yükümlülüklerin takibi, ödeme onaylama ve hesap hareketine bağlama.
10. **Global Komut Paleti (`Ctrl+K`), Kısayollar, Uygulama Kilidi (`Ctrl+L`), Gizlilik Modu (`Ctrl+Shift+P`), Sistem Tepsisi, İlk Kurulum & Ayarlar Merkezi (`CommandPaletteWindow`, `SettingsView`, `SystemTrayManager`, `PasswordDialogWindow`, `EncryptedBackupService`, `AppSecurityService`, `DemoWorkspaceSeeder`, `BackupRestoreService`, `AppPreferenceStore`, `GlobalSearchService`):** Tüm modüllerde, kredilerde, borç/alacaklarda ve `#etiket` kayıtlarında anında arama/geçiş; yerel **PBKDF2-HMAC-SHA256 (600.000 iterasyon)** PIN/parola kilidi + yanlış deneme kısıtlama (throttling) + otomatik hareketsizlik kilidi; `Ctrl+Shift+P` ile tutarları maskeleyen **Gizlilik Modu**; pencere kapatıldığında **Windows Sistem Tepsisi** (`NotifyIcon`) arka plan çalışması ve günlük sessiz doğrulanmış yedekleme; boş çalışma alanında **İlk Kurulum Sihirbazı** ve izole **`Demo Portföyü`** vitrini; özel kategori kuralları ve **`PBKDF2-HMAC-SHA256` + `AES-256-GCM` + `GZip`** şifreli **`.pftbak` v2 tam taşınabilir arşiv** (SQLite DB + `Attachments/` + SHA-256 `manifest.json`, v1 geriye dönük uyumlu).

---

## Mühendislik ve Mimari Öne Çıkanlar

- **Katmanlı Core + MVVM + DI Mimarisi (`PersonalFinanceTracker.Core` + `PersonalFinanceTracker.Wpf`):**
  - `PersonalFinanceTracker.Core` (saf `net10.0`, sıfır UI/WPF bağımlılığı — yansıma testi ile doğrulanır):
    - `Infrastructure/` — Veritabanı erişimi (`FinanceDatabase`), şema geçişleri (`WorkspaceSchemaMigrator`), gezinme geçmişi (`PageNavigationHistory`), Türkçe tutar ayrıştırıcı (`TurkishAmountParser`), CSV dışa aktarıcı ve önizleme veritabanı oluşturucu (`UiPreviewDatabaseBuilder`).
    - `Models/` — Domain modelleri, portföy analitiği (`PortfolioAnalyticsService`) ve yatırım işlem hesaplayıcısı (`InvestmentTransactionCalculator`).
    - `Services/` — Dönem raporlaması (`FinancialReportService`), çoklu varlık net durum analizi (`AdvancedFinancialAnalysisService`), **çoklu çalışma alanı konsolide servet (`ConsolidatedWealthService`) & yıllık mali/vergi özeti (`AnnualTaxAndSummaryService`)**, **veritabanı sağlığı, indeks optimizasyonu & VACUUM (`DatabaseMaintenanceService`)**, 6 ay–5 yıl nominal/reel projeksiyon & "Ya Şöyle Olursa?" simülasyonu (`FinancialProjectionService`, `FinancialForecastService`), **kredi amortisman & erken kapama motoru (`LoanAmortizationService`)**, 0–100 Finansal Sağlık Skoru (`FinancialInsightsService`), **yerel Akıllı İçgörü/Anomali & Gizli Abonelik Keşif Motoru (`SmartInsightsEngine`)**, **PBKDF2 uygulama kilidi & Gizlilik Modu (`AppSecurityService`)**, **belge/fiş ekleri (`AttachmentService`)**, **saf OpenXML 6 sekmeli Excel ihracı (`ExcelWorkbookExporter`)**, **izole Demo Çalışma Alanı seeder (`DemoWorkspaceSeeder`)**, kredi kartı dönem ekstresi & taksit motoru (`CreditCardStatementService`, `InstallmentPlanStore`), portföy strateji/rebalancing, kur etkisi ayrıştırması & benchmark motoru (`PortfolioStrategyService`, `TargetAllocationStore`), proaktif bildirim & aksiyon merkezi (`AlertCenterService`), canlı piyasa & baz kur motoru (`MarketDataProviders`, `MarketDataService`, `MarketDataSyncService`, HTTP retry/timeout & offline önbellek, `PortfolioSnapshotStore`), akıllı banka ekstresi CSV içe aktarım (`CsvStatementParser`, `SmartCsvImportService`, `TransactionImportService`), HTML/PDF yönetici raporu üreticisi (`ExecutiveReportHtmlExporter` v2), doğrulanmış/günlük sessiz yedekleme/geri yükleme (`BackupRestoreService`), **`PBKDF2` + `AES-256-GCM` şifreli `.pftbak` v2 arşivleme (`EncryptedBackupService`)** ve kredi/etiket destekli çapraz modül arama (`GlobalSearchService`).
    - `Data/` — SQLite depoları (`*Store.cs`, `MarketPriceHistoryStore`, `LoanAndDebtStore`, `TransactionSplitStore`, `FxAccountTransferStore`, `AppPreferenceStore`).
    - `DependencyInjection/` — Hafif DI konteyneri & Composition Root (`IFinanceServices`, `FinanceServiceContainer : IServiceProvider`).
    - `Mvvm/` & `ViewModels/` — `ObservableObject`, `RelayCommand`, `AsyncRelayCommand` (re-entrancy korumalı) ve UI'dan bağımsız test edilebilen **13 ViewModel** (%100 MVVM kapsamı: `DashboardViewModel`, `TransactionsViewModel`, `AccountsViewModel`, `LoansAndDebtsViewModel`, `InvestmentsViewModel`, `BudgetsViewModel`, `SavingsGoalsViewModel`, `RecurringPlansViewModel`, `PaymentCalendarViewModel`, `ReportsViewModel`, `SettingsViewModel`, `CommandPaletteViewModel`, `AlertCenterViewModel`).
  - `PersonalFinanceTracker.Wpf` (ince WPF kabuğu):
    - `Views/` — 10 modül görünümü (`UserControl`, `LoansAndDebtsView` ve `SettingsView` dahil).
    - `Windows/` — Canlı önizlemeli modal diyaloglar, `CommandPaletteWindow` ve geçmiş pencereleri.
    - **İnteraktif Grafik Drill-Down (`NavigationContext`):** Genel Bakış kategori halkası/listesi ve nakit akışı ayları ile Raporlar aylık çubukları, kategori çubukları ve `#etiket` özet satırlarına tıklandığında ilgili kategori, `#etiket`, tür ve tarih aralığıyla doğrudan İşlemler ekranını filtreleyerek açar.
    - `Styles/`, `Controls/ProMarketChartControl`, `Infrastructure/ThemeManager.cs`, `Infrastructure/MotionHelper.cs` & `Infrastructure/LocalizationManager.cs` — **Midnight Liquid Glass** tasarım sistemi (**v2.8.0**): Tüm 11 ekranda paylaşımlı `AuroraBackdrop` (`BitmapCache`, kart/metinlerde sıfır `BlurEffect`), `14px` specular cam kartlar, **60 FPS** kademeli sekme girişi (`MotionHelper`), KPI sayısal akış (Gizlilik Modunda kesinlikle kapalı), halka/çizgi dolum animasyonları, kayan `ActiveNavPill`, tema uyumlu `ThemedMessageDialog`, *"İsviçre Özel Bankacılığı"* Açık Tema (`#F6F7F9` / `#FFFFFF` / `#111318`), **saf WPF `DrawingVisual` tabanlı `ProMarketChartControl`**, **198 varlıklı `Piyasa (198) | Takip Listem (N)` tarayıcısı** + **Canlı Piyasa Nabzı** + **Piyasa Radarı (24s)**, Win32 `WM_GETMINMAXINFO` (`WindowStyle="None"`) DPI/tam-ekran taşma koruması ve açılışta otomatik **v0–v3 → v4** SQLite şema yükseltmesi (`DatabaseSchemaUpgradeService`).
    - **Sürüm Güncelleme Kontrolü (`AppUpdateService`):** SemVer karşılaştırması ve GitHub Releases uç noktası üzerinden asenkron, çevrimdışı-güvenli (otomatik indirme yapmayan) sürüm kontrolü.
- **Veri Güvenliği ve Atomiklik:**
  - Her yazma/güncelleme/silme işlemi öncesinde `Backups/` altında `PRAGMA integrity_check` ile doğrulanan otomatik SQLite yedeği (`TransactionWriteStore.CreateVerifiedBackupForWrite`).
  - Yatırım alım/satım/temettü ve pozisyon güncellemeleri `BEGIN IMMEDIATE` (`deferred: false`) SQLite transaction içinde atomik çalışır.
  - Varlık alım/satımları `Transactions` harcama tablosuna yazılmaz; böylece bütçe ve harcama raporları bozulmazken bağlı hesap bakiyesi `InvestmentIn` / `InvestmentOut` üzerinden doğru güncellenir.
- **Test İzolasyonu:** `FinanceDatabase`, test ve görsel önizleme oturumlarında gerçek kullanıcı veritabanına (`%LOCALAPPDATA%\PersonalFinanceTracker\transactions.db`) erişimi keskin biçimde engeller.
- **Otomatik Test Kapsamı:** `dotnet test` — **229 geçti, 3 atlandı** (explicit gerçek DB / migration provası & entegrasyon testleri), **0 başarısız** (`232` toplam; birim testler, **v2.8.0 198 varlıklı `MarketSymbolCatalog`, `MarketDiscoveryService` (canlı arama birleştirme, offline fallback, Binance 120 sn önbellekli top movers, **15 dk Frankfurter çok günlük günlük `%` aralığı + bileşik Altın/Gümüş `%`**, **TEFAS 20 dk toplu önbellek & serileştirilmiş istek** ve `GetCategoryQuickQuotesAsync` testleri — `MarketDiscoveryAndCatalogTests`)**, **merkezi kategori kataloğu (`DefaultCategoryCatalog`), akıllı kategori önerisi (`SmartCategorySuggestionService` — yeni/tür değişimi/düzenleme canlı STA akışları dahil), tema uyumlu `ThemedMessageDialog`, tek tıkla işlem kopyalama, akıllı sekme önbelleği (`WorkspaceDataVersion`), grafikten kategori drill-down & UI sadeleştirme testleri (`V280SmartFeaturesAndPerfTests`)**, **profesyonel mum/OHLCV, `MarketChartSeriesCache` 90 sn TTL & race cancellation, `Piyasa (198) | Takip Listem` sanal tarayıcı + sembol değişiminde istatistik şeridi sıfırlama + kalıcı yıldız çıkarma (`MarketWatchlistMeta`), `MA20/MA50/EMA20` & dönem High/Low/Değişim, `GC=F` Ons Altın USD, TTL kontrollü `RefreshWatchlistAsync`, `WatchlistStore` CRUD (`PRAGMA user_version = 4`), boş portföy Benchmark, akıllı varlık türü önerisi ve 2 sütunlu `InvestmentEntryWindow` testleri (`ProChartAndWatchlistTests` & `InvestmentEntryModalTests`)**, **çok kaynaklı canlı piyasa (`LiveMarketAndTefasTests`)**, **otomatik yerel SQLite şema yükseltme (`EditorialV25AndSchemaUpgradeTests`)**, **yerel PDF e-Fatura/Dekont tarayıcı, `AutoTag` kural motoru ve anlık `TR ↔ EN` yerelleştirme testleri**, interaktif drill-down, atomik toplu işlemler, canlı Light/Dark/System tema geçişi & `AppUpdateService` SemVer/HTTP testleri, konsolide servet/yıllık mali özet/6 sekmeli `.xlsx` + DB bakım/VACUUM/yetim temizliği & **10.000 işlem stres testi**, kredi amortismanı/erken kapama/borç-alacak, bölünmüş işlem doğrulama & dağılım, çapraz kur FX transferi ve `.pftbak` v2 DB + `Attachments/` SHA-256 geri yükleme testleri, `#etiket`/belge eki traversal/yetim temizliği, akıllı anomali/gizli abonelik keşfi & PBKDF2 kilit/gizlilik modu/demo seeder, AES-256-GCM kripto/bütünlük, tüm **13 ViewModel** için headless MVVM & DI mimari testleri, portföy strateji/rebalancing + proaktif bildirim + kredi kartı ekstre + What-If simülatörü + `1920x1080`/`1280x720`/`Maximized` UI sanallaştırma & responsive STA WPF testleri).
- **CI/CD, Yayın Paketi & Kurulum Sihirbazı:** GitHub Actions (`.github/workflows/ci.yml`) push ve PR'larda .NET 10 SDK ile Release build (`--warnaserror`) ve tüm `dotnet test` paketini otomatik çalıştırır; `scripts/publish-release.ps1` `win-x64` için `PublishSingleFile` / self-contained `.exe` ve taşınabilir `.zip` üretip `dist/` altına `VERSION.txt` + `SHA256SUMS.txt` yazar; isteğe bağlı `-BuildInstaller` anahtarıyla `.pftbak` dosya uzantısı ilişkilendirmeli **Inno Setup 6 (`installer/PersonalFinanceTracker.iss`)** kurulum paketini derler (tüm sürüm notları için bkz. `CHANGELOG.md`).

---

## Çözüm Yapısı

| Proje | Rol |
| --- | --- |
| `PersonalFinanceTracker.Core` | UI'dan tamamen bağımsız çekirdek domain, SQLite veri katmanı, servisler, DI ve MVVM ViewModel'ler (`.NET 10`) |
| `PersonalFinanceTracker.Wpf` | Ana masaüstü uygulaması (`.NET 10`, WPF, SQLite) |
| `PersonalFinanceTracker.Wpf.Tests` | xUnit birim, headless ViewModel/DI mimari, veri katmanı ve WPF UI entegrasyon testleri |
| `PersonalFinanceTracker.Wpf.PreviewTool` | Doğrudan `Core` kullanan (`net10.0`) örnek önizleme DB oluşturucu CLI |
| `PersonalFinanceTracker.MigrationTool` | Doğrudan `Core` kullanan (`net10.0`) güvenli şema geçişi CLI aracı |
| `PersonalFinanceTracker` | Başlangıç WinForms v1 prototipi (referans amaçlı korunuyor) |

---

## Kurulum ve Çalıştırma

### Gereksinimler
- Windows 10/11
- [.NET 10 SDK](https://dotnet.microsoft.com/)

### Komutlar

```powershell
# Bağımlılıkları yükle ve tüm çözümü derle
dotnet restore .\PersonalFinanceTracker.slnx
dotnet build .\PersonalFinanceTracker.slnx

# Tüm testleri çalıştır
dotnet test .\PersonalFinanceTracker.slnx

# Ana WPF uygulamasını başlat
dotnet run --project .\PersonalFinanceTracker.Wpf\PersonalFinanceTracker.Wpf.csproj
```

Örnek verilerle izole bir görsel önizleme başlatmak için (gerçek veritabanınıza dokunmaz):

```powershell
.\PersonalFinanceTracker.Wpf\Start-WorkspaceAcceptanceTest.ps1
```

Tek çalıştırılabilir Windows (`win-x64`) sürüm paketi + taşınabilir `.zip` arşivi (`dist/` içine `PublishSingleFile`, `VERSION.txt` ve `SHA256SUMS.txt`, isteğe bağlı `-BuildInstaller` ile Inno Setup `.exe`) oluşturmak için:

```powershell
.\scripts\publish-release.ps1 -Version "2.8.0"
```

---

## Veritabanı ve Gizlilik

Uygulama yerel veritabanını kullanıcı profilinde saklar:

```text
%LOCALAPPDATA%\PersonalFinanceTracker\transactions.db
```

Bu dosya kişisel finans verileri içerdiğinden `.gitignore` ile sürüm kontrolünün dışında tutulur. Portföy ve ekran görüntüleri tamamen sentetik önizleme verileriyle üretilmiştir.

---

### English Summary

**Personal Finance Tracker v2.8.0** is a bilingual (**TR ↔ EN**) .NET 10 WPF desktop application with an editorial Mercury / Stripe / Copilot Money desktop design system (**44px** `WindowStyle="None"` `WindowChrome` TopBar with Win32 `WM_GETMINMAXINFO` multi-DPI/maximized boundary safety, **215px** compact sidebar, **38px SemiBold Tabular Hero Net Worth + frameless metric strip**, zero pill clutter, hover-crosshair `CashflowCanvas`, **Multi-Source Live Market, TEFAS Funds, `DrawingVisual`-powered `ProMarketChartControl` Candlestick/OHLCV Terminal (with calm tonal toolbar, Volume histogram, MA20/MA50/EMA20 toggles, zoom/pan, and 2-column Brokerage `InvestmentEntryWindow` powered by `MarketSymbolCatalog` & `WatchlistStore` inside a 3-sub-tab Investments layout)**, **Slide-Over Drawer** Master-Detail Loans/Debts view, **Linear** transactions table with live filtered totals & hover-only actions, **3-sub-tab Reports + unified KPI Ribbon**, Savings Goals unified KPI Ribbon, editorial Dark/Light/System themes, and automatic `v0–v3 → v4` SQLite schema upgrade) backed by SQLite, organized around a UI-independent **`PersonalFinanceTracker.Core`** (`net10.0`) class library, a custom **`IServiceProvider` DI composition root** (`FinanceServiceContainer`), zero-dependency **MVVM primitives & 13 headless ViewModels** (`DashboardViewModel`, `TransactionsViewModel`, `AccountsViewModel`, `LoansAndDebtsViewModel`, `InvestmentsViewModel`, `BudgetsViewModel`, `SavingsGoalsViewModel`, `RecurringPlansViewModel`, `PaymentCalendarViewModel`, `ReportsViewModel`, `SettingsViewModel`, `CommandPaletteViewModel`, `AlertCenterViewModel`) for 100% MVVM coverage, **SQLite/Core batch & single-pass query optimizations**, **full event-leak & UI-thread async safety**, **Local Managed PDF e-Invoice / Bank Receipt Smart Parser (`PdfReceiptParserService`, `FlateDecode` + `/ToUnicode` CMap) & One-Click Autofill/Attach (`TransactionEntryWindow`)**, **Rule-Based Auto-Tagging (`CategoryRuleStore.AutoTag`)**, **Instant Dynamic Bilingual Localization (`LocalizationService`, `LocalizationManager`, `Strings.tr-TR.xaml`, `Strings.en-US.xaml`)**, **Interactive Chart Drill-Down (`NavigationContext`) & Atomic Multi-Select Bulk Actions**, **Dynamic Light/Dark/System Theme Engine (`ThemeManager`, `DarkTheme.xaml`, `LightTheme.xaml`)**, **SemVer Update Checker (`AppUpdateService`)**, **GitHub Actions CI + Portable ZIP + `SHA256SUMS.txt` + Inno Setup 6 `.iss` template (`scripts/publish-release.ps1`, `installer/PersonalFinanceTracker.iss`, `CHANGELOG.md`)**, **Consolidated Multi-Workspace Wealth (`ConsolidatedWealthService`)**, **Annual Fiscal & Tax Summary (`AnnualTaxAndSummaryService`)**, **Database Health & Optimization (`DatabaseMaintenanceService`)**, **Loan Amortization & Early Payoff Simulator + Personal Debts/Receivables Ledger (`LoanAmortizationService` + `LoanAndDebtStore`)**, **Split Transactions (`TransactionSplitStore`) & Cross-Currency FX Account Transfers (`FxAccountTransferStore`)**, **Portable `.pftbak` v2 Archives (DB + SHA-256 verified `Attachments/`)**, **Cross-Category Hashtagging (`TransactionTagStore`) & Receipt/Invoice Attachments (`AttachmentService`)**, **6-Sheet Pure OpenXML Excel Exporter (`ExcelWorkbookExporter`)**, **Desktop System Tray & Daily Silent Backups**, **Local Smart Insights Engine (`SmartInsightsEngine`)**, **App Lock & Privacy Mode (`AppSecurityService`)**, **First-Run Onboarding & Isolated Demo Workspace**, **Portfolio Strategy & Rebalancing**, **Proactive Alert Center**, **Smart CSV Import**, **Credit Card Billing Cycles**, and **Financial Health Score + Nominal/Real What-If Forecasting**, verified by **216 passing tests** (3 explicit real-DB/migration tests skipped, 0 failures — including built-in category catalog, smart category suggestion live STA flows, theme-aware `ThemedMessageDialog`, 1-click duplicate, smart tab cache, drill-down, deterministic live market/TEFAS/Binance/metals mocks, zero-data-loss & TTL cache tests, candlestick/OHLCV/catalog/watchlist tests, PDF extraction, dynamic localization, live WPF theme switching, atomic bulk operations, **10,000-transaction stress benchmarks**, UI virtualization, and `1920x1080`/`1280x720`/`Maximized` responsive WPF UI integration tests).
