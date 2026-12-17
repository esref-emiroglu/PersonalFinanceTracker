using System.Globalization;
using System.ComponentModel;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker
{
    public partial class Form1 : Form
    {
        private static readonly CultureInfo TurkishCulture = CultureInfo.GetCultureInfo("tr-TR");
        private readonly BindingList<TransactionRecord> transactions = new();
        private readonly TransactionRepository repository = new();
        private DataGridView transactionsGrid = new();
        private readonly Label totalIncomeLabel = new();
        private readonly Label totalExpenseLabel = new();
        private readonly Label balanceLabel = new();
        private readonly BindingSource transactionView = new();
        private readonly ComboBox categoryFilter = new();
        private readonly DateTimePicker startDateFilter = new();
        private readonly DateTimePicker endDateFilter = new();
        private readonly CheckBox startDateEnabled = new();
        private readonly CheckBox endDateEnabled = new();
        private readonly Label emptyResultsLabel = new();
        private readonly ComboBox reportMonth = new();
        private readonly NumericUpDown reportYear = new();
        private readonly Label monthlyIncomeLabel = new();
        private readonly Label monthlyExpenseLabel = new();
        private readonly Label monthlyBalanceLabel = new();
        private readonly MonthlyComparisonChart monthlyChart = new();
        private bool databaseAvailable;

        public Form1()
        {
            InitializeComponent();
            try
            {
                repository.Initialize();
                foreach (TransactionRecord record in repository.GetAll())
                    transactions.Add(record);
                databaseAvailable = true;
            }
            catch (Exception ex)
            {
                MessageBox.Show(
                    GetUserFriendlyError("Kayıt veritabanı açılamadı; kayıtlar yüklenemedi", ex),
                    "Veritabanı hatası", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            BuildDashboard();
            UpdateTotals();
            RefreshMonthlyReport();
        }

        private void BuildDashboard()
        {
            Text = "Gelir Gider Takip";
            StartPosition = FormStartPosition.CenterScreen;
            MinimumSize = new Size(1080, 820);
            ClientSize = new Size(1280, 920);
            BackColor = Color.FromArgb(246, 248, 251);
            Font = new Font("Segoe UI", 10F);

            var page = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                Padding = new Padding(32, 26, 32, 28),
                ColumnCount = 1,
                RowCount = 4,
                BackColor = BackColor
            };
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 92));
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 160));
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 250));
            page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var header = new TableLayoutPanel
            {
                Dock = DockStyle.Fill,
                ColumnCount = 2,
                RowCount = 1,
                BackColor = BackColor,
                Margin = new Padding(0)
            };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var heading = new Panel { Dock = DockStyle.Fill, BackColor = BackColor };
            heading.Controls.Add(new Label
            {
                Text = "Gelir Gider Takip", AutoSize = true, Font = new Font("Segoe UI", 21F, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 41, 59), Location = new Point(0, 2)
            });
            heading.Controls.Add(new Label
            {
                Text = "Finansal durumunu tek ekrandan takip et.", AutoSize = true,
                Font = new Font("Segoe UI", 10F), ForeColor = Color.FromArgb(110, 122, 139), Location = new Point(2, 48)
            });
            header.Controls.Add(heading, 0, 0);

            var buttons = new FlowLayoutPanel
            {
                AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.LeftToRight,
                WrapContents = false, Anchor = AnchorStyles.Right, BackColor = BackColor, Margin = new Padding(0, 18, 0, 0)
            };
            var addIncomeButton = CreateActionButton("+  Gelir Ekle", Color.FromArgb(22, 163, 116));
            addIncomeButton.Click += (_, _) => AddTransaction("Gelir");
            buttons.Controls.Add(addIncomeButton);
            var addExpenseButton = CreateActionButton("−  Gider Ekle", Color.FromArgb(239, 106, 91));
            addExpenseButton.Click += (_, _) => AddTransaction("Gider");
            buttons.Controls.Add(addExpenseButton);
            header.Controls.Add(buttons, 1, 0);
            page.Controls.Add(header, 0, 0);

            var summaries = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, BackColor = BackColor, Margin = new Padding(0, 5, 0, 18)
            };
            for (int i = 0; i < 3; i++) summaries.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.333F));
            summaries.Controls.Add(CreateSummaryCard("TOPLAM GELİR · TÜM KAYITLAR", totalIncomeLabel, Color.FromArgb(22, 163, 116), "↗"), 0, 0);
            summaries.Controls.Add(CreateSummaryCard("TOPLAM GİDER · TÜM KAYITLAR", totalExpenseLabel, Color.FromArgb(239, 106, 91), "↘"), 1, 0);
            summaries.Controls.Add(CreateSummaryCard("BAKİYE · TÜM KAYITLAR", balanceLabel, Color.FromArgb(83, 105, 210), "₺"), 2, 0);
            page.Controls.Add(summaries, 0, 1);

            page.Controls.Add(CreateMonthlyReportPanel(), 0, 2);

            var activity = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(20, 14, 20, 18),
                Margin = new Padding(0), ColumnCount = 1, RowCount = 3, CellBorderStyle = TableLayoutPanelCellBorderStyle.None
            };
            activity.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
            activity.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
            activity.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var activityHeader = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = new Padding(0), BackColor = Color.White
            };
            activityHeader.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            activityHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            activityHeader.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var activityTitle = new Label
            {
                Text = "Son İşlemler", AutoSize = true, Font = new Font("Segoe UI", 14F, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 41, 59), Anchor = AnchorStyles.Left, Margin = new Padding(0, 0, 0, 0)
            };
            activityHeader.Controls.Add(activityTitle, 0, 0);
            var editButton = new Button
            {
                Text = "Seçili İşlemi Düzenle", AutoSize = true, Height = 34, FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(237, 242, 255), ForeColor = Color.FromArgb(67, 85, 176),
                Font = new Font("Segoe UI", 9F, FontStyle.Bold), Cursor = Cursors.Hand,
                Anchor = AnchorStyles.Right, Margin = new Padding(8, 0, 0, 0), Padding = new Padding(8, 0, 8, 0)
            };
            editButton.Click += (_, _) => EditSelectedTransaction();
            activityHeader.Controls.Add(editButton, 1, 0);
            var deleteButton = new Button
            {
                Text = "Seçili İşlemi Sil", AutoSize = true, Height = 34, FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(255, 241, 240), ForeColor = Color.FromArgb(190, 65, 55),
                Font = new Font("Segoe UI", 9F, FontStyle.Bold), Cursor = Cursors.Hand,
                Anchor = AnchorStyles.Right, Margin = new Padding(8, 0, 0, 0), Padding = new Padding(8, 0, 8, 0)
            };
            deleteButton.Click += (_, _) => DeleteSelectedTransaction();
            activityHeader.Controls.Add(deleteButton, 2, 0);
            activity.Controls.Add(activityHeader, 0, 0);
            var filters = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false,
                BackColor = Color.White, Padding = new Padding(0, 8, 0, 0), Margin = new Padding(0)
            };
            filters.Controls.Add(new Label { Text = "Kategori", AutoSize = true, Margin = new Padding(0, 7, 6, 0), ForeColor = Color.FromArgb(71, 85, 105) });
            categoryFilter.DropDownStyle = ComboBoxStyle.DropDownList;
            categoryFilter.Width = 145;
            categoryFilter.Items.Add("Tüm kategoriler");
            categoryFilter.SelectedIndex = 0;
            categoryFilter.SelectedIndexChanged += (_, _) => RefreshFilteredTransactions();
            filters.Controls.Add(categoryFilter);
            startDateEnabled.Text = "Başlangıç";
            startDateEnabled.AutoSize = true;
            startDateEnabled.Margin = new Padding(12, 7, 5, 0);
            startDateEnabled.CheckedChanged += (_, _) => { startDateFilter.Enabled = startDateEnabled.Checked; RefreshFilteredTransactions(); };
            filters.Controls.Add(startDateEnabled);
            ConfigureDateFilter(startDateFilter);
            startDateFilter.Enabled = false;
            startDateFilter.ValueChanged += (_, _) => RefreshFilteredTransactions();
            filters.Controls.Add(startDateFilter);
            endDateEnabled.Text = "Bitiş";
            endDateEnabled.AutoSize = true;
            endDateEnabled.Margin = new Padding(10, 7, 5, 0);
            endDateEnabled.CheckedChanged += (_, _) => { endDateFilter.Enabled = endDateEnabled.Checked; RefreshFilteredTransactions(); };
            filters.Controls.Add(endDateEnabled);
            ConfigureDateFilter(endDateFilter);
            endDateFilter.Enabled = false;
            endDateFilter.ValueChanged += (_, _) => RefreshFilteredTransactions();
            filters.Controls.Add(endDateFilter);
            var clearFiltersButton = new Button
            {
                Text = "Filtreleri Temizle", AutoSize = true, Height = 30, FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(237, 242, 255), ForeColor = Color.FromArgb(67, 85, 176),
                Font = new Font("Segoe UI", 9F, FontStyle.Bold), Cursor = Cursors.Hand,
                Margin = new Padding(12, 0, 0, 0), Padding = new Padding(7, 0, 7, 0)
            };
            clearFiltersButton.Click += (_, _) =>
            {
                categoryFilter.SelectedIndex = 0;
                startDateEnabled.Checked = false;
                endDateEnabled.Checked = false;
                RefreshFilteredTransactions();
            };
            filters.Controls.Add(clearFiltersButton);
            var thisMonthButton = new Button
            {
                Text = "Bu Ay", AutoSize = true, Height = 30, FlatStyle = FlatStyle.Flat,
                BackColor = Color.FromArgb(237, 242, 255), ForeColor = Color.FromArgb(67, 85, 176),
                Font = new Font("Segoe UI", 9F, FontStyle.Bold), Cursor = Cursors.Hand,
                Margin = new Padding(7, 0, 0, 0), Padding = new Padding(9, 0, 9, 0)
            };
            thisMonthButton.Click += (_, _) =>
            {
                DateTime today = DateTime.Today;
                startDateFilter.Value = new DateTime(today.Year, today.Month, 1);
                endDateFilter.Value = new DateTime(today.Year, today.Month, DateTime.DaysInMonth(today.Year, today.Month));
                startDateEnabled.Checked = true;
                endDateEnabled.Checked = true;
                RefreshFilteredTransactions();
            };
            filters.Controls.Add(thisMonthButton);
            activity.Controls.Add(filters, 0, 1);
            transactionsGrid = new DataGridView
            {
                Name = "transactionsGrid", Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false,
                AllowUserToDeleteRows = false, AllowUserToResizeRows = false, MultiSelect = false,
                RowHeadersVisible = false, AutoGenerateColumns = false, SelectionMode = DataGridViewSelectionMode.FullRowSelect,
                BackgroundColor = Color.White, BorderStyle = BorderStyle.None, GridColor = Color.FromArgb(235, 239, 244),
                EnableHeadersVisualStyles = false, ColumnHeadersHeight = 42, RowTemplate = { Height = 42 },
                Font = new Font("Segoe UI", 9.5F), Margin = new Padding(0)
            };
            transactionsGrid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle
            {
                BackColor = Color.FromArgb(248, 250, 252), ForeColor = Color.FromArgb(100, 116, 139),
                Font = new Font("Segoe UI", 9F, FontStyle.Bold), Padding = new Padding(8), SelectionBackColor = Color.FromArgb(248, 250, 252)
            };
            transactionsGrid.DefaultCellStyle = new DataGridViewCellStyle
            {
                BackColor = Color.White, ForeColor = Color.FromArgb(51, 65, 85), Padding = new Padding(8, 0, 8, 0),
                SelectionBackColor = Color.FromArgb(239, 246, 255), SelectionForeColor = Color.FromArgb(30, 41, 59)
            };
            transactionsGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "TARİH", DataPropertyName = nameof(TransactionRecord.Date), Width = 150, DefaultCellStyle = new DataGridViewCellStyle { Format = "dd.MM.yyyy" } });
            transactionsGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "TÜR", DataPropertyName = nameof(TransactionRecord.Type), Width = 130 });
            transactionsGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "AÇIKLAMA", DataPropertyName = nameof(TransactionRecord.Description), AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, MinimumWidth = 180 });
            transactionsGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "KATEGORİ", DataPropertyName = nameof(TransactionRecord.Category), Width = 180 });
            transactionsGrid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "TUTAR", DataPropertyName = nameof(TransactionRecord.Amount), Width = 160, DefaultCellStyle = new DataGridViewCellStyle { Alignment = DataGridViewContentAlignment.MiddleRight, Format = "C2", FormatProvider = TurkishCulture } });
            transactionsGrid.DataSource = transactionView;
            emptyResultsLabel.Text = "Bu filtrelere uygun işlem bulunamadı.";
            emptyResultsLabel.Dock = DockStyle.Fill;
            emptyResultsLabel.TextAlign = ContentAlignment.MiddleCenter;
            emptyResultsLabel.ForeColor = Color.FromArgb(110, 122, 139);
            emptyResultsLabel.Visible = false;
            var gridArea = new Panel { Dock = DockStyle.Fill, BackColor = Color.White };
            gridArea.Controls.Add(transactionsGrid);
            gridArea.Controls.Add(emptyResultsLabel);
            activity.Controls.Add(gridArea, 0, 2);
            RefreshCategoryFilter();
            RefreshFilteredTransactions();
            page.Controls.Add(activity, 0, 3);
            Controls.Add(page);
        }

        private Control CreateMonthlyReportPanel()
        {
            var report = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, BackColor = Color.White, Padding = new Padding(20, 14, 20, 14),
                Margin = new Padding(0), ColumnCount = 1, RowCount = 2, CellBorderStyle = TableLayoutPanelCellBorderStyle.None
            };
            report.RowStyles.Add(new RowStyle(SizeType.Absolute, 46));
            report.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var header = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, BackColor = Color.White, ColumnCount = 2, RowCount = 1, Margin = new Padding(0)
            };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            header.Controls.Add(new Label
            {
                Text = "Aylık Rapor", AutoSize = true, Anchor = AnchorStyles.Left,
                Font = new Font("Segoe UI", 14F, FontStyle.Bold), ForeColor = Color.FromArgb(30, 41, 59),
                Margin = new Padding(0)
            }, 0, 0);

            var selectors = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false,
                AutoSize = true, BackColor = Color.White, Margin = new Padding(0), Padding = new Padding(0)
            };
            selectors.Controls.Add(new Label
            {
                Text = "Ay", AutoSize = true, ForeColor = Color.FromArgb(71, 85, 105),
                Margin = new Padding(0, 7, 5, 0)
            });
            reportMonth.DropDownStyle = ComboBoxStyle.DropDownList;
            reportMonth.Width = 130;
            reportMonth.Items.AddRange(Enumerable.Range(1, 12)
                .Select(month => TurkishCulture.DateTimeFormat.GetMonthName(month)).ToArray());
            reportMonth.SelectedIndex = DateTime.Today.Month - 1;
            reportMonth.Margin = new Padding(0, 0, 12, 0);
            selectors.Controls.Add(reportMonth);
            selectors.Controls.Add(new Label
            {
                Text = "Yıl", AutoSize = true, ForeColor = Color.FromArgb(71, 85, 105),
                Margin = new Padding(0, 7, 5, 0)
            });
            reportYear.Minimum = 2000;
            reportYear.Maximum = 2100;
            reportYear.Value = Math.Clamp(DateTime.Today.Year, (int)reportYear.Minimum, (int)reportYear.Maximum);
            reportYear.Width = 82;
            reportYear.Margin = new Padding(0);
            selectors.Controls.Add(reportYear);
            reportMonth.SelectedIndexChanged += (_, _) => RefreshMonthlyReport();
            reportYear.ValueChanged += (_, _) => RefreshMonthlyReport();
            header.Controls.Add(selectors, 1, 0);
            report.Controls.Add(header, 0, 0);

            var content = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, BackColor = Color.White, ColumnCount = 2, RowCount = 1, Margin = new Padding(0)
            };
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 34F));
            content.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 66F));

            var totals = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = new Padding(0, 0, 18, 0), BackColor = Color.White
            };
            for (int row = 0; row < 3; row++)
                totals.RowStyles.Add(new RowStyle(SizeType.Percent, 33.333F));
            totals.Controls.Add(CreateMonthlyTotal("AYLIK GELİR", monthlyIncomeLabel, Color.FromArgb(22, 163, 116)), 0, 0);
            totals.Controls.Add(CreateMonthlyTotal("AYLIK GİDER", monthlyExpenseLabel, Color.FromArgb(239, 106, 91)), 0, 1);
            totals.Controls.Add(CreateMonthlyTotal("NET BAKİYE", monthlyBalanceLabel, Color.FromArgb(83, 105, 210)), 0, 2);
            content.Controls.Add(totals, 0, 0);

            monthlyChart.Dock = DockStyle.Fill;
            monthlyChart.BackColor = Color.White;
            monthlyChart.AccessibleName = "Seçilen ay dahil son 6 ayın gelir ve gider grafiği";
            content.Controls.Add(monthlyChart, 1, 0);
            report.Controls.Add(content, 0, 1);
            return report;
        }

        private static Panel CreateMonthlyTotal(string title, Label amount, Color accent)
        {
            var card = new Panel
            {
                Dock = DockStyle.Fill, BackColor = Color.FromArgb(249, 250, 252),
                BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(0, 0, 0, 6), Padding = new Padding(12, 6, 12, 4)
            };
            card.Controls.Add(new Label
            {
                Text = title, AutoSize = true, Location = new Point(10, 6),
                Font = new Font("Segoe UI", 8F, FontStyle.Bold), ForeColor = Color.FromArgb(110, 122, 139)
            });
            amount.AutoSize = true;
            amount.Location = new Point(10, 25);
            amount.Font = new Font("Segoe UI", 12F, FontStyle.Bold);
            amount.ForeColor = accent;
            card.Controls.Add(amount);
            return card;
        }

        private void RefreshMonthlyReport()
        {
            int selectedMonth = reportMonth.SelectedIndex + 1;
            if (selectedMonth < 1)
                return;

            if (!databaseAvailable)
            {
                SetMonthlyTotals(0m, 0m);
                monthlyChart.SetPoints(Array.Empty<MonthlyComparisonPoint>());
                return;
            }

            try
            {
                var selectedMonthStart = new DateTime((int)reportYear.Value, selectedMonth, 1);
                var endExclusive = selectedMonthStart.AddMonths(1);
                var sixMonthStart = selectedMonthStart.AddMonths(-5);
                List<TransactionRecord> selectedMonthItems = repository.GetBetween(selectedMonthStart, endExclusive);
                List<TransactionRecord> history = repository.GetBetween(sixMonthStart, endExclusive);

                decimal income = selectedMonthItems.Where(item => item.Type == "Gelir").Sum(item => item.Amount);
                decimal expense = selectedMonthItems.Where(item => item.Type == "Gider").Sum(item => item.Amount);
                SetMonthlyTotals(income, expense);

                var byMonth = history.GroupBy(item => new DateTime(item.Date.Year, item.Date.Month, 1))
                    .ToDictionary(
                        group => group.Key,
                        group => new
                        {
                            Income = group.Where(item => item.Type == "Gelir").Sum(item => item.Amount),
                            Expense = group.Where(item => item.Type == "Gider").Sum(item => item.Amount)
                        });
                monthlyChart.SetPoints(Enumerable.Range(0, 6)
                    .Select(offset => sixMonthStart.AddMonths(offset))
                    .Select(month =>
                    {
                        byMonth.TryGetValue(month, out var totals);
                        return new MonthlyComparisonPoint(
                            $"{TurkishCulture.DateTimeFormat.GetAbbreviatedMonthName(month.Month)}\n{month.Year}",
                            totals?.Income ?? 0m,
                            totals?.Expense ?? 0m);
                    }).ToArray());
            }
            catch (Exception ex)
            {
                SetMonthlyTotals(0m, 0m);
                monthlyChart.SetPoints(Array.Empty<MonthlyComparisonPoint>());
                MessageBox.Show(this, GetUserFriendlyError("Aylık rapor verileri okunamadı", ex),
                    "Rapor hatası", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void SetMonthlyTotals(decimal income, decimal expense)
        {
            monthlyIncomeLabel.Text = income.ToString("C2", TurkishCulture);
            monthlyExpenseLabel.Text = expense.ToString("C2", TurkishCulture);
            monthlyBalanceLabel.Text = (income - expense).ToString("C2", TurkishCulture);
        }

        private static Button CreateActionButton(string text, Color color)
        {
            return new Button
            {
                Text = text, AutoSize = true, Height = 42, MinimumSize = new Size(132, 42), FlatStyle = FlatStyle.Flat,
                BackColor = color, ForeColor = Color.White, Font = new Font("Segoe UI", 9.5F, FontStyle.Bold),
                Cursor = Cursors.Hand, Margin = new Padding(0, 0, 10, 0), Padding = new Padding(8, 0, 8, 0)
            };
        }

        private static void ConfigureDateFilter(DateTimePicker picker)
        {
            picker.Format = DateTimePickerFormat.Short;
            picker.Width = 125;
        }

        private void RefreshCategoryFilter()
        {
            string? selected = categoryFilter.SelectedItem?.ToString();
            categoryFilter.BeginUpdate();
            categoryFilter.Items.Clear();
            categoryFilter.Items.Add("Tüm kategoriler");
            foreach (string category in transactions.Select(item => item.Category)
                         .Where(category => !string.IsNullOrWhiteSpace(category))
                         .Distinct(StringComparer.CurrentCultureIgnoreCase)
                         .OrderBy(category => category, StringComparer.CurrentCultureIgnoreCase))
                categoryFilter.Items.Add(category);
            int selectedIndex = selected is null ? 0 : categoryFilter.Items.IndexOf(selected);
            categoryFilter.SelectedIndex = selectedIndex >= 0 ? selectedIndex : 0;
            categoryFilter.EndUpdate();
        }

        private void RefreshFilteredTransactions()
        {
            string? category = categoryFilter.SelectedIndex > 0 ? categoryFilter.SelectedItem?.ToString() : null;
            DateTime? start = startDateEnabled.Checked ? startDateFilter.Value.Date : null;
            DateTime? end = endDateEnabled.Checked ? endDateFilter.Value.Date : null;
            var filtered = transactions.Where(item =>
                (category is null || string.Equals(item.Category, category, StringComparison.CurrentCultureIgnoreCase)) &&
                (!start.HasValue || item.Date.Date >= start.Value) &&
                (!end.HasValue || item.Date.Date <= end.Value)).ToList();
            transactionView.DataSource = filtered;
            emptyResultsLabel.Visible = filtered.Count == 0;
            transactionsGrid.Visible = filtered.Count > 0;
        }

        private void RefreshDashboard()
        {
            RefreshCategoryFilter();
            RefreshFilteredTransactions();
            UpdateTotals();
            RefreshMonthlyReport();
        }

        private static string GetUserFriendlyError(string action, Exception exception)
        {
            string reason = exception switch
            {
                SqliteException => "Veritabanına erişilemedi. Veritabanı dosyasının kullanımda olmadığını ve diskte yeterli alan bulunduğunu kontrol edin.",
                UnauthorizedAccessException => "Dosyaya erişim izni yok. Uygulamayı kapatıp tekrar açın veya klasör izinlerini kontrol edin.",
                IOException => "Dosya okunamadı veya yazılamadı. Uygulamayı yeniden deneyin.",
                _ => "Beklenmeyen bir sorun oluştu. Lütfen işlemi tekrar deneyin."
            };
            return $"{action}. {reason}";
        }

        private bool EnsureDatabaseAvailable()
        {
            if (databaseAvailable)
                return true;

            MessageBox.Show(this, "Veritabanı kullanılamadığı için bu işlem yapılamıyor. Uygulamayı yeniden başlatın.",
                "Veritabanı kullanılamıyor", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }

        private void AddTransaction(string type)
        {
            if (!EnsureDatabaseAvailable())
                return;
            using var dialog = new TransactionEntryForm(type);
            if (dialog.ShowDialog(this) != DialogResult.OK || dialog.NewTransaction is null)
                return;

            try
            {
                dialog.NewTransaction.Id = repository.Add(dialog.NewTransaction);
                transactions.Add(dialog.NewTransaction);
                RefreshDashboard();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, GetUserFriendlyError("İşlem kaydedilemedi", ex),
                    "Kayıt hatası", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void DeleteSelectedTransaction()
        {
            if (!EnsureDatabaseAvailable())
                return;
            if (transactionsGrid.CurrentRow?.DataBoundItem is not TransactionRecord selected)
            {
                MessageBox.Show(this, "Lütfen önce silmek istediğiniz işlemi seçin.", "İşlem seçilmedi",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var answer = MessageBox.Show(this, "Seçili işlemi silmek istediğinize emin misiniz?", "İşlemi sil",
                MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes)
                return;

            try
            {
                repository.Delete(selected.Id);
                transactions.Remove(selected);
                RefreshDashboard();
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, GetUserFriendlyError("İşlem silinemedi", ex),
                    "Silme hatası", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void EditSelectedTransaction()
        {
            if (!EnsureDatabaseAvailable())
                return;
            if (transactionsGrid.CurrentRow?.DataBoundItem is not TransactionRecord selected)
            {
                MessageBox.Show(this, "Lütfen önce düzenlemek istediğiniz işlemi seçin.", "İşlem seçilmedi",
                    MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            using var dialog = new TransactionEntryForm(selected.Type, selected);
            if (dialog.ShowDialog(this) != DialogResult.OK || dialog.NewTransaction is null)
                return;

            int selectedIndex = transactions.IndexOf(selected);
            try
            {
                repository.Update(dialog.NewTransaction);
                transactions[selectedIndex] = dialog.NewTransaction;
                RefreshDashboard();
                if (selectedIndex < transactionsGrid.Rows.Count)
                    transactionsGrid.CurrentCell = transactionsGrid.Rows[selectedIndex].Cells[0];
            }
            catch (Exception ex)
            {
                MessageBox.Show(this, GetUserFriendlyError("İşlem güncellenemedi", ex),
                    "Güncelleme hatası", MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
        }

        private void UpdateTotals()
        {
            decimal income = transactions.Where(item => item.Type == "Gelir").Sum(item => item.Amount);
            decimal expense = transactions.Where(item => item.Type == "Gider").Sum(item => item.Amount);
            totalIncomeLabel.Text = income.ToString("C2", TurkishCulture);
            totalExpenseLabel.Text = expense.ToString("C2", TurkishCulture);
            balanceLabel.Text = (income - expense).ToString("C2", TurkishCulture);
        }

        private static Panel CreateSummaryCard(string title, Label amount, Color accent, string symbol)
        {
            var card = new Panel
            {
                Dock = DockStyle.Fill, BackColor = Color.White, Margin = new Padding(0, 0, 14, 0),
                Padding = new Padding(20), BorderStyle = BorderStyle.FixedSingle
            };
            card.Controls.Add(new Label
            {
                Text = title, AutoSize = true, Font = new Font("Segoe UI", 9F, FontStyle.Bold),
                ForeColor = Color.FromArgb(110, 122, 139), Location = new Point(19, 18)
            });
            amount.AutoSize = true;
            amount.Text = 0m.ToString("C2", TurkishCulture);
            amount.Font = new Font("Segoe UI", 20F, FontStyle.Bold);
            amount.ForeColor = Color.FromArgb(30, 41, 59);
            amount.Location = new Point(18, 46);
            card.Controls.Add(amount);
            var badge = new Label
            {
                Text = symbol, TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Segoe UI", 14F, FontStyle.Bold),
                ForeColor = accent, BackColor = Color.FromArgb(240, 249, 246), Size = new Size(42, 42),
                Location = new Point(270, 30), Anchor = AnchorStyles.Top | AnchorStyles.Right
            };
            card.Controls.Add(badge);
            return card;
        }

    }
}
