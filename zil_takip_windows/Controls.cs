using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace ZilTakip
{
    static class Draw
    {
        public static int S(this Control c, int px) => px * c.DeviceDpi / 96;

        public static void Round(Graphics g, Rectangle r, int radius, Color? fill, Color? border = null, float width = 1)
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            var d = radius * 2;
            using (var p = new GraphicsPath())
            {
                p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
                p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
                p.CloseFigure();
                if (fill is Color f) using (var b = new SolidBrush(f)) g.FillPath(b, p);
                if (border is Color l) using (var pen = new Pen(l, width)) g.DrawPath(pen, p);
            }
            g.SmoothingMode = SmoothingMode.Default;
        }

        public static void Switch(Graphics g, Rectangle r, bool on, bool enabled)
        {
            Round(g, r, r.Height / 2, !enabled ? Ui.Line : on ? Ui.Green : Color.FromArgb(168, 181, 174));
            var k = r.Height - 6;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.FillEllipse(Brushes.White, on ? r.Right - k - 3 : r.X + 3, r.Y + 3, k, k);
            g.SmoothingMode = SmoothingMode.Default;
        }

        public static void Text(Graphics g, string t, Font f, Color c, Rectangle r, TextFormatFlags flags = TextFormatFlags.Left) =>
            TextRenderer.DrawText(g, t, f, r, c, flags | TextFormatFlags.NoPrefix | TextFormatFlags.EndEllipsis | TextFormatFlags.NoPadding);
    }

    /// <summary>Düz, köşesi hafif yuvarlak düğme. Fill verilmezse beyaz ve çerçevelidir.</summary>
    class FlatButton : Button
    {
        Color? _fill;
        protected bool Hover, Down;
        public Color? Fill { get => _fill; set { if (_fill != value) { _fill = value; Invalidate(); } } }
        public Color TextColor = Color.White;

        public FlatButton() { FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0; Cursor = Cursors.Hand; }
        protected override void OnMouseEnter(EventArgs e) { Hover = true; base.OnMouseEnter(e); }
        protected override void OnMouseLeave(EventArgs e) { Hover = Down = false; base.OnMouseLeave(e); }
        protected override void OnMouseDown(MouseEventArgs e) { Down = true; base.OnMouseDown(e); }
        protected override void OnMouseUp(MouseEventArgs e) { Down = false; base.OnMouseUp(e); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Parent?.BackColor ?? Ui.Back);
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            var fill = _fill ?? (Hover ? Ui.Soft : Color.White);
            if (_fill != null && Hover) fill = ControlPaint.Light(fill, Down ? 0f : 0.15f);
            if (!Enabled) fill = Ui.Soft;
            Draw.Round(g, r, this.S(5), fill, _fill == null ? Ui.Border : (Color?)null);
            if (Focused && ShowFocusCues) Draw.Round(g, Rectangle.Inflate(r, -3, -3), this.S(3), null, _fill == null ? Ui.Green : Color.White, 1.5f);
            Draw.Text(g, Text, Font, !Enabled ? Ui.Muted : _fill == null ? Ui.Ink : TextColor, ClientRectangle, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    /// <summary>Aç/kapat anahtarı.</summary>
    class Toggle : CheckBox
    {
        public Toggle() { AutoSize = true; Cursor = Cursors.Hand; }
        public override Size GetPreferredSize(Size p) => new Size(TextRenderer.MeasureText(Text, Font).Width + this.S(52), this.S(28));
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent?.BackColor ?? Ui.Back);
            var h = this.S(20);
            Draw.Switch(e.Graphics, new Rectangle(1, (Height - h) / 2, this.S(36), h), Checked, Enabled);
            var text = new Rectangle(this.S(46), 0, Width - this.S(46), Height);
            Draw.Text(e.Graphics, Text, Font, Enabled ? Ui.Ink : Ui.Muted, text, TextFormatFlags.VerticalCenter);
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(e.Graphics, ClientRectangle);
        }
    }

    /// <summary>Gün seçme düğmesi (Pzt, Sal...).</summary>
    class Chip : CheckBox
    {
        public Chip() { AutoSize = false; Cursor = Cursors.Hand; Size = new Size(52, 34); Margin = new Padding(0, 3, 6, 3); }
        protected override void OnPaint(PaintEventArgs e)
        {
            e.Graphics.Clear(Parent?.BackColor ?? Ui.Back);
            var r = new Rectangle(0, 0, Width - 1, Height - 1);
            Draw.Round(e.Graphics, r, this.S(5), Checked ? Ui.Green : Color.White, Checked ? Ui.Green : Ui.Border);
            if (Focused && ShowFocusCues) Draw.Round(e.Graphics, Rectangle.Inflate(r, -3, -3), this.S(3), null, Checked ? Color.White : Ui.Green, 1.5f);
            Draw.Text(e.Graphics, Text, Checked ? Ui.Bold : Font, Checked ? Color.White : Ui.Ink, ClientRectangle, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
        }
    }

    /// <summary>Ferah satırlı tablo. Adı "" olan ilk sütun Evet/Hayır değerini anahtar olarak çizer; eksi genişlikli sütun boşluğu doldurur.</summary>
    class Table : ListView
    {
        readonly int[] _widths;
        readonly int _stretch;
        readonly Label _empty = new Label { Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleCenter, ForeColor = Ui.Muted, BackColor = Color.White, Visible = false };
        public Func<ListViewItem, int, Color?> CellColor;
        public event Action SwitchClicked, RowOpened;
        bool HasSwitch => Columns[0].Text == "";

        public Table((string Name, int Width)[] cols, string empty)
        {
            View = View.Details; FullRowSelect = true; HideSelection = false; MultiSelect = false; ShowItemToolTips = true; OwnerDraw = true;
            BorderStyle = BorderStyle.None; HeaderStyle = ColumnHeaderStyle.Nonclickable; Dock = DockStyle.Fill; DoubleBuffered = true; Font = Ui.Font;
            foreach (var (n, w) in cols) Columns.Add(n, Math.Abs(w));
            _widths = cols.Select(c => c.Width).ToArray();
            _stretch = Math.Max(0, Array.FindIndex(_widths, w => w < 0));
            _empty.Text = empty;
            Controls.Add(_empty);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            SmallImageList = new ImageList { ImageSize = new Size(1, this.S(36)) }; // satır yüksekliğini belirlemenin yolu bu
            Fit();
        }
        protected override void OnClientSizeChanged(EventArgs e) { base.OnClientSizeChanged(e); Fit(); }

        void Fit()
        {
            if (_widths == null || !IsHandleCreated) return;
            var rest = ClientSize.Width;
            for (var i = 0; i < _widths.Length; i++)
                if (i != _stretch) { var w = this.S(_widths[i]); rest -= w; if (Columns[i].Width != w) Columns[i].Width = w; }
            rest = Math.Max(rest, this.S(Math.Abs(_widths[_stretch])));
            if (Columns[_stretch].Width != rest) Columns[_stretch].Width = rest;
        }

        public void ShowEmpty() => _empty.Visible = Items.Count == 0;

        protected override void OnDrawColumnHeader(DrawListViewColumnHeaderEventArgs e)
        {
            e.Graphics.FillRectangle(Brushes.White, e.Bounds);
            using (var p = new Pen(Ui.Border)) e.Graphics.DrawLine(p, e.Bounds.Left, e.Bounds.Bottom - 1, e.Bounds.Right, e.Bounds.Bottom - 1);
            Draw.Text(e.Graphics, e.Header.Text, Ui.Small, Ui.Muted, Rectangle.Inflate(e.Bounds, -this.S(8), 0), TextFormatFlags.VerticalCenter);
        }

        protected override void OnDrawSubItem(DrawListViewSubItemEventArgs e)
        {
            var r = new Rectangle(e.Bounds.X, e.Item.Bounds.Y, Columns[e.ColumnIndex].Width, e.Item.Bounds.Height);
            using (var b = new SolidBrush(e.Item.Selected ? Ui.Selection : Color.White)) e.Graphics.FillRectangle(b, r);
            using (var p = new Pen(Ui.Line)) e.Graphics.DrawLine(p, r.Left, r.Bottom - 1, r.Right, r.Bottom - 1);
            var off = HasSwitch && e.Item.SubItems[0].Text != "Evet";
            if (e.ColumnIndex == 0 && HasSwitch)
            {
                var h = this.S(18);
                Draw.Switch(e.Graphics, new Rectangle(r.X + this.S(8), r.Y + (r.Height - h) / 2, this.S(32), h), !off, true);
                return;
            }
            var time = Columns[e.ColumnIndex].Text == "Saat";
            var color = CellColor?.Invoke(e.Item, e.ColumnIndex) ?? (off ? Ui.Muted : Ui.Ink);
            Draw.Text(e.Graphics, e.SubItem.Text, time ? Ui.Time : Font, color, Rectangle.Inflate(r, -this.S(8), 0), TextFormatFlags.VerticalCenter);
        }

        bool OnSwitch(Point p) => HasSwitch && p.X < Columns[0].Width && HitTest(p).Item != null;
        protected override void OnMouseClick(MouseEventArgs e) { base.OnMouseClick(e); if (e.Button == MouseButtons.Left && OnSwitch(e.Location)) SwitchClicked?.Invoke(); }
        protected override void OnMouseDoubleClick(MouseEventArgs e) { base.OnMouseDoubleClick(e); if (!OnSwitch(e.Location)) RowOpened?.Invoke(); }
        protected override void OnKeyDown(KeyEventArgs e)
        {
            base.OnKeyDown(e);
            if (SelectedItems.Count == 0) return;
            if (e.KeyCode == Keys.Enter) RowOpened?.Invoke();
            if (e.KeyCode == Keys.Space && HasSwitch) SwitchClicked?.Invoke();
        }
    }

    /// <summary>Sekme başlıkları gizli sayfa kabı; sayfa seçimi sol menüden yapılır.</summary>
    class Pages : TabControl
    {
        public Pages() { Dock = DockStyle.Fill; TabStop = false; }
        protected override void WndProc(ref Message m)
        {
            if (m.Msg == 0x1328) m.Result = (IntPtr)1; // TCM_ADJUSTRECT: başlık ve kenarlığa yer ayırma
            else base.WndProc(ref m);
        }
    }

    /// <summary>Sol menü. Pages içindeki her sayfa için bir satır; altta her sayfadan erişilen düğmeler.</summary>
    class SideMenu : Panel
    {
        class Item : FlatButton
        {
            public bool Active;
            protected override void OnPaint(PaintEventArgs e)
            {
                e.Graphics.Clear(Active || Hover ? Ui.PineLight : Ui.Pine);
                if (Active) using (var b = new SolidBrush(Ui.Brass)) e.Graphics.FillRectangle(b, 0, 0, this.S(4), Height);
                Draw.Text(e.Graphics, Text, Active ? Ui.Bold : Ui.Font, Active ? Color.White : Ui.OnPine, new Rectangle(this.S(22), 0, Width - this.S(26), Height), TextFormatFlags.VerticalCenter);
                if (Focused && ShowFocusCues) using (var p = new Pen(Color.White)) e.Graphics.DrawRectangle(p, 2, 2, Width - 5, Height - 5);
            }
        }

        public SideMenu(string title, Pages pages, params Control[] bottom)
        {
            if (pages.SelectedTab == null) { var h = pages.Handle; pages.SelectedIndex = 0; } // TabControl, penceresi oluşmadan sayfa seçmiyor
            Dock = DockStyle.Left; Width = 212; BackColor = Ui.Pine;
            var items = pages.TabPages.Cast<TabPage>().Select(p => { var i = new Item { Text = p.Text, Dock = DockStyle.Top, Height = 42 }; i.Click += (s, e) => pages.SelectedTab = p; return (Page: p, Item: i); }).ToList();
            foreach (var (_, i) in Enumerable.Reverse(items)) Controls.Add(i);
            Controls.Add(new Label { Text = title, Dock = DockStyle.Top, Height = 92, Padding = new Padding(20, 24, 8, 0), ForeColor = Color.White, Font = Ui.Display(14f) });
            var low = new Panel { Dock = DockStyle.Bottom, Height = bottom.Length * 58 + 12 };
            for (var n = 0; n < bottom.Length; n++) { bottom[n].SetBounds(14, n * 58, 184, 48); low.Controls.Add(bottom[n]); }
            Controls.Add(low);
            for (var n = 0; n < items.Count; n++) items[n].Item.TabIndex = n;
            void Sync(object s, EventArgs e) { foreach (var (p, i) in items) { i.Active = p == pages.SelectedTab; i.Invalidate(); } }
            pages.SelectedIndexChanged += Sync;
            Sync(null, null);
        }
    }

    /// <summary>Ana sayfadaki durum satırı: renkli nokta, başlık, açıklama. Tıklanınca ilgili sayfayı açar.</summary>
    class StatusRow : FlatButton
    {
        string _detail = ""; Color _dot = Ui.Muted;
        public StatusRow(string title, Action open) { Text = title; Dock = DockStyle.Top; Height = 58; Click += (s, e) => open(); }
        public void Set(Color dot, string detail) { if (_dot == dot && _detail == detail) return; _dot = dot; _detail = detail; AccessibleDescription = detail; Invalidate(); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(Hover ? Ui.Soft : Color.White);
            using (var p = new Pen(Ui.Line)) g.DrawLine(p, 0, Height - 1, Width, Height - 1);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            using (var b = new SolidBrush(_dot)) g.FillEllipse(b, this.S(8), this.S(14), this.S(10), this.S(10));
            var x = this.S(28);
            Draw.Text(g, Text, Ui.Bold, Ui.Ink, new Rectangle(x, this.S(8), Width - x, this.S(22)));
            Draw.Text(g, _detail, Ui.Small, _dot == Ui.Red ? Ui.Red : Ui.Muted, new Rectangle(x, this.S(30), Width - x - this.S(4), this.S(20)));
            if (Focused && ShowFocusCues) ControlPaint.DrawFocusRectangle(g, ClientRectangle);
        }
    }

    /// <summary>Saat, sıradaki zil ve günün bütün zillerini zaman çizgisinde gösteren gün şeridi.</summary>
    class DayBoard : Control
    {
        static readonly CultureInfo Tr = new CultureInfo("tr-TR");
        static readonly Font Clock = Ui.Display(50f), Seconds = Ui.Display(20f), NextTime = Ui.Display(28f), Big = new Font("Segoe UI", 12f);
        readonly ToolTip _tip = new ToolTip { InitialDelay = 100 };
        DateTime _now = DateTime.Now; List<Occurrence> _today = new List<Occurrence>(); Occurrence _next; string _note;

        public DayBoard() { DoubleBuffered = true; Dock = DockStyle.Top; Height = 258; BackColor = Ui.Pine; }

        public void Set(DateTime now, List<Occurrence> today, Occurrence next, string note)
        {
            _now = now; _today = today; _next = next; _note = note;
            AccessibleName = next == null ? "Sıradaki zil yok" : $"Sıradaki zil {next.At:HH:mm} {next.Label}";
            Invalidate();
        }

        public static string Remaining(TimeSpan t) =>
            t.TotalDays >= 1 ? $"{(int)t.TotalDays} gün {t.Hours} saat kaldı" : t.TotalHours >= 1 ? $"{t.Hours} saat {t.Minutes} dakika kaldı" : t.TotalMinutes >= 1 ? $"{t.Minutes} dakika kaldı" : $"{Math.Max(0, t.Seconds)} saniye kaldı";

        (double From, double To) Range()
        {
            var hours = _today.Select(o => o.At.TimeOfDay.TotalHours).Concat(new[] { _now.TimeOfDay.TotalHours }).ToList();
            return (Math.Min(7, Math.Floor(hours.Min())), Math.Min(24, Math.Max(18, Math.Floor(hours.Max()) + 1)));
        }

        int X(double hour) { var (a, b) = Range(); var pad = this.S(32); return pad + (int)((Width - 2 * pad) * (hour - a) / (b - a)); }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            var pad = this.S(32);
            var clock = _now.ToString("HH:mm", CultureInfo.InvariantCulture);
            var cw = TextRenderer.MeasureText(g, clock, Clock, Size.Empty, TextFormatFlags.NoPadding);
            Draw.Text(g, clock, Clock, Color.White, new Rectangle(pad, this.S(18), cw.Width + this.S(6), cw.Height));
            Draw.Text(g, _now.ToString("ss", CultureInfo.InvariantCulture), Seconds, Ui.OnPine, new Rectangle(pad + cw.Width + this.S(8), this.S(30), this.S(60), this.S(40)));
            Draw.Text(g, _now.ToString("d MMMM dddd", Tr), Big, Ui.OnPine, new Rectangle(pad + this.S(2), this.S(20) + cw.Height, this.S(320), this.S(28)));

            var x = Math.Max(Width / 2, pad + cw.Width + this.S(90));
            var w = Width - x - pad;
            Draw.Text(g, _next == null ? "Önümüzdeki 7 günde zil yok" : "Sıradaki zil", Ui.Font, Ui.OnPine, new Rectangle(x, this.S(26), w, this.S(22)));
            if (_next != null)
            {
                var day = _next.At.Date == _now.Date ? "" : _next.At.Date == _now.Date.AddDays(1) ? "Yarın " : _next.At.ToString("dddd ", Tr);
                Draw.Text(g, day + _next.At.ToString("HH:mm", CultureInfo.InvariantCulture), NextTime, Ui.Brass, new Rectangle(x, this.S(46), w, this.S(46)));
                Draw.Text(g, _next.Label, Big, Color.White, new Rectangle(x, this.S(93), w, this.S(26)));
                Draw.Text(g, Remaining(_next.At - _now), Ui.Font, Ui.OnPine, new Rectangle(x, this.S(119), w, this.S(22)));
            }

            // Gün şeridi
            var y = Height - this.S(54);
            var (from, to) = Range();
            var nowX = X(_now.TimeOfDay.TotalHours);
            using (var b = new SolidBrush(Ui.PineLight)) g.FillRectangle(b, X(from), y, X(to) - X(from), this.S(4));
            using (var b = new SolidBrush(Ui.PineDim)) g.FillRectangle(b, X(from), y, nowX - X(from), this.S(4));
            var step = X(from + 1) - X(from) < this.S(44) ? 2 : 1;
            for (var h = (int)from; h <= to; h += step)
                Draw.Text(g, h.ToString("00"), Ui.Small, Ui.OnPine, new Rectangle(X(h) - this.S(20), y + this.S(16), this.S(40), this.S(20)), TextFormatFlags.HorizontalCenter);
            foreach (var o in _today)
            {
                var isNext = _next != null && o.At == _next.At;
                var h = this.S(isNext ? 30 : 20);
                using (var b = new SolidBrush(isNext ? Ui.Brass : o.At <= _now ? Ui.PineDim : Color.White))
                    g.FillRectangle(b, X(o.At.TimeOfDay.TotalHours) - this.S(2), y + this.S(2) - h, this.S(4), h);
            }
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.FillEllipse(Brushes.White, nowX - this.S(6), y - this.S(4), this.S(12), this.S(12));
            if (_note != null) Draw.Text(g, _note, Ui.Font, Ui.Brass, new Rectangle(pad, y - this.S(56), Width / 2 - pad, this.S(22)));
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            var near = e.Y < Height - this.S(90) ? null : string.Join("\n", _today.Where(o => Math.Abs(X(o.At.TimeOfDay.TotalHours) - e.X) <= this.S(5)).Select(o => $"{o.At:HH:mm}  {o.Label}"));
            if (_tip.GetToolTip(this) != (near ?? "")) _tip.SetToolTip(this, near);
            base.OnMouseMove(e);
        }
        protected override void Dispose(bool d) { if (d) _tip.Dispose(); base.Dispose(d); }
    }
}
