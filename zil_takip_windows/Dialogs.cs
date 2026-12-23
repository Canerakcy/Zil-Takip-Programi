using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;

namespace ZilTakip
{
    static class Ui
    {
        public const string Title = "Ceselsan Zil Takip Programı";
        public static readonly string[] Days = { "Pazartesi", "Salı", "Çarşamba", "Perşembe", "Cuma", "Cumartesi", "Pazar" };
        public static readonly string[] Short = { "Pzt", "Sal", "Çar", "Per", "Cum", "Cmt", "Paz" };
        // Çam yeşili zemin, pirinç (zilin rengi) yalnızca "şimdi/sıradaki" için, kırmızı yalnızca yangın ve hata için.
        public static readonly Color Pine = Rgb(0x143D30), PineLight = Rgb(0x215645), PineDim = Rgb(0x6F9C8B), OnPine = Rgb(0xC9DDD4), Brass = Rgb(0xE2A72E),
            Green = Rgb(0x1E7A55), Red = Rgb(0xBF2A1E), Ink = Rgb(0x17241E), Muted = Rgb(0x5A6A62), Border = Rgb(0xC4D0CA), Line = Rgb(0xE6ECE9), Soft = Rgb(0xEEF4F1), Selection = Rgb(0xDCEBE4),
            Back = Color.White, Gray = Muted, Amber = Rgb(0xFBE3AE);
        static Color Rgb(int v) => Color.FromArgb(255, Color.FromArgb(v));
        public static readonly Font Font = new Font("Segoe UI", 10f), Bold = new Font("Segoe UI Semibold", 10f), Small = new Font("Segoe UI", 9f), Time = Display(12f);

        /// <summary>Saat ve başlık yazısı: tabela harfi Bahnschrift, Windows 7'de yoksa Segoe UI Semibold.</summary>
        public static Font Display(float size)
        {
            var f = new Font("Bahnschrift SemiBold", size);
            return f.Name.StartsWith("Bahnschrift") ? f : new Font("Segoe UI Semibold", size);
        }
        public static readonly Icon Icon = new Icon(typeof(Ui).Assembly.GetManifestResourceStream("app.ico"));

        public static string DayText(IEnumerable<int> days)
        {
            var d = days.Where(x => x >= 0 && x < 7).Distinct().OrderBy(x => x).ToList();
            if (d.Count == 7) return "Her gün";
            if (d.SequenceEqual(new[] { 0, 1, 2, 3, 4 })) return "Hafta içi";
            return string.Join(", ", d.Select(x => Short[x]));
        }

        // Telefondaki yollar "/" ile ayrılır; ikisinde de yalnızca dosya adını göster.
        public static string SoundText(string s) => string.IsNullOrWhiteSpace(s) || s == "default" ? "(Varsayılan ses)" : s.Split('/', '\\').Last();

        public static FlatButton Button(string text, Action click, Color? color = null)
        {
            var b = new FlatButton { Text = text, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Padding = new Padding(8, 4, 8, 4), Margin = new Padding(3, 3, 5, 3), Fill = color, Font = color == null ? Font : Bold };
            b.Click += (s, e) => click();
            return b;
        }

        public static Label Text(string text, Color? color = null, bool bold = false, int maxWidth = 780) =>
            new Label { Text = text, AutoSize = true, MaximumSize = new Size(maxWidth, 0), ForeColor = color ?? Ink, Font = bold ? Bold : Font, Margin = new Padding(3, 8, 6, 5) };

        public static FlowLayoutPanel Row(params Control[] items)
        {
            var p = new FlowLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, WrapContents = true, Margin = new Padding(0, 2, 0, 2) };
            p.Controls.AddRange(items);
            return p;
        }

        public static CheckBox Check(string text, bool value, Action<bool> changed = null)
        {
            var c = new Toggle { Text = text, Checked = value, Margin = new Padding(3, 4, 3, 4) };
            if (changed != null) c.CheckedChanged += (s, e) => changed(c.Checked);
            return c;
        }

        public static Table List(string empty, params (string Name, int Width)[] cols) => new Table(cols, empty);

        public static void Fill(Table l, IEnumerable<(object Tag, string[] Cells)> rows)
        {
            var top = l.TopItem?.Index ?? 0;
            var sel = l.SelectedIndices.Count > 0 ? l.SelectedIndices[0] : -1;
            l.BeginUpdate();
            l.Items.Clear();
            foreach (var (tag, cells) in rows) l.Items.Add(new ListViewItem(cells) { Tag = tag });
            if (sel >= 0 && sel < l.Items.Count) l.Items[sel].Selected = true;
            l.EndUpdate();
            l.ShowEmpty();
            if (top > 0 && top < l.Items.Count) l.TopItem = l.Items[top];
        }

        public static T Selected<T>(ListView l) where T : class
        {
            if (l.SelectedItems.Count > 0) return (T)l.SelectedItems[0].Tag;
            Info("Lütfen önce listeden bir satır seçin.");
            return null;
        }

        public static void Info(string t) => MessageBox.Show(t, Title, MessageBoxButtons.OK, MessageBoxIcon.Information);
        public static void Error(string t) => MessageBox.Show(t, Title, MessageBoxButtons.OK, MessageBoxIcon.Error);
        public static bool Ask(string t) => MessageBox.Show(t, Title, MessageBoxButtons.YesNo, MessageBoxIcon.Question) == DialogResult.Yes;

        public static DateTimePicker TimePicker(string value)
        {
            ConfigStore.TryTime(value, out var t);
            return new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "HH:mm", ShowUpDown = true, Width = 80, Value = DateTime.Today + t };
        }

        public static string TimeOf(DateTimePicker p) => p.Value.ToString("HH:mm", CultureInfo.InvariantCulture);
    }

    /// <summary>Ses dosyası seçme satırı. Uzak cihazda yeni dosya seçilemez: bu bilgisayardaki dosyaya o cihaz erişemez.</summary>
    class SoundPicker : FlowLayoutPanel
    {
        readonly TextBox _text = new TextBox { ReadOnly = true, Width = 260, BackColor = Color.White, Margin = new Padding(3, 9, 5, 3) };
        readonly Button _clear;
        string _value;
        public event Action Changed;

        public SoundPicker(string value, bool remote, string empty = "(Varsayılan ses)")
        {
            AutoSize = true; WrapContents = false; Margin = new Padding(0);
            Tag = empty;
            Controls.Add(_text);
            if (!remote) Controls.Add(Ui.Button("Seç...", Choose));
            Controls.Add(_clear = Ui.Button("Kaldır", () => { Value = null; Changed?.Invoke(); }));
            Value = value;
        }

        public string Value
        {
            get => _value;
            set { _value = string.IsNullOrWhiteSpace(value) || value == "default" ? null : value; _text.Text = _value == null ? (string)Tag : Ui.SoundText(_value); _clear.Visible = _value != null; }
        }

        void Choose()
        {
            using (var d = new OpenFileDialog { Title = "Ses dosyası seç", Filter = "Ses dosyaları|*.wav;*.mp3;*.ogg;*.flac;*.m4a;*.wma|Tüm dosyalar|*.*" })
            {
                if (d.ShowDialog(FindForm()) != DialogResult.OK) return;
                try { using (AudioPlayer.Open(d.FileName)) { } }
                catch (Exception ex) { Ui.Error("Bu dosya çalınamıyor, lütfen başka bir ses seçin.\n\n" + ex.Message); return; }
                Value = d.FileName;
                Changed?.Invoke();
            }
        }
    }

    /// <summary>Etiket + kontrol satırlarından oluşan Kaydet/İptal penceresi.</summary>
    class FormDialog : Form
    {
        protected readonly TableLayoutPanel Table = new TableLayoutPanel { AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, ColumnCount = 2, Padding = new Padding(22, 18, 22, 16) };

        public FormDialog(string title)
        {
            Text = title; Font = Ui.Font; BackColor = Ui.Back; Icon = Ui.Icon;
            AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi; AutoSize = true; AutoSizeMode = AutoSizeMode.GrowAndShrink;
            FormBorderStyle = FormBorderStyle.FixedDialog; MaximizeBox = MinimizeBox = false; StartPosition = FormStartPosition.CenterParent; ShowInTaskbar = false;
            Controls.Add(Table);
        }

        protected override void OnLoad(EventArgs e) { PerformAutoScale(); base.OnLoad(e); }

        protected void Add(string label, Control c) { Table.Controls.Add(Ui.Text(label)); Table.Controls.Add(c); }
        protected void Wide(Control c) { Table.Controls.Add(c); Table.SetColumnSpan(c, 2); }

        protected void Buttons(Func<string> save)
        {
            var ok = Ui.Button("Kaydet", () =>
            {
                var error = save();
                if (error == null) DialogResult = DialogResult.OK; else Ui.Error(error);
            }, Ui.Green);
            var cancel = Ui.Button("İptal", () => DialogResult = DialogResult.Cancel);
            Wide(Ui.Row(ok, cancel));
            AcceptButton = ok; CancelButton = cancel;
        }
    }

    class EntryDialog : FormDialog
    {
        public EntryDialog(BellEntry e, bool remote) : base("Zil Kaydı")
        {
            var label = new TextBox { Text = e.Label, Width = 320 };
            var time = Ui.TimePicker(e.Time);
            var days = Ui.Short.Select((d, i) => new Chip { Text = d, AccessibleName = Ui.Days[i], Checked = e.Days.Contains(i) }).ToArray();
            var dayPanel = Ui.Row(days);
            void Set(Func<int, bool> on) { for (var i = 0; i < 7; i++) days[i].Checked = on(i); }
            var sound = new SoundPicker(e.Sound, remote);
            var enabled = Ui.Check("Etkin", e.Enabled);
            Add("Etiket:", label);
            Add("Saat:", time);
            Add("Günler:", dayPanel);
            Add("", Ui.Row(Ui.Button("Hafta içi", () => Set(i => i < 5)), Ui.Button("Her gün", () => Set(i => true)), Ui.Button("Temizle", () => Set(i => false))));
            Add("Ses:", sound);
            Add("", enabled);
            Buttons(() =>
            {
                var chosen = Enumerable.Range(0, 7).Where(i => days[i].Checked).ToList();
                if (chosen.Count == 0) return "En az bir gün seçmelisiniz.";
                e.Label = label.Text.Trim() == "" ? "Zil" : label.Text.Trim();
                e.Time = Ui.TimeOf(time); e.Days = chosen; e.Sound = sound.Value ?? "default"; e.Enabled = enabled.Checked;
                return null;
            });
        }
    }

    class FridayDialog : FormDialog
    {
        public FridayDialog(FridayOffset o, bool remote) : base("Cuma Namazı Zili")
        {
            var minutes = new NumericUpDown { Minimum = 0, Maximum = 180, Value = Math.Max(0, Math.Min(180, o.Minutes)), Width = 80 };
            var before = new RadioButton { Text = "Namazdan önce", Checked = !o.After, AutoSize = true };
            var after = new RadioButton { Text = "Namazdan sonra", Checked = o.After, AutoSize = true };
            var label = new TextBox { Text = o.Label, Width = 320 };
            var sound = new SoundPicker(o.Sound, remote);
            var enabled = Ui.Check("Etkin", o.Enabled);
            Add("Dakika:", minutes);
            Add("Yön:", Ui.Row(before, after));
            Add("Etiket:", label);
            Add("", Ui.Text("Boş bırakırsanız dakikaya göre yazılır.", Ui.Gray));
            Add("Ses:", sound);
            Add("", enabled);
            Buttons(() =>
            {
                o.Minutes = (int)minutes.Value; o.Direction = after.Checked ? "after" : "before";
                o.Label = label.Text.Trim(); o.Label = o.DisplayLabel; o.Sound = sound.Value; o.Enabled = enabled.Checked;
                return null;
            });
        }
    }

    class HolidayDialog : FormDialog
    {
        public HolidayDialog(Holiday h, bool remote) : base("Tatil Günü")
        {
            var date = new DateTimePicker { Format = DateTimePickerFormat.Custom, CustomFormat = "dd.MM.yyyy", Width = 130 };
            if (DateTime.TryParseExact(h.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) date.Value = d;
            var label = new TextBox { Text = h.Label, Width = 320 };
            var yearly = Ui.Check("Her yıl bu tarihte tekrarla (ör. her 10 Kasım)", h.Yearly);
            var keep = Ui.Check("Normal zil programı bu gün de çalışsın", h.KeepSchedule);
            var ring = Ui.Check("Bu tarihte özel bir zil çalsın", h.Ring);
            var time = Ui.TimePicker(h.RingTime ?? "09:00");
            var sound = new SoundPicker(h.RingSound, remote);
            void Sync() => time.Enabled = sound.Enabled = ring.Checked;
            ring.CheckedChanged += (s, e) => Sync();
            Add("Tarih:", date);
            Add("Açıklama:", label);
            Wide(yearly);
            Wide(keep);
            Wide(ring);
            Add("Özel zil saati:", time);
            Add("Özel zil sesi:", sound);
            Sync();
            Buttons(() =>
            {
                h.Date = date.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                h.Label = label.Text.Trim(); h.Yearly = yearly.Checked; h.KeepSchedule = keep.Checked; h.Ring = ring.Checked;
                h.RingTime = ring.Checked ? Ui.TimeOf(time) : null; h.RingSound = ring.Checked ? sound.Value : null;
                return null;
            });
        }
    }

    /// <summary>Gelen eşleştirme isteği. Program tepside olsa da en önde açılır; 30 saniyede yanıt yoksa reddeder.</summary>
    class PairingDialog : FormDialog
    {
        public PairingDialog(string name) : base("Eşleştirme İsteği")
        {
            TopMost = true; StartPosition = FormStartPosition.CenterScreen; ShowInTaskbar = true;
            var left = 29;
            var count = Ui.Text("", Ui.Gray);
            void Show() => count.Text = $"{left} saniye içinde yanıtlanmazsa reddedilecek.";
            Show();
            Wide(Ui.Text($"'{name}' bu bilgisayara bağlanmak istiyor.\n\nOnaylarsanız zili uzaktan çalıp durdurabilir, hoparlörden canlı konuşabilir ve tüm ayarları değiştirebilir.", maxWidth: 420));
            Wide(count);
            var reject = Ui.Button("Reddet", () => DialogResult = DialogResult.No);
            Wide(Ui.Row(Ui.Button("Onayla", () => DialogResult = DialogResult.Yes, Ui.Green), reject));
            ActiveControl = reject; // pencere yazı yazarken öne gelirse boşluk tuşu yanlışlıkla onaylamasın
            var timer = new Timer { Interval = 1000, Enabled = true };
            timer.Tick += (s, e) => { if (--left <= 0) DialogResult = DialogResult.No; else Show(); };
            FormClosed += (s, e) => timer.Dispose();
        }
    }
}
