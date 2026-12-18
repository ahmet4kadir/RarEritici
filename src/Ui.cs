using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

namespace RarEritici
{
    /// <summary>Renkler, yazı tipleri ve ölçek. Windows'un açık/koyu tercihini izler.</summary>
    internal static class Theme
    {
        public static Color Page, Surface, Border, Text, Muted, Accent, AccentHover, OnAccent, Track, Danger, DangerHover, Success, Warning;
        public static Font Body, Strong, Small, Title, Huge, Icon, IconLarge;
        public static bool Dark { get; private set; }
        static float scale = 1;

        public static int S(int pixels) => (int)Math.Round(pixels * scale);

        public static void Load(bool? dark = null)
        {
            using (var g = Graphics.FromHwnd(IntPtr.Zero)) scale = g.DpiX / 96f;
            if (Body == null)
            {
                Body = new Font("Segoe UI", 10f);
                Strong = new Font("Segoe UI Semibold", 10f);
                Small = new Font("Segoe UI", 9f);
                Title = new Font("Segoe UI Semibold", 16f);
                Huge = new Font("Segoe UI Semibold", 24f);
                Icon = new Font("Segoe MDL2 Assets", 14f);
                IconLarge = new Font("Segoe MDL2 Assets", 24f);
            }
            if (SystemInformation.HighContrast)
            {
                Dark = false;
                Page = Surface = Track = SystemColors.Window;
                Border = Text = Muted = Success = Warning = SystemColors.WindowText;
                Accent = AccentHover = Danger = DangerHover = SystemColors.Highlight;
                OnAccent = SystemColors.HighlightText;
                return;
            }
            Dark = dark ?? SystemPrefersDark();
            Color C(int light, int night) => Color.FromArgb(unchecked((int)0xFF000000) | (Dark ? night : light));
            Page = C(0xF6F7F9, 0x1B1C20);
            Surface = C(0xFFFFFF, 0x26282E);
            Border = C(0xD9DCE3, 0x3B3E47);
            Text = C(0x1A1D24, 0xF1F2F5);
            Muted = C(0x5C6370, 0xA5ABB8);
            Accent = C(0x2F5BDB, 0x8AA8FF);
            AccentHover = C(0x244ABB, 0xA3BBFF);
            OnAccent = C(0xFFFFFF, 0x10131C);
            Track = C(0xE3E6EC, 0x3B3E47);
            Danger = C(0xC2362B, 0xFF8A80);
            DangerHover = C(0xA12A21, 0xFFA39B);
            Success = C(0x1D7F4E, 0x6BD49B);
            Warning = C(0x9A5B00, 0xF2BA5C);
        }

        static bool SystemPrefersDark()
        {
            try
            {
                return Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "AppsUseLightTheme", 1) is int v && v == 0;
            }
            catch (Exception) { return false; }
        }

        public static Color Blend(Color over, Color under, float amount) => Color.FromArgb(
            (int)(under.R + (over.R - under.R) * amount), (int)(under.G + (over.G - under.G) * amount), (int)(under.B + (over.B - under.B) * amount));

        public static GraphicsPath Rounded(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 0) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void Box(Graphics g, Rectangle bounds, int radius, Color fill, Color line, float width = 1, bool dashed = false)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            float w = width * scale;
            var r = new RectangleF(bounds.X + w / 2, bounds.Y + w / 2, bounds.Width - w - 1, bounds.Height - w - 1);
            using (var path = Rounded(r, S(radius)))
            using (var brush = new SolidBrush(fill))
            using (var pen = new Pen(line, w))
            {
                if (dashed) pen.DashPattern = new[] { 5f, 4f };
                g.FillPath(brush, path);
                g.DrawPath(pen, path);
            }
        }

        public static void Circle(Graphics g, Rectangle r, Color fill, string text, Font font, Color color)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var brush = new SolidBrush(fill)) g.FillEllipse(brush, r);
            Write(g, text, font, r, color, Centered);
        }

        public const TextFormatFlags Centered = TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding;

        public static void Write(Graphics g, string text, Font font, Rectangle r, Color color, TextFormatFlags flags) =>
            TextRenderer.DrawText(g, text, font, r, color, flags | TextFormatFlags.NoPrefix);

        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);

        public static void TitleBar(Form form)
        {
            int on = Dark ? 1 : 0;
            try { DwmSetWindowAttribute(form.Handle, 20, ref on, 4); } catch (Exception) { } // Eski Windows'ta yok
        }
    }

    /// <summary>Glif kodları (Segoe MDL2 Assets; Windows 10 ve 11'de var).</summary>
    internal static class Glyph
    {
        public const string Package = "\uE7B8", Download = "\uE896", Check = "\uE73E", Cross = "\uE711", Warning = "\uE7BA";
    }

    internal sealed class TextLabel : Label
    {
        public TextFormatFlags Flags = TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter;

        public TextLabel(Font font, Color color)
        {
            Font = font;
            ForeColor = color;
            UseMnemonic = false;
        }

        protected override void OnPaint(PaintEventArgs e) =>
            Theme.Write(e.Graphics, Text, Font, ClientRectangle, ForeColor, Flags | TextFormatFlags.NoPadding);
    }

    internal enum ButtonKind { Primary, Secondary, Danger, Tab }

    internal sealed class FlatButton : Button
    {
        readonly ButtonKind kind;
        bool hover, pressed, selected;

        public bool Selected
        {
            set
            {
                selected = value;
                AccessibleDescription = value ? Lang.T("Seçili", "Selected") : "";
                Invalidate();
            }
        }

        public FlatButton(string text, ButtonKind kind)
        {
            this.kind = kind;
            Text = text;
            Font = Theme.Strong;
            Cursor = Cursors.Hand;
            UseMnemonic = false;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; base.OnMouseEnter(e); Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; base.OnMouseLeave(e); Invalidate(); }
        protected override void OnMouseDown(MouseEventArgs e) { pressed = true; base.OnMouseDown(e); Invalidate(); }
        protected override void OnMouseUp(MouseEventArgs e) { pressed = false; base.OnMouseUp(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent.BackColor);
            Color fill, line, text;
            if (!Enabled) { fill = line = Theme.Track; text = Theme.Muted; }
            else if (kind == ButtonKind.Tab)
            {
                fill = line = selected ? Theme.Blend(Theme.Accent, Parent.BackColor, 0.14f) : hover ? Theme.Blend(Theme.Text, Parent.BackColor, 0.06f) : Parent.BackColor;
                text = selected ? Theme.Accent : Theme.Muted;
            }
            else if (kind == ButtonKind.Secondary)
            {
                fill = hover ? Theme.Blend(Theme.Text, Theme.Surface, pressed ? 0.12f : 0.06f) : Theme.Surface;
                line = Theme.Border;
                text = Theme.Text;
            }
            else
            {
                bool danger = kind == ButtonKind.Danger;
                fill = line = hover ? (danger ? Theme.DangerHover : Theme.AccentHover) : (danger ? Theme.Danger : Theme.Accent);
                text = Theme.OnAccent;
            }
            Theme.Box(g, ClientRectangle, 8, fill, line);
            if (Focused && ShowFocusCues)
                Theme.Box(g, Rectangle.Inflate(ClientRectangle, -Theme.S(3), -Theme.S(3)), 6, fill, text, 1.5f);
            Theme.Write(g, Text, Font, ClientRectangle, text, Theme.Centered | TextFormatFlags.EndEllipsis);
        }
    }

    /// <summary>İki dilli seçici; seçili olan vurgulanır.</summary>
    internal sealed class LanguageSwitch : Control
    {
        public event Action Changed;
        readonly FlatButton turkish = new FlatButton("Türkçe", ButtonKind.Tab), english = new FlatButton("English", ButtonKind.Tab);

        public LanguageSwitch()
        {
            TabStop = false;
            turkish.Font = english.Font = Theme.Small;
            turkish.Click += (s, e) => Pick(false);
            english.Click += (s, e) => Pick(true);
            Controls.AddRange(new Control[] { turkish, english });
            Sync();
        }

        public void Sync()
        {
            AccessibleName = Lang.T("Dil", "Language");
            turkish.Selected = !Lang.English;
            english.Selected = Lang.English;
        }

        void Pick(bool toEnglish)
        {
            if (toEnglish == Lang.English) return;
            Lang.Save(toEnglish);
            Changed?.Invoke();
        }

        protected override void OnSizeChanged(EventArgs e)
        {
            base.OnSizeChanged(e);
            int half = Width / 2;
            turkish.Bounds = new Rectangle(0, 0, half, Height);
            english.Bounds = new Rectangle(half, 0, Width - half, Height);
        }
    }

    /// <summary>Yuvarlak köşeli kutu; içindeki kontroller zemin rengini devralır.</summary>
    internal sealed class Card : Panel
    {
        bool hot;
        public bool Hot { set { if (hot != value) { hot = value; Invalidate(); } } }
        public Color Line = Theme.Border;

        public Card()
        {
            BackColor = Theme.Surface;
            DoubleBuffered = true;
        }

        protected override void OnPaintBackground(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent.BackColor);
            Theme.Box(e.Graphics, ClientRectangle, 10, BackColor, hot ? Theme.Accent : Line, hot ? 2 : 1);
        }
    }

    internal sealed class IconCircle : Control
    {
        string glyph = Glyph.Package;
        Color color = Theme.Accent;

        public IconCircle() { DoubleBuffered = true; TabStop = false; }

        public void Set(string newGlyph, Color newColor) { glyph = newGlyph; color = newColor; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent.BackColor);
            Theme.Circle(e.Graphics, new Rectangle(0, 0, Width - 1, Height - 1), Theme.Blend(color, Parent.BackColor, 0.14f), glyph,
                Width > Theme.S(50) ? Theme.IconLarge : Theme.Icon, color);
        }
    }

    /// <summary>Boş ekranı kaplayan bırakma alanı; tıklanınca ya da Enter/Boşluk ile dosya seçtirir.</summary>
    internal sealed class DropZone : Button
    {
        bool hot, hover;
        public bool Hot { set { if (hot != value) { hot = value; Invalidate(); } } }

        public DropZone()
        {
                        Cursor = Cursors.Hand;
        }

        protected override void OnMouseEnter(EventArgs e) { hover = true; base.OnMouseEnter(e); Invalidate(); }
        protected override void OnMouseLeave(EventArgs e) { hover = false; base.OnMouseLeave(e); Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            int S(int v) => Theme.S(v);
            bool active = hot || hover || (Focused && ShowFocusCues);
            g.Clear(Parent.BackColor);
            var fill = hot ? Theme.Blend(Theme.Accent, Theme.Surface, 0.10f) : Theme.Surface;
            Theme.Box(g, ClientRectangle, 14, fill, active ? Theme.Accent : Theme.Blend(Theme.Muted, Theme.Surface, 0.55f), 2, true);

            int y = (Height - S(212)) / 2, icon = S(72);
            Theme.Circle(g, new Rectangle((Width - icon) / 2, y, icon, icon), Theme.Blend(Theme.Accent, fill, 0.14f),
                hot ? Glyph.Download : Glyph.Package, Theme.IconLarge, Theme.Accent);
            Rectangle Row(int top, int height) => new Rectangle(S(16), y + S(top), Width - S(32), S(height));
            Theme.Write(g, hot ? Lang.T("Bırakın", "Drop it") : Lang.T("Arşivi buraya sürükleyin", "Drop an archive here"), Theme.Title, Row(90, 34), Theme.Text, Theme.Centered);
            Theme.Write(g, Lang.T("RAR veya ZIP. Çok parçalıysa herhangi bir parça yeter.", "RAR or ZIP. For multi-part archives, any part will do."), Theme.Body, Row(126, 24), Theme.Muted, Theme.Centered);
            var pill = new Rectangle((Width - S(132)) / 2, y + S(172), S(132), S(40));
            var accent = hover ? Theme.AccentHover : Theme.Accent;
            Theme.Box(g, pill, 8, accent, accent);
            Theme.Write(g, Lang.T("Dosya seç…", "Choose file…"), Theme.Strong, pill, Theme.OnAccent, Theme.Centered);
        }
    }

    internal sealed class ProgressLine : Control
    {
        double value;
        Color fill = Theme.Accent;

        public ProgressLine()
        {
            DoubleBuffered = true;
            TabStop = false;
            AccessibleRole = AccessibleRole.ProgressBar;
        }

        public static string Percent(double part) => Lang.T("%" + (int)(part * 100), (int)(part * 100) + "%");

        /// <summary>0-1 arası hedef; çizim hedefe yumuşakça yaklaşır, geriye ise hemen döner.</summary>
        public void Advance(double target, Color color)
        {
            double next = target < value || target - value < 0.001 ? target : value + (target - value) * 0.3;
            if (next == value && fill == color) return;
            value = next;
            fill = color;
            AccessibleDescription = Percent(target);
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent.BackColor);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var r = new RectangleF(0, 0, Width - 1, Height - 1);
            using (var path = Theme.Rounded(r, r.Height / 2))
            using (var brush = new SolidBrush(Theme.Track)) g.FillPath(brush, path);
            if (SystemInformation.HighContrast)
                using (var path = Theme.Rounded(r, r.Height / 2))
                using (var pen = new Pen(Theme.Border)) g.DrawPath(pen, path);
            if (value <= 0) return;
            r.Width = Math.Max(r.Height, (float)(r.Width * value));
            using (var path = Theme.Rounded(r, r.Height / 2))
            using (var brush = new SolidBrush(fill)) g.FillPath(brush, path);
        }
    }

    /// <summary>"1 Doğrulama — 2 Açma" göstergesi.</summary>
    internal sealed class Steps : Control
    {
        static string[] Names => new[] { Lang.T("Doğrulama", "Verify"), Lang.T("Açma", "Extract") };
        int current;
        public int Current { set { if (current != value) { current = value; Invalidate(); } } }

        public Steps() { DoubleBuffered = true; TabStop = false; }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent.BackColor);
            int x = 0, size = Height - 1;
            var names = Names;
            for (int i = 0; i < names.Length; i++)
            {
                bool done = i < current, active = i == current;
                Theme.Circle(g, new Rectangle(x, 0, size, size), done || active ? Theme.Accent : Theme.Track, done ? Glyph.Check : (i + 1).ToString(),
                    done ? Theme.Icon : Theme.Strong, done || active ? Theme.OnAccent : Theme.Muted);
                x += size + Theme.S(10);
                var font = active ? Theme.Strong : Theme.Body;
                int w = TextRenderer.MeasureText(g, names[i], font, Size.Empty, TextFormatFlags.NoPadding).Width + Theme.S(4);
                Theme.Write(g, names[i], font, new Rectangle(x, 0, w, size), active ? Theme.Text : Theme.Muted, TextFormatFlags.VerticalCenter | TextFormatFlags.NoPadding);
                x += w + Theme.S(12);
                if (i == names.Length - 1) break;
                using (var pen = new Pen(done ? Theme.Accent : Theme.Border, Theme.S(2))) g.DrawLine(pen, x, size / 2, x + Theme.S(48), size / 2);
                x += Theme.S(60);
            }
        }
    }

    /// <summary>Soru, uyarı ve parola pencereleri.</summary>
    internal sealed class Dialog : Form
    {
        readonly TextBox input;

        Dialog(string title, string message, string yes, ButtonKind kind, string no, bool password)
        {
            int S(int v) => Theme.S(v);
            AutoScaleMode = AutoScaleMode.None;
            Text = "RarEritici";
            Font = Theme.Body;
            BackColor = Theme.Page;
            ForeColor = Theme.Text;
            FormBorderStyle = FormBorderStyle.FixedDialog;
            MaximizeBox = MinimizeBox = ShowInTaskbar = ShowIcon = false;
            StartPosition = FormStartPosition.CenterParent;
            AccessibleDescription = title + ". " + message;

            int width = S(460), inner = width - S(48), y = S(22);
            Controls.Add(new TextLabel(Theme.Title, Theme.Text) { Text = title, Bounds = new Rectangle(S(24), y, inner, S(34)) });
            y += S(44);
            const TextFormatFlags wrap = TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl | TextFormatFlags.NoPadding | TextFormatFlags.NoPrefix;
            int height = TextRenderer.MeasureText(message, Theme.Body, new Size(inner, int.MaxValue), wrap).Height + S(4);
            Controls.Add(new TextLabel(Theme.Body, Theme.Muted) { Text = message, Flags = wrap, Bounds = new Rectangle(S(24), y, inner, height) });
            y += height + S(16);
            if (password)
            {
                var card = new Card { Bounds = new Rectangle(S(24), y, inner, S(40)) };
                input = new TextBox
                {
                    UseSystemPasswordChar = true, BorderStyle = BorderStyle.None, BackColor = Theme.Surface, ForeColor = Theme.Text,
                    AccessibleName = Lang.T("Parola", "Password"), Width = inner - S(24)
                };
                card.Controls.Add(input);
                input.Location = new Point(S(12), (card.Height - input.Height) / 2);
                Controls.Add(card);
                y += S(56);
            }
            int x = width - S(24);
            FlatButton Add(string text, ButtonKind k, DialogResult result)
            {
                int w = Math.Max(S(100), TextRenderer.MeasureText(text, Theme.Strong).Width + S(32));
                x -= w;
                var b = new FlatButton(text, k) { DialogResult = result, Bounds = new Rectangle(x, y, w, S(40)) };
                Controls.Add(b);
                x -= S(10);
                return b;
            }
            var ok = Add(yes, kind, DialogResult.OK);
            var cancel = no == null ? null : Add(no, ButtonKind.Secondary, DialogResult.Cancel);
            ClientSize = new Size(width, y + S(64));
            CancelButton = cancel ?? ok;
            if (password) AcceptButton = ok;
            // Geri dönüşü olmayan işlerde Enter güvenli seçeneğe gider
            Control first = input ?? (Control)(kind == ButtonKind.Danger && cancel != null ? cancel : ok);
            Shown += (s, e) => first.Focus();
        }

        protected override void OnHandleCreated(EventArgs e) { base.OnHandleCreated(e); Theme.TitleBar(this); }

        public static bool Confirm(IWin32Window owner, string title, string message, string yes, string no)
        {
            using (var d = new Dialog(title, message, yes, ButtonKind.Danger, no, false)) return d.ShowDialog(owner) == DialogResult.OK;
        }

        public static void Tell(IWin32Window owner, string title, string message)
        {
            using (var d = new Dialog(title, message, Lang.T("Tamam", "OK"), ButtonKind.Primary, null, false)) d.ShowDialog(owner);
        }

        public static string Password(IWin32Window owner, bool wrong)
        {
            using (var d = new Dialog(wrong ? Lang.T("Parola yanlış", "Wrong password") : Lang.T("Arşiv parolalı", "Password required"),
                wrong ? Lang.T("Parolayı yeniden girin.", "Enter the password again.") : Lang.T("Açmak için arşivin parolasını girin.", "Enter the archive's password to open it."),
                Lang.T("Devam", "Continue"), ButtonKind.Primary, Lang.T("Vazgeç", "Cancel"), true))
                return d.ShowDialog(owner) == DialogResult.OK && d.input.Text != "" ? d.input.Text : null;
        }
    }
}
