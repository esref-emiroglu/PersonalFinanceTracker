using System.Globalization;

namespace PersonalFinanceTracker
{
    internal sealed class TransactionRecord
    {
        public int Id { get; set; }
        public DateTime Date { get; set; }
        public string Type { get; set; } = "";
        public string Description { get; set; } = "";
        public string Category { get; set; } = "";
        public decimal Amount { get; set; }
    }

    internal sealed class TransactionEntryForm : Form
    {
        private static readonly CultureInfo TurkishCulture = CultureInfo.GetCultureInfo("tr-TR");
        private readonly ComboBox typeBox = new();
        private readonly TextBox descriptionBox = new();
        private readonly TextBox amountBox = new();
        private readonly ComboBox categoryBox = new();
        private readonly DateTimePicker datePicker = new();
        private readonly int editingId;

        public TransactionRecord? NewTransaction { get; private set; }

        public TransactionEntryForm(string initialType, TransactionRecord? existingTransaction = null)
        {
            bool isEditing = existingTransaction is not null;
            editingId = existingTransaction?.Id ?? 0;
            Text = isEditing ? "İşlemi Düzenle" : "Yeni İşlem Ekle";
            StartPosition = FormStartPosition.CenterParent;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = false;
            MinimizeBox = false;
            ShowInTaskbar = false;
            ClientSize = new Size(440, 430);
            BackColor = Color.FromArgb(246, 248, 251);
            Font = new Font("Segoe UI", 10F);

            var title = new Label
            {
                Text = isEditing ? "İşlem bilgilerini düzenle" : "İşlem bilgileri", AutoSize = true, Font = new Font("Segoe UI", 17F, FontStyle.Bold),
                ForeColor = Color.FromArgb(30, 41, 59), Location = new Point(28, 22)
            };
            Controls.Add(title);

            typeBox.DropDownStyle = ComboBoxStyle.DropDownList;
            typeBox.Items.AddRange(new object[] { "Gelir", "Gider" });
            typeBox.SelectedItem = existingTransaction?.Type ?? initialType;
            descriptionBox.PlaceholderText = "Örn. Aylık maaş";
            amountBox.PlaceholderText = "Örn. 1250,50";
            if (existingTransaction is not null)
            {
                descriptionBox.Text = existingTransaction.Description;
                amountBox.Text = existingTransaction.Amount.ToString("G", TurkishCulture);
            }
            categoryBox.DropDownStyle = ComboBoxStyle.DropDown;
            categoryBox.Items.AddRange(new object[] { "Maaş", "Yemek", "Ulaşım", "Fatura", "Alışveriş", "Konut", "Sağlık", "Eğlence", "Diğer" });
            categoryBox.Text = existingTransaction?.Category ?? "Diğer";
            datePicker.Format = DateTimePickerFormat.Short;
            if (existingTransaction is not null)
                datePicker.Value = existingTransaction.Date;

            AddField("İşlem türü", typeBox, 78);
            AddField("Açıklama", descriptionBox, 137);
            AddField("Tutar (₺)", amountBox, 196);
            AddField("Kategori", categoryBox, 255);
            AddField("Tarih", datePicker, 314);

            var cancelButton = new Button
            {
                Text = "Vazgeç", DialogResult = DialogResult.Cancel, Size = new Size(100, 40),
                Location = new Point(140, 370), FlatStyle = FlatStyle.Flat, BackColor = Color.White,
                ForeColor = Color.FromArgb(71, 85, 105), Cursor = Cursors.Hand
            };
            var saveButton = new Button
            {
                Text = isEditing ? "Değişiklikleri Kaydet" : "Kaydet", Size = new Size(180, 40), Location = new Point(250, 370),
                FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(83, 105, 210), ForeColor = Color.White,
                Font = new Font("Segoe UI", 9.5F, FontStyle.Bold), Cursor = Cursors.Hand
            };
            saveButton.Click += SaveTransaction;
            Controls.Add(cancelButton);
            Controls.Add(saveButton);
            AcceptButton = saveButton;
            CancelButton = cancelButton;
        }

        private void AddField(string caption, Control input, int top)
        {
            Controls.Add(new Label
            {
                Text = caption, AutoSize = true, Location = new Point(30, top + 5),
                ForeColor = Color.FromArgb(71, 85, 105)
            });
            input.Location = new Point(165, top);
            input.Size = new Size(245, 32);
            input.Font = new Font("Segoe UI", 10F);
            if (input is TextBox textBox)
            {
                textBox.BorderStyle = BorderStyle.FixedSingle;
            }
            Controls.Add(input);
        }

        private void SaveTransaction(object? sender, EventArgs e)
        {
            string description = descriptionBox.Text.Trim();
            if (description.Length == 0)
            {
                MessageBox.Show(this, "Lütfen işlem için kısa bir açıklama yazın.", "Açıklama gerekli",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                descriptionBox.Focus();
                return;
            }

            string category = categoryBox.Text.Trim();
            if (category.Length == 0)
            {
                MessageBox.Show(this, "Lütfen bir kategori seçin veya kategori adı yazın.", "Kategori gerekli",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                categoryBox.Focus();
                return;
            }

            if (!decimal.TryParse(amountBox.Text, NumberStyles.Number, TurkishCulture, out decimal amount) || amount <= 0)
            {
                MessageBox.Show(this, "Lütfen sıfırdan büyük geçerli bir tutar girin. Örnek: 1250,50", "Tutar hatalı",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
                amountBox.Focus();
                amountBox.SelectAll();
                return;
            }

            NewTransaction = new TransactionRecord
            {
                Id = editingId,
                Type = typeBox.SelectedItem?.ToString() ?? "Gelir",
                Description = description,
                Amount = amount,
                Category = category,
                Date = datePicker.Value.Date
            };
            DialogResult = DialogResult.OK;
            Close();
        }
    }
}
