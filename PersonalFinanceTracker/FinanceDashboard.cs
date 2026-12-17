using System.Globalization;
using Microsoft.Data.Sqlite;

namespace PersonalFinanceTracker
{
    internal sealed class FinanceDashboard : Form
    {
        private static readonly CultureInfo Tr = CultureInfo.GetCultureInfo("tr-TR");
        private static readonly Color Background = Color.FromArgb(10, 17, 30);
        private static readonly Color Sidebar = Color.FromArgb(14, 24, 41);
        private static readonly Color Surface = Color.FromArgb(21, 33, 53);
        private static readonly Color SurfaceAlt = Color.FromArgb(27, 42, 66);
        private static readonly Color Border = Color.FromArgb(31, 44, 64);
        private static readonly Color TextPrimary = Color.FromArgb(239, 244, 250);
        private static readonly Color TextMuted = Color.FromArgb(153, 168, 188);
        private static readonly Color Emerald = Color.FromArgb(28, 190, 132);
        private static readonly Color Coral = Color.FromArgb(242, 111, 105);
        private static readonly Color Blue = Color.FromArgb(111, 154, 246);

        private readonly TransactionRepository repository = new();
        private readonly Panel contentHost = new();
        private readonly List<Button> navigationButtons = new();
        private List<TransactionRecord> transactions = new();
        private bool databaseReady;
        private string activeSection = "Genel Bakış";

        public FinanceDashboard()
        {
            Text = "Gelir Gider Takip";
            StartPosition = FormStartPosition.CenterScreen;
            AutoScaleMode = AutoScaleMode.Dpi;
            MinimumSize = new Size(1080, 760);
            ClientSize = new Size(1440, 960);
            BackColor = Background;
            ForeColor = TextPrimary;
            Font = new Font("Segoe UI", 9.5F);
            BuildShell();

            try
            {
                repository.Initialize();
                transactions = repository.GetAll();
                databaseReady = true;
            }
            catch (Exception ex)
            {
                ShowError("Veritabanı açılamadı. Kayıtlar yüklenemedi.", ex);
            }

            Navigate("Genel Bakış");
        }

        private void BuildShell()
        {
            var shell = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, BackColor = Background, Margin = new Padding(0)
            };
            shell.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 248));
            shell.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            shell.Controls.Add(BuildSidebar(), 0, 0);
            contentHost.Dock = DockStyle.Fill;
            contentHost.BackColor = Background;
            shell.Controls.Add(contentHost, 1, 0);
            Controls.Add(shell);
        }

        private Control BuildSidebar()
        {
            var sidebar = new Panel { Dock = DockStyle.Fill, BackColor = Sidebar, Padding = new Padding(18, 22, 18, 18) };
            var layout = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = Sidebar, Margin = new Padding(0)
            };
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 86));
            layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));

            var brand = new Panel { Dock = DockStyle.Fill, BackColor = Sidebar };
            var brandMark = new Label
            {
                Text = "₺", TextAlign = ContentAlignment.MiddleCenter, Font = new Font("Segoe UI", 17F, FontStyle.Bold),
                ForeColor = Color.FromArgb(7, 37, 29), BackColor = Emerald, Size = new Size(42, 42), Location = new Point(0, 2)
            };
            brand.Controls.Add(brandMark);
            brand.Controls.Add(new Label
            {
                Text = "Kişisel Finans", AutoSize = true, Font = new Font("Segoe UI", 13F, FontStyle.Bold),
                ForeColor = TextPrimary, Location = new Point(53, 2)
            });
            brand.Controls.Add(new Label
            {
                Text = "GELİR · GİDER TAKİBİ", AutoSize = true, Font = new Font("Segoe UI", 7.5F, FontStyle.Bold),
                ForeColor = TextMuted, Location = new Point(54, 27)
            });
            layout.Controls.Add(brand, 0, 0);

            var nav = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false,
                AutoScroll = false, BackColor = Sidebar, Margin = new Padding(0), Padding = new Padding(0, 5, 0, 0)
            };
            AddNavigation(nav, "Genel Bakış", "◫");
            AddNavigation(nav, "İşlemler", "↕");
            AddNavigation(nav, "Bütçeler", "▤");
            AddNavigation(nav, "Birikim Hedefleri", "◎");
            AddNavigation(nav, "Raporlar", "▥");
            layout.Controls.Add(nav, 0, 1);

            var footer = new Panel { Dock = DockStyle.Fill, BackColor = Sidebar };
            footer.Controls.Add(new Label
            {
                Text = "Yerel SQLite veritabanı", AutoSize = true, Font = new Font("Segoe UI", 8.5F),
                ForeColor = TextMuted, Location = new Point(0, 18)
            });
            layout.Controls.Add(footer, 0, 2);
            sidebar.Controls.Add(layout);
            return sidebar;
        }

        private void AddNavigation(FlowLayoutPanel nav, string section, string icon)
        {
            var button = new Button
            {
                Text = $"  {icon}     {section}", TextAlign = ContentAlignment.MiddleLeft,
                Width = 208, Height = 46, FlatStyle = FlatStyle.Flat, BackColor = Sidebar, ForeColor = TextMuted,
                Font = new Font("Segoe UI", 9.5F, FontStyle.Bold), Cursor = Cursors.Hand,
                Margin = new Padding(0, 3, 0, 5), Padding = new Padding(8, 0, 0, 0), Tag = section
            };
            button.FlatAppearance.BorderSize = 0;
            button.FlatAppearance.MouseOverBackColor = SurfaceAlt;
            button.Click += (_, _) => Navigate(section);
            navigationButtons.Add(button);
            nav.Controls.Add(button);
        }

        private void Navigate(string section)
        {
            activeSection = section;
            foreach (Button button in navigationButtons)
            {
                bool selected = Equals(button.Tag, section);
                button.BackColor = selected ? Color.FromArgb(20, 63, 54) : Sidebar;
                button.ForeColor = selected ? Emerald : TextMuted;
                button.FlatAppearance.BorderSize = 0;
            }

            while (contentHost.Controls.Count > 0)
            {
                Control old = contentHost.Controls[0];
                contentHost.Controls.RemoveAt(0);
                old.Dispose();
            }

            Control page = section switch
            {
                "Genel Bakış" => BuildOverviewPage(),
                "İşlemler" => BuildTransactionsPage(),
                "Bütçeler" => BuildBudgetsPage(),
                "Birikim Hedefleri" => BuildGoalsPage(),
                "Raporlar" => BuildReportsPage(),
                _ => BuildOverviewPage()
            };
            page.Dock = DockStyle.Fill;
            contentHost.Controls.Add(page);
        }

        private Control BuildOverviewPage()
        {
            var page = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 4, Padding = new Padding(28, 22, 28, 24),
                BackColor = Background, Margin = new Padding(0), AutoSize = false
            };
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 74));
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 132));
            page.RowStyles.Add(new RowStyle(SizeType.Absolute, 246));
            page.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var incomeButton = CreateButton("+ Gelir Ekle", Emerald, Color.FromArgb(5, 38, 29));
            incomeButton.Click += (_, _) => AddTransaction("Gelir");
            var expenseButton = CreateButton("− Gider Ekle", SurfaceAlt, TextPrimary);
            expenseButton.Click += (_, _) => AddTransaction("Gider");
            page.Controls.Add(CreatePageHeader("Genel Bakış", "Finansal durumun ve son hareketlerin.", incomeButton, expenseButton), 0, 0);
            page.Controls.Add(BuildOverviewMetrics(), 0, 1);
            page.Controls.Add(BuildOverviewCharts(), 0, 2);
            page.Controls.Add(BuildOverviewDetails(), 0, 3);
            return page;
        }

        private Control BuildOverviewMetrics()
        {
            DateTime monthStart = new(DateTime.Today.Year, DateTime.Today.Month, 1);
            var monthRecords = transactions.Where(item => item.Date >= monthStart && item.Date < monthStart.AddMonths(1)).ToList();
            decimal income = transactions.Where(item => item.Type == "Gelir").Sum(item => item.Amount);
            decimal expenses = transactions.Where(item => item.Type == "Gider").Sum(item => item.Amount);
            decimal monthIncome = monthRecords.Where(item => item.Type == "Gelir").Sum(item => item.Amount);
            decimal monthExpenses = monthRecords.Where(item => item.Type == "Gider").Sum(item => item.Amount);

            var metrics = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 4, RowCount = 1, Margin = new Padding(0) };
            for (int i = 0; i < 4; i++) metrics.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 25F));
            metrics.Controls.Add(CreateMetricCard("TOPLAM BAKİYE", income - expenses, Blue, "₺", "Tüm kayıtların neti", prominent: true), 0, 0);
            metrics.Controls.Add(CreateMetricCard("TOPLAM GELİR", income, Emerald, "↗", "Tüm kayıtlar"), 1, 0);
            metrics.Controls.Add(CreateMetricCard("TOPLAM GİDER", expenses, Coral, "↘", "Tüm kayıtlar"), 2, 0);
            metrics.Controls.Add(CreateMetricCard("BU AY NET", monthIncome - monthExpenses, monthIncome >= monthExpenses ? Emerald : Coral, "◷", $"{Tr.DateTimeFormat.GetMonthName(DateTime.Today.Month)} {DateTime.Today.Year}"), 3, 0);
            return metrics;
        }

        private Control BuildOverviewCharts()
        {
            DateTime currentMonth = new(DateTime.Today.Year, DateTime.Today.Month, 1);
            DateTime firstMonth = currentMonth.AddMonths(-5);
            List<MonthlyComparisonPoint> monthlyPoints = BuildMonthlyPoints(transactions, firstMonth, currentMonth.AddMonths(1));
            var monthlyChart = new MonthlyComparisonChart { Dock = DockStyle.Fill, BackColor = Surface, AccessibleName = "Aylık gelir ve gider grafiği" };
            monthlyChart.SetPoints(monthlyPoints);

            var categoryChart = new CategorySpendingChart { Dock = DockStyle.Fill, BackColor = Surface, AccessibleName = "Tüm dönem kategori harcamaları grafiği" };
            List<CategorySpendingPoint> categoryPoints = transactions
                .Where(item => item.Type == "Gider")
                .GroupBy(item => item.Category)
                .Select(group => new CategorySpendingPoint(group.Key, group.Sum(item => item.Amount)))
                .OrderByDescending(item => item.Amount).ToList();
            categoryChart.SetPoints(categoryPoints);

            var charts = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
            charts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58F));
            charts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42F));
            charts.Controls.Add(CreateChartCard("Aylık gelir ve gider", "Son 6 ay", monthlyChart), 0, 0);
            charts.Controls.Add(CreateChartCard("Harcama dağılımı", "Tüm dönem · en yüksek kategoriler", categoryChart), 1, 0);
            return charts;
        }

        private Control BuildOverviewDetails()
        {
            var details = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
            details.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58F));
            details.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42F));
            details.Controls.Add(BuildRecentActivity(), 0, 0);
            details.Controls.Add(BuildBudgetGoalHighlights(), 1, 0);
            return details;
        }

        private Control BuildRecentActivity()
        {
            var card = CreateCard("Son işlemler", "En son eklenen 5 hareket");
            card.Margin = new Padding(0, 0, 12, 0);
            if (transactions.Count == 0)
            {
                var empty = new Panel { Dock = DockStyle.Fill, BackColor = Surface };
                empty.Controls.Add(new Label
                {
                    Text = "Henüz işlem yok. İlk gelir veya gider kaydını ekleyerek başlayabilirsin.",
                    Dock = DockStyle.Top, Height = 66, TextAlign = ContentAlignment.MiddleLeft,
                    ForeColor = TextMuted, Font = new Font("Segoe UI", 10F)
                });
                var add = CreateButton("İlk işlemini ekle", Emerald, Color.FromArgb(5, 38, 29));
                add.Location = new Point(0, 74);
                add.Click += (_, _) => AddTransaction("Gelir");
                empty.Controls.Add(add);
                GetCardBody(card).Controls.Add(empty);
            }
            else
            {
                var grid = CreateTransactionGrid(false, compact: true);
                grid.DataSource = transactions.OrderByDescending(item => item.Date).ThenByDescending(item => item.Id).Take(5).ToList();
                GetCardBody(card).Controls.Add(grid);
            }
            return card;
        }

        private Control BuildBudgetGoalHighlights()
        {
            var card = CreateCard("Aylık planlar", "Bütçe kullanımı ve birikim hedeflerin");
            var monthStart = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            List<BudgetRecord> monthBudgets = new();
            List<SavingsGoalRecord> goals = new();
            if (databaseReady)
            {
                try
                {
                    monthBudgets = repository.GetBudgets(monthStart.Year, monthStart.Month);
                    goals = repository.GetSavingsGoals();
                }
                catch (Exception ex) { ShowError("Özet bilgileri yüklenemedi.", ex); }
            }

            var content = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false,
                AutoScroll = true, BackColor = Surface, Padding = new Padding(0, 2, 8, 4), Margin = new Padding(0)
            };
            content.Resize += (_, _) => FitSummaryRows(content);
            GetCardBody(card).Controls.Add(content);

            void AddSectionTitle(string title, string buttonText, string targetSection)
            {
                var heading = new Panel { Height = 34, BackColor = Surface, Margin = new Padding(0, 2, 0, 2) };
                var label = new Label { Text = title, AutoSize = true, ForeColor = TextMuted, Font = new Font("Segoe UI", 8F, FontStyle.Bold), Location = new Point(0, 8) };
                var action = CreateButton(buttonText, SurfaceAlt, Emerald);
                action.Height = 28;
                action.MinimumSize = new Size(78, 28);
                action.Location = new Point(250, 0);
                action.Click += (_, _) => Navigate(targetSection);
                heading.Controls.Add(label);
                heading.Controls.Add(action);
                content.Controls.Add(heading);
                heading.Width = Math.Max(260, content.ClientSize.Width - 8);
                action.Left = Math.Max(label.Right + 8, heading.ClientSize.Width - action.Width - 2);
                heading.Resize += (_, _) => action.Left = Math.Max(label.Right + 8, heading.ClientSize.Width - action.Width - 2);
            }

            void AddEntry(string text, double percent, Color color)
            {
                var row = new Panel { Height = 40, BackColor = Surface, Margin = new Padding(0, 1, 0, 3) };
                var label = new Label { Text = text, AutoSize = false, Height = 22, Location = new Point(0, 0), ForeColor = TextPrimary, Font = new Font("Segoe UI", 8.5F), AutoEllipsis = true };
                var progress = CreateProgressBar(percent, color, 5);
                progress.Location = new Point(0, 28);
                progress.Height = 5;
                row.Controls.Add(label);
                row.Controls.Add(progress);
                content.Controls.Add(row);
                row.Width = Math.Max(260, content.ClientSize.Width - 8);
                label.Width = row.ClientSize.Width;
                progress.Width = row.ClientSize.Width;
                row.Resize += (_, _) => { label.Width = row.ClientSize.Width; progress.Width = row.ClientSize.Width; };
            }

            AddSectionTitle("BU AYIN BÜTÇELERİ", "Bütçeleri aç", "Bütçeler");
            List<TransactionRecord> monthRecords = transactions.Where(item => item.Type == "Gider" && item.Date >= monthStart && item.Date < monthStart.AddMonths(1)).ToList();
            if (monthBudgets.Count == 0)
            {
                content.Controls.Add(new Label { Text = "Bu ay için henüz bütçe yok.", AutoSize = true, ForeColor = TextMuted, Margin = new Padding(0, 2, 0, 7) });
            }
            else
            {
                foreach (BudgetRecord budget in monthBudgets.OrderBy(item => item.Category).Take(2))
                {
                    decimal spent = monthRecords.Where(item => string.Equals(item.Category, budget.Category, StringComparison.CurrentCultureIgnoreCase)).Sum(item => item.Amount);
                    decimal percent = budget.LimitAmount <= 0 ? 0 : spent / budget.LimitAmount * 100m;
                    AddEntry($"{budget.Category}  ·  {Money(spent, 0)} / {Money(budget.LimitAmount, 0)}  ·  %{percent.ToString("N0", Tr)}", (double)percent, spent > budget.LimitAmount ? Coral : Emerald);
                }
            }

            AddSectionTitle("BİRİKİM HEDEFLERİ", "Hedefleri aç", "Birikim Hedefleri");
            if (goals.Count == 0)
                content.Controls.Add(new Label { Text = "Henüz birikim hedefi oluşturulmadı.", AutoSize = true, ForeColor = TextMuted, Margin = new Padding(0, 2, 0, 7) });
            else
            {
                foreach (SavingsGoalRecord goal in goals.Take(2))
                {
                    decimal percent = goal.TargetAmount <= 0 ? 0 : goal.SavedAmount / goal.TargetAmount * 100m;
                    AddEntry($"{goal.Name}  ·  {Money(goal.SavedAmount, 0)} / {Money(goal.TargetAmount, 0)}  ·  %{percent.ToString("N0", Tr)}", (double)percent, Blue);
                }
            }
            return card;
        }

        private static void FitSummaryRows(FlowLayoutPanel content)
        {
            int width = Math.Max(260, content.ClientSize.Width - content.Padding.Horizontal - 10);
            foreach (Control child in content.Controls)
            {
                if (child is not Panel panel) continue;
                panel.Width = width;
                foreach (Control item in panel.Controls)
                {
                    if (item is Label label) label.Width = width;
                    else if (item is Panel progress) progress.Width = width;
                }
                foreach (Control button in panel.Controls.OfType<Button>())
                    button.Left = Math.Max(0, panel.ClientSize.Width - button.Width);
            }
        }

        private Control BuildTransactionsPage()
        {
            var root = NewPageRoot("İşlemler", "Gelir ve gider kayıtlarını görüntüle, filtrele ve yönet.");
            var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = new Padding(0) };
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 132));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));

            var filters = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, BackColor = Surface, Padding = new Padding(12, 5, 10, 5), Margin = new Padding(0, 0, 0, 10) };
            for (int row = 0; row < 3; row++) filters.RowStyles.Add(new RowStyle(SizeType.Percent, 33.333F));
            var searchRow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, BackColor = Surface, Margin = new Padding(0) };
            var quickRow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, BackColor = Surface, Margin = new Padding(0) };
            var dateRow = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, BackColor = Surface, Margin = new Padding(0) };
            var search = new TextBox { Width = 165, Height = 30, BackColor = SurfaceAlt, ForeColor = TextPrimary, BorderStyle = BorderStyle.FixedSingle, PlaceholderText = "Açıklama veya kategori ara…", Margin = new Padding(0, 2, 12, 0) };
            var category = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 132, BackColor = SurfaceAlt, ForeColor = TextPrimary, FlatStyle = FlatStyle.Flat };
            category.Items.Add("Tüm kategoriler");
            foreach (string name in transactions.Select(item => item.Category).Where(item => !string.IsNullOrWhiteSpace(item)).Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(item => item))
                category.Items.Add(name);
            category.SelectedIndex = 0;
            var useStart = new CheckBox { Text = "Başlangıç", AutoSize = true, ForeColor = TextMuted, Margin = new Padding(12, 5, 3, 0) };
            var start = NewDatePicker();
            start.Enabled = false;
            var useEnd = new CheckBox { Text = "Bitiş", AutoSize = true, ForeColor = TextMuted, Margin = new Padding(10, 5, 3, 0) };
            var end = NewDatePicker();
            end.Enabled = false;
            searchRow.Controls.Add(search);
            searchRow.Controls.Add(new Label { Text = "Kategori", AutoSize = true, ForeColor = TextMuted, Margin = new Padding(0, 8, 6, 0) });
            searchRow.Controls.Add(category);
            Button MakeQuickFilter(string label, string range)
            {
                var button = CreateButton(label, SurfaceAlt, TextMuted);
                button.Height = 30;
                button.MinimumSize = new Size(label == "Tüm zamanlar" ? 92 : 70, 30);
                button.Margin = new Padding(0, 1, 8, 0);
                button.Click += (_, _) =>
                {
                    DateTime today = DateTime.Today;
                    if (range == "month")
                    {
                        start.Value = new DateTime(today.Year, today.Month, 1); end.Value = start.Value.Date.AddMonths(1).AddDays(-1);
                        useStart.Checked = true; useEnd.Checked = true;
                    }
                    else if (range == "previous")
                    {
                        DateTime previous = new DateTime(today.Year, today.Month, 1).AddMonths(-1);
                        start.Value = previous; end.Value = previous.AddMonths(1).AddDays(-1);
                        useStart.Checked = true; useEnd.Checked = true;
                    }
                    else if (range == "three")
                    {
                        start.Value = new DateTime(today.Year, today.Month, 1).AddMonths(-2); end.Value = today;
                        useStart.Checked = true; useEnd.Checked = true;
                    }
                    else { useStart.Checked = false; useEnd.Checked = false; }
                };
                return button;
            }
            quickRow.Controls.Add(MakeQuickFilter("Bu Ay", "month"));
            quickRow.Controls.Add(MakeQuickFilter("Geçen Ay", "previous"));
            quickRow.Controls.Add(MakeQuickFilter("Son 3 Ay", "three"));
            quickRow.Controls.Add(MakeQuickFilter("Tüm zamanlar", "all"));
            dateRow.Controls.Add(useStart);
            dateRow.Controls.Add(start);
            dateRow.Controls.Add(useEnd);
            dateRow.Controls.Add(end);
            var clear = CreateButton("Temizle", SurfaceAlt, TextPrimary);
            clear.Height = 30;
            clear.Click += (_, _) => { search.Clear(); category.SelectedIndex = 0; useStart.Checked = false; useEnd.Checked = false; };
            dateRow.Controls.Add(clear);
            var export = CreateButton("CSV dışa aktar", SurfaceAlt, Emerald);
            export.Height = 30;
            dateRow.Controls.Add(export);
            filters.Controls.Add(searchRow, 0, 0);
            filters.Controls.Add(quickRow, 0, 1);
            filters.Controls.Add(dateRow, 0, 2);
            body.Controls.Add(filters, 0, 0);

            var gridArea = new Panel { Dock = DockStyle.Fill, BackColor = Surface, Padding = new Padding(8) };
            var grid = CreateTransactionGrid(true);
            var empty = EmptyMessage("Bu filtrelere uygun işlem yok.");
            gridArea.Controls.Add(grid);
            gridArea.Controls.Add(empty);
            body.Controls.Add(gridArea, 0, 1);
            void ApplyFilters()
            {
                string? selectedCategory = category.SelectedIndex > 0 ? category.SelectedItem?.ToString() : null;
                DateTime? from = useStart.Checked ? start.Value.Date : null;
                DateTime? through = useEnd.Checked ? end.Value.Date : null;
                string query = search.Text.Trim();
                List<TransactionRecord> filtered = transactions.Where(item =>
                    (selectedCategory is null || string.Equals(item.Category, selectedCategory, StringComparison.CurrentCultureIgnoreCase)) &&
                    (query.Length == 0 || item.Description.Contains(query, StringComparison.CurrentCultureIgnoreCase) || item.Category.Contains(query, StringComparison.CurrentCultureIgnoreCase)) &&
                    (!from.HasValue || item.Date.Date >= from.Value) &&
                    (!through.HasValue || item.Date.Date <= through.Value)).ToList();
                grid.DataSource = filtered;
                grid.Visible = filtered.Count > 0;
                empty.Visible = filtered.Count == 0;
            }
            category.SelectedIndexChanged += (_, _) => ApplyFilters();
            search.TextChanged += (_, _) => ApplyFilters();
            useStart.CheckedChanged += (_, _) => { start.Enabled = useStart.Checked; ApplyFilters(); };
            useEnd.CheckedChanged += (_, _) => { end.Enabled = useEnd.Checked; ApplyFilters(); };
            start.ValueChanged += (_, _) => ApplyFilters();
            end.ValueChanged += (_, _) => ApplyFilters();
            ApplyFilters();

            export.Click += (_, _) =>
            {
                if (grid.DataSource is not List<TransactionRecord> visible || visible.Count == 0)
                {
                    MessageBox.Show(this, "Dışa aktarılacak işlem bulunamadı.", "CSV dışa aktarma", MessageBoxButtons.OK, MessageBoxIcon.Information);
                    return;
                }
                using var dialog = new SaveFileDialog { Title = "İşlemleri CSV olarak kaydet", Filter = "CSV dosyası (*.csv)|*.csv", DefaultExt = "csv", AddExtension = true, FileName = $"GelirGider-{DateTime.Today:yyyy-MM-dd}.csv" };
                if (dialog.ShowDialog(this) != DialogResult.OK) return;
                try
                {
                    var lines = new List<string> { "Tarih;Tür;Açıklama;Kategori;Tutar (TL)" };
                    lines.AddRange(visible.Select(item => string.Join(";", Csv(item.Date.ToString("dd.MM.yyyy", Tr)), Csv(item.Type), Csv(item.Description), Csv(item.Category), Csv(item.Amount.ToString("N2", Tr)))));
                    File.WriteAllText(dialog.FileName, string.Join(Environment.NewLine, lines), new System.Text.UTF8Encoding(true));
                    MessageBox.Show(this, $"{visible.Count} işlem CSV dosyasına aktarıldı.", "Dışa aktarma tamamlandı", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                catch (Exception ex) { ShowError("CSV dosyası kaydedilemedi.", ex); }
            };
            static string Csv(string value) => $"\"{value.Replace("\"", "\"\"")}\"";

            var income = CreateButton("+ Gelir Ekle", Emerald, Color.FromArgb(5, 38, 29));
            income.Click += (_, _) => AddTransaction("Gelir");
            var expense = CreateButton("− Gider Ekle", SurfaceAlt, TextPrimary);
            expense.Click += (_, _) => AddTransaction("Gider");
            var edit = CreateButton("Düzenle", SurfaceAlt, Blue);
            edit.Click += (_, _) => EditTransaction(grid.CurrentRow?.DataBoundItem as TransactionRecord);
            var delete = CreateButton("Sil", SurfaceAlt, Coral);
            delete.Click += (_, _) => DeleteTransaction(grid.CurrentRow?.DataBoundItem as TransactionRecord);
            root.Controls.Add(body, 0, 1);
            root.AddToHeaderActions(income, expense, edit, delete);
            return root;
        }

        private Control BuildBudgetsPage()
        {
            var root = NewPageRoot("Bütçeler", "Kategorilere aylık limit koy ve harcamalarını takip et.");
            var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = new Padding(0) };
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var toolbar = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, BackColor = Background, Padding = new Padding(0, 4, 0, 0) };
            var month = NewMonthCombo();
            month.SelectedIndex = DateTime.Today.Month - 1;
            var year = NewYearPicker();
            toolbar.Controls.Add(new Label { Text = "Dönem", AutoSize = true, ForeColor = TextMuted, Margin = new Padding(0, 8, 7, 0) });
            toolbar.Controls.Add(month);
            toolbar.Controls.Add(year);
            var add = CreateButton("+ Yeni Bütçe", Emerald, Color.FromArgb(5, 38, 29));
            add.Margin = new Padding(14, 0, 0, 0);
            toolbar.Controls.Add(add);
            body.Controls.Add(toolbar, 0, 0);

            var list = new FlowLayoutPanel
            {
                Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false,
                AutoScroll = true, BackColor = Background, Padding = new Padding(0, 4, 8, 8)
            };
            list.Resize += (_, _) => FitListCards(list);
            body.Controls.Add(list, 0, 1);
            void Render()
            {
                ClearAndDisposeControls(list.Controls);
                if (!databaseReady) { list.Controls.Add(EmptyMessage("Veritabanı kullanılamıyor.")); return; }
                int selectedMonth = month.SelectedIndex + 1;
                int selectedYear = (int)year.Value;
                DateTime from = new(selectedYear, selectedMonth, 1);
                List<TransactionRecord> expenses;
                List<BudgetRecord> budgets;
                try
                {
                    expenses = repository.GetBetween(from, from.AddMonths(1)).Where(item => item.Type == "Gider").ToList();
                    budgets = repository.GetBudgets(selectedYear, selectedMonth);
                }
                catch (Exception ex)
                {
                    ShowError("Bütçeler yüklenemedi.", ex);
                    list.Controls.Add(EmptyMessage("Bütçe bilgileri şu anda görüntülenemiyor."));
                    return;
                }
                if (budgets.Count == 0)
                {
                    var empty = CreateEmptyState("Bu ay için henüz bütçe yok", "Kategori seçip aylık limit belirleyerek harcamalarını kontrol altında tut.", "İlk bütçeni oluştur", () => OpenBudgetDialog(null, selectedYear, selectedMonth, Render));
                    list.Controls.Add(empty);
                    return;
                }
                foreach (BudgetRecord budget in budgets)
                {
                    decimal spent = expenses.Where(item => string.Equals(item.Category, budget.Category, StringComparison.CurrentCultureIgnoreCase)).Sum(item => item.Amount);
                    list.Controls.Add(CreateBudgetCard(budget, spent, list.ClientSize.Width - 28, Render));
                }
            }
            add.Click += (_, _) => OpenBudgetDialog(null, (int)year.Value, month.SelectedIndex + 1, Render);
            month.SelectedIndexChanged += (_, _) => Render();
            year.ValueChanged += (_, _) => Render();
            root.Controls.Add(body, 0, 1);
            Render();
            return root;
        }

        private Control CreateBudgetCard(BudgetRecord budget, decimal spent, int width, Action refresh)
        {
            var card = new Panel { BackColor = Surface, BorderStyle = BorderStyle.None, Margin = new Padding(0, 0, 0, 10) };
            card.Width = Math.Max(500, width);
            card.Height = 142;
            card.Padding = new Padding(18, 12, 18, 12);
            var head = new TableLayoutPanel { Dock = DockStyle.Top, Height = 34, ColumnCount = 2, RowCount = 1, BackColor = Surface, Margin = new Padding(0) };
            head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            head.Controls.Add(new Label
            {
                Text = budget.Category, AutoSize = true, Anchor = AnchorStyles.Left,
                ForeColor = TextPrimary, Font = new Font("Segoe UI", 12F, FontStyle.Bold), Margin = new Padding(0)
            }, 0, 0);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, FlowDirection = FlowDirection.LeftToRight, BackColor = Surface, Margin = new Padding(0) };
            var edit = CreateButton("Düzenle", SurfaceAlt, Blue); edit.Height = 29; edit.Click += (_, _) => OpenBudgetDialog(budget, budget.Year, budget.Month, refresh);
            var delete = CreateButton("Sil", SurfaceAlt, Coral); delete.Height = 29; delete.Click += (_, _) => DeleteBudget(budget, refresh);
            actions.Controls.Add(edit); actions.Controls.Add(delete);
            head.Controls.Add(actions, 1, 0);
            card.Controls.Add(head);
            decimal percent = budget.LimitAmount == 0 ? 0 : spent / budget.LimitAmount * 100m;
            bool exceeded = spent > budget.LimitAmount;
            decimal remainder = Math.Abs(budget.LimitAmount - spent);
            var amountLine = new Label
            {
                Text = $"Harcanan  {Money(spent)}     /     Bütçe  {Money(budget.LimitAmount)}     ·     %{percent.ToString("N0", Tr)}",
                Dock = DockStyle.Top, Height = 27, ForeColor = TextMuted, Margin = new Padding(0, 4, 0, 0)
            };
            card.Controls.Add(amountLine);
            var progress = CreateProgressBar((double)percent, exceeded ? Coral : Emerald, 9);
            progress.Dock = DockStyle.Top;
            card.Controls.Add(progress);
            var status = new Label
            {
                Text = exceeded ? $"Bütçe {Money(remainder)} aşıldı" : $"Kalan {Money(remainder)}",
                Dock = DockStyle.Top, Height = 24, ForeColor = exceeded ? Coral : Emerald, Margin = new Padding(0, 5, 0, 0)
            };
            card.Controls.Add(status);
            return card;
        }

        private void DeleteBudget(BudgetRecord budget, Action refresh)
        {
            if (MessageBox.Show(this, $"{budget.Category} bütçesini silmek istiyor musun? Harcama kayıtların etkilenmez.", "Bütçeyi sil", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            try { repository.DeleteBudget(budget.Id); refresh(); }
            catch (Exception ex) { ShowError("Bütçe silinemedi.", ex); }
        }

        private Control BuildGoalsPage()
        {
            var root = NewPageRoot("Birikim Hedefleri", "Büyük planlarını küçük ve takip edilebilir adımlara böl.");
            var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Margin = new Padding(0) };
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 56));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var toolbar = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, BackColor = Background, Padding = new Padding(0, 4, 0, 0) };
            toolbar.Controls.Add(new Label { Text = "Hedeflerinin ilerlemesini burada takip edebilirsin.", AutoSize = true, ForeColor = TextMuted, Margin = new Padding(0, 8, 8, 0) });
            var add = CreateButton("+ Yeni Hedef", Emerald, Color.FromArgb(5, 38, 29));
            toolbar.Controls.Add(add);
            body.Controls.Add(toolbar, 0, 0);
            var list = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoScroll = true, BackColor = Background, Padding = new Padding(0, 4, 8, 8) };
            list.Resize += (_, _) => FitListCards(list);
            body.Controls.Add(list, 0, 1);
            void Render()
            {
                ClearAndDisposeControls(list.Controls);
                if (!databaseReady) { list.Controls.Add(EmptyMessage("Veritabanı kullanılamıyor.")); return; }
                List<SavingsGoalRecord> goals;
                try { goals = repository.GetSavingsGoals(); }
                catch (Exception ex)
                {
                    ShowError("Birikim hedefleri yüklenemedi.", ex);
                    list.Controls.Add(EmptyMessage("Hedef bilgileri şu anda görüntülenemiyor."));
                    return;
                }
                if (goals.Count == 0)
                {
                    list.Controls.Add(CreateEmptyState("Henüz birikim hedefi yok", "Örneğin tatil, eğitim veya acil durum fonu için bir hedef oluştur.", "İlk hedefini oluştur", () => OpenGoalDialog(null, Render)));
                    return;
                }
                foreach (SavingsGoalRecord goal in goals)
                    list.Controls.Add(CreateGoalCard(goal, list.ClientSize.Width - 28, Render));
            }
            add.Click += (_, _) => OpenGoalDialog(null, Render);
            root.Controls.Add(body, 0, 1);
            Render();
            return root;
        }

        private Control CreateGoalCard(SavingsGoalRecord goal, int width, Action refresh)
        {
            var card = new Panel { BackColor = Surface, BorderStyle = BorderStyle.None, Margin = new Padding(0, 0, 0, 10) };
            card.Width = Math.Max(500, width);
            card.Height = 150;
            card.Padding = new Padding(18, 12, 18, 12);
            var head = new TableLayoutPanel { Dock = DockStyle.Top, Height = 34, ColumnCount = 2, RowCount = 1, BackColor = Surface, Margin = new Padding(0) };
            head.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100)); head.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            head.Controls.Add(new Label { Text = goal.Name, AutoSize = true, Anchor = AnchorStyles.Left, ForeColor = TextPrimary, Font = new Font("Segoe UI", 12F, FontStyle.Bold), Margin = new Padding(0) }, 0, 0);
            var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, WrapContents = false, FlowDirection = FlowDirection.LeftToRight, BackColor = Surface, Margin = new Padding(0) };
            var edit = CreateButton("Düzenle", SurfaceAlt, Blue); edit.Height = 29; edit.Click += (_, _) => OpenGoalDialog(goal, refresh);
            var delete = CreateButton("Sil", SurfaceAlt, Coral); delete.Height = 29; delete.Click += (_, _) => DeleteGoal(goal, refresh);
            actions.Controls.Add(edit); actions.Controls.Add(delete); head.Controls.Add(actions, 1, 0); card.Controls.Add(head);
            decimal percent = goal.TargetAmount <= 0 ? 0 : goal.SavedAmount / goal.TargetAmount * 100m;
            decimal remaining = Math.Max(0, goal.TargetAmount - goal.SavedAmount);
            card.Controls.Add(new Label
            {
                Text = $"Birikim  {Money(goal.SavedAmount)}     /     Hedef  {Money(goal.TargetAmount)}     ·     %{percent.ToString("N0", Tr)}",
                Dock = DockStyle.Top, Height = 28, ForeColor = TextMuted, Margin = new Padding(0, 4, 0, 0)
            });
            var progress = CreateProgressBar((double)percent, percent >= 100 ? Emerald : Blue, 10); progress.Dock = DockStyle.Top; card.Controls.Add(progress);
            card.Controls.Add(new Label
            {
                Text = percent >= 100 ? "Hedefe ulaşıldı! Tebrikler." : $"Kalan {Money(remaining)}",
                Dock = DockStyle.Top, Height = 25, ForeColor = percent >= 100 ? Emerald : TextMuted, Margin = new Padding(0, 6, 0, 0)
            });
            return card;
        }

        private void OpenGoalDialog(SavingsGoalRecord? existing, Action refresh)
        {
            if (!EnsureDatabase()) return;
            using var dialog = new SavingsGoalEntryDialog(existing);
            if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Goal is null) return;
            try
            {
                if (existing is null) repository.AddSavingsGoal(dialog.Goal);
                else repository.UpdateSavingsGoal(dialog.Goal);
                refresh();
            }
            catch (Exception ex) { ShowError("Birikim hedefi kaydedilemedi.", ex); }
        }

        private void DeleteGoal(SavingsGoalRecord goal, Action refresh)
        {
            if (MessageBox.Show(this, $"“{goal.Name}” hedefini silmek istiyor musun?", "Hedefi sil", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            try { repository.DeleteSavingsGoal(goal.Id); refresh(); }
            catch (Exception ex) { ShowError("Birikim hedefi silinemedi.", ex); }
        }

        private Control BuildReportsPage()
        {
            var root = NewPageRoot("Raporlar", "İstediğin tarih aralığındaki gelir, gider ve kategori dağılımını incele.");
            var body = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 3, Margin = new Padding(0) };
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 58));
            body.RowStyles.Add(new RowStyle(SizeType.Absolute, 120));
            body.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            var controls = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, BackColor = Surface, Padding = new Padding(14, 12, 10, 8) };
            var start = NewDatePicker();
            start.Value = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1);
            var end = NewDatePicker();
            controls.Controls.Add(new Label { Text = "Başlangıç", AutoSize = true, ForeColor = TextMuted, Margin = new Padding(0, 5, 6, 0) });
            controls.Controls.Add(start);
            controls.Controls.Add(new Label { Text = "Bitiş", AutoSize = true, ForeColor = TextMuted, Margin = new Padding(16, 5, 6, 0) });
            controls.Controls.Add(end);
            var update = CreateButton("Raporu Göster", Emerald, Color.FromArgb(5, 38, 29));
            update.Margin = new Padding(16, 0, 0, 0);
            controls.Controls.Add(update);
            body.Controls.Add(controls, 0, 0);

            var summaries = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 3, RowCount = 1, Margin = new Padding(0, 12, 0, 12) };
            for (int i = 0; i < 3; i++) summaries.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 33.333F));
            var income = new Label(); var expenses = new Label(); var net = new Label();
            var incomeNote = new Label(); var expenseNote = new Label(); var netNote = new Label();
            summaries.Controls.Add(CreateMetricCard("DÖNEM GELİRİ", 0m, Emerald, "↗", "Seçilen dönem", income, incomeNote), 0, 0);
            summaries.Controls.Add(CreateMetricCard("DÖNEM GİDERİ", 0m, Coral, "↘", "Seçilen dönem", expenses, expenseNote), 1, 0);
            summaries.Controls.Add(CreateMetricCard("NET SONUÇ", 0m, Blue, "₺", "Gelir − gider", net, netNote), 2, 0);
            body.Controls.Add(summaries, 0, 1);

            var charts = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0) };
            charts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 60F)); charts.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 40F));
            var monthly = new MonthlyComparisonChart { Dock = DockStyle.Fill, BackColor = Surface, AccessibleName = "Seçilen dönem aylık gelir gider grafiği" };
            var categories = new CategorySpendingChart { Dock = DockStyle.Fill, BackColor = Surface, AccessibleName = "Seçilen dönem kategori harcamaları" };
            charts.Controls.Add(CreateChartCard("Gelir ve gider", "Tutarlar aylara göre", monthly), 0, 0);
            charts.Controls.Add(CreateChartCard("Kategori dağılımı", "Giderlerin kırılımı", categories), 1, 0);
            body.Controls.Add(charts, 0, 2);
            void RefreshReport()
            {
                if (end.Value.Date < start.Value.Date)
                {
                    MessageBox.Show(this, "Bitiş tarihi başlangıç tarihinden önce olamaz.", "Tarih aralığı hatalı", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return;
                }
                if (!EnsureDatabase()) return;
                try
                {
                    List<TransactionRecord> selected = repository.GetBetween(start.Value.Date, end.Value.Date.AddDays(1));
                    decimal incomeTotal = selected.Where(item => item.Type == "Gelir").Sum(item => item.Amount);
                    decimal expenseTotal = selected.Where(item => item.Type == "Gider").Sum(item => item.Amount);
                    int rangeDays = (end.Value.Date - start.Value.Date).Days + 1;
                    DateTime previousEnd = start.Value.Date;
                    DateTime previousStart = previousEnd.AddDays(-rangeDays);
                    List<TransactionRecord> previous = repository.GetBetween(previousStart, previousEnd);
                    bool hasPreviousData = previous.Count > 0;
                    decimal previousIncome = previous.Where(item => item.Type == "Gelir").Sum(item => item.Amount);
                    decimal previousExpense = previous.Where(item => item.Type == "Gider").Sum(item => item.Amount);
                    income.Text = Money(incomeTotal);
                    expenses.Text = Money(expenseTotal);
                    net.Text = Money(incomeTotal - expenseTotal);
                    incomeNote.Text = hasPreviousData ? $"Önceki aralık: {Money(previousIncome)}" : "Önceki aralıkta veri yok";
                    expenseNote.Text = hasPreviousData ? $"Önceki aralık: {Money(previousExpense)}" : "Önceki aralıkta veri yok";
                    netNote.Text = hasPreviousData ? $"Önceki net: {Money(previousIncome - previousExpense)}" : "Önceki aralıkta veri yok";
                    monthly.SetPoints(BuildMonthlyPoints(selected, new DateTime(start.Value.Year, start.Value.Month, 1), new DateTime(end.Value.Year, end.Value.Month, 1).AddMonths(1)));
                    categories.SetPoints(selected.Where(item => item.Type == "Gider")
                        .GroupBy(item => item.Category).Select(group => new CategorySpendingPoint(group.Key, group.Sum(item => item.Amount)))
                        .OrderByDescending(item => item.Amount).ToList());
                }
                catch (Exception ex) { ShowError("Rapor bilgileri okunamadı.", ex); }
            }
            update.Click += (_, _) => RefreshReport();
            root.Controls.Add(body, 0, 1);
            RefreshReport();
            return root;
        }

        private TableLayoutPanel NewPageRoot(string title, string subtitle)
        {
            var root = new TableLayoutPanel
            {
                Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 2, Padding = new Padding(28, 24, 28, 24),
                BackColor = Background, Margin = new Padding(0)
            };
            root.RowStyles.Add(new RowStyle(SizeType.Absolute, 78));
            root.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            root.Controls.Add(CreatePageHeader(title, subtitle), 0, 0);
            return root;
        }

        private Control CreatePageHeader(string title, string subtitle, params Control[] actions)
        {
            var header = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 1, Margin = new Padding(0), BackColor = Background };
            header.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            header.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            var text = new Panel { Dock = DockStyle.Fill, BackColor = Background };
            text.Controls.Add(new Label { Text = title, AutoSize = true, Font = new Font("Segoe UI", 21F, FontStyle.Bold), ForeColor = TextPrimary, Location = new Point(0, 0) });
            text.Controls.Add(new Label { Text = subtitle, AutoSize = true, Font = new Font("Segoe UI", 9.5F), ForeColor = TextMuted, Location = new Point(2, 40) });
            header.Controls.Add(text, 0, 0);
            var actionPanel = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, FlowDirection = FlowDirection.LeftToRight, WrapContents = false, Anchor = AnchorStyles.Right, BackColor = Background, Margin = new Padding(0, 12, 0, 0) };
            foreach (Control action in actions) { action.Margin = new Padding(0, 0, 8, 0); actionPanel.Controls.Add(action); }
            header.Controls.Add(actionPanel, 1, 0);
            return header;
        }

        private static TableLayoutPanel CreateMetricCard(string title, decimal value, Color accent, string icon, string note, Label? valueLabel = null, Label? noteLabel = null, bool prominent = false)
        {
            var card = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, RowCount = 3, BackColor = prominent ? Color.FromArgb(38, 47, 87) : Surface, Margin = new Padding(0, 0, 12, 0), Padding = new Padding(16, 13, 14, 12) };
            card.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100F)); card.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 34F));
            card.RowStyles.Add(new RowStyle(SizeType.Absolute, 23)); card.RowStyles.Add(new RowStyle(SizeType.Absolute, 42)); card.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            card.Controls.Add(new Label { Text = title, AutoSize = true, ForeColor = TextMuted, Font = new Font("Segoe UI", 8F, FontStyle.Bold), Margin = new Padding(0) }, 0, 0);
            card.Controls.Add(new Label { Text = icon, TextAlign = ContentAlignment.MiddleCenter, Dock = DockStyle.Fill, ForeColor = accent, BackColor = prominent ? Color.FromArgb(61, 68, 119) : Color.FromArgb(31, 49, 73), Font = new Font("Segoe UI", 13F, FontStyle.Bold), Margin = new Padding(0) }, 1, 0);
            valueLabel ??= new Label { Text = Money(value), AutoSize = true, ForeColor = TextPrimary, Font = new Font("Segoe UI", 20F, FontStyle.Bold), Margin = new Padding(0, 4, 0, 0) };
            valueLabel.Text = Money(value);
            valueLabel.AutoSize = false;
            valueLabel.Dock = DockStyle.Fill;
            valueLabel.AutoEllipsis = true;
            valueLabel.TextAlign = ContentAlignment.MiddleLeft;
            valueLabel.ForeColor = TextPrimary;
            valueLabel.Font = new Font("Segoe UI", 18F, FontStyle.Bold);
            valueLabel.Margin = new Padding(0, 3, 0, 0);
            card.Controls.Add(valueLabel, 0, 1);
            noteLabel ??= new Label();
            noteLabel.Text = note;
            noteLabel.AutoSize = false;
            noteLabel.Dock = DockStyle.Fill;
            noteLabel.AutoEllipsis = true;
            noteLabel.TextAlign = ContentAlignment.MiddleLeft;
            noteLabel.ForeColor = TextMuted;
            noteLabel.Font = new Font("Segoe UI", 8.5F);
            noteLabel.Margin = new Padding(0);
            card.Controls.Add(noteLabel, 0, 2);
            return card;
        }

        private static Panel CreateCard(string title, string subtitle)
        {
            var card = new Panel { Dock = DockStyle.Fill, BackColor = Surface, Padding = new Padding(16), Margin = new Padding(0), BorderStyle = BorderStyle.None };
            var head = new Panel { Dock = DockStyle.Top, Height = 48, BackColor = Surface };
            head.Controls.Add(new Label { Text = title, AutoSize = true, ForeColor = TextPrimary, Font = new Font("Segoe UI", 11F, FontStyle.Bold), Location = new Point(0, 0) });
            if (!string.IsNullOrWhiteSpace(subtitle))
                head.Controls.Add(new Label { Text = subtitle, AutoSize = true, ForeColor = TextMuted, Font = new Font("Segoe UI", 8.5F), Location = new Point(0, 25) });
            var body = new Panel { Dock = DockStyle.Fill, BackColor = Surface, Padding = new Padding(0) };
            card.Controls.Add(body);
            card.Controls.Add(head);
            head.BringToFront();
            card.Tag = body;
            return card;
        }

        private static Control GetCardBody(Control card) => card.Tag as Control ?? card;

        private static void FitListCards(FlowLayoutPanel list)
        {
            int width = Math.Max(320, list.ClientSize.Width - list.Padding.Horizontal - 20);
            foreach (Control child in list.Controls)
                if (child is Panel)
                    child.Width = width;
        }

        private static void ClearAndDisposeControls(Control.ControlCollection controls)
        {
            while (controls.Count > 0)
            {
                Control control = controls[0];
                controls.RemoveAt(0);
                control.Dispose();
            }
        }

        private static Control CreateChartCard(string title, string subtitle, Control chart)
        {
            var card = CreateCard(title, subtitle);
            card.Margin = new Padding(0, 0, 12, 0);
            chart.Dock = DockStyle.Fill;
            GetCardBody(card).Controls.Add(chart);
            return card;
        }

        private static Button CreateButton(string text, Color background, Color foreground)
        {
            var button = new RoundedActionButton { Text = text, AutoSize = true, MinimumSize = new Size(88, 38), Height = 38, FlatStyle = FlatStyle.Flat, BackColor = background, ForeColor = foreground, Font = new Font("Segoe UI", 9F, FontStyle.Bold), Cursor = Cursors.Hand, Padding = new Padding(12, 0, 12, 0), Margin = new Padding(0, 0, 8, 0) };
            button.FlatAppearance.BorderSize = background == SurfaceAlt ? 1 : 0;
            button.FlatAppearance.BorderColor = Border;
            button.FlatAppearance.MouseOverBackColor = Color.FromArgb(Math.Min(background.R + 10, 255), Math.Min(background.G + 10, 255), Math.Min(background.B + 10, 255));
            button.FlatAppearance.MouseDownBackColor = Color.FromArgb(Math.Max(background.R - 12, 0), Math.Max(background.G - 12, 0), Math.Max(background.B - 12, 0));
            return button;
        }

        private sealed class RoundedActionButton : Button
        {
            private bool pointerOver;
            private bool pointerDown;

            public RoundedActionButton()
            {
                SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.ResizeRedraw, true);
                FlatStyle = FlatStyle.Flat;
                FlatAppearance.BorderSize = 0;
            }

            protected override void OnMouseEnter(EventArgs e) { pointerOver = true; Invalidate(); base.OnMouseEnter(e); }
            protected override void OnMouseLeave(EventArgs e) { pointerOver = false; pointerDown = false; Invalidate(); base.OnMouseLeave(e); }
            protected override void OnMouseDown(MouseEventArgs e) { if (e.Button == MouseButtons.Left) pointerDown = true; Invalidate(); base.OnMouseDown(e); }
            protected override void OnMouseUp(MouseEventArgs e) { pointerDown = false; Invalidate(); base.OnMouseUp(e); }
            protected override void OnEnabledChanged(EventArgs e) { Invalidate(); base.OnEnabledChanged(e); }

            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.SmoothingMode = System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                Rectangle bounds = ClientRectangle;
                bounds.Width--;
                bounds.Height--;
                if (bounds.Width <= 0 || bounds.Height <= 0) return;

                Color fill = !Enabled ? Color.FromArgb(40, 51, 68) : pointerDown ? FlatAppearance.MouseDownBackColor : pointerOver ? FlatAppearance.MouseOverBackColor : BackColor;
                using var path = RoundedPath(bounds, 8);
                using var fillBrush = new SolidBrush(fill);
                e.Graphics.FillPath(fillBrush, path);
                if (FlatAppearance.BorderSize > 0)
                {
                    using var borderPen = new Pen(FlatAppearance.BorderColor, 1F);
                    e.Graphics.DrawPath(borderPen, path);
                }

                Color textColor = Enabled ? ForeColor : Color.FromArgb(110, 124, 143);
                var textBounds = new Rectangle(bounds.Left + Padding.Left, bounds.Top + Padding.Top,
                    Math.Max(0, bounds.Width - Padding.Horizontal), Math.Max(0, bounds.Height - Padding.Vertical));
                TextRenderer.DrawText(e.Graphics, Text, Font, textBounds, textColor,
                    TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine | TextFormatFlags.NoPrefix);
                if (Focused && ShowFocusCues)
                {
                    Rectangle focus = Rectangle.Inflate(bounds, -5, -5);
                    ControlPaint.DrawFocusRectangle(e.Graphics, focus, textColor, fill);
                }
            }

            private static System.Drawing.Drawing2D.GraphicsPath RoundedPath(Rectangle bounds, int radius)
            {
                int diameter = Math.Min(radius * 2, Math.Min(bounds.Width, bounds.Height));
                var path = new System.Drawing.Drawing2D.GraphicsPath();
                path.AddArc(bounds.Left, bounds.Top, diameter, diameter, 180, 90);
                path.AddArc(bounds.Right - diameter, bounds.Top, diameter, diameter, 270, 90);
                path.AddArc(bounds.Right - diameter, bounds.Bottom - diameter, diameter, diameter, 0, 90);
                path.AddArc(bounds.Left, bounds.Bottom - diameter, diameter, diameter, 90, 90);
                path.CloseFigure();
                return path;
            }
        }

        private static DataGridView CreateTransactionGrid(bool selectRows, bool compact = false)
        {
            var grid = new DataGridView
            {
                Dock = DockStyle.Fill, ReadOnly = true, AllowUserToAddRows = false, AllowUserToDeleteRows = false,
                AllowUserToResizeRows = false, MultiSelect = false, RowHeadersVisible = false, AutoGenerateColumns = false,
                SelectionMode = selectRows ? DataGridViewSelectionMode.FullRowSelect : DataGridViewSelectionMode.CellSelect,
                BackgroundColor = Surface, BorderStyle = BorderStyle.None, GridColor = Border, ScrollBars = ScrollBars.Vertical,
                EnableHeadersVisualStyles = false, ColumnHeadersHeight = 42, RowTemplate = { Height = 38 },
                Font = new Font("Segoe UI", 9F), AutoSizeRowsMode = DataGridViewAutoSizeRowsMode.None, ShowCellToolTips = true
            };
            grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle { BackColor = SurfaceAlt, ForeColor = TextMuted, Font = new Font("Segoe UI", 8F, FontStyle.Bold), Padding = new Padding(8), SelectionBackColor = SurfaceAlt, SelectionForeColor = TextMuted };
            grid.DefaultCellStyle = new DataGridViewCellStyle { BackColor = Surface, ForeColor = TextPrimary, Padding = new Padding(8, 0, 8, 0), SelectionBackColor = Color.FromArgb(32, 63, 67), SelectionForeColor = TextPrimary };
            grid.AlternatingRowsDefaultCellStyle = new DataGridViewCellStyle { BackColor = Color.FromArgb(24, 37, 57), ForeColor = TextPrimary, SelectionBackColor = Color.FromArgb(32, 63, 67), SelectionForeColor = TextPrimary };
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "TARİH", DataPropertyName = nameof(TransactionRecord.Date), AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 16, MinimumWidth = 82, DefaultCellStyle = new DataGridViewCellStyle { Format = "dd.MM.yyyy" } });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "TÜR", DataPropertyName = nameof(TransactionRecord.Type), AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 11, MinimumWidth = 66 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = compact ? "İŞLEM" : "AÇIKLAMA", DataPropertyName = nameof(TransactionRecord.Description), AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = compact ? 48 : 35, MinimumWidth = 135 });
            if (!compact)
                grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "KATEGORİ", DataPropertyName = nameof(TransactionRecord.Category), AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 20, MinimumWidth = 95 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "TUTAR", DataPropertyName = nameof(TransactionRecord.Amount), AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill, FillWeight = 25, MinimumWidth = 112, DefaultCellStyle = new DataGridViewCellStyle { Alignment = DataGridViewContentAlignment.MiddleRight } });
            grid.CellFormatting += (_, e) =>
            {
                if (e.RowIndex < 0 || e.ColumnIndex < 0) return;
                if (grid.Columns[e.ColumnIndex].DataPropertyName == nameof(TransactionRecord.Type) && e.Value is string kind)
                    e.CellStyle.ForeColor = kind == "Gelir" ? Emerald : Coral;
                else if (grid.Columns[e.ColumnIndex].DataPropertyName == nameof(TransactionRecord.Amount) && e.Value is decimal amount)
                {
                    e.Value = Money(amount);
                    e.FormattingApplied = true;
                }
                else if (compact && grid.Columns[e.ColumnIndex].DataPropertyName == nameof(TransactionRecord.Description) && grid.Rows[e.RowIndex].DataBoundItem is TransactionRecord recent)
                {
                    e.Value = $"{recent.Description}  ·  {recent.Category}";
                    e.FormattingApplied = true;
                }
            };
            grid.CellToolTipTextNeeded += (_, e) =>
            {
                if (e.RowIndex < 0 || e.ColumnIndex < 0 || grid.Rows[e.RowIndex].DataBoundItem is not TransactionRecord record) return;
                string property = grid.Columns[e.ColumnIndex].DataPropertyName;
                if (property == nameof(TransactionRecord.Description)) e.ToolTipText = compact ? $"{record.Description} — {record.Category}" : record.Description;
                else if (property == nameof(TransactionRecord.Category)) e.ToolTipText = record.Category;
            };
            return grid;
        }

        private static Control EmptyMessage(string text)
        {
            return new Label { Text = text, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = TextMuted, BackColor = Surface, Font = new Font("Segoe UI", 10F) };
        }

        private static Control CreateEmptyState(string title, string message, string buttonText, Action action)
        {
            var card = new Panel { Width = 660, Height = 190, BackColor = Surface, Padding = new Padding(24), Margin = new Padding(0, 4, 0, 14), BorderStyle = BorderStyle.None };
            card.Controls.Add(new Label { Text = "✦", AutoSize = true, ForeColor = Emerald, Font = new Font("Segoe UI", 22F, FontStyle.Bold), Location = new Point(22, 20) });
            card.Controls.Add(new Label { Text = title, AutoSize = true, ForeColor = TextPrimary, Font = new Font("Segoe UI", 14F, FontStyle.Bold), Location = new Point(72, 24) });
            card.Controls.Add(new Label { Text = message, AutoSize = false, Width = 530, Height = 45, ForeColor = TextMuted, Font = new Font("Segoe UI", 9.5F), Location = new Point(72, 58) });
            var button = CreateButton(buttonText, Emerald, Color.FromArgb(5, 38, 29));
            button.Location = new Point(72, 115);
            button.Click += (_, _) => action();
            card.Controls.Add(button);
            return card;
        }

        private static Control CreateProgressBar(double percent, Color color, int height)
        {
            var track = new Panel { Height = height, BackColor = SurfaceAlt, Margin = new Padding(0) };
            var fill = new Panel { Height = height, BackColor = color, Location = new Point(0, 0) };
            track.Controls.Add(fill);
            void ResizeFill() => fill.Width = Math.Max(0, (int)(track.ClientSize.Width * Math.Clamp(percent, 0, 100) / 100));
            track.Resize += (_, _) => ResizeFill();
            ResizeFill();
            return track;
        }

        private static List<MonthlyComparisonPoint> BuildMonthlyPoints(IEnumerable<TransactionRecord> records, DateTime startMonth, DateTime endExclusive)
        {
            var byMonth = records.GroupBy(item => new DateTime(item.Date.Year, item.Date.Month, 1)).ToDictionary(
                group => group.Key,
                group => (Income: group.Where(item => item.Type == "Gelir").Sum(item => item.Amount), Expense: group.Where(item => item.Type == "Gider").Sum(item => item.Amount)));
            var result = new List<MonthlyComparisonPoint>();
            for (DateTime month = startMonth; month < endExclusive; month = month.AddMonths(1))
            {
                byMonth.TryGetValue(month, out var total);
                result.Add(new MonthlyComparisonPoint($"{Tr.DateTimeFormat.GetAbbreviatedMonthName(month.Month)}\n{month.Year}", total.Income, total.Expense));
            }
            return result;
        }

        private void AddTransaction(string type)
        {
            if (!EnsureDatabase()) return;
            using var dialog = new TransactionEntryForm(type);
            StyleDialog(dialog);
            if (dialog.ShowDialog(this) != DialogResult.OK || dialog.NewTransaction is null) return;
            try
            {
                dialog.NewTransaction.Id = repository.Add(dialog.NewTransaction);
                ReloadTransactions();
            }
            catch (Exception ex) { ShowError("İşlem kaydedilemedi.", ex); }
        }

        private void EditTransaction(TransactionRecord? selected)
        {
            if (selected is null) { MessageBox.Show(this, "Lütfen önce düzenlemek istediğin işlemi seç.", "İşlem seçilmedi", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            if (!EnsureDatabase()) return;
            using var dialog = new TransactionEntryForm(selected.Type, selected);
            StyleDialog(dialog);
            if (dialog.ShowDialog(this) != DialogResult.OK || dialog.NewTransaction is null) return;
            try { repository.Update(dialog.NewTransaction); ReloadTransactions(); }
            catch (Exception ex) { ShowError("İşlem güncellenemedi.", ex); }
        }

        private void DeleteTransaction(TransactionRecord? selected)
        {
            if (selected is null) { MessageBox.Show(this, "Lütfen önce silmek istediğin işlemi seç.", "İşlem seçilmedi", MessageBoxButtons.OK, MessageBoxIcon.Information); return; }
            if (MessageBox.Show(this, $"“{selected.Description}” işlemini silmek istiyor musun?", "İşlemi sil", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            try { repository.Delete(selected.Id); ReloadTransactions(); }
            catch (Exception ex) { ShowError("İşlem silinemedi.", ex); }
        }

        private void ReloadTransactions()
        {
            transactions = repository.GetAll();
            Navigate(activeSection);
        }

        private bool EnsureDatabase()
        {
            if (databaseReady) return true;
            MessageBox.Show(this, "Veritabanı şu anda kullanılamıyor. Uygulamayı yeniden başlatıp tekrar dene.", "Veritabanı kullanılamıyor", MessageBoxButtons.OK, MessageBoxIcon.Error);
            return false;
        }

        private void ShowError(string action, Exception exception)
        {
            System.Diagnostics.Debug.WriteLine(exception);
            string message = exception is SqliteException sqlite
                ? sqlite.SqliteErrorCode == 19
                    ? "Bu bilgi daha önce eklenmiş olabilir. Alanları kontrol edip yeniden dene."
                    : "Veritabanı işlemi tamamlanamadı. Kayıtların korunmuştur; tekrar deneyebilirsin."
                : "Beklenmeyen bir sorun oluştu. Bilgileri kontrol edip tekrar deneyebilirsin.";
            MessageBox.Show(this, $"{action}\n\n{message}", "İşlem tamamlanamadı", MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        private static void StyleDialog(Form dialog)
        {
            dialog.BackColor = Background;
            dialog.ForeColor = TextPrimary;
            ApplyDialogTheme(dialog);
        }

        private static void ApplyDialogTheme(Control parent)
        {
            foreach (Control control in parent.Controls)
            {
                if (control is Label label)
                    label.ForeColor = label.Font.Bold && label.Font.Size >= 15 ? TextPrimary : TextMuted;
                else if (control is TextBox textBox)
                {
                    textBox.BackColor = SurfaceAlt;
                    textBox.ForeColor = TextPrimary;
                }
                else if (control is ComboBox combo)
                {
                    combo.BackColor = SurfaceAlt;
                    combo.ForeColor = TextPrimary;
                    combo.FlatStyle = FlatStyle.Flat;
                }
                else if (control is DateTimePicker datePicker)
                {
                    datePicker.CalendarMonthBackground = SurfaceAlt;
                    datePicker.CalendarForeColor = TextPrimary;
                }
                else if (control is Button button)
                {
                    bool cancel = button.DialogResult == DialogResult.Cancel;
                    button.FlatStyle = FlatStyle.Flat;
                    button.BackColor = cancel ? SurfaceAlt : Emerald;
                    button.ForeColor = cancel ? TextPrimary : Color.FromArgb(5, 38, 29);
                    button.FlatAppearance.BorderSize = 0;
                }
                else if (control is Panel or TableLayoutPanel or FlowLayoutPanel)
                    control.BackColor = Background;

                if (control.HasChildren)
                    ApplyDialogTheme(control);
            }
        }

        private static ComboBox NewMonthCombo()
        {
            var combo = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 138, BackColor = SurfaceAlt, ForeColor = TextPrimary, FlatStyle = FlatStyle.Flat, Margin = new Padding(0, 0, 8, 0) };
            combo.Items.AddRange(Enumerable.Range(1, 12).Select(month => Tr.DateTimeFormat.GetMonthName(month)).ToArray());
            return combo;
        }

        private static NumericUpDown NewYearPicker()
        {
            return new NumericUpDown { Minimum = 2000, Maximum = 2100, Value = Math.Clamp(DateTime.Today.Year, 2000, 2100), Width = 90, BackColor = SurfaceAlt, ForeColor = TextPrimary, BorderStyle = BorderStyle.FixedSingle, Margin = new Padding(0) };
        }

        private static DateTimePicker NewDatePicker()
        {
            return new DateTimePicker { Format = DateTimePickerFormat.Short, Width = 132, CalendarMonthBackground = Surface, CalendarForeColor = TextPrimary, Margin = new Padding(0, 0, 3, 0) };
        }

        private static Label EmptyPageLabel(string title, string body)
        {
            return new Label { Text = $"{title}\n{body}", Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = TextMuted, Font = new Font("Segoe UI", 10F) };
        }

        private static string Money(decimal amount, int decimals = 2) => $"{amount.ToString(decimals == 0 ? "N0" : "N2", Tr)} TL";

        private void OpenBudgetDialog(BudgetRecord? existing, int year, int month, Action refresh)
        {
            if (!EnsureDatabase()) return;
            var categories = transactions.Select(item => item.Category).Append("Market").Append("Konut").Append("Faturalar").Append("Ulaşım").Append("Sağlık").Append("Eğlence").Append("Diğer").Distinct(StringComparer.CurrentCultureIgnoreCase).OrderBy(item => item).ToList();
            using var dialog = new BudgetEntryDialog(existing, categories, year, month);
            if (dialog.ShowDialog(this) != DialogResult.OK || dialog.Budget is null) return;
            try
            {
                if (existing is null) repository.AddBudget(dialog.Budget);
                else repository.UpdateBudget(dialog.Budget);
                refresh();
            }
            catch (Exception ex) { ShowError("Bütçe kaydedilemedi. Aynı kategori ve ay için zaten bir bütçe olabilir.", ex); }
        }

        private sealed class BudgetEntryDialog : Form
        {
            private readonly ComboBox category = new();
            private readonly ComboBox month = new();
            private readonly NumericUpDown year = new();
            private readonly TextBox limit = new();
            private readonly int id;
            public BudgetRecord? Budget { get; private set; }

            public BudgetEntryDialog(BudgetRecord? existing, IEnumerable<string> categories, int defaultYear, int defaultMonth)
            {
                id = existing?.Id ?? 0;
                Text = existing is null ? "Yeni Bütçe" : "Bütçeyi Düzenle";
                StartPosition = FormStartPosition.CenterParent; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
                ClientSize = new Size(470, 330); BackColor = Background; ForeColor = TextPrimary; Font = new Font("Segoe UI", 9.5F);
                var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(24), ColumnCount = 2, RowCount = 6, BackColor = Background };
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 125)); layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 50));
                for (int i = 0; i < 4; i++) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 48));
                layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                layout.Controls.Add(new Label { Text = Text, AutoSize = true, Font = new Font("Segoe UI", 16F, FontStyle.Bold), ForeColor = TextPrimary, Anchor = AnchorStyles.Left }, 0, 0); layout.SetColumnSpan(layout.GetControlFromPosition(0, 0)!, 2);
                StyleInput(category); category.DropDownStyle = ComboBoxStyle.DropDown; category.Items.AddRange(categories.Cast<object>().ToArray()); category.Text = existing?.Category ?? "";
                StyleInput(month); month.DropDownStyle = ComboBoxStyle.DropDownList; month.Items.AddRange(Enumerable.Range(1, 12).Select(i => Tr.DateTimeFormat.GetMonthName(i)).ToArray()); month.SelectedIndex = (existing?.Month ?? defaultMonth) - 1;
                StyleInput(year); year.Minimum = 2000; year.Maximum = 2100; year.Value = Math.Clamp(existing?.Year ?? defaultYear, 2000, 2100);
                StyleInput(limit); limit.PlaceholderText = "Örn. 5000"; limit.Text = existing?.LimitAmount.ToString("G", Tr) ?? "";
                AddDialogRow(layout, "Kategori", category, 1); AddDialogRow(layout, "Ay", month, 2); AddDialogRow(layout, "Yıl", year, 3); AddDialogRow(layout, "Aylık limit (₺)", limit, 4);
                var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, BackColor = Background };
                var save = CreateButton("Kaydet", Emerald, Color.FromArgb(5, 38, 29)); save.Click += Save;
                var cancel = CreateButton("Vazgeç", SurfaceAlt, TextPrimary); cancel.DialogResult = DialogResult.Cancel;
                actions.Controls.Add(save); actions.Controls.Add(cancel); layout.Controls.Add(actions, 0, 5); layout.SetColumnSpan(actions, 2);
                Controls.Add(layout); AcceptButton = save; CancelButton = cancel;
            }

            private void Save(object? sender, EventArgs e)
            {
                string name = category.Text.Trim();
                if (name.Length == 0 || month.SelectedIndex < 0) { MessageBox.Show(this, "Kategori ve ay seçmelisin.", "Bilgi eksik", MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
                if (!decimal.TryParse(limit.Text, NumberStyles.Number, Tr, out decimal amount) || amount <= 0) { MessageBox.Show(this, "Bütçe tutarı sıfırdan büyük olmalı.", "Tutar hatalı", MessageBoxButtons.OK, MessageBoxIcon.Warning); limit.Focus(); return; }
                Budget = new BudgetRecord { Id = id, Category = name, Year = (int)year.Value, Month = month.SelectedIndex + 1, LimitAmount = amount };
                DialogResult = DialogResult.OK; Close();
            }
        }

        private sealed class SavingsGoalEntryDialog : Form
        {
            private readonly TextBox name = new();
            private readonly TextBox target = new();
            private readonly TextBox saved = new();
            private readonly int id;
            public SavingsGoalRecord? Goal { get; private set; }

            public SavingsGoalEntryDialog(SavingsGoalRecord? existing)
            {
                id = existing?.Id ?? 0;
                Text = existing is null ? "Yeni Birikim Hedefi" : "Hedefi Düzenle";
                StartPosition = FormStartPosition.CenterParent; FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = false; MinimizeBox = false; ShowInTaskbar = false;
                ClientSize = new Size(470, 300); BackColor = Background; ForeColor = TextPrimary; Font = new Font("Segoe UI", 9.5F);
                var layout = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(24), ColumnCount = 2, RowCount = 5, BackColor = Background };
                layout.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 160)); layout.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
                layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 52)); for (int i = 0; i < 3; i++) layout.RowStyles.Add(new RowStyle(SizeType.Absolute, 49)); layout.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
                var title = new Label { Text = Text, AutoSize = true, Font = new Font("Segoe UI", 16F, FontStyle.Bold), ForeColor = TextPrimary, Anchor = AnchorStyles.Left };
                layout.Controls.Add(title, 0, 0); layout.SetColumnSpan(title, 2);
                StyleInput(name); name.PlaceholderText = "Örn. Acil durum fonu"; name.Text = existing?.Name ?? "";
                StyleInput(target); target.PlaceholderText = "Örn. 50000"; target.Text = existing?.TargetAmount.ToString("G", Tr) ?? "";
                StyleInput(saved); saved.PlaceholderText = "Örn. 12000"; saved.Text = existing?.SavedAmount.ToString("G", Tr) ?? "0";
                AddDialogRow(layout, "Hedef adı", name, 1); AddDialogRow(layout, "Hedef tutarı (₺)", target, 2); AddDialogRow(layout, "Mevcut birikim (₺)", saved, 3);
                var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, WrapContents = false, BackColor = Background };
                var saveButton = CreateButton("Kaydet", Emerald, Color.FromArgb(5, 38, 29)); saveButton.Click += Save;
                var cancel = CreateButton("Vazgeç", SurfaceAlt, TextPrimary); cancel.DialogResult = DialogResult.Cancel;
                actions.Controls.Add(saveButton); actions.Controls.Add(cancel); layout.Controls.Add(actions, 0, 4); layout.SetColumnSpan(actions, 2);
                Controls.Add(layout); AcceptButton = saveButton; CancelButton = cancel;
            }

            private void Save(object? sender, EventArgs e)
            {
                string title = name.Text.Trim();
                if (title.Length == 0) { MessageBox.Show(this, "Hedef için bir ad yazmalısın.", "Hedef adı gerekli", MessageBoxButtons.OK, MessageBoxIcon.Warning); name.Focus(); return; }
                if (!decimal.TryParse(target.Text, NumberStyles.Number, Tr, out decimal targetValue) || targetValue <= 0) { MessageBox.Show(this, "Hedef tutarı sıfırdan büyük olmalı.", "Tutar hatalı", MessageBoxButtons.OK, MessageBoxIcon.Warning); target.Focus(); return; }
                if (!decimal.TryParse(saved.Text, NumberStyles.Number, Tr, out decimal savedValue) || savedValue < 0) { MessageBox.Show(this, "Mevcut birikim sıfır veya daha büyük olmalı.", "Tutar hatalı", MessageBoxButtons.OK, MessageBoxIcon.Warning); saved.Focus(); return; }
                Goal = new SavingsGoalRecord { Id = id, Name = title, TargetAmount = targetValue, SavedAmount = savedValue };
                DialogResult = DialogResult.OK; Close();
            }
        }

        private static void AddDialogRow(TableLayoutPanel layout, string label, Control input, int row)
        {
            layout.Controls.Add(new Label { Text = label, AutoSize = true, ForeColor = TextMuted, Anchor = AnchorStyles.Left, Margin = new Padding(0) }, 0, row);
            input.Dock = DockStyle.Fill;
            layout.Controls.Add(input, 1, row);
        }

        private static void StyleInput(Control input)
        {
            input.Font = new Font("Segoe UI", 9.5F);
            input.BackColor = SurfaceAlt;
            input.ForeColor = TextPrimary;
            if (input is TextBox text) text.BorderStyle = BorderStyle.FixedSingle;
            if (input is ComboBox combo) combo.FlatStyle = FlatStyle.Flat;
            if (input is NumericUpDown numeric) numeric.BorderStyle = BorderStyle.FixedSingle;
        }
    }

    internal static class PageHeaderExtensions
    {
        public static void AddToHeaderActions(this TableLayoutPanel root, params Control[] actions)
        {
            if (root.Controls.Count == 0 || root.Controls[0] is not TableLayoutPanel header || header.Controls.Count < 2 || header.Controls[1] is not FlowLayoutPanel actionPanel)
                return;
            foreach (Control action in actions)
            {
                action.Margin = new Padding(0, 0, 8, 0);
                actionPanel.Controls.Add(action);
            }
        }
    }
}
