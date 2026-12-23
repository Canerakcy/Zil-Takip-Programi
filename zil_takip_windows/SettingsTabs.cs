using System;
using System.Collections.Generic;
using System.Drawing;
using System.Globalization;
using System.Linq;
using System.Windows.Forms;
using Newtonsoft.Json.Linq;

namespace ZilTakip
{
    /// <summary>Düzenlenen ayar kümesi: bu bilgisayarınki ya da uzaktaki bir cihazınki.</summary>
    public class ConfigSession
    {
        public AppConfig Cfg;
        public Action Save;
        public Action<string> Test;
        public bool Remote;
        public Func<AppConfig, IDictionary<string, string>> TodayTimings; // yalnızca yerelde
    }

    /// <summary>Hem ana pencerenin hem uzak ayar penceresinin kullandığı ayar sekmeleri.</summary>
    class SettingsTabs
    {
        readonly ConfigSession _s;
        readonly Table _entries = Ui.List("Henüz zil yok. Eklemek için yukarıdaki Zil ekle düğmesine basın.", ("", 60), ("Saat", 80), ("Etiket", -200), ("Günler", 190), ("Ses", 200));
        readonly Table _friday = Ui.List("Cuma için zil yok.", ("", 60), ("Zaman", 130), ("Etiket", -200), ("Ses", 180));
        readonly Table _holidays = Ui.List("Tatil günü eklenmedi. Eklediğiniz günlerde ziller çalmaz.", ("Tarih", 190), ("Açıklama", -180), ("Normal program", 130), ("Özel zil", 210));
        readonly CheckBox _prayerOn, _topMost;
        readonly TextBox _city = new TextBox { Width = 200, Margin = new Padding(3, 6, 8, 3) };
        readonly Label _timings = Ui.Text("", Ui.Muted);
        readonly Dictionary<string, (CheckBox On, SoundPicker Sound, Label Time)> _daily = new Dictionary<string, (CheckBox, SoundPicker, Label)>();
        readonly SoundPicker _default, _fire;
        readonly TrackBar _volume = new TrackBar { Minimum = 0, Maximum = 100, TickStyle = TickStyle.None, Width = 320, Height = 32, AutoSize = false, Margin = new Padding(0, 6, 3, 3) };
        readonly Label _volumeText = Ui.Text("");
        readonly Timer _saveLater = new Timer { Interval = 500 };
        bool _loading;

        public readonly FlowLayoutPanel SoundTop = Stack(), GeneralTop = Stack(); // ana pencere kendi satırlarını buraya ekler
        public readonly TabPage Bells, Prayer, Holidays, Sound;

        AppConfig C => _s.Cfg;

        public SettingsTabs(ConfigSession session, TabControl tabs)
        {
            _s = session;
            _saveLater.Tick += (s, e) => { _saveLater.Stop(); _s.Save(); };
            tabs.Disposed += (s, e) => _saveLater.Dispose();

            // ----- Zil programı -----
            void ToggleEntry() { if (Ui.Selected<BellEntry>(_entries) is BellEntry e) { e.Enabled = !e.Enabled; Commit(); } }
            tabs.TabPages.Add(Bells = ListPage("Zil programı", _entries,
                Ui.Button("Zil ekle", AddEntry, Ui.Green), Ui.Button("Düzenle", EditEntry), Ui.Button("Kopyala", CopyEntry), Ui.Button("Sil", DeleteEntry),
                Ui.Button("Şimdi çal", () => { if (Ui.Selected<BellEntry>(_entries) is BellEntry e) _s.Test(e.Sound); })));
            _entries.RowOpened += EditEntry;
            _entries.SwitchClicked += ToggleEntry;

            // ----- Namaz -----
            _prayerOn = Ui.Check("Namaz vakitlerine göre zil çalınsın", true, v => Change(() => C.Prayer.Enabled = v));
            _city.Leave += (s, e) => { if (_city.Text.Trim() != C.Prayer.City) Change(() => C.Prayer.City = _city.Text.Trim()); };
            _city.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; _city.Parent.SelectNextControl(_city, true, true, true, true); } };
            var prayer = Stack();
            prayer.Controls.Add(_prayerOn);
            prayer.Controls.Add(Ui.Row(Ui.Text("İl / ilçe"), _city, _timings));
            prayer.Controls.Add(Heading("Vakit girince çal"));
            var grid = new TableLayoutPanel { ColumnCount = 4, AutoSize = true, Margin = new Padding(0) };
            foreach (var k in ConfigStore.VakitKeys)
            {
                var key = k;
                var on = Ui.Check(ConfigStore.VakitLabels[k], false, v => Change(() => C.Prayer.Daily[key].Enabled = v));
                on.Margin = new Padding(3, 8, 12, 3);
                var sound = new SoundPicker(null, _s.Remote);
                sound.Changed += () => Change(() => C.Prayer.Daily[key].Sound = sound.Value);
                var time = new Label { AutoSize = true, Font = Ui.Time, ForeColor = Ui.Ink, Margin = new Padding(3, 11, 18, 3) };
                grid.Controls.Add(on); grid.Controls.Add(time); grid.Controls.Add(sound);
                grid.Controls.Add(Ui.Button("Dene", () => _s.Test(sound.Value)));
                _daily[k] = (on, sound, time);
            }
            prayer.Controls.Add(grid);
            prayer.Controls.Add(Heading("Cuma namazı"));
            prayer.Controls.Add(Ui.Text("Yalnızca Cuma günleri, öğle vaktine göre çalar. Örneğin 15 dakika önce paydos, 30 dakika sonra dönüş.", Ui.Muted));
            prayer.Controls.Add(Ui.Row(Ui.Button("Cuma zili ekle", () => { var o = new FridayOffset(); if (Dialog(new FridayDialog(o, _s.Remote))) { C.Prayer.FridayOffsets.Add(o); Commit(); } }, Ui.Green),
                Ui.Button("Düzenle", EditFriday),
                Ui.Button("Sil", () => { if (Ui.Selected<FridayOffset>(_friday) is FridayOffset o && Ui.Ask($"'{o.DisplayLabel}' silinsin mi?")) { C.Prayer.FridayOffsets.RemoveAll(x => x.Id == o.Id); Commit(); } }),
                Ui.Button("Şimdi çal", () => { if (Ui.Selected<FridayOffset>(_friday) is FridayOffset o) _s.Test(o.Sound); })));
            _friday.Dock = DockStyle.None; _friday.Size = new Size(780, 190);
            prayer.Controls.Add(_friday);
            _friday.RowOpened += EditFriday;
            _friday.SwitchClicked += () => { if (Ui.Selected<FridayOffset>(_friday) is FridayOffset o) { o.Enabled = !o.Enabled; Commit(); } };
            tabs.TabPages.Add(Prayer = Page("Namaz vakitleri", prayer));

            // ----- Tatiller -----
            _holidays.RowOpened += EditHoliday;
            tabs.TabPages.Add(Holidays = ListPage("Tatil günleri", _holidays,
                Ui.Button("Tatil ekle", () => { var h = new Holiday { Date = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) }; if (Dialog(new HolidayDialog(h, _s.Remote))) PutHoliday(null, h); }, Ui.Green),
                Ui.Button("Düzenle", EditHoliday),
                Ui.Button("Sil", () => { if (Ui.Selected<Holiday>(_holidays) is Holiday h && Ui.Ask($"'{h.Label}' tatil günü silinsin mi?")) { C.Holidays.RemoveAll(x => x.Date == h.Date); Commit(); } })));

            // ----- Ses -----
            _default = new SoundPicker(null, _s.Remote, "(Seçilmedi)");
            _fire = new SoundPicker(null, _s.Remote);
            _default.Changed += () => Change(() => C.DefaultSound = _default.Value);
            _fire.Changed += () => Change(() => C.FireSound = _fire.Value);
            _volume.ValueChanged += (s, e) =>
            {
                _volumeText.Text = $"%{_volume.Value}";
                if (_loading) return;
                C.Volume = _volume.Value / 100.0;
                _saveLater.Stop(); _saveLater.Start(); // sürüklerken her adımda diske/ağa yazma
            };
            var soundTab = Stack();
            soundTab.Controls.Add(SoundTop);
            soundTab.Controls.Add(Heading("Varsayılan zil sesi"));
            soundTab.Controls.Add(Ui.Row(_default, Ui.Button("Dene", () => _s.Test(null), Ui.Green)));
            soundTab.Controls.Add(Ui.Text("Kendi sesi seçilmemiş bütün ziller bu sesi çalar.", Ui.Muted));
            soundTab.Controls.Add(Heading("Yangın sesi"));
            soundTab.Controls.Add(_fire);
            soundTab.Controls.Add(Ui.Text("Durdur düğmesine basılana kadar tekrar eder.", Ui.Muted));
            soundTab.Controls.Add(Heading("Ses seviyesi"));
            soundTab.Controls.Add(Ui.Row(_volume, _volumeText));
            tabs.TabPages.Add(Sound = Page("Ses", soundTab));

            _topMost = Ui.Check("Pencere hep en üstte dursun", false, v => Change(() => C.Prayer.TopMost = v));
            GeneralTop.Controls.Add(_topMost);

            Reload();
        }

        // ---------- Yerleşim ----------
        static FlowLayoutPanel Stack() => new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, WrapContents = false, AutoSize = true, AutoSizeMode = AutoSizeMode.GrowAndShrink, Margin = new Padding(0) };

        public static Label Heading(string text) => new Label { Text = text, AutoSize = true, Font = Ui.Display(12.5f), ForeColor = Ui.Ink, Margin = new Padding(3, 20, 3, 6) };

        public static TabPage Page(string title, Control content)
        {
            var p = new TabPage(title) { BackColor = Ui.Back, AutoScroll = true, Padding = new Padding(0, 0, 0, 20) };
            content.Location = new Point(28, 4);
            p.Controls.Add(content);
            return p;
        }

        public static TabPage ListPage(string title, ListView list, params Control[] buttons)
        {
            var p = new TabPage(title) { BackColor = Ui.Back, Padding = new Padding(28, 0, 28, 12) };
            var row = Ui.Row(buttons);
            row.Dock = DockStyle.Top; row.Padding = new Padding(0, 0, 0, 10);
            p.Controls.Add(list); p.Controls.Add(row);
            return p;
        }

        // ---------- Veri ----------
        void Commit() { _s.Save(); Reload(); }
        void Change(Action a) { if (_loading) return; a(); _s.Save(); }

        static bool Dialog(Form f) { using (f) return f.ShowDialog(ActiveForm()) == DialogResult.OK; }
        static Form ActiveForm() => Form.ActiveForm;

        /// <summary>Ayar dışarıdan değişmiş olabilir (telefon, içe aktarma): ekranı baştan doldur.</summary>
        public void Reload()
        {
            _loading = true;
            Ui.Fill(_entries, C.Entries.OrderBy(e => ConfigStore.TryTime(e.Time, out var t) ? t : TimeSpan.MaxValue).Select(e => ((object)e,
                new[] { e.Enabled ? "Evet" : "Hayır", e.Time, e.Label, Ui.DayText(e.Days), Ui.SoundText(e.Sound) })));
            Ui.Fill(_friday, C.Prayer.FridayOffsets.Select(o => ((object)o,
                new[] { o.Enabled ? "Evet" : "Hayır", $"{o.Minutes} dk {(o.After ? "sonra" : "önce")}", o.DisplayLabel, Ui.SoundText(o.Sound) })));
            Ui.Fill(_holidays, C.Holidays.OrderBy(h => h.Date).Select(h => ((object)h, new[]
            {
                (DateTime.TryParseExact(h.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d.ToString("dd.MM.yyyy", CultureInfo.InvariantCulture) : h.Date) + (h.Yearly ? " (her yıl)" : ""),
                h.Label, h.KeepSchedule ? "Çalışır" : "Durur", h.Ring ? $"{h.RingTime} - {Ui.SoundText(h.RingSound)}" : "-",
            })));
            _prayerOn.Checked = C.Prayer.Enabled;
            _topMost.Checked = C.Prayer.TopMost;
            if (!_city.Focused) _city.Text = C.Prayer.City;
            foreach (var kv in _daily)
            {
                kv.Value.On.Checked = C.Prayer.Daily[kv.Key].Enabled;
                kv.Value.Sound.Value = C.Prayer.Daily[kv.Key].Sound;
            }
            _default.Value = C.DefaultSound;
            _fire.Value = C.FireSound;
            _volume.Value = (int)Math.Round(C.Volume * 100);
            _volumeText.Text = $"%{_volume.Value}";
            _loading = false;
        }

        // Pencere açıkken ayar uzaktan değişmiş olabilir: kopya üzerinde düzenle, sonra kimliğiyle güncel listeye yerleştir.
        static T Copy<T>(T x) => JObject.FromObject(x).ToObject<T>();

        void AddEntry()
        {
            var e = new BellEntry { Days = new List<int> { 0, 1, 2, 3, 4 } };
            if (Dialog(new EntryDialog(e, _s.Remote))) { C.Entries.Add(e); Commit(); }
        }

        void EditEntry()
        {
            if (!(Ui.Selected<BellEntry>(_entries) is BellEntry sel)) return;
            var e = Copy(sel);
            if (Dialog(new EntryDialog(e, _s.Remote))) { Put(C.Entries, x => x.Id == e.Id, e); Commit(); }
        }

        void CopyEntry()
        {
            if (!(Ui.Selected<BellEntry>(_entries) is BellEntry sel)) return;
            var e = Copy(sel);
            e.Id = Guid.NewGuid().ToString();
            if (Dialog(new EntryDialog(e, _s.Remote))) { C.Entries.Add(e); Commit(); }
        }

        void DeleteEntry()
        {
            if (Ui.Selected<BellEntry>(_entries) is BellEntry e && Ui.Ask($"'{e.Time} {e.Label}' silinsin mi?")) { C.Entries.RemoveAll(x => x.Id == e.Id); Commit(); }
        }

        void EditFriday()
        {
            if (!(Ui.Selected<FridayOffset>(_friday) is FridayOffset sel)) return;
            var o = Copy(sel);
            if (Dialog(new FridayDialog(o, _s.Remote))) { Put(C.Prayer.FridayOffsets, x => x.Id == o.Id, o); Commit(); }
        }

        void EditHoliday()
        {
            if (!(Ui.Selected<Holiday>(_holidays) is Holiday sel)) return;
            var h = Copy(sel);
            if (Dialog(new HolidayDialog(h, _s.Remote))) PutHoliday(sel.Date, h);
        }

        void PutHoliday(string oldDate, Holiday h)
        {
            if (h.Date != oldDate && C.Holidays.Any(x => x.Date == h.Date) && !Ui.Ask("Bu tarihte zaten bir kayıt var. Üzerine yazılsın mı?")) return;
            C.Holidays.RemoveAll(x => x.Date == oldDate || x.Date == h.Date);
            C.Holidays.Add(h);
            Commit();
        }

        static void Put<T>(List<T> list, Predicate<T> match, T item)
        {
            var i = list.FindIndex(match);
            if (i >= 0) list[i] = item; else list.Add(item);
        }

        /// <summary>Bugünün vakitlerini satırların yanına yazar. Yalnızca bu bilgisayarın ayarlarında çalışır.</summary>
        public void ShowTimings()
        {
            if (_s.TodayTimings == null) return;
            var t = _s.TodayTimings(C);
            foreach (var kv in _daily) kv.Value.Time.Text = t == null ? "--:--" : t[kv.Key];
            _timings.Text = t == null ? "Vakitler henüz alınamadı. İnterneti ve il / ilçe adını kontrol edin." : "Aşağıdaki saatler bugünün vakitleri.";
            _timings.ForeColor = t == null ? Ui.Red : Ui.Muted;
        }
    }
}
