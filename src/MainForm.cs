using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Threading;
using System.Windows.Forms;

namespace RarEritici
{
    internal sealed class MainForm : Form
    {
        readonly TextBox archiveBox = new TextBox { Dock = DockStyle.Fill, ReadOnly = true };
        readonly TextBox targetBox = new TextBox { Dock = DockStyle.Fill };
        readonly Button archiveButton = new Button { Text = "Arşiv seç…", Size = new Size(130, 30), Margin = new Padding(6, 1, 3, 3) };
        readonly Button targetButton = new Button { Text = "Konum seç…", Size = new Size(130, 30), Margin = new Padding(6, 1, 3, 3) };
        readonly Button startButton = new Button { Text = "Aç ve arşivi sil", AutoSize = true, Enabled = false, Padding = new Padding(12, 4, 12, 4) };
        readonly Button cancelButton = new Button { Text = "İptal", AutoSize = true, Enabled = false, Padding = new Padding(12, 4, 12, 4) };
        readonly ProgressBar bar = new ProgressBar { Dock = DockStyle.Fill, Maximum = 1000 };
        readonly Label status = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, TextAlign = ContentAlignment.BottomLeft };
        readonly Label detail = new Label { Dock = DockStyle.Fill, AutoEllipsis = true, ForeColor = SystemColors.GrayText };
        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 200 };
        Engine engine;
        bool closeWhenStopped;

        public MainForm(string initial)
        {
            SuspendLayout();
            Text = "RarEritici";
            AutoScaleDimensions = new SizeF(96, 96);
            AutoScaleMode = AutoScaleMode.Dpi;
            Font = new Font("Segoe UI", 10f);
            ClientSize = new Size(680, 320);
            StartPosition = FormStartPosition.CenterScreen;
            AllowDrop = true;
            status.Text = "Bir .rar ya da .zip dosyasını bu pencereye sürükleyin ya da seçin.";

            var grid = new TableLayoutPanel { Dock = DockStyle.Fill, Padding = new Padding(16), ColumnCount = 2, RowCount = 8 };
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            grid.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
            for (int i = 0; i < 4; i++) grid.RowStyles.Add(new RowStyle(SizeType.AutoSize));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 40));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 28));
            grid.RowStyles.Add(new RowStyle(SizeType.Absolute, 30));
            grid.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
            Label Caption(string t) => new Label { Text = t, AutoSize = true, Margin = new Padding(3, 4, 3, 0) };
            void Wide(Control c, int row) { grid.Controls.Add(c, 0, row); grid.SetColumnSpan(c, 2); }
            grid.Controls.Add(Caption("Arşiv (çok parçalıysa herhangi bir parça)"), 0, 0);
            grid.Controls.Add(archiveBox, 0, 1);
            grid.Controls.Add(archiveButton, 1, 1);
            grid.Controls.Add(Caption("Çıkarılacak klasör"), 0, 2);
            grid.Controls.Add(targetBox, 0, 3);
            grid.Controls.Add(targetButton, 1, 3);
            Wide(status, 4);
            Wide(detail, 5);
            Wide(bar, 6);
            var buttons = new FlowLayoutPanel { Dock = DockStyle.Fill, FlowDirection = FlowDirection.RightToLeft, Margin = new Padding(0, 8, 0, 0) };
            buttons.Controls.Add(startButton);
            buttons.Controls.Add(cancelButton);
            Wide(buttons, 7);
            Controls.Add(grid);
            ResumeLayout(true);
            MinimumSize = Size;

            archiveButton.Click += (s, e) =>
            {
                using (var d = new OpenFileDialog { Filter = "RAR ve ZIP arşivleri|*.rar;*.r??;*.zip;*.z??;*.zip.0??|Tüm dosyalar|*.*" })
                    if (d.ShowDialog(this) == DialogResult.OK) SetArchive(d.FileName);
            };
            targetButton.Click += (s, e) =>
            {
                using (var d = new FolderBrowserDialog { Description = "İçine yeni klasör açılacak konum" })
                    if (d.ShowDialog(this) == DialogResult.OK)
                        targetBox.Text = Path.Combine(d.SelectedPath, archiveBox.Text == "" ? "" : Path.GetFileName(Engine.SuggestDestination(archiveBox.Text)));
            };
            startButton.Click += (s, e) => StartWork();
            cancelButton.Click += (s, e) => TryCancel();
            timer.Tick += (s, e) => ShowProgress();
            DragEnter += (s, e) => e.Effect = engine == null && e.Data.GetDataPresent(DataFormats.FileDrop) ? DragDropEffects.Copy : DragDropEffects.None;
            DragDrop += (s, e) => { if (engine == null) SetArchive(((string[])e.Data.GetData(DataFormats.FileDrop))[0]); };
            FormClosing += (s, e) =>
            {
                if (engine == null) return;
                e.Cancel = true;
                if (TryCancel()) closeWhenStopped = true;
            };
            if (initial != null) SetArchive(initial);
        }

        void SetArchive(string path)
        {
            try
            {
                if (!File.Exists(path)) throw new RarException("Dosya bulunamadı: " + path);
                path = Engine.FirstVolume(Path.GetFullPath(path));
                archiveBox.Text = path;
                targetBox.Text = Engine.SuggestDestination(path);
                startButton.Enabled = true;
                status.Text = "Hazır. Önce arşiv doğrulanır, sonra açılırken silinir.";
                detail.Text = "";
                bar.Value = 0;
            }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        }

        void StartWork()
        {
            if (MessageBox.Show(this,
                    "Bu işlem arşivi KALICI olarak siler (çöp kutusuna gitmez):\n\n" + archiveBox.Text +
                    "\n\nÖnce arşivin tamamı doğrulanır; bozuksa ya da yer yetmiyorsa hiçbir şey silinmez. " +
                    "Çıkarma başladıktan sonra iptal edilirse veya elektrik kesilirse kalan dosyalar kurtarılamaz.\n\nDevam edilsin mi?",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return;
            Engine work;
            try { work = new Engine(archiveBox.Text, targetBox.Text) { AskPassword = AskPassword }; }
            catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); return; }
            engine = work;
            SetBusy(true);
            new Thread(() =>
            {
                Exception error = null;
                Native.SetThreadExecutionState(0x80000001); // Sürerken bilgisayar uyumasın
                try { work.Run(); }
                catch (Exception ex) { error = ex; }
                BeginInvoke((Action)(() => Finish(work, error)));
            }) { Name = "RarEritici" }.Start();
        }

        void SetBusy(bool busy)
        {
            startButton.Enabled = !busy;
            cancelButton.Enabled = busy;
            archiveButton.Enabled = targetButton.Enabled = targetBox.Enabled = !busy;
            timer.Enabled = busy;
        }

        void ShowProgress()
        {
            var e = engine;
            if (e == null) return;
            bar.Value = (int)Math.Min(1000, e.Processed * 1000 / Math.Max(1, e.Total));
            string wait = e.WaitReason;
            if (wait != null)
            {
                status.Text = "Yazılamıyor, bekleniyor. Sorunu giderin (ör. yer açın), kendiliğinden devam eder.";
                detail.Text = wait;
            }
            else if (e.Stage == Stage.Verifying)
            {
                status.Text = "1/2 Doğrulanıyor (henüz hiçbir şey silinmiyor): " + e.CurrentFile;
                detail.Text = Engine.Size(e.Processed) + " / " + Engine.Size(e.Total);
            }
            else if (e.Stage == Stage.Extracting)
            {
                status.Text = "2/2 Açılıyor: " + e.CurrentFile;
                detail.Text = "Yazılan: " + Engine.Size(e.Written) + " / " + Engine.Size(e.UnpackedSize) +
                              "   •   Arşivden silinen: " + Engine.Size(e.Freed) + " / " + Engine.Size(e.Total);
            }
        }

        bool TryCancel()
        {
            if (engine == null) return false;
            if (engine.Destroyed && MessageBox.Show(this,
                    "Arşivin bir kısmı silindi. Şimdi iptal ederseniz henüz çıkarılmamış dosyalar KAYBOLUR.\n\nYine de iptal edilsin mi?",
                    Text, MessageBoxButtons.YesNo, MessageBoxIcon.Stop, MessageBoxDefaultButton.Button2) != DialogResult.Yes) return false;
            if (engine == null) return false; // Soru açıkken iş bitmiş olabilir
            engine.Cancel = true;
            return true;
        }

        void Finish(Engine work, Exception error)
        {
            engine = null;
            SetBusy(false);
            startButton.Enabled = error != null && !work.Destroyed && File.Exists(archiveBox.Text);
            if (error == null)
            {
                bar.Value = bar.Maximum;
                status.Text = "Bitti. " + Engine.Size(work.UnpackedSize) + " çıkarıldı, arşiv silindi.";
                detail.Text = work.Destination;
                if (!closeWhenStopped)
                {
                    if (work.Warnings.Count > 0)
                        MessageBox.Show(this, "Bitti, ancak " + work.Warnings.Count + " not var. Ayrıntılar klasördeki RarEritici-notlar.txt dosyasında.", Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
                    try { Process.Start("explorer.exe", "\"" + work.Destination + "\""); } catch (Exception) { }
                }
            }
            else
            {
                bool cancelled = error is OperationCanceledException;
                bar.Value = 0;
                status.Text = cancelled ? "İptal edildi." : "Tamamlanamadı.";
                detail.Text = work.Destroyed
                    ? "Arşivin bir kısmı silinmişti. Çıkarılan dosyalar: " + work.Destination
                    : "Arşive dokunulmadı.";
                if (!cancelled)
                    MessageBox.Show(this, error.Message + (work.Destroyed ? "\n\n" + detail.Text : ""), Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            }
            if (closeWhenStopped) Close();
        }

        string AskPassword(bool wrong) => (string)Invoke((Func<string>)(() =>
        {
            using (var f = new Form { Text = "Parola", FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false, StartPosition = FormStartPosition.CenterParent })
            {
                f.SuspendLayout();
                f.AutoScaleDimensions = new SizeF(96, 96);
                f.AutoScaleMode = AutoScaleMode.Dpi;
                f.Font = Font;
                f.ClientSize = new Size(380, 130);
                var label = new Label { Text = wrong ? "Parola yanlış, yeniden deneyin:" : "Arşiv parolalı. Parolayı girin:", Location = new Point(16, 14), AutoSize = true };
                var box = new TextBox { UseSystemPasswordChar = true, Location = new Point(16, 42), Width = 348 };
                var ok = new Button { Text = "Tamam", DialogResult = DialogResult.OK, Location = new Point(188, 84), Size = new Size(84, 32) };
                var no = new Button { Text = "Vazgeç", DialogResult = DialogResult.Cancel, Location = new Point(280, 84), Size = new Size(84, 32) };
                f.Controls.AddRange(new Control[] { label, box, ok, no });
                f.AcceptButton = ok;
                f.CancelButton = no;
                f.ResumeLayout(true);
                return f.ShowDialog(this) == DialogResult.OK && box.Text != "" ? box.Text : null;
            }
        }));
    }
}
