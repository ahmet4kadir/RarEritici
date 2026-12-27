using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace RarEritici
{
    /// <summary>Tek pencere, dört ekran: boş → hazır → çalışıyor → sonuç.</summary>
    internal sealed class MainForm : Form
    {
        const int W = 600, H = 460, Pad = 28, Inner = W - 2 * Pad; // 96 DPI'da piksel
        const TextFormatFlags PathText = TextFormatFlags.PathEllipsis | TextFormatFlags.VerticalCenter;

        readonly Panel emptyView, readyView, workView, resultView;
        readonly ToolTip tips = new ToolTip();

        // Boş
        readonly DropZone drop = new DropZone();
        readonly LanguageSwitch emptyLanguage = new LanguageSwitch(), readyLanguage = new LanguageSwitch();

        // Hazır
        readonly TextLabel readyTitle = new TextLabel(Theme.Title, Theme.Text);
        readonly Card fileCard = new Card();
        readonly TextLabel fileName = new TextLabel(Theme.Strong, Theme.Text) { Flags = PathText };
        readonly TextLabel fileInfo = new TextLabel(Theme.Small, Theme.Muted) { Flags = PathText };
        readonly FlatButton archiveButton = new FlatButton("", ButtonKind.Secondary);
        readonly TextBox targetBox = new TextBox { BorderStyle = BorderStyle.None, BackColor = Theme.Surface, ForeColor = Theme.Text };
        readonly FlatButton targetButton = new FlatButton("", ButtonKind.Secondary);
        readonly FlatButton startButton = new FlatButton("", ButtonKind.Primary);

        // Çalışıyor
        readonly Steps steps = new Steps();
        readonly TextLabel workTitle = new TextLabel(Theme.Title, Theme.Text);
        readonly TextLabel workNote = new TextLabel(Theme.Body, Theme.Muted);
        readonly TextLabel percent = new TextLabel(Theme.Huge, Theme.Text) { Flags = TextFormatFlags.Right | TextFormatFlags.VerticalCenter };
        readonly ProgressLine bar = new ProgressLine();
        readonly TextLabel currentFile = new TextLabel(Theme.Small, Theme.Muted) { Flags = PathText };
        readonly TextLabel leftCaption = new TextLabel(Theme.Small, Theme.Muted), leftValue = new TextLabel(Theme.Strong, Theme.Text);
        readonly TextLabel rightCaption = new TextLabel(Theme.Small, Theme.Muted), rightValue = new TextLabel(Theme.Strong, Theme.Text);
        readonly TextLabel speedCaption = new TextLabel(Theme.Small, Theme.Muted), speedValue = new TextLabel(Theme.Strong, Theme.Text);
        readonly TextLabel timeCaption = new TextLabel(Theme.Small, Theme.Muted), timeValue = new TextLabel(Theme.Strong, Theme.Text);
        readonly Card speedCard, timeCard;
        readonly Card waitCard = new Card { Line = Theme.Warning, Visible = false };
        readonly TextLabel waitReason = new TextLabel(Theme.Small, Theme.Muted);
        readonly FlatButton cancelButton = new FlatButton("", ButtonKind.Secondary);
        readonly FlatButton pauseButton = new FlatButton("", ButtonKind.Secondary);
        readonly FlatButton finishButton = new FlatButton("", ButtonKind.Secondary) { Visible = false };

        // Sonuç
        readonly IconCircle resultIcon = new IconCircle();
        readonly TextLabel resultTitle = new TextLabel(Theme.Title, Theme.Text) { Flags = Theme.Centered };
        readonly TextLabel resultText = new TextLabel(Theme.Body, Theme.Muted)
        {
            Flags = TextFormatFlags.HorizontalCenter | TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.EndEllipsis
        };
        readonly TextLabel resultPath = new TextLabel(Theme.Small, Theme.Muted) { Flags = Theme.Centered | TextFormatFlags.PathEllipsis };
        readonly FlatButton openButton = new FlatButton("", ButtonKind.Primary);
        readonly FlatButton retryButton = new FlatButton("", ButtonKind.Primary);
        readonly FlatButton newButton = new FlatButton("", ButtonKind.Secondary);

        readonly System.Windows.Forms.Timer timer = new System.Windows.Forms.Timer { Interval = 50 };
        readonly List<Action> texts = new List<Action>();
        readonly NotifyIcon tray = new NotifyIcon();   // Yalnızca pencere gizliyken görünür
        bool trayExplained;
        string archive;
        readonly Pace speed = new Pace(), progress = new Pace(); // Hız okunan/yazılan veriden, süre arşivdeki konumdan
        readonly Stopwatch clock = new Stopwatch();
        double nextSample, nextText;
        Stage pacedStage;
        Engine engine;
        ResumeState resume;                         // Hazır ekrandaki arşiv yarım bırakıldıysa kaydı
        bool closeWhenStopped;

        public MainForm(string initial)
        {
            SuspendLayout();
            AutoScaleMode = AutoScaleMode.None; // Ölçüler Theme.S ile ölçeklenir
            Text = "RarEritici";
            Font = Theme.Body;
            BackColor = Theme.Page;
            ForeColor = Theme.Text;
            ClientSize = new Size(Theme.S(W), Theme.S(H));
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            AllowDrop = true;
            try { Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath); } catch (Exception) { }

            emptyView = View();
            Put(emptyView, drop, Pad, Pad, Inner, 356);
            Put(emptyView, Say(new TextLabel(Theme.Small, Theme.Muted), "Önce arşivin tamamı doğrulanır; sorun varsa hiçbir şey silinmez.",
                "The archive is checked first; on any problem nothing is deleted."), Pad, 399, Inner - 146, 32);
            Put(emptyView, emptyLanguage, W - Pad - 136, 400, 136, 30);

            readyView = View();
            Put(readyView, readyTitle, Pad, 24, Inner - 146, 34);
            Put(readyView, readyLanguage, W - Pad - 136, 26, 136, 30);
            Put(readyView, fileCard, Pad, 74, Inner, 76);
            Put(fileCard, new IconCircle(), 16, 16, 44, 44);
            Put(fileCard, fileName, 74, 16, Inner - 200, 24);
            Put(fileCard, fileInfo, 74, 40, Inner - 200, 20);
            Put(fileCard, archiveButton, Inner - 112, 20, 96, 36);
            Put(readyView, Say(new TextLabel(Theme.Strong, Theme.Text), "Çıkarılacak klasör", "Extract to"), Pad, 170, Inner, 22);
            var targetCard = new Card();
            Put(readyView, targetCard, Pad, 198, Inner - 126, 40);
            Put(targetCard, targetBox, 12, 0, Inner - 150, 20);
            targetBox.Top = (targetCard.Height - targetBox.Height) / 2;
            targetCard.Click += (s, e) => targetBox.Focus();
            Put(readyView, targetButton, W - Pad - 116, 198, 116, 40);
            var warning = new Card();
            var warningIcon = new IconCircle();
            warningIcon.Set(Glyph.Warning, Theme.Warning);
            Put(readyView, warning, Pad, 262, Inner, 92);
            Put(warning, warningIcon, 16, 24, 44, 44);
            Put(warning, Say(new TextLabel(Theme.Strong, Theme.Text), "Arşiv kalıcı olarak silinir", "The archive is permanently deleted"), 74, 12, Inner - 90, 24);
            Put(warning, Say(new TextLabel(Theme.Small, Theme.Muted) { Flags = TextFormatFlags.WordBreak },
                "Önce tamamı doğrulanır; sorun varsa hiçbir şey silinmez. Açma başladıktan sonra iptal edilirse kalan dosyalar kurtarılamaz.",
                "It is checked first; on any problem nothing is deleted. If you cancel once extraction has started, the remaining files are lost."),
                74, 38, Inner - 90, 44);
            Put(readyView, startButton, W - Pad - 206, H - Pad - 42, 206, 42);

            workView = View();
            Put(workView, steps, Pad, 28, Inner, 28);
            Put(workView, workTitle, Pad, 84, Inner - 130, 34);
            Put(workView, workNote, Pad, 118, Inner - 130, 24);
            Put(workView, percent, W - Pad - 126, 88, 126, 48);
            Put(workView, bar, Pad, 156, Inner, 12);
            Put(workView, currentFile, Pad, 176, Inner, 22);
            const int half = (Inner - 14) / 2;
            Card Stat(int x, int y, TextLabel caption, TextLabel value)
            {
                var c = new Card();
                Put(workView, c, x, y, half, 70);
                Put(c, caption, 16, 12, half - 32, 20);
                Put(c, value, 16, 34, half - 32, 24);
                return c;
            }
            Stat(Pad, 214, leftCaption, leftValue);
            Stat(Pad + half + 14, 214, rightCaption, rightValue);
            speedCard = Stat(Pad, 298, speedCaption, speedValue);
            timeCard = Stat(Pad + half + 14, 298, timeCaption, timeValue);
            Put(workView, waitCard, Pad, 298, Inner, 70); // Beklerken hız ve süre kutularının yerini alır
            Put(waitCard, Say(new TextLabel(Theme.Strong, Theme.Warning), "Yazılamıyor, bekleniyor. Sorunu giderince kendiliğinden sürer.",
                "Can't write, waiting. It resumes once the problem is fixed."), 16, 12, Inner - 32, 24);
            Put(waitCard, waitReason, 16, 38, Inner - 32, 22);
            Put(workView, finishButton, Pad, H - Pad - 42, 236, 42);
            Put(workView, pauseButton, W - Pad - 272, H - Pad - 42, 130, 42);
            Put(workView, cancelButton, W - Pad - 130, H - Pad - 42, 130, 42);

            resultView = View();
            Put(resultView, resultIcon, (W - 76) / 2, 54, 76, 76);
            Put(resultView, resultTitle, Pad, 148, Inner, 36);
            Put(resultView, resultText, Pad + 20, 192, Inner - 40, 122);
            Put(resultView, resultPath, Pad, 322, Inner, 24);
            Put(resultView, openButton, W / 2 + 6, H - Pad - 52, 150, 42);
            Put(resultView, retryButton, W / 2 + 6, H - Pad - 52, 150, 42);
            Put(resultView, newButton, W / 2 - 156, H - Pad - 52, 150, 42);

            Say(drop, "Arşivi buraya sürükleyin ya da seçin", "Drop an archive here or choose one");
            Say(archiveButton, "Değiştir…", "Change…");
            Say(targetButton, "Konum seç…", "Browse…");
            Say(rightCaption, "Arşivden silinen", "Deleted from archive");
            Say(speedCaption, "Hız", "Speed");
            Say(openButton, "Klasörü aç", "Open folder");
            Say(retryButton, "Yeniden dene", "Try again");
            Say(newButton, "Başka arşiv aç", "Open another");
            emptyLanguage.Changed += ApplyLanguage;
            readyLanguage.Changed += ApplyLanguage;
            ApplyLanguage();

            Show(emptyView);
            ResumeLayout(true);

            tray.Icon = Icon;
            var menu = new ContextMenuStrip();
            var openItem = menu.Items.Add("", null, (s, e) => LeaveTray());
            var pauseItem = menu.Items.Add("", null, (s, e) => TogglePause());
            var exitItem = menu.Items.Add("", null, (s, e) => Close());
            menu.Opening += (s, e) =>
            {
                openItem.Text = Lang.T("Göster", "Show");
                pauseItem.Text = engine != null && engine.Pause ? Lang.T("Devam et", "Resume") : Lang.T("Duraklat", "Pause");
                pauseItem.Visible = engine != null && !engine.Cancel;
                exitItem.Text = Lang.T("Çıkış", "Exit");
            };
            tray.ContextMenuStrip = menu;
            tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) LeaveTray(); };
            tray.BalloonTipClicked += (s, e) => LeaveTray();
            FormClosed += (s, e) => tray.Dispose();

            drop.Click += (s, e) => PickArchive();
            archiveButton.Click += (s, e) => PickArchive();
            newButton.Click += (s, e) => { Show(emptyView); drop.Focus(); };
            retryButton.Click += (s, e) =>
            {
                if (resume != null) { SetArchive(archive); return; } // Kayıt bu arada kullanılmış olabilir
                Show(readyView);
                startButton.Focus();
            };
            openButton.Click += (s, e) => OpenFolder(resultPath.Text);
            targetButton.Click += (s, e) =>
            {
                using (var d = new FolderBrowserDialog { Description = Lang.T("İçine yeni klasör açılacak konum", "Where to create the new folder") })
                    if (d.ShowDialog(this) == DialogResult.OK)
                        targetBox.Text = Path.Combine(d.SelectedPath, Path.GetFileName(Engine.SuggestDestination(archive)));
            };
            targetBox.TextChanged += (s, e) => startButton.Enabled = targetBox.Text.Trim() != "";
            startButton.Click += (s, e) => StartWork();
            cancelButton.Click += (s, e) => TryCancel();
            pauseButton.Click += (s, e) => TogglePause();
            finishButton.Click += (s, e) =>
            {
                if (engine == null) return;
                engine.StopAfterFile = !engine.StopAfterFile;
                if (engine.StopAfterFile) engine.Pause = false; // Dosyanın bitmesi için sürmeli
                ShowProgress();
            };
            timer.Tick += (s, e) => ShowProgress();
            DragEnter += (s, e) =>
            {
                bool ok = engine == null && e.Data.GetDataPresent(DataFormats.FileDrop);
                e.Effect = ok ? DragDropEffects.Copy : DragDropEffects.None;
                Highlight(ok);
            };
            DragLeave += (s, e) => Highlight(false);
            DragDrop += (s, e) =>
            {
                Highlight(false);
                if (engine != null || !(e.Data.GetData(DataFormats.FileDrop) is string[] files) || files.Length == 0) return;
                BeginInvoke((Action)(() => { Activate(); SetArchive(files[0]); })); // Uyarı çıkarsa Gezgin beklemesin
            };
            FormClosing += (s, e) =>
            {
                if (engine == null) return;
                e.Cancel = true;
                if (TryCancel()) closeWhenStopped = true;
            };
            Shown += (s, e) =>
            {
                if (initial != null) { SetArchive(initial); return; }
                var left = ResumeState.Latest();
                if (left != null) SetArchive(left.Archive);
            };
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.TitleBar(this); }

        /// <summary>Simge durumuna küçült düğmesi pencereyi görev çubuğu yerine bildirim alanına gönderir.</summary>
        protected override void WndProc(ref Message m)
        {
            const int SysCommand = 0x112, Minimize = 0xF020;
            if (m.Msg == SysCommand && ((int)m.WParam.ToInt64() & 0xFFF0) == Minimize) EnterTray();
            else base.WndProc(ref m);
        }

        void EnterTray()
        {
            TrayText(engine == null ? "" : workTitle.Text);
            tray.Visible = true;
            Visible = false;
            timer.Interval = 500; // Görünmeyen pencere boşuna çizilmesin
            if (trayExplained) return;
            trayExplained = true;
            Notify(Lang.T("Burada çalışmayı sürdürüyor. Açmak için simgeye tıklayın.", "Still running here. Click the icon to open it."), ToolTipIcon.Info);
        }

        void LeaveTray()
        {
            if (!tray.Visible) return;
            timer.Interval = 50;
            Visible = true;
            tray.Visible = false;
            Activate();
        }

        void TrayText(string state) => tray.Text = state == "" ? "RarEritici" : "RarEritici: " + state; // En çok 63 karakter

        void Notify(string text, ToolTipIcon icon) => tray.ShowBalloonTip(5000, "RarEritici", text, icon);

        void TogglePause()
        {
            if (engine == null || engine.Cancel) return;
            engine.Pause = !engine.Pause;
            ShowProgress();
        }

        /// <summary>Metni iki dilde kaydeder; ApplyLanguage geçerli dili yazar.</summary>
        Control Say(Control c, string turkish, string english)
        {
            texts.Add(() => c.Text = Lang.T(turkish, english));
            return c;
        }

        void ApplyLanguage()
        {
            foreach (var apply in texts) apply();
            archiveButton.AccessibleName = Lang.T("Başka arşiv seç", "Choose another archive");
            targetBox.AccessibleName = Lang.T("Çıkarılacak klasör", "Extract to");
            readyTitle.Text = resume != null ? Lang.T("Kaldığı yerden sürmeye hazır", "Ready to continue") : Lang.T("Açmaya hazır", "Ready to extract");
            startButton.Text = resume != null ? Lang.T("Kaldığı yerden sürdür", "Continue") : Lang.T("Aç ve arşivi sil", "Extract and delete archive");
            bar.AccessibleName = Lang.T("İlerleme", "Progress");
            emptyLanguage.Sync();
            readyLanguage.Sync();
            drop.Invalidate();
            if (archive != null) ShowFileInfo();
        }

        void ShowFileInfo()
        {
            if (resume != null)
            {
                fileInfo.Text = Lang.T("Kalan: ", "Left: ") + Engine.Size(resume.Left) + "  •  " + Path.GetDirectoryName(archive);
                return;
            }
            bool parts = Regex.IsMatch(archive, @"(\.part\d+\.[^.\\]+|\.zip\.\d{3,}|\.z01)$", RegexOptions.IgnoreCase) || File.Exists(Path.ChangeExtension(archive, ".r00"));
            string size = parts ? Lang.T("Çok parçalı arşiv", "Multi-part archive") : File.Exists(archive) ? Engine.Size(new FileInfo(archive).Length) : "?";
            fileInfo.Text = size + "  •  " + Path.GetDirectoryName(archive);
        }

        Panel View()
        {
            var p = new Panel { Dock = DockStyle.Fill, Visible = false };
            Controls.Add(p);
            return p;
        }

        static void Put(Control parent, Control c, int x, int y, int w, int h)
        {
            c.Bounds = new Rectangle(Theme.S(x), Theme.S(y), Theme.S(w), Theme.S(h));
            parent.Controls.Add(c);
        }

        void Show(Panel view)
        {
            view.Visible = true;
            foreach (var v in new[] { emptyView, readyView, workView, resultView }) if (v != view) v.Visible = false;
        }

        void Highlight(bool on) { drop.Hot = on; fileCard.Hot = on; }

        void PickArchive()
        {
            using (var d = new OpenFileDialog { Filter = Lang.T("RAR ve ZIP arşivleri", "RAR and ZIP archives") + "|*.rar;*.r??;*.zip;*.z??;*.zip.0??|" + Lang.T("Tüm dosyalar", "All files") + "|*.*" })
                if (d.ShowDialog(this) == DialogResult.OK) SetArchive(d.FileName);
        }

        void SetArchive(string path)
        {
            if (engine != null) return;
            try
            {
                if (!File.Exists(path)) throw new RarException(Lang.T("Dosya bulunamadı: ", "File not found: ") + path);
                path = Path.GetFullPath(path);
                var left = ResumeState.Find(path);
                path = left != null ? left.Archive : Engine.FirstVolume(path);
                string target = left != null ? left.Destination : Engine.SuggestDestination(path);
                resume = left;
                targetBox.ReadOnly = left != null;
                targetButton.Enabled = left == null;
                fileName.Text = Path.GetFileName(path);
                tips.SetToolTip(fileName, path);
                tips.SetToolTip(fileInfo, path);
                archive = path;
                ApplyLanguage();
                targetBox.Text = target;
                Show(readyView);
                startButton.Focus();
            }
            catch (Exception ex) { Dialog.Tell(this, Lang.T("Arşiv açılamadı", "Couldn't open the archive"), ex.Message); }
        }

        void StartWork()
        {
            // Sürdürülen işte silme zaten onaylanmıştı
            if (resume == null && !Dialog.Confirm(this, Lang.T("Arşiv silinsin mi?", "Delete the archive?"),
                    Path.GetFileName(archive) + Lang.T(
                        " açılırken kalıcı olarak silinir, çöp kutusuna gitmez.\n\n" +
                        "Önce arşivin tamamı doğrulanır; bozuksa ya da yer yetmiyorsa hiçbir şey silinmez. " +
                        "Çıkarma başladıktan sonra iptal edilirse veya elektrik kesilirse kalan dosyalar kurtarılamaz.",
                        " is permanently deleted while it is extracted; it does not go to the Recycle Bin.\n\n" +
                        "The whole archive is checked first. If it is corrupt or there is not enough space, nothing is deleted. " +
                        "If you cancel or lose power after extraction has started, the remaining files can't be recovered."),
                    startButton.Text, Lang.T("Vazgeç", "Cancel"))) return;
            Engine work;
            try
            {
                work = resume != null ? new Engine(resume) : new Engine(archive, targetBox.Text);
                work.AskPassword = AskPassword;
            }
            catch (Exception ex) { Dialog.Tell(this, Lang.T("Başlatılamadı", "Couldn't start"), ex.Message); return; }
            engine = work;
            cancelButton.Enabled = pauseButton.Enabled = true;
            cancelButton.Text = Lang.T("İptal", "Cancel");
            bar.Advance(0, Theme.Accent);
            pacedStage = Stage.Idle;
            clock.Restart();
            ShowProgress();
            Show(workView);
            timer.Start();
            new Thread(() =>
            {
                Exception error = null;
                Native.SetThreadExecutionState(0x80000001); // Sürerken bilgisayar uyumasın
                try { work.Run(); }
                catch (Exception ex) { error = ex; }
                BeginInvoke((Action)(() => Finish(work, error)));
            }) { Name = "RarEritici" }.Start();
        }

        void ShowProgress()
        {
            var e = engine;
            if (e == null) return;
            bool extracting = e.Stage == Stage.Extracting || e.Stage == Stage.Done;
            bool pause = e.Pause, finishing = e.StopAfterFile;
            finishButton.Visible = e.CanStop && !e.Cancel;
            finishButton.Text = finishing ? Lang.T("Kapatmaktan vazgeç", "Don't close") : Lang.T("Bu dosyayı bitir ve kapat", "Finish this file and close");
            string wait = pause ? null : e.WaitReason;
            double part = Math.Min(1, e.Processed / (double)Math.Max(1, e.Total));
            steps.Current = extracting ? 1 : 0;
            pauseButton.Text = pause ? Lang.T("Devam et", "Resume") : Lang.T("Duraklat", "Pause");
            workTitle.Text = pause ? (e.Paused ? Lang.T("Duraklatıldı", "Paused") : Lang.T("Duraklatılıyor…", "Pausing…"))
                : extracting ? Lang.T("Dosyalar açılıyor", "Extracting files") : Lang.T("Arşiv doğrulanıyor", "Checking the archive");
            workNote.Text = pause && extracting
                ? Lang.T("Kaldığı yerden sürebilmesi için programı kapatmayın.", "Keep the program open so it can pick up where it left off.")
                : finishing ? Lang.T("Bu dosya bitince kapanır; sonra kaldığı yerden sürer.", "Closes after this file; you can continue later.")
                : extracting
                ? Lang.T("Arşiv açıldıkça siliniyor. Lütfen kapatmayın.", "The archive is being deleted as it goes. Please don't close.")
                : Lang.T("Henüz hiçbir şey silinmiyor.", "Nothing is being deleted yet.");
            percent.Text = ProgressLine.Percent(part);
            bar.Advance(part, pause ? Theme.Muted : wait == null ? Theme.Accent : Theme.Warning);
            currentFile.Text = e.CurrentFile;
            leftCaption.Text = extracting ? Lang.T("Yazılan", "Written") : Lang.T("Okunan", "Read");
            leftValue.Text = extracting ? Engine.Size(e.Written) + " / " + Engine.Size(e.UnpackedSize) : Engine.Size(e.Processed) + " / " + Engine.Size(e.Total);
            rightValue.Text = Engine.Size(e.Freed) + " / " + Engine.Size(e.Total);
            if (wait != null) waitReason.Text = wait;
            waitCard.Visible = wait != null;
            speedCard.Visible = timeCard.Visible = wait == null;
            ShowPace(e, extracting, pause || wait != null);
            if (tray.Visible) TrayText(workTitle.Text + " " + percent.Text);
            string problem = e.StopProblem;
            if (problem == null) return;
            e.StopProblem = null;
            LeaveTray();
            Dialog.Tell(this, Lang.T("Bırakılamadı, açma sürüyor", "Couldn't stop, still extracting"), problem);
        }

        void ShowPace(Engine e, bool extracting, bool waiting)
        {
            double now = clock.Elapsed.TotalSeconds;
            var stage = extracting ? Stage.Extracting : Stage.Verifying;
            if (waiting || stage != pacedStage)
            {
                pacedStage = waiting ? Stage.Idle : stage; // Bekleme bitince ölçüm baştan başlar
                speed.Reset();
                progress.Reset();
                nextSample = nextText = 0;
                timeCaption.Text = extracting ? Lang.T("Tahmini kalan süre", "Estimated time left") : Lang.T("Doğrulama için tahmini süre", "Estimated time to verify");
                speedValue.Text = timeValue.Text = waiting ? "—" : Lang.T("Hesaplanıyor…", "Calculating…");
                if (waiting) return;
            }
            if (now < nextSample) return;
            nextSample = now + 0.25;
            speed.Add(now, extracting ? e.Written : e.Processed);
            progress.Add(now, e.Processed);
            if (now < nextText || speed.Rate == null) return;
            nextText = now + 1; // Saniyede bir yenilenir, okunabilsin
            speedValue.Text = Engine.Size((long)speed.Rate.Value) + Lang.T("/sn", "/s");
            double? left = progress.SecondsTo(e.Total);
            timeValue.Text = left == null ? Lang.T("Hesaplanıyor…", "Calculating…") : Pace.Describe(left.Value);
        }

        bool TryCancel()
        {
            if (engine == null) return false;
            if (engine.Destroyed) LeaveTray(); // Soru görünür olsun
            string hint = engine.CanStop ? Lang.T("\n\nKayıpsız kapatmak için \"Bu dosyayı bitir ve kapat\" düğmesini kullanın.",
                "\n\nTo close without losing anything, use \"Finish this file and close\".") : "";
            if (engine.Destroyed && !Dialog.Confirm(this, Lang.T("Kalan dosyalar kaybolur", "Remaining files will be lost"),
                    Lang.T("Arşivin bir kısmı silindi. Şimdi iptal ederseniz henüz çıkarılmamış dosyalar kurtarılamaz.",
                        "Part of the archive has been deleted. If you cancel now, files not yet extracted can't be recovered.") + hint,
                    Lang.T("Yine de iptal et", "Cancel anyway"), Lang.T("Devam etsin", "Keep going"))) return false;
            if (engine == null) return false; // Soru açıkken iş bitmiş olabilir
            engine.Cancel = true;
            cancelButton.Enabled = pauseButton.Enabled = false;
            cancelButton.Text = Lang.T("Durduruluyor…", "Stopping…");
            return true;
        }

        void Finish(Engine work, Exception error)
        {
            engine = null;
            timer.Stop();
            bool cancelled = error is OperationCanceledException;
            if ((error == null && (work.Stopped || work.StopAfterFile)) || (closeWhenStopped && (error == null || cancelled))) { Close(); return; }
            closeWhenStopped = false; // Hata varsa pencere kapanmaz, kullanıcı görsün
            bool folder = error == null || work.Destroyed, retry = !folder && File.Exists(archive);
            if (error == null)
            {
                resultIcon.Set(Glyph.Check, Theme.Success);
                resultTitle.Text = Lang.T("Bitti", "Done");
                resultText.Text = Engine.Size(work.UnpackedSize) + Lang.T(" çıkarıldı, arşiv silindi.", " extracted, archive deleted.") +
                    (work.Warnings.Count > 0 ? "\n\n" + work.Warnings.Count +
                        Lang.T(" not var. Ayrıntılar klasörde: ", " note(s). Details in the folder: ") + Engine.NotesFile : "");
            }
            else
            {
                resultIcon.Set(cancelled ? Glyph.Cross : Glyph.Warning, cancelled && !work.Destroyed ? Theme.Muted : Theme.Danger);
                resultTitle.Text = cancelled ? Lang.T("İptal edildi", "Cancelled") : Lang.T("Tamamlanamadı", "Couldn't finish");
                string state = work.Destroyed
                    ? Lang.T("Arşivin bir kısmı silinmişti. Çıkarılan dosyalar aşağıdaki klasörde.", "Part of the archive was already deleted. The extracted files are in the folder below.")
                    : Lang.T("Arşive dokunulmadı.", "The archive was not touched.");
                resultText.Text = cancelled ? state : error.Message.Contains(state) ? error.Message : error.Message + "\n\n" + state;
            }
            resultPath.Text = folder ? work.Destination : "";
            // Kutu metne göre kısalır; yoksa hemen altındaki klasör yolunu örter
            var room = new Size(resultText.Width, Theme.S(122));
            resultText.Height = Math.Min(room.Height, TextRenderer.MeasureText(resultText.Text, resultText.Font, room, resultText.Flags | TextFormatFlags.NoPadding).Height);
            resultPath.Top = resultText.Bottom + Theme.S(8);
            tips.SetToolTip(resultPath, resultPath.Text);
            tips.SetToolTip(resultText, error == null ? "" : resultText.Text);
            openButton.Visible = folder;
            retryButton.Visible = retry;
            newButton.Left = Theme.S(folder || retry ? W / 2 - 156 : (W - 150) / 2);
            Show(resultView);
            (folder ? openButton : retry ? retryButton : newButton).Focus();
            if (tray.Visible)
            {
                // Oyun ya da film oynarken klasör öne çıkmasın, bildirim yeter
                TrayText(resultTitle.Text);
                Notify(resultTitle.Text + ": " + Path.GetFileName(work.Destination), error == null ? ToolTipIcon.Info : ToolTipIcon.Warning);
            }
            else if (error == null) OpenFolder(work.Destination);
        }

        static void OpenFolder(string path)
        {
            try { Process.Start("explorer.exe", "\"" + path + "\""); } catch (Exception) { }
        }

        string AskPassword(bool wrong) => (string)Invoke((Func<string>)(() => { LeaveTray(); return Dialog.Password(this, wrong); }));
    }
}
