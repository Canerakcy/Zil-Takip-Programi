using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32;
using Newtonsoft.Json.Linq;
using Timer = System.Windows.Forms.Timer;

namespace ZilTakip
{
    class MainForm : Form
    {
        static readonly Dictionary<string, string> Kinds = new Dictionary<string, string>
        {
            ["entry"] = "Zil Programı", ["prayer"] = "Namaz Vakti", ["friday"] = "Cuma Namazı", ["holiday"] = "Tatil Günü",
            ["fire_button"] = "Yangın", ["remote"] = "Uzaktan Zil", ["remote_fire_button"] = "Uzaktan Yangın", ["talk"] = "Canlı konuşma",
        };

        readonly AudioPlayer _player = new AudioPlayer();
        readonly PrayerService _prayer;
        readonly BellScheduler _scheduler;
        public readonly RemoteControl Remote;
        readonly ConfigSession _session;
        volatile AppConfig _live; // diğer iş parçacıklarının okuduğu değişmez kopya

        public readonly Pages Tabs = new Pages();
        readonly SettingsTabs _settings;
        readonly TabPage _home, _remotePage, _historyPage;
        readonly DayBoard _board = new DayBoard();
        readonly Table _today = Ui.List("Bugün çalacak zil yok.", ("Saat", 80), ("Zil", -180), ("Durum", 130));
        readonly StatusRow _stSound, _stPhone, _stPrayer, _stAuto;
        readonly Label _title = new Label { Dock = DockStyle.Top, Height = 74, Padding = new Padding(28, 22, 0, 0), Font = Ui.Display(18f), ForeColor = Ui.Ink };
        readonly Label _statusLine = new Label { Dock = DockStyle.Bottom, Height = 30, Padding = new Padding(28, 0, 8, 0), TextAlign = ContentAlignment.MiddleLeft, Font = Ui.Small, ForeColor = Ui.Muted, BackColor = Ui.Soft, AutoEllipsis = true };
        readonly FlatButton _stopButton;
        readonly Label _banner = new Label { Dock = DockStyle.Top, Height = 40, BackColor = Ui.Amber, ForeColor = Ui.Ink, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(28, 0, 0, 0), Cursor = Cursors.Hand, Font = Ui.Bold, Visible = false };
        readonly RichTextBox _log = new RichTextBox { Dock = DockStyle.Bottom, Height = 150, ReadOnly = true, BackColor = Ui.Soft, BorderStyle = BorderStyle.None, Font = Ui.Small };
        readonly Table _history = Ui.List("Henüz çalan zil yok.", ("Tarih", 160), ("Zil", -200), ("Tür", 130), ("Durum", 230));
        readonly Label _counts = Ui.Text("");
        readonly Table _devices = Ui.List("Eşleşmiş telefon yok. Bağlamak için Telefonu bağla düğmesine basın.", ("Cihaz", -200), ("Durum", 150), ("Son görülme", 150), ("Adres", 140));
        readonly ComboBox _output = new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Width = 380, Margin = new Padding(3, 6, 3, 8) };
        readonly NotifyIcon _tray = new NotifyIcon { Icon = Ui.Icon, Text = Ui.Title, Visible = false };
        readonly Timer _tick = new Timer { Interval = 1000 };
        const string SystemDefault = "(Sistem varsayılanı)";
        bool _exiting, _filling;

        public MainForm(bool startServices = true, bool startInTray = false)
        {
            Text = Ui.Title; Font = Ui.Font; Icon = Ui.Icon; BackColor = Ui.Back;
            AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi; ClientSize = new Size(1080, 700); MinimumSize = new Size(960, 620); StartPosition = FormStartPosition.CenterScreen;
            SuspendLayout();

            Log.Written += OnLog;
            _live = ConfigStore.Load(Log.Write);
            _session = new ConfigSession { Cfg = ConfigStore.Clone(_live), Save = SaveLocal, Test = TestSound };
            _prayer = new PrayerService(ConfigStore.FilePath("vakit_cache_v2.json"));
            _session.TodayTimings = c => _prayer.Get(c.Prayer.City, c.Prayer.Country, DateTime.Today);
            _scheduler = new BellScheduler(() => _live, d => _prayer.Get(_live.Prayer.City, _live.Prayer.Country, d), Ring, Missed, DateTime.Now, ConfigStore.FilePath("son_zil.txt"));
            Remote = new RemoteControl(new RemoteHost
            {
                GetConfig = () => _live,
                SetConfig = j => Invoke(new Action(() => Adopt(ConfigStore.Merge(_session.Cfg, j)))),
                Ring = (sound, who) => PlayLogged(sound, false, $"Uzaktan Zil ('{who}')", "remote"),
                Fire = who => PlayLogged(_live.FireSound, true, $"Uzaktan Yangın ('{who}')", "remote_fire_button"),
                Stop = _player.Stop,
                Talk = (who, audio, ready) =>
                {
                    _player.Talk(audio, _live, () => { ready(); Log.Write($"'{who}' telefondan canlı konuşuyor."); RingHistory.Add($"Canlı konuşma ('{who}')", "talk"); });
                    Log.Write($"'{who}' konuşmayı bitirdi.");
                },
                AskPairing = (name, decide) => BeginInvoke(new Action(() => { using (var d = new PairingDialog(name)) decide(d.ShowDialog() == DialogResult.Yes); })),
            }, ConfigStore.FilePath("paired_devices.json"));
            Remote.DevicesChanged += () => Later(FillDevices);

            // ----- Sayfalar -----
            Tabs.TabPages.Add(_home = new TabPage("Ana sayfa") { BackColor = Ui.Back });
            _settings = new SettingsTabs(_session, Tabs);
            Tabs.TabPages.Add(_remotePage = BuildRemote());
            Tabs.TabPages.Add(_historyPage = BuildHistory());
            BuildLocalSettings();
            var general = SettingsTabs.Page("Genel", _settings.GeneralTop);
            Tabs.TabPages.Add(general);

            var status = new Panel { Dock = DockStyle.Right, Width = 300, Padding = new Padding(24, 0, 24, 0) };
            _stSound = new StatusRow("Ses", () => Tabs.SelectedTab = _settings.Sound);
            _stPhone = new StatusRow("Telefon", () => Tabs.SelectedTab = _remotePage);
            _stPrayer = new StatusRow("Namaz vakitleri", () => Tabs.SelectedTab = _settings.Prayer);
            _stAuto = new StatusRow("Windows ile başlama", () => Tabs.SelectedTab = general);
            status.Controls.AddRange(new Control[] { _stAuto, _stPrayer, _stPhone, _stSound, HomeHeading("Durum") });
            var today = new Panel { Dock = DockStyle.Fill, Padding = new Padding(24, 0, 0, 8) };
            today.Controls.Add(_today); today.Controls.Add(HomeHeading("Bugünün zilleri"));
            _home.Controls.Add(today); _home.Controls.Add(status); _home.Controls.Add(_board);
            _today.CellColor = (i, col) => col != 2 ? (i.SubItems[2].Text == "Çaldı" ? Ui.Muted : (Color?)null) : i.SubItems[2].Text == "Çalmadı" ? Ui.Red : i.SubItems[2].Text == "Çaldı" ? Ui.Green : Ui.Muted;
            _history.CellColor = (i, col) => ((RingRecord)i.Tag).Success ? (Color?)null : Ui.Red;
            _devices.CellColor = (i, col) => col != 1 ? (Color?)null : ((PairedDevice)i.Tag).Online ? Ui.Green : Ui.Red;

            // ----- Çerçeve: solda menü, altında her sayfadan erişilen Durdur ve Yangın -----
            _stopButton = Ui.Button("Sesi durdur", () => { _player.Stop(); Log.Write("Ses durduruldu."); }, Ui.PineLight);
            var fire = Ui.Button("Yangın alarmı", () => { try { PlayLogged(_live.FireSound, true, "Yangın Butonu", "fire_button"); } catch (Exception ex) { Ui.Error("Ses çalınamadı: " + ex.Message); } }, Ui.Red);
            foreach (var b in new[] { _stopButton, fire }) { b.AutoSize = false; b.Font = Ui.Display(12f); }
            var content = new Panel { Dock = DockStyle.Fill };
            content.Controls.Add(Tabs); content.Controls.Add(_title); content.Controls.Add(_banner); content.Controls.Add(_statusLine);
            Controls.Add(content); Controls.Add(new SideMenu("Ceselsan\nZil Takip", Tabs, _stopButton, fire));
            _banner.Click += (s, e) => Tabs.SelectedTab = _settings.Sound;
            Tabs.SelectedIndexChanged += (s, e) => PageChanged();
            PageChanged(); FillDevices(); FillOutputs();

            // ----- Tepsi -----
            _tray.ContextMenuStrip = new ContextMenuStrip();
            _tray.ContextMenuStrip.Items.Add("Göster", null, (s, e) => ShowWindow());
            _tray.ContextMenuStrip.Items.Add("Sesi Durdur", null, (s, e) => _player.Stop());
            _tray.ContextMenuStrip.Items.Add("Çıkış", null, (s, e) => ExitApp());
            _tray.DoubleClick += (s, e) => ShowWindow();

            ResumeLayout(false);
            PerformAutoScale();
            var handle = Handle; // tepside başlarken de Invoke çalışsın
            _tick.Tick += (s, e) => Tick();
            Tick();
            ApplyLocal();
            if (!startServices) return;
            _tray.Visible = true;
            _tick.Start();
            _prayer.Start(() => _live);
            _scheduler.Start();
            Remote.Start();
            SystemEvents.PowerModeChanged += OnPower;
            Log.Write($"Program başladı (sürüm {Application.ProductVersion}).");
            _hideFirst = startInTray;
        }

        bool _hideFirst;
        protected override void SetVisibleCore(bool value)
        {
            if (_hideFirst) { _hideFirst = false; value = false; }
            base.SetVisibleCore(value);
        }

        void Later(Action a) { try { if (IsHandleCreated && !IsDisposed) BeginInvoke(a); } catch (InvalidOperationException) { /* kapanırken */ } }

        // ---------- Ses ----------
        void PlayLogged(string sound, bool fire, string label, string kind)
        {
            try
            {
                var cfg = _live;
                // WASAPI nesneleri arayüz iş parçacığında (STA) oluşturulursa çalma iş parçacığından erişilemeyebilir.
                Task.Run(() => _player.Play(sound, cfg, fire)).GetAwaiter().GetResult();
                Log.Write("Zil çalıyor: " + label);
                RingHistory.Add(label, kind);
            }
            catch (Exception ex)
            {
                Log.Write($"HATA: Ses çalınamadı ({label}): {ex.Message}");
                RingHistory.Add(label, kind, ex.Message);
                throw;
            }
        }

        void Ring(Occurrence o)
        {
            try { PlayLogged(o.Sound, false, o.Label, o.Kind); }
            catch (Exception ex) { Later(() => _tray.ShowBalloonTip(10000, "Zil çalınamadı!", $"{o.Label}: {ex.Message}", ToolTipIcon.Error)); }
        }

        void Missed(Occurrence o)
        {
            Log.Write($"HATA: Zil kaçırıldı: {o.At:dd.MM HH:mm} {o.Label} (bilgisayar uykudaydı ya da saat değişti).");
            RingHistory.Add(o.Label, o.Kind, $"Kaçırıldı ({o.At:HH:mm})");
        }

        void TestSound(string sound)
        {
            var cfg = _live;
            try { Task.Run(() => _player.Play(sound, cfg)).GetAwaiter().GetResult(); Log.Write("Test sesi çalınıyor."); }
            catch (Exception ex) { Ui.Error("Ses çalınamadı: " + ex.Message); }
        }

        // ---------- Ayarlar ----------
        void SaveLocal()
        {
            try { ConfigStore.Save(_session.Cfg); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { Ui.Error("Ayarlar diske kaydedilemedi: " + ex.Message); }
            _live = ConfigStore.Clone(_session.Cfg);
            _prayer.RetryNow();
            ApplyLocal();
        }

        /// <summary>Telefondan ya da kodla gelen ayarı devreye alır.</summary>
        void Adopt(AppConfig cfg) { _session.Cfg = cfg; SaveLocal(); _settings.Reload(); }

        void ApplyLocal()
        {
            TopMost = _live.Prayer.TopMost;
            var ok = !string.IsNullOrWhiteSpace(_live.DefaultSound) && File.Exists(_live.DefaultSound);
            _banner.Visible = !ok;
            _homeDirty = true;
            _banner.Text = string.IsNullOrWhiteSpace(_live.DefaultSound) ? "Zil sesi seçilmedi, ziller çalamaz. Seçmek için buraya tıklayın." : "Varsayılan zil sesi dosyası bulunamıyor. Yeniden seçmek için buraya tıklayın.";
        }

        void BuildLocalSettings()
        {
            _output.SelectedIndexChanged += (s, e) =>
            {
                if (_filling) return;
                _session.Cfg.OutputDevice = _output.SelectedIndex <= 0 ? null : (string)_output.SelectedItem;
                SaveLocal();
            };
            _output.DropDown += (s, e) => FillOutputs(); // sonradan takılan hoparlör de görünsün
            _settings.SoundTop.Controls.Add(SettingsTabs.Heading("Hoparlör"));
            _settings.SoundTop.Controls.Add(_output);

            _settings.GeneralTop.Controls.Add(Ui.Check("Pencere kapatılınca program saatin yanında çalışmaya devam etsin", _live.MinimizeToTray, v => { _session.Cfg.MinimizeToTray = v; SaveLocal(); }));
            _settings.GeneralTop.Controls.Add(Ui.Check("Bilgisayar boşta kalınca uyumasın (uyursa zil çalmaz, telefon bağlanamaz)", _live.KeepAwake, v => { _session.Cfg.KeepAwake = v; SaveLocal(); WindowsSetup.KeepAwake(v); }));
            CheckBox auto = null;
            var busy = false;
            auto = Ui.Check("Windows ile birlikte başlasın ve kapanırsa 1 dakika içinde kendini yeniden açsın", WindowsSetup.AutostartEnabled, v =>
            {
                if (busy) return;
                try { WindowsSetup.SetAutostart(v); _session.Cfg.StartWithWindows = v; SaveLocal(); }
                catch (Exception ex) { Ui.Error("Ayarlanamadı: " + ex.Message); busy = true; auto.Checked = WindowsSetup.AutostartEnabled; busy = false; }
            });
            _settings.GeneralTop.Controls.Add(auto);
            _settings.GeneralTop.Controls.Add(SettingsTabs.Heading("Ayarları taşı"));
            _settings.GeneralTop.Controls.Add(Ui.Row(Ui.Button("Ayarları kodla paylaş", ExportConfig), Ui.Button("Kodla ayar al", ImportConfig)));
            _settings.GeneralTop.Controls.Add(Ui.Text("Bütün zilleri, namaz ve tatil ayarlarını aynı ağdaki başka bir bilgisayara ya da telefona taşır.", Ui.Muted));
            _settings.GeneralTop.Controls.Add(SettingsTabs.Heading("Program kayıtları"));
            _settings.GeneralTop.Controls.Add(Ui.Button("Kayıt klasörünü aç", () => Process.Start("explorer.exe", Log.Dir)));
        }

        void FillOutputs()
        {
            _filling = true;
            List<string> names;
            try { names = Task.Run(() => AudioPlayer.Devices()).GetAwaiter().GetResult(); } catch (Exception ex) { names = new List<string>(); Log.Write("HATA: Hoparlörler listelenemedi: " + ex.Message); }
            var saved = _session.Cfg.OutputDevice;
            _output.Items.Clear();
            _output.Items.Add(SystemDefault);
            _output.Items.AddRange(names.ToArray());
            var i = saved == null ? 0 : names.FindIndex(n => AudioPlayer.NameMatches(saved, n)) + 1;
            if (i == 0 && saved != null) i = _output.Items.Add(saved); // takılı değil, ama seçim kaybolmasın
            _output.SelectedIndex = i;
            _filling = false;
        }

        void ExportConfig()
        {
            var code = Remote.CreateExportCode(_live);
            using (var d = new CodeDialog("Ayarları Kodla Paylaş", "Bu kodu, aynı ağdaki diğer cihazda \"Kod ile İçe Aktar\" ekranına girin. Kod 5 dakika ve tek kullanım geçerlidir.", code)) d.ShowDialog(this);
            Remote.CancelExportCode();
        }

        void ImportConfig()
        {
            using (var d = new AskCodeDialog("Kodla Ayar Al"))
            {
                JObject got = null; string host = null;
                d.Run = (code, status) => (got = Remote.ImportConfig(code, status, out host)) != null;
                if (d.ShowDialog(this) != DialogResult.OK || got == null) return;
                if (!Ui.Ask($"'{host}' cihazının zilleri, namaz ve tatil ayarları buradakilerin yerine geçecek. Devam edilsin mi?")) return;
                try { Adopt(ConfigStore.Merge(_session.Cfg, got)); Log.Write($"Ayarlar '{host}' cihazından alındı."); }
                catch (Exception ex) { Ui.Error("Gelen ayarlar geçersiz: " + ex.Message); }
            }
        }

        // ---------- İstatistik ----------
        TabPage BuildHistory()
        {
            var p = SettingsTabs.ListPage("Geçmiş", _history);
            _counts.Dock = DockStyle.Top; _counts.Padding = new Padding(0, 0, 0, 12);
            var title = SettingsTabs.Heading("Program kayıtları");
            title.Dock = DockStyle.Bottom; title.Padding = new Padding(0, 14, 0, 6);
            p.Controls.Add(_counts); p.Controls.Add(title); p.Controls.Add(_log);
            return p;
        }

        void FillHistory()
        {
            var all = RingHistory.Load();
            var ok = all.Where(r => r.Success).ToList();
            var today = DateTime.Today;
            var week = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
            _counts.Text = $"Bugün {ok.Count(r => r.Time.Date == today)}, bu hafta {ok.Count(r => r.Time >= week)}, bu ay {ok.Count(r => r.Time >= today.AddDays(1 - today.Day))} zil çaldı. Bu ay çalmayan: {all.Count(r => !r.Success && r.Time >= today.AddDays(1 - today.Day))}.";
            Ui.Fill(_history, all.OrderByDescending(r => r.Time).Take(300).Select(r => ((object)r,
                new[] { r.Time.ToString("dd.MM.yyyy HH:mm:ss", CultureInfo.InvariantCulture), r.Label, Kinds.TryGetValue(r.Kind ?? "", out var k) ? k : r.Kind, r.Success ? "Çaldı" : "Çalmadı: " + r.Error })));
        }

        // ---------- Uzaktan erişim ----------
        TabPage BuildRemote()
        {
            var p = SettingsTabs.ListPage("Uzaktan erişim", _devices,
                Ui.Button("Zili çal", () => Command("ring_now", "zil çaldırıldı")), Ui.Button("Yangın alarmı", () => Command("fire_button", "yangın sesi başlatıldı")),
                Ui.Button("Durdur", () => Command("stop", "ses durduruldu")), Ui.Button("Ayarlarını aç", OpenRemote),
                Ui.Button("Eşleştirmeyi kaldır", () => { if (Ui.Selected<PairedDevice>(_devices) is PairedDevice d && Ui.Ask($"'{d.Name}' eşleştirmesi kaldırılsın mı?")) Remote.Remove(d); }));
            var top = Ui.Row(
                Ui.Button("Telefonu bağla", () =>
                {
                    using (var d = new CodeDialog("Eşleştirme Kodu", "Telefondaki uygulamada \"Uzaktan\" sekmesine bu kodu girip Bağlan'a basın. İki cihaz aynı ağda (Wi-Fi) olmalı. Kod 5 dakika ve tek kullanım geçerlidir.", Remote.CreatePairCode()))
                    {
                        Action close = () => Later(() => { if (!d.IsDisposed) d.Close(); });
                        Remote.DevicesChanged += close;
                        d.ShowDialog(this);
                        Remote.DevicesChanged -= close;
                    }
                }, Ui.Green),
                Ui.Button("Kod girerek bağlan", () => { using (var d = new AskCodeDialog("Kod Girerek Bağlan") { Run = (c, st) => Remote.PairWithCode(c, st) != null }) d.ShowDialog(this); }),
                Ui.Button("Güvenlik duvarı izni ver", () =>
                {
                    if (!Ui.Ask("Windows Güvenlik Duvarı'nda yalnızca bu programa ve yalnızca yerel ağdan gelen bağlantılara izin verilecek. Windows yönetici onayı isteyecek. Devam edilsin mi?")) return;
                    Ui.Info(WindowsSetup.AllowFirewall() ? "İzin verildi. Telefon artık bu bilgisayara ulaşabilir." : "İzin verilemedi. Yönetici onayı gerekiyor.");
                }));
            top.Dock = DockStyle.Top; top.Padding = new Padding(0);
            var note = Ui.Text("Bağlı cihazlar sürekli yoklanır; ağ kopar ya da adres değişirse bağlantı kendiliğinden yeniden kurulur. Telefon bulunamıyorsa önce güvenlik duvarı izni verin.", Ui.Muted, maxWidth: 780);
            note.Dock = DockStyle.Top; note.Padding = new Padding(3, 4, 0, 14);
            p.Controls.Add(note); p.Controls.Add(top);
            return p;
        }

        void FillDevices()
        {
            var selected = _devices.SelectedItems.Count > 0 ? ((PairedDevice)_devices.SelectedItems[0].Tag).Token : null;
            Ui.Fill(_devices, Remote.Devices.Select(d => ((object)d,
                new[] { d.Name, d.Online ? "Bağlı" : "Ulaşılamıyor", d.LastSeen == default ? "-" : d.LastSeen.ToString("dd.MM HH:mm:ss", CultureInfo.InvariantCulture), d.Ip ?? "-" })));
            foreach (ListViewItem i in _devices.Items) i.Selected = ((PairedDevice)i.Tag).Token == selected;
            _homeDirty = true;
        }

        void Command(string cmd, string done)
        {
            if (!(Ui.Selected<PairedDevice>(_devices) is PairedDevice d)) return;
            Task.Run(() =>
            {
                try
                {
                    var r = Remote.Send(d, new JObject { ["cmd"] = cmd, ["sound"] = null });
                    Log.Write((bool?)r["ok"] == true ? $"'{d.Name}': {done}." : $"HATA: '{d.Name}' komutu reddetti: {r["error"]}");
                }
                catch (Exception ex) { Log.Write($"HATA: '{d.Name}': {ex.Message}"); }
            });
        }

        void OpenRemote() { if (Ui.Selected<PairedDevice>(_devices) is PairedDevice d) new RemoteForm(Remote, d).Show(this); }

        // ---------- Pencere ----------
        static Label HomeHeading(string text) { var l = SettingsTabs.Heading(text); l.Dock = DockStyle.Top; l.Padding = new Padding(6, 18, 0, 8); return l; }

        void PageChanged()
        {
            _title.Text = Tabs.SelectedTab.Text;
            _title.Visible = Tabs.SelectedTab != _home;
            _homeDirty = true;
            Tick();
        }

        void FillHome(DateTime now, List<Occurrence> today, Occurrence next)
        {
            var rang = RingHistory.Load().Where(r => r.Time.Date == now.Date).ToList();
            Ui.Fill(_today, today.Select(o =>
            {
                var r = rang.LastOrDefault(x => x.Label == o.Label && x.Kind == o.Kind && x.Time >= o.At.AddSeconds(-1));
                var state = o.At > now ? (next != null && o.At == next.At ? "Sıradaki" : "Bekliyor") : r == null ? "Kayıt yok" : r.Success ? "Çaldı" : "Çalmadı";
                return ((object)o, new[] { o.At.ToString("HH:mm", CultureInfo.InvariantCulture), o.Label, state });
            }));
            var i = today.FindIndex(o => o.At > now);
            if (i > 0) _today.EnsureVisible(Math.Min(today.Count - 1, i + 3));

            if (_banner.Visible) _stSound.Set(Ui.Red, "Zil sesi seçilmeli");
            else _stSound.Set(Ui.Green, $"{Ui.SoundText(_live.DefaultSound)}, %{Math.Round(_live.Volume * 100)}");
            var devices = Remote.Devices; var online = devices.Count(d => d.Online);
            if (devices.Count == 0) _stPhone.Set(Ui.Muted, "Eşleşmiş telefon yok");
            else _stPhone.Set(online > 0 ? Ui.Green : Ui.Red, online > 0 ? $"{online} cihaz bağlı" : "Telefona ulaşılamıyor");
            if (!_live.Prayer.Enabled) _stPrayer.Set(Ui.Muted, "Kapalı");
            else if (_session.TodayTimings(_live) == null) _stPrayer.Set(Ui.Red, "Alınamadı, yeniden deneniyor");
            else _stPrayer.Set(Ui.Green, $"{_live.Prayer.City} için güncel");
            var auto = WindowsSetup.AutostartEnabled;
            _stAuto.Set(auto ? Ui.Green : Ui.Muted, auto ? "Açık, kapanırsa yeniden açılır" : "Kapalı, açmak için tıklayın");
        }

        int _seconds, _minute = -1;
        bool _homeDirty = true;
        void Tick()
        {
            if (_board == null || _stAuto == null) return;
            var now = DateTime.Now;
            _stopButton.Fill = _player.Playing ? Ui.Brass : Ui.PineLight;
            _stopButton.Text = _player.Talking ? "Konuşmayı kes" : "Sesi durdur";
            _stopButton.TextColor = _player.Playing ? Ui.Ink : Color.White;
            if (Tabs.SelectedTab == _settings.Prayer) _settings.ShowTimings();
            if (Tabs.SelectedTab == _historyPage && _homeDirty) { _homeDirty = false; FillHistory(); }
            if (Tabs.SelectedTab == _home)
            {
                IDictionary<string, string> Timings(DateTime d) => _prayer.Get(_live.Prayer.City, _live.Prayer.Country, d);
                var today = Schedule.ForDay(_live, now.Date, Timings(now.Date)).OrderBy(o => o.At).ToList();
                var next = Schedule.Between(_live, now, now.AddDays(7), Timings).FirstOrDefault();
                var holiday = _live.Holidays.FirstOrDefault(h => h.Matches(now.Date));
                _board.Set(now, today, next, holiday == null || holiday.KeepSchedule ? null : $"Bugün tatil: {holiday.Label}");
                if (_homeDirty || _minute != now.Minute) { _homeDirty = false; _minute = now.Minute; FillHome(now, today, next); }
            }
            if (++_seconds % 15 == 0 && Visible) FillDevices();
        }

        void OnLog(string message)
        {
            if (IsHandleCreated) Later(() => ShowLog(message)); else ShowLog(message); // açılıştaki ayar uyarıları da görünsün
        }

        void ShowLog(string message)
        {
            if (_log.Lines.Length > 500) { _log.Select(0, _log.GetFirstCharIndexFromLine(200)); _log.ReadOnly = false; _log.SelectedText = ""; _log.ReadOnly = true; }
            _log.SelectionStart = _log.TextLength;
            _log.SelectionColor = message.StartsWith("HATA") ? Ui.Red : message.StartsWith("Zil çalıyor") ? Ui.Green : Ui.Muted;
            _log.AppendText($"{DateTime.Now:HH:mm:ss}  {message}\n");
            _log.ScrollToCaret();
            _statusLine.Text = $"{DateTime.Now:HH:mm}  {message}";
            _statusLine.ForeColor = message.StartsWith("HATA") ? Ui.Red : Ui.Muted;
            _homeDirty = true;
        }

        void OnPower(object s, PowerModeChangedEventArgs e) { if (e.Mode == PowerModes.Resume) { _prayer.RetryNow(); Remote.Refresh(); } }

        public void ShowWindow()
        {
            Show();
            if (WindowState == FormWindowState.Minimized) WindowState = FormWindowState.Normal;
            Activate();
        }

        public static string ExitFlag => ConfigStore.FilePath("bilerek_kapatildi");

        void ExitApp()
        {
            if (!Ui.Ask("Program kapanırsa ziller ÇALMAZ. Yine de kapatılsın mı?")) return;
            File.WriteAllText(ExitFlag, ""); // yeniden açma görevi bilerek yapılan çıkışı geri almasın
            _exiting = true;
            Close();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            if (!_exiting && e.CloseReason == CloseReason.UserClosing)
            {
                e.Cancel = true;
                if (_live.MinimizeToTray) { Hide(); Log.Write("Pencere gizlendi, program saatin yanında çalışmaya devam ediyor."); }
                else BeginInvoke(new Action(ExitApp));
                return;
            }
            base.OnFormClosing(e);
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                SystemEvents.PowerModeChanged -= OnPower;
                Log.Written -= OnLog;
                _tick.Dispose(); _scheduler?.Stop(); Remote?.Dispose(); _player.Stop();
                _tray.Visible = false; _tray.Dispose();
            }
            base.Dispose(disposing);
        }
    }

    class CodeDialog : FormDialog
    {
        public CodeDialog(string title, string text, string code) : base(title)
        {
            Wide(Ui.Text(text, maxWidth: 420));
            Wide(new Label { Text = code, AutoSize = true, Font = Ui.Display(34f), ForeColor = Ui.Green, Margin = new Padding(0, 8, 0, 8) });
            var close = Ui.Button("Kapat", () => DialogResult = DialogResult.OK);
            Wide(Ui.Row(Ui.Button("Kopyala", () => Clipboard.SetText(code)), close));
            CancelButton = close;
        }
    }

    class AskCodeDialog : FormDialog
    {
        public Func<string, Action<string>, bool> Run; // arka planda çalışır, true dönerse pencere kapanır

        public AskCodeDialog(string title) : base(title)
        {
            var code = new TextBox { Width = 220, Font = Ui.Display(15f) };
            var status = Ui.Text("Diğer cihazda gösterilen kodu girin.", Ui.Gray, maxWidth: 400);
            Button go = null;
            go = Ui.Button("Bağlan", async () =>
            {
                var c = code.Text.Replace(" ", "");
                if (c == "") return;
                go.Enabled = false;
                void Status(string t) { try { BeginInvoke(new Action(() => status.Text = t)); } catch (InvalidOperationException) { } }
                var ok = false;
                try { ok = await Task.Run(() => Run(c, Status)); } catch (Exception ex) { Status("Bağlanılamadı: " + ex.Message); }
                if (IsDisposed) return;
                go.Enabled = true;
                if (ok) DialogResult = DialogResult.OK;
            }, Ui.Green);
            Add("Kod:", code);
            Wide(status);
            Wide(Ui.Row(go, Ui.Button("Kapat", () => DialogResult = DialogResult.Cancel)));
            AcceptButton = go;
        }
    }

    /// <summary>
    /// Uzak cihazın ayarları. Değişiklikler hemen gönderilir; bağlantı koparsa cihaz geri gelene kadar
    /// en son hali yeniden denenir, hiçbir değişiklik kaybolmaz.
    /// </summary>
    class RemoteForm : Form
    {
        readonly RemoteControl _rc;
        readonly PairedDevice _device;
        readonly Label _status = new Label { Dock = DockStyle.Top, Height = 32, TextAlign = ContentAlignment.MiddleLeft, Padding = new Padding(28, 0, 0, 0), Font = Ui.Bold, ForeColor = Ui.Green, BackColor = Ui.Soft };
        readonly AutoResetEvent _changed = new AutoResetEvent(false);
        JObject _outgoing;
        volatile bool _closed;

        public RemoteForm(RemoteControl rc, PairedDevice d)
        {
            _rc = rc; _device = d;
            Text = $"Uzak Ayarlar - {d.Name}"; Font = Ui.Font; Icon = Ui.Icon; BackColor = Ui.Back; AutoScaleDimensions = new SizeF(96, 96); AutoScaleMode = AutoScaleMode.Dpi;
            ClientSize = new Size(1040, 640); StartPosition = FormStartPosition.CenterParent;
            Controls.Add(_status);
            _status.Text = "Ayarlar alınıyor...";
            Shown += (s, e) => new Thread(Work) { IsBackground = true, Name = "Uzak ayarlar" }.Start();
        }

        void Say(string t) => On(() => { if (_status.Text != t) _status.Text = t; });
        void On(Action a) { try { if (!_closed) BeginInvoke(a); } catch (InvalidOperationException) { } }

        void Work()
        {
            JObject raw = null;
            while (!_closed && raw == null)
                try
                {
                    var r = _rc.Send(_device, new JObject { ["cmd"] = "get_config" });
                    raw = r["data"] as JObject ?? throw new IOException((string)r["error"] ?? "geçersiz yanıt");
                    var cfg = ConfigStore.Parse(raw);
                    On(() => Build(cfg));
                }
                catch (Exception ex) { raw = null; Say($"{ex.Message} Yeniden deneniyor..."); if (ex is RemoteControl.RejectedException) return; Thread.Sleep(3000); }

            while (true)
            {
                _changed.WaitOne();
                JObject send;
                while ((send = Interlocked.Exchange(ref _outgoing, null)) != null)
                {
                    try
                    {
                        Say("Gönderiliyor...");
                        var r = _rc.Send(_device, new JObject { ["cmd"] = "set_config", ["config"] = send });
                        Say((bool?)r["ok"] == true ? $"Kaydedildi ({DateTime.Now:HH:mm:ss})" : "Cihaz ayarı kabul etmedi: " + r["error"]);
                    }
                    catch (RemoteControl.RejectedException ex) { Say(ex.Message); return; }
                    catch (Exception ex)
                    {
                        Interlocked.CompareExchange(ref _outgoing, send, null); // bu arada daha yenisi geldiyse o gider
                        Say($"{ex.Message} Değişiklik saklandı, yeniden deneniyor...");
                        if (_closed) { Log.Write($"HATA: '{_device.Name}' cihazına son ayar değişikliği gönderilemedi."); return; }
                        Thread.Sleep(3000);
                    }
                }
                if (_closed) return;
            }
        }

        void Build(AppConfig cfg)
        {
            var tabs = new Pages();
            var session = new ConfigSession { Cfg = cfg, Remote = true };
            session.Save = () => { Interlocked.Exchange(ref _outgoing, JObject.FromObject(session.Cfg)); _changed.Set(); };
            session.Test = sound => Task.Run(() =>
            {
                try { var r = _rc.Send(_device, new JObject { ["cmd"] = "ring_now", ["sound"] = sound == "default" ? null : sound }); Say((bool?)r["ok"] == true ? "Uzak cihazda test sesi çalıyor." : "Çalınamadı: " + r["error"]); }
                catch (Exception ex) { Say(ex.Message); }
            });
            new SettingsTabs(session, tabs);
            var title = new Label { Dock = DockStyle.Top, Height = 70, Padding = new Padding(28, 20, 0, 0), Font = Ui.Display(18f), ForeColor = Ui.Ink, Text = tabs.TabPages[0].Text };
            tabs.SelectedIndexChanged += (s, e) => title.Text = tabs.SelectedTab.Text;
            var content = new Panel { Dock = DockStyle.Fill };
            content.Controls.Add(tabs); content.Controls.Add(title);
            var menu = new SideMenu(_device.Name, tabs);
            foreach (var c in new Control[] { menu, content }) c.Scale(new SizeF(DeviceDpi / 96f, DeviceDpi / 96f)); // pencere açıldıktan sonra eklenenler kendiliğinden ölçeklenmez
            Controls.Add(menu);
            Controls.Add(content);
            content.BringToFront();
            _status.Text = $"'{_device.Name}' cihazına bağlandı. Değişiklikler anında gönderilir.";
        }

        protected override void OnFormClosed(FormClosedEventArgs e) { _closed = true; _changed.Set(); base.OnFormClosed(e); }
    }
}
