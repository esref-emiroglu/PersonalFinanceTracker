using System.IO;
using System.Windows;
using System.Windows.Controls;
using PersonalFinanceTracker.Core;
using PersonalFinanceTracker.Core.Infrastructure;
using PersonalFinanceTracker.Core.Services;
using Xunit;

namespace PersonalFinanceTracker.Wpf.Tests;

public sealed class V280SmartFeaturesUnitTests
{
    [Fact]
    public void SmartCategorySuggestionService_SuggestsMostFrequentCategoryFromHistory_AndRespectsTurkishNormalization()
    {
        var service = new SmartCategorySuggestionService();
        var today = new DateTime(2026, 12, 18);
        var history = new List<FinanceTransaction>
        {
            new(1, "Gider", "Migros Sanal Market", 620m, "Market", today.AddDays(-10)),
            new(2, "Gider", "Migros Jet Alışveriş", 310m, "Market", today.AddDays(-5)),
            new(3, "Gider", "Migros Hızlı Sipariş", 450m, "Ev & Yaşam", today.AddDays(-2)),
            new(4, "Gider", "Şehir İçi Yol Kartı", 200m, "Ulaşım", today.AddDays(-8)),
            new(5, "Gider", "İstanbulkart Yol Dolum", 350m, "Ulaşım", today.AddDays(-3)),
            new(6, "Gelir", "Aylık Maaş Ödemesi", 55_000m, "Maaş", today.AddDays(-12))
        };

        // 1. Historical frequency wins ("Market" 2x vs "Ev & Yaşam" 1x)
        var migros = service.Suggest("migros şube", "Gider", history);
        Assert.NotNull(migros);
        Assert.Equal("Market", migros!.Category);
        Assert.True(migros.FromHistory);
        Assert.Equal(2, migros.MatchCount);

        // 2. Turkish diacritics folded ("yol" / "şubatta maaş")
        var yol = service.Suggest("otobüs yol ücreti", "Gider", history);
        Assert.NotNull(yol);
        Assert.Equal("Ulaşım", yol!.Category);

        var maas = service.Suggest("şubat maaş", "Gelir", history);
        Assert.NotNull(maas);
        Assert.Equal("Maaş", maas!.Category);

        // 3. Fallback to CategoryRuleStore when history has no match
        var fatura = service.Suggest("Türk Telekom Fatura", "Gider", history);
        Assert.NotNull(fatura);
        Assert.Equal("Faturalar", fatura!.Category);
        Assert.False(fatura.FromHistory);
    }

    [Fact]
    public void TransactionsViewModel_DuplicateTransaction_CreatesCopyWithTodayDate_CopiesTags_AndBumpsDataVersion()
    {
        var root = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker.V280Dup", Guid.NewGuid().ToString("N"));
        var dbPath = Path.Combine(root, "transactions-preview.db");
        Directory.CreateDirectory(root);
        try
        {
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: false);
            var db = FinanceDatabase.ForTest(dbPath, root);
            var ws = new WorkspaceContext();
            ws.Select(new WorkspaceStore(db).LoadCatalog().Workspaces.First());
            var services = FinanceServiceContainer.CreateForDatabase(db, ws);
            var vm = new TransactionsViewModel(services);
            vm.Refresh();

            var sourceId = vm.AddTransaction(new FinanceTransaction(
                0,
                "Gider",
                "Ev Kirası Tekrar",
                18_500m,
                "Kira",
                DateTime.Today.AddMonths(-1)));
            vm.SetTransactionTags(sourceId, ["#kira", "#sabit"]);

            var versionBefore = services.DataVersion.CurrentVersion;
            var countBefore = vm.AllTransactions.Count;

            var duplicated = vm.DuplicateTransaction(sourceId);

            Assert.True(duplicated.Id > sourceId);
            Assert.Equal("Ev Kirası Tekrar", duplicated.Description);
            Assert.Equal(18_500m, duplicated.Amount);
            Assert.Equal("Kira", duplicated.Category);
            Assert.Equal(DateTime.Today.Date, duplicated.Date.Date);
            Assert.Equal(countBefore + 1, vm.AllTransactions.Count);
            Assert.True(services.DataVersion.CurrentVersion > versionBefore);
            Assert.Contains("#kira", vm.TagsByTransaction[duplicated.Id]);
            Assert.Contains("#sabit", vm.TagsByTransaction[duplicated.Id]);
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void DefaultCategoryCatalog_ProvidesFullTrAndEnLists_AndMergesCustomWithoutDuplicates()
    {
        var trExpense = DefaultCategoryCatalog.GetExpenseCategories("tr-TR");
        var trIncome = DefaultCategoryCatalog.GetIncomeCategories("tr-TR");
        Assert.Equal(14, trExpense.Count);
        Assert.Equal(8, trIncome.Count);
        Assert.Contains("Market & Gıda", trExpense);
        Assert.Contains("Faturalar", trExpense);
        Assert.Contains("Banka Ücretleri", trExpense);
        Assert.Contains("Maaş", trIncome);
        Assert.Contains("Burs / Harçlık", trIncome);
        Assert.Equal("Diğer", trExpense[^1]);
        Assert.Equal("Diğer", trIncome[^1]);

        var enExpense = DefaultCategoryCatalog.GetExpenseCategories("en-US");
        var enIncome = DefaultCategoryCatalog.GetIncomeCategories("en-US");
        Assert.Equal(14, enExpense.Count);
        Assert.Equal(8, enIncome.Count);
        Assert.Contains("Groceries & Food", enExpense);
        Assert.Contains("Bank Fees", enExpense);
        Assert.Contains("Salary", enIncome);
        Assert.Equal("Other", enExpense[^1]);

        // Merging custom categories preserves built-ins, avoids case/Turkish duplicates, and places "Diğer" last
        var merged = DefaultCategoryCatalog.MergeWithCustom(
            ["diğer", "faturalar", "Evcil Hayvan", "EVcil Hayvan", "Maaş"],
            "Gider",
            "tr-TR");
        Assert.Equal(1, merged.Count(c => string.Equals(c, "Faturalar", StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(1, merged.Count(c => string.Equals(c, "Diğer", StringComparison.OrdinalIgnoreCase)));
        Assert.Equal(1, merged.Count(c => string.Equals(c, "Evcil Hayvan", StringComparison.OrdinalIgnoreCase)));
        Assert.Equal("Diğer", merged[^1]);
    }

    [Fact]
    public void SmartCategorySuggestionService_StarterRulesWorkOnEmptyOrGenericHistory_WhileSpecificHistoryWins()
    {
        var service = new SmartCategorySuggestionService();
        var today = new DateTime(2026, 12, 18);

        // Even when history is completely empty or all entries are "Diğer", starter keyword rules still suggest right categories
        IReadOnlyList<FinanceTransaction> genericOnlyHistory =
        [
            new(1, "Gider", "Elektrik faturası", 720m, "Diğer", today.AddDays(-10)),
            new(2, "Gider", "Migros alışverişi", 540m, "Diğer", today.AddDays(-6)),
            new(3, "Gelir", "Aylık maaş", 45_000m, "Diğer", today.AddDays(-4))
        ];

        foreach (var pool in new IReadOnlyList<FinanceTransaction>[] { [], genericOnlyHistory })
        {
            Assert.Equal("Maaş", service.Suggest("Aylık maaş ödemesi", "Gelir", pool)?.Category);
            Assert.Equal("Burs / Harçlık", service.Suggest("KYK burs ödemesi", "Gelir", pool)?.Category);
            Assert.Equal("Alacak Tahsilatı", service.Suggest("Ahmet alacak tahsilatı", "Gelir", pool)?.Category);
            Assert.Equal("Faturalar", service.Suggest("Elektrik su internet faturası", "Gider", pool)?.Category);
            Assert.Equal("Ulaşım & Yakıt", service.Suggest("Otobüs metro yol kartı", "Gider", pool)?.Category);
            Assert.Equal("Market & Gıda", service.Suggest("Migros ve Bim market", "Gider", pool)?.Category);
            Assert.Equal("Kira & Aidat", service.Suggest("Apartman kira ve aidat", "Gider", pool)?.Category);
        }

        // English starter mapping
        Assert.Equal("Salary", service.Suggest("Monthly salary payroll", "Income", [], languageCode: "en-US")?.Category);
        Assert.Equal("Bills & Utilities", service.Suggest("Electricity bill", "Expense", [], languageCode: "en-US")?.Category);

        // Short keyword ("su") must not false-trigger on "sunum"
        Assert.Null(service.Suggest("Sunum dosyası", "Gider", []));

        // Specific user history takes top priority over generic/starter rules
        var specificHistory = new List<FinanceTransaction>
        {
            new(10, "Gider", "Migros alışveriş", 850m, "Özel Marketim", today.AddDays(-3)),
            new(11, "Gider", "Migros şube", 420m, "Özel Marketim", today.AddDays(-1))
        };
        var histMatch = service.Suggest("Migros", "Gider", specificHistory);
        Assert.NotNull(histMatch);
        Assert.True(histMatch!.FromHistory);
        Assert.Equal("Özel Marketim", histMatch.Category);
    }
}

[Collection(WpfUiTestCollection.Name)]
public sealed class V280SmartFeaturesWpfTests(WpfApplicationFixture wpf)
{
    [Fact]
    public void SmartTabCache_SkipsRedundantRefresh_WhenDataVersionUnchanged_AndRefreshesAfterMutation()
    {
        var root = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker.V280Cache", Guid.NewGuid().ToString("N"));
        var dbPath = Path.Combine(root, "transactions-preview.db");
        Directory.CreateDirectory(root);
        try
        {
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: false);
            var db = FinanceDatabase.ForTest(dbPath, root);

            wpf.Invoke(() =>
            {
                var main = new MainWindow(db);
                try
                {
                    main.Show();
                    main.UpdateLayout();

                    var txBtn = Assert.IsType<Button>(main.FindName("TransactionsNavButton"));
                    var accBtn = Assert.IsType<Button>(main.FindName("AccountsNavButton"));

                    // First visits initialize and populate tab versions
                    txBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, txBtn));
                    main.UpdateLayout();
                    var countAfterFirstTxVisit = main.TabRefreshCount;

                    accBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, accBtn));
                    main.UpdateLayout();
                    var countAfterFirstAccVisit = main.TabRefreshCount;
                    Assert.True(countAfterFirstAccVisit > countAfterFirstTxVisit);

                    // Switching back without any DataVersion mutation must skip reload
                    txBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, txBtn));
                    main.UpdateLayout();
                    Assert.Equal(countAfterFirstAccVisit, main.TabRefreshCount);

                    accBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, accBtn));
                    main.UpdateLayout();
                    Assert.Equal(countAfterFirstAccVisit, main.TabRefreshCount);

                    // After DataVersion bumps (simulating write mutation), returning to tx must reload once
                    var txView = Assert.IsType<TransactionsView>(Assert.IsType<ContentControl>(main.FindName("TransactionsPage")).Content);
                    var vm = Assert.IsType<TransactionsViewModel>(txView.DataContext);
                    vm.AddTransaction(new FinanceTransaction(0, "Gider", "Cache Invalidation Check", 45m, "Diğer", DateTime.Today));

                    txBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, txBtn));
                    main.UpdateLayout();
                    Assert.True(main.TabRefreshCount > countAfterFirstAccVisit);
                }
                finally
                {
                    main.Close();
                }
            });
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void CategoryDrillDown_AndEmptyUiSimplifications_WorkCleanly()
    {
        var root = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker.V280DrillDown", Guid.NewGuid().ToString("N"));
        var dbPath = Path.Combine(root, "transactions-preview.db");
        Directory.CreateDirectory(root);
        try
        {
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: false);
            var db = FinanceDatabase.ForTest(dbPath, root);

            wpf.Invoke(() =>
            {
                var services = FinanceServiceContainer.CreateForDatabase(db);
                var main = new MainWindow(services);
                try
                {
                    main.Show();
                    main.UpdateLayout();

                    // 1. Trigger category drill-down via NavigationContext (same path used by Dashboard & Reports category clicks)
                    services.NavigationContext.RequestTransactionsDrillDown(new TransactionFilterRequest(
                        Category: "Market",
                        TransactionType: "Gider"));
                    main.UpdateLayout();

                    var txPage = Assert.IsType<ContentControl>(main.FindName("TransactionsPage"));
                    Assert.Equal(Visibility.Visible, txPage.Visibility);
                    var txView = Assert.IsType<TransactionsView>(txPage.Content);
                    var txVm = Assert.IsType<TransactionsViewModel>(txView.DataContext);
                    Assert.Equal("Market", txVm.SelectedCategory);
                    Assert.All(txVm.FilteredTransactions, t => Assert.Equal("Market", t.Category));

                    // 2. LoansAndDebtsView hides EarlyPayoffSimulatorCard when no loan is selected
                    var loansBtn = Assert.IsType<Button>(main.FindName("LoansNavButton"));
                    loansBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, loansBtn));
                    main.UpdateLayout();
                    var loansView = Assert.IsType<LoansAndDebtsView>(Assert.IsType<ContentControl>(main.FindName("LoansPage")).Content);
                    var simulatorCard = Assert.IsType<Border>(loansView.FindName("EarlyPayoffSimulatorCard"));
                    Assert.Equal(Visibility.Collapsed, simulatorCard.Visibility);

                    // 3. PaymentCalendarView action buttons fit cleanly within viewport
                    var calBtn = Assert.IsType<Button>(main.FindName("PaymentCalendarNavButton"));
                    calBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, calBtn));
                    main.UpdateLayout();
                    var calView = Assert.IsType<PaymentCalendarView>(Assert.IsType<ContentControl>(main.FindName("PaymentCalendarPage")).Content);
                    var skipBtn = Assert.IsType<Button>(calView.FindName("SkipButton"));
                    var bottomRight = skipBtn.TransformToAncestor(main).Transform(new Point(0, skipBtn.ActualHeight));
                    Assert.True(bottomRight.Y <= main.ActualHeight + 2d, $"PaymentCalendar SkipButton overflowed bottom: {bottomRight.Y} > {main.ActualHeight}");
                }
                finally
                {
                    main.Close();
                }
            });
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void EmptyDatabase_AllCategorySelectorsExposeFullCatalog_NotJustOther()
    {
        var root = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker.V280EmptyCats", Guid.NewGuid().ToString("N"));
        var dbPath = Path.Combine(root, "empty-finance.db");
        Directory.CreateDirectory(root);
        try
        {
            var db = FinanceDatabase.ForTest(dbPath, root);
            var services = FinanceServiceContainer.CreateForDatabase(db);

            // Empty database ViewModels must still expose curated categories instead of empty/single "Diğer"
            var txVm = services.GetRequiredService<TransactionsViewModel>();
            txVm.Refresh();
            Assert.True(txVm.AvailableCategories.Count >= 18);
            Assert.Contains("Market & Gıda", txVm.AvailableCategories);
            Assert.Contains("Maaş", txVm.AvailableCategories);
            Assert.Contains("Diğer", txVm.AvailableCategories);

            var budgetVm = services.GetRequiredService<BudgetsViewModel>();
            var budgetCats = budgetVm.LoadCategories();
            Assert.True(budgetCats.Count >= 13);
            Assert.Contains("Market & Gıda", budgetCats);
            Assert.Contains("Faturalar", budgetCats);

            var recurringVm = services.GetRequiredService<RecurringPlansViewModel>();
            var recurringIncomeCats = recurringVm.LoadCategories("Gelir");
            Assert.Contains("Maaş", recurringIncomeCats);
            Assert.Contains("Burs / Harçlık", recurringIncomeCats);

            wpf.Invoke(() =>
            {
                // 1. TransactionEntryWindow: both Income & Expense tabs list full curated categories
                var txWindow = new TransactionEntryWindow([]);
                try
                {
                    var categoryBox = Assert.IsType<ComboBox>(txWindow.FindName("CategoryBox"));
                    var incomeBtn = Assert.IsType<Button>(txWindow.FindName("IncomeButton"));
                    var expenseBtn = Assert.IsType<Button>(txWindow.FindName("ExpenseButton"));

                    // Default starts on Gelir
                    var incomeItems = categoryBox.Items.Cast<object>().Select(x => x.ToString()).ToList();
                    Assert.Equal(8, incomeItems.Count);
                    Assert.Contains("Maaş", incomeItems);
                    Assert.Contains("Burs / Harçlık", incomeItems);

                    // Switch to Gider -> expense categories appear cleanly
                    expenseBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, expenseBtn));
                    var expenseItems = categoryBox.Items.Cast<object>().Select(x => x.ToString()).ToList();
                    Assert.Equal(14, expenseItems.Count);
                    Assert.Contains("Market & Gıda", expenseItems);
                    Assert.Contains("Ulaşım & Yakıt", expenseItems);
                    Assert.Contains("Banka Ücretleri", expenseItems);

                    // Switch back to Gelir
                    incomeBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, incomeBtn));
                    Assert.Contains("Alacak Tahsilatı", categoryBox.Items.Cast<object>().Select(x => x.ToString()));
                }
                finally
                {
                    txWindow.Close();
                }

                // 2. BudgetEntryWindow exposes curated expense categories even when given empty list
                var budgetWindow = new BudgetEntryWindow([], 2026, 12);
                try
                {
                    var budgetBox = Assert.IsType<ComboBox>(budgetWindow.FindName("CategoryBox"));
                    var budgetItems = budgetBox.ItemsSource!.Cast<object>().Select(x => x.ToString()).ToList();
                    Assert.True(budgetItems.Count >= 13);
                    Assert.Contains("Kira & Aidat", budgetItems);
                }
                finally
                {
                    budgetWindow.Close();
                }

                // 3. RecurringPlanEntryWindow uses editable ComboBox with curated categories switching by TypeBox
                var recurringWindow = new RecurringPlanEntryWindow([]);
                try
                {
                    var typeBox = Assert.IsType<ComboBox>(recurringWindow.FindName("TypeBox"));
                    var recCatBox = Assert.IsType<ComboBox>(recurringWindow.FindName("CategoryBox"));
                    Assert.True(recCatBox.IsEditable);

                    var recExpenseItems = recCatBox.ItemsSource!.Cast<object>().Select(x => x.ToString()).ToList();
                    Assert.Contains("Faturalar", recExpenseItems);

                    typeBox.SelectedItem = "Gelir";
                    var recIncomeItems = recCatBox.ItemsSource!.Cast<object>().Select(x => x.ToString()).ToList();
                    Assert.Contains("Maaş", recIncomeItems);
                }
                finally
                {
                    recurringWindow.Close();
                }
            });
        }
        finally
        {
            if (Directory.Exists(root))
                Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void TransactionEntryWindow_LiveSuggestion_WorksAfterShow_OnTypeSwitch_AndWhenEditingGenericCategory()
    {
        wpf.Invoke(() =>
        {
            // a) New transaction -> Show() triggers ComboBox template -> Expense -> type "Migros" -> "Market & Gıda"
            var winA = new TransactionEntryWindow([]);
            try
            {
                winA.Show();
                winA.UpdateLayout();

                var expenseBtn = Assert.IsType<Button>(winA.FindName("ExpenseButton"));
                var descBox = Assert.IsType<TextBox>(winA.FindName("DescriptionBox"));
                var catBox = Assert.IsType<ComboBox>(winA.FindName("CategoryBox"));

                expenseBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, expenseBtn));
                descBox.Text = "Migros";

                Assert.Equal("Market & Gıda", catBox.Text);
            }
            finally
            {
                winA.Close();
            }

            // b) New transaction -> type "Market" first -> then select Expense -> "Market & Gıda"
            var winB = new TransactionEntryWindow([]);
            try
            {
                winB.Show();
                winB.UpdateLayout();

                var expenseBtn = Assert.IsType<Button>(winB.FindName("ExpenseButton"));
                var descBox = Assert.IsType<TextBox>(winB.FindName("DescriptionBox"));
                var catBox = Assert.IsType<ComboBox>(winB.FindName("CategoryBox"));

                descBox.Text = "Market";
                expenseBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, expenseBtn));

                Assert.Equal("Market & Gıda", catBox.Text);
            }
            finally
            {
                winB.Close();
            }

            // c) Edit existing Expense transaction with "Diğer" -> change description to "Migros" -> "Market & Gıda"
            var genericExisting = new FinanceTransaction(42, "Gider", "Eski Açıklama", 250m, "Diğer", DateTime.Today);
            var winC = new TransactionEntryWindow([], existing: genericExisting);
            try
            {
                winC.Show();
                winC.UpdateLayout();

                var descBox = Assert.IsType<TextBox>(winC.FindName("DescriptionBox"));
                var catBox = Assert.IsType<ComboBox>(winC.FindName("CategoryBox"));

                descBox.Text = "Migros";

                Assert.Equal("Market & Gıda", catBox.Text);
            }
            finally
            {
                winC.Close();
            }

            // Guard: Edit existing Expense transaction with a specific category ("Sağlık") -> must NOT be overwritten
            var specificExisting = new FinanceTransaction(43, "Gider", "Eczane", 410m, "Sağlık", DateTime.Today);
            var winD = new TransactionEntryWindow([], existing: specificExisting);
            try
            {
                winD.Show();
                winD.UpdateLayout();

                var descBox = Assert.IsType<TextBox>(winD.FindName("DescriptionBox"));
                var catBox = Assert.IsType<ComboBox>(winD.FindName("CategoryBox"));

                descBox.Text = "Migros";

                Assert.Equal("Sağlık", catBox.Text);
            }
            finally
            {
                winD.Close();
            }
        });
    }

    [Fact]
    public void ThemedMessageDialog_RendersCleanlyInDarkAndLightThemes_WithLocalizedButtonsAndIcons()
    {
        wpf.Invoke(() =>
        {
            var prevTheme = ThemeManager.CurrentMode;
            try
            {
                // 1. Dark theme Warning / YesNo dialog
                ThemeManager.ApplyTheme(AppThemeMode.Dark);
                var darkDialog = new ThemedMessageDialog(
                    "Lütfen atanacak kategori adını seçin veya yazın.",
                    "Toplu Kategori Atama",
                    MessageBoxButton.YesNo,
                    MessageBoxImage.Warning);
                try
                {
                    darkDialog.Show();
                    darkDialog.UpdateLayout();

                    var titleText = Assert.IsType<TextBlock>(darkDialog.FindName("TitleText"));
                    var msgText = Assert.IsType<TextBlock>(darkDialog.FindName("MessageText"));
                    var iconGlyph = Assert.IsType<TextBlock>(darkDialog.FindName("IconGlyph"));
                    var primaryBtn = Assert.IsType<Button>(darkDialog.FindName("PrimaryButton"));
                    var secondaryBtn = Assert.IsType<Button>(darkDialog.FindName("SecondaryButton"));
                    var tertiaryBtn = Assert.IsType<Button>(darkDialog.FindName("TertiaryButton"));

                    Assert.Equal("Toplu Kategori Atama", titleText.Text);
                    Assert.Equal("Lütfen atanacak kategori adını seçin veya yazın.", msgText.Text);
                    Assert.Equal("!", iconGlyph.Text);
                    Assert.Equal(Visibility.Visible, primaryBtn.Visibility);
                    Assert.Equal(Visibility.Visible, secondaryBtn.Visibility);
                    Assert.Equal(Visibility.Collapsed, tertiaryBtn.Visibility);
                    var darkSurface = Assert.IsType<System.Windows.Media.SolidColorBrush>(Application.Current.TryFindResource("Theme.SurfacePrimary"));
                    Assert.True(darkSurface.Color.R < 50);
                }
                finally
                {
                    darkDialog.Close();
                }

                // 2. Light theme Information / OK dialog
                ThemeManager.ApplyTheme(AppThemeMode.Light);
                var lightDialog = new ThemedMessageDialog(
                    "İşlem başarıyla kaydedildi.",
                    "Kayıt tamamlandı",
                    MessageBoxButton.OK,
                    MessageBoxImage.Information);
                try
                {
                    lightDialog.Show();
                    lightDialog.UpdateLayout();

                    var iconGlyph = Assert.IsType<TextBlock>(lightDialog.FindName("IconGlyph"));
                    var primaryBtn = Assert.IsType<Button>(lightDialog.FindName("PrimaryButton"));
                    var secondaryBtn = Assert.IsType<Button>(lightDialog.FindName("SecondaryButton"));

                    Assert.Equal("i", iconGlyph.Text);
                    Assert.Equal(Visibility.Visible, primaryBtn.Visibility);
                    Assert.Equal(Visibility.Collapsed, secondaryBtn.Visibility);
                    var lightSurface = Assert.IsType<System.Windows.Media.SolidColorBrush>(Application.Current.TryFindResource("Theme.SurfacePrimary"));
                    Assert.True(lightSurface.Color.R > 220);
                }
                finally
                {
                    lightDialog.Close();
                }
            }
            finally
            {
                ThemeManager.ApplyTheme(prevTheme);
            }
        });
    }

    [Fact]
    public void MotionHelper_KpiCountUp_RespectsPrivacyMode_AndAnimatesCleanlyWhenUnmasked()
    {
        wpf.Invoke(() =>
        {
            var prevForce = MotionHelper.ForceAnimationsForTest;
            var host = new Window
            {
                Width = 520,
                Height = 220,
                WindowStartupLocation = WindowStartupLocation.Manual,
                Left = 0,
                Top = 0
            };
            var card = new Border { Tag = "CascadeItem" };
            var stack = new StackPanel();
            var amountTb = new TextBlock { Text = "₺71.428,35", FontSize = 24 };
            var dashTb = new TextBlock { Text = "—", FontSize = 24 };
            var maskedTb = new TextBlock { Text = "₺ ••••", FontSize = 24 };
            stack.Children.Add(amountTb);
            stack.Children.Add(dashTb);
            stack.Children.Add(maskedTb);
            card.Child = stack;
            host.Content = card;

            try
            {
                MotionHelper.ForceAnimationsForTest = true;
                host.Show();
                host.UpdateLayout();

                // 1. Privacy Mode ON: count-up MUST NOT touch any TextBlock
                MotionHelper.PlayTabEntrance(host, isPrivacyModeEnabled: true, tabName: "privacy-test");
                Assert.Equal("₺71.428,35", amountTb.Text);
                Assert.Equal("—", dashTb.Text);
                Assert.Equal("₺ ••••", maskedTb.Text);
                MotionHelper.StopActiveAnimations(host);
                Assert.Equal("₺71.428,35", amountTb.Text);
                Assert.Equal("₺ ••••", maskedTb.Text);

                // 2. Privacy Mode OFF: numeric KPI starts at ~65% and settles cleanly at exact original string
                MotionHelper.PlayTabEntrance(host, isPrivacyModeEnabled: false, tabName: "countup-test");
                Assert.NotEqual("₺71.428,35", amountTb.Text);
                Assert.StartsWith("₺", amountTb.Text);
                Assert.Equal("—", dashTb.Text);
                Assert.Equal("₺ ••••", maskedTb.Text);

                // Stopping mid-flight restores exact original text cleanly
                MotionHelper.StopActiveAnimations(host);
                Assert.Equal("₺71.428,35", amountTb.Text);
                Assert.Equal("—", dashTb.Text);
                Assert.Equal("₺ ••••", maskedTb.Text);

                // Parser unit checks (TR / EN / sign / non-numeric)
                Assert.True(MotionHelper.TryParseCountUpToken("+1.250,50 USD", out var enTok));
                Assert.Equal(1250.50m, enTok.TargetValue);
                Assert.False(MotionHelper.TryParseCountUpToken("—", out _));
                Assert.False(MotionHelper.TryParseCountUpToken("₺ ••••", out _));
                Assert.False(MotionHelper.TryParseCountUpToken("75/100", out _));
            }
            finally
            {
                MotionHelper.StopActiveAnimations(host);
                MotionHelper.ForceAnimationsForTest = prevForce;
                host.Close();
            }
        });
    }

    [Fact]
    public void MainWindow_CachedTabReentry_TriggersTabEntranceCleanly_AndHandlesRapidSwitching()
    {
        var root = Path.Combine(Path.GetTempPath(), "PersonalFinanceTracker.TabAnim", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var dbPath = Path.Combine(root, "transactions-preview.db");
            UiPreviewDatabaseBuilder.Create(dbPath, root, includeInvestments: true);
            var db = FinanceDatabase.ForTest(dbPath, root);

            wpf.Invoke(() =>
            {
                var prevForce = MotionHelper.ForceAnimationsForTest;
                var main = new MainWindow(db)
                {
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = 0,
                    Top = 0,
                    Width = 1280,
                    Height = 760
                };
                try
                {
                    main.Show();
                    main.UpdateLayout();

                    var invBtn = Assert.IsType<Button>(main.FindName("InvestmentsNavButton"));
                    var overviewBtn = Assert.IsType<Button>(main.FindName("OverviewNavButton"));
                    var txBtn = Assert.IsType<Button>(main.FindName("TransactionsNavButton"));
                    var reportsBtn = Assert.IsType<Button>(main.FindName("ReportsNavButton"));
                    var goalsBtn = Assert.IsType<Button>(main.FindName("SavingsGoalsNavButton"));

                    // Overview -> Investments
                    var countBefore = MotionHelper.TabEntrancePlayCount;
                    invBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, invBtn));
                    main.UpdateLayout();
                    Assert.Equal(countBefore + 1, MotionHelper.TabEntrancePlayCount);
                    Assert.Equal("investments", MotionHelper.LastAnimatedTabName);

                    // Cached return: Investments -> Overview (TabRefreshCount MUST NOT rise, entrance MUST play!)
                    var refreshBeforeCachedReturn = main.TabRefreshCount;
                    overviewBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, overviewBtn));
                    main.UpdateLayout();
                    Assert.Equal(refreshBeforeCachedReturn, main.TabRefreshCount);
                    Assert.Equal(countBefore + 2, MotionHelper.TabEntrancePlayCount);
                    Assert.Equal("overview", MotionHelper.LastAnimatedTabName);

                    var overviewPage = Assert.IsType<ScrollViewer>(main.FindName("OverviewPage"));
                    Assert.Equal(1d, overviewPage.Opacity);

                    // Rapid switching under live animation mode must clean up cleanly with zero exceptions
                    MotionHelper.ForceAnimationsForTest = true;
                    txBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, txBtn));
                    reportsBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, reportsBtn));
                    goalsBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, goalsBtn));
                    invBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, invBtn));
                    overviewBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent, overviewBtn));
                    main.Dispatcher.Invoke(System.Windows.Threading.DispatcherPriority.Loaded, new Action(() => { }));
                    MotionHelper.StopActiveAnimations();
                }
                finally
                {
                    MotionHelper.StopActiveAnimations();
                    MotionHelper.ForceAnimationsForTest = prevForce;
                    main.Close();
                }
            });
        }
        finally
        {
            Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }
}
