using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ZilTakip
{
    static class Tests
    {
        static int _failed;
        static void Is(string name, object actual, object expected)
        {
            var ok = Equals(actual?.ToString(), expected?.ToString());
            if (!ok) _failed++;
            Console.WriteLine($"{(ok ? "OK  " : "HATA")} {name}" + (ok ? "" : $"\n       beklenen: {expected}\n       gelen:    {actual}"));
        }

        [STAThread]
        static int Main(string[] args)
        {
            Console.OutputEncoding = new UTF8Encoding(false);
            // Gerçek ayarlara asla dokunma.
            var dir = Path.Combine(Path.GetTempPath(), "ziltest-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            Environment.SetEnvironmentVariable("APPDATA", dir);
            try
            {
                if (args.FirstOrDefault() == "serve") { Serve(args); return 0; }
                if (args.FirstOrDefault() == "app") { App(int.Parse(args[1])); return 0; }
                if (args.FirstOrDefault() == "shots") { Shots(args[1]); return 0; }
                ConfigTests(); ScheduleTests(); PrayerTests(); MiscTests();
                Console.WriteLine(_failed == 0 ? "\nTÜM TESTLER GEÇTİ" : $"\n{_failed} TEST BAŞARISIZ");
                return _failed;
            }
            finally { try { Directory.Delete(dir, true); } catch (IOException) { } }
        }

        static AppConfig Cfg(params BellEntry[] e)
        {
            var c = ConfigStore.Parse(new JObject());
            c.Entries = e.ToList();
            return c;
        }
        static BellEntry Bell(string time, string label = null) => new BellEntry { Time = time, Label = label ?? time, Days = Enumerable.Range(0, 7).ToList() };
        static DateTime At(string s) => DateTime.Parse(s, System.Globalization.CultureInfo.InvariantCulture);

        static void ConfigTests()
        {
            var path = ConfigStore.FilePath("config.json");
            var c = Cfg(Bell("09:00", "Ders ğüşıöç"));
            c.Holidays.Add(new Holiday { Date = "2026-11-10", Yearly = true, Ring = true, RingTime = "09:05" });
            ConfigStore.Save(c); ConfigStore.Save(c);
            Is("ayar kaydet/oku", ConfigStore.Load(_ => { }).Entries[0].Label, "Ders ğüşıöç");
            Is("tatil tarihi değişmez", ConfigStore.Load(_ => { }).Holidays[0].Date, "2026-11-10");
            File.WriteAllBytes(path, File.ReadAllBytes(path).Take(60).ToArray());
            Is("yarım kalmış dosyada yedekten döner", ConfigStore.Load(_ => { }).Entries[0].Label, "Ders ğüşıöç");
            File.WriteAllBytes(path, new byte[500]);
            Is("sıfırlanmış dosyada yedekten döner", ConfigStore.Load(_ => { }).Entries[0].Label, "Ders ğüşıöç");
            Is("bozuk dosya saklanır", Directory.GetFiles(ConfigStore.Dir, "config.bozuk-*").Length > 0, true);

            Is("8:30 -> 08:30", ConfigStore.Parse(JObject.Parse("{entries:[{id:'a',time:'8:30',days:[0]}]}")).Entries[0].Time, "08:30");

            var old = ConfigStore.Parse(JObject.Parse("{friday_prayer:{city:'Ankara',offsets:[{minutes:20,direction:'after',label:'Dönüş',sound:'default'}]}}"));
            Is("ilk sürüm göçü", $"{old.Prayer.City} {old.Prayer.FridayOffsets[0].Minutes} {old.Prayer.FridayOffsets[0].After} {old.Prayer.FridayOffsets[0].Sound ?? "yok"}", "Ankara 20 True yok");
            var v3 = ConfigStore.Parse(JObject.Parse("{prayer_times:{city:'Bursa',vakitler:{ogle:{sesli:true,sound:'a.wav'}},sela:{sesli:true,minutes_before:45},cuma_sela:true}}"));
            Is("'vakitler' göçü", $"{v3.Prayer.Daily["ogle"].Enabled} {v3.Prayer.Daily["ogle"].Sound} {v3.Prayer.FridayOffsets.Single().Label} {v3.Prayer.FridayOffsets.Single().Minutes}", "True a.wav Sela 45");
            var v2 = ConfigStore.Parse(JObject.Parse("{prayer_times:{alerts:[{vakit:'aksam',sesli:true,sound:'b.wav'},{friday_only:true,minutes:10}]}}"));
            Is("'alerts' göçü", $"{v2.Prayer.Daily["aksam"].Sound} {v2.Prayer.FridayOffsets.Single().Minutes}", "b.wav 10");

            // Telefon output_device/minimize_to_tray göndermez; eskiden hoparlör seçimi bu yüzden sıfırlanıyordu.
            var pc = Cfg(Bell("09:00")); pc.OutputDevice = "Amfi"; pc.MinimizeToTray = false; pc.Prayer.TopMost = true;
            var merged = ConfigStore.Merge(pc, JObject.Parse("{volume:0.5,output_device:'Baska',entries:[{id:'x',label:'Yeni',time:'10:00',days:[0,1],sound:null,enabled:true}],prayer_times:{city:'İzmir'},start_on_boot:true}"));
            Is("uzaktan ayar yerel alanları korur", $"{merged.OutputDevice} {merged.MinimizeToTray} {merged.Prayer.TopMost}", "Amfi False True");
            Is("uzaktan ayar uygulanır", $"{merged.Volume} {merged.Entries.Single().Label} {merged.Prayer.City}", $"{0.5} Yeni İzmir");
            Is("bilinmeyen alan korunur", (bool)JObject.FromObject(merged)["start_on_boot"], true);
            Is("tam sayılar JSON'da tam sayı", JObject.FromObject(merged)["entries"][0]["days"][0].Type, JTokenType.Integer);
        }

        static void ScheduleTests()
        {
            IDictionary<string, string> none(DateTime d) => null;
            var log = new List<string>();
            BellScheduler Make(AppConfig c, string start, Func<DateTime, IDictionary<string, string>> t = null, string state = null) =>
                new BellScheduler(() => c, t ?? none, o => log.Add("çaldı " + o.Label), o => log.Add("kaçtı " + o.Label), At(start), state);
            string Take() { var s = string.Join(", ", log); log.Clear(); return s; }

            var c1 = Cfg(Bell("08:30"));
            var s1 = Make(c1, "2026-12-23 08:00:00");
            s1.Tick(At("2026-12-23 08:29:59")); Is("vakti gelmeden çalmaz", Take(), "");
            s1.Tick(At("2026-12-23 08:30:00")); s1.Tick(At("2026-12-23 08:30:01")); Is("tam vaktinde bir kez", Take(), "çaldı 08:30");
            c1.Entries[0].Time = "10:00"; s1.Tick(At("2026-12-23 10:00:00")); Is("çaldıktan sonra saati değişen zil yeniden çalar", Take(), "çaldı 08:30");
            s1.Tick(At("2026-12-23 09:59:58")); s1.Tick(At("2026-12-23 10:00:01")); Is("saat eşitlenince ikinci kez çalmaz", Take(), "");

            var s2 = Make(Cfg(Bell("08:30")), "2026-12-23 08:20:00");
            s2.Tick(At("2026-12-23 08:29:58")); s2.Tick(At("2026-12-23 08:31:10")); Is("70 sn takılmada geç de olsa çalar", Take(), "çaldı 08:30");
            var s3 = Make(Cfg(Bell("08:30"), Bell("09:10")), "2026-12-23 08:00:00");
            s3.Tick(At("2026-12-23 09:11:00")); Is("uykudan dönünce eskisi kaçtı, yenisi çalar", Take(), "kaçtı 08:30, çaldı 09:10");
            var s4 = Make(Cfg(Bell("00:01"), Bell("23:59")), "2026-12-23 23:58:30");
            s4.Tick(At("2026-12-24 00:00:30")); s4.Tick(At("2026-12-24 00:01:00")); Is("gece yarısı geçişi", Take(), "çaldı 23:59, çaldı 00:01");

            var state = ConfigStore.FilePath("t.txt");
            Make(Cfg(Bell("08:30")), "2026-12-23 08:29:50", null, state).Tick(At("2026-12-23 08:30:00")); Take();
            Make(Cfg(Bell("08:30")), "2026-12-23 08:30:40", null, state).Tick(At("2026-12-23 08:30:41")); Is("yeniden açılınca aynı zili tekrar çalmaz", Take(), "");
            Make(Cfg(Bell("08:30")), "2026-12-24 08:30:40", null, state).Tick(At("2026-12-24 08:30:41")); Is("çöküp açılınca az önceki zili çalar", Take(), "çaldı 08:30");

            var c5 = Cfg(Bell("08:30"));
            c5.Holidays.Add(new Holiday { Date = "2020-11-10", Yearly = true, Label = "Anma", Ring = true, RingTime = "09:05" });
            string Day(AppConfig c, string d, IDictionary<string, string> t = null) => string.Join(", ", Schedule.ForDay(c, At(d), t).OrderBy(o => o.At).Select(o => $"{o.At:HH:mm} {o.Label}"));
            Is("tatilde yalnız özel zil", Day(c5, "2026-11-10"), "09:05 Anma");
            c5.Holidays[0].KeepSchedule = true; Is("tatil + normal program", Day(c5, "2026-11-10"), "08:30 08:30, 09:05 Anma");
            Is("tatil dışı gün", Day(c5, "2026-11-11"), "08:30 08:30");

            var c6 = Cfg(); var t6 = ConfigStore.VakitKeys.ToDictionary(k => k, k => "13:05");
            c6.Prayer.Daily["ogle"].Enabled = true;
            Is("cuma: öğle + önce/sonra", Day(c6, "2026-12-25", t6), "12:35 Cuma Namazı - 30 dk kala, 12:50 Cuma Namazı - 15 dk kala, 13:05 Öğle");
            Is("perşembe: yalnız öğle", Day(c6, "2026-12-24", t6), "13:05 Öğle");
            Is("gün seçimi (Pazar=6)", Day(Cfg(new BellEntry { Time = "10:00", Label = "p", Days = { 6 } }), "2026-12-27"), "10:00 p");
        }

        static void PrayerTests()
        {
            string Month(int y, int m) => new JObject { ["data"] = new JArray(Enumerable.Range(1, DateTime.DaysInMonth(y, m)).Select(d => JObject.Parse(
                $"{{date:{{gregorian:{{date:'{d:00}-{m:00}-{y}'}}}},timings:{{Imsak:'06:37 (+03)',Fajr:'06:47 (+03)',Sunrise:'08:19 (+03)',Dhuhr:'13:08 (+03)',Asr:'15:26 (+03)',Maghrib:'17:47 (+03)',Isha:'19:14 (+03)'}}}}"))) }.ToString();
            var calls = 0; var online = false;
            Func<string, Task<string>> net = url => { calls++; if (!online) throw new IOException("ağ yok"); var p = new Uri(url).AbsolutePath.Split('/'); return Task.FromResult(Month(int.Parse(p[3]), int.Parse(p[4]))); };
            var path = ConfigStore.FilePath("v.json"); var today = DateTime.Today;
            var s = new PrayerService(path, net);
            Is("ağ yokken başarısız", s.Ensure("Ankara", "Turkey", today).Result, false);
            online = true;
            Is("ağ gelince yeniden dener", s.Ensure("Ankara", "Turkey", today).Result, true);
            Is("imsak = Fajr", s.Get("Ankara", "Turkey", today)["imsak"], "06:47");
            online = false;
            var again = new PrayerService(path, net);
            Is("yeniden açılınca internetsiz çalışır", again.Get("Ankara", "Turkey", today.AddDays(5))?["ogle"], "13:08");
        }

        static void MiscTests()
        {
            Is("31 karakterde kesik hoparlör adı eşleşir", AudioPlayer.NameMatches("Hoparlör (Realtek(R) Audio Devi", "Hoparlör (Realtek(R) Audio Device X)"), true);
            Is("farklı hoparlör eşleşmez", AudioPlayer.NameMatches("Hoparlör", "Hoparlör 2"), false);
            var a = new SingleInstance(51899); var b = new SingleInstance(51899);
            var shown = new ManualResetEventSlim(); a.ShowRequested += shown.Set;
            Is("ikinci kopya açılamaz", $"{a.Acquire()} {b.Acquire()}", "True False");
            SingleInstance.ShowRunning(51899); Is("ikinci kopya pencereyi öne getirir", shown.Wait(3000), true);
            a.Dispose();
            Is("görev XML'i geçerli", System.Xml.Linq.XDocument.Parse(WindowsSetup.WatchdogXml(@"C:\A & B\zil.exe").Substring(1 + "<?xml version=\"1.0\" encoding=\"UTF-16\"?>".Length)).Descendants().First(x => x.Name.LocalName == "Command").Value, @"C:\A & B\zil.exe");

            var wav = Path.Combine(ConfigStore.Dir, "sessiz.wav");
            using (var w = new NAudio.Wave.WaveFileWriter(wav, new NAudio.Wave.WaveFormat(44100, 16, 1))) w.Write(new byte[44100], 0, 44100); // 0,5 sn sessizlik
            var cfg = Cfg(); cfg.DefaultSound = wav;
            Is("silinmiş ses yerine varsayılan", AudioPlayer.ResolveSound(@"C:\yok.mp3", wav), wav);
            string Err(Action x) { try { x(); return "hata yok"; } catch (Exception ex) { return ex.GetType().Name; } }
            Is("ses seçilmemişse hata bildirir", Err(() => AudioPlayer.ResolveSound(null, null)), "FileNotFoundException");
            var devices = Task.Run(() => AudioPlayer.Devices()).Result;
            Console.WriteLine($"     ({devices.Count} hoparlör bulundu)");
            if (devices.Count == 0) return;
            var p = new AudioPlayer();
            Task.Run(() => p.Play(null, cfg)).Wait(); Is("ses başlar", p.Playing, true);
            Thread.Sleep(1500); Is("ses kendiliğinden biter", p.Playing, false);
            Task.Run(() => p.Play(null, cfg, true)).Wait(); Thread.Sleep(1800); Is("yangın sesi tekrar eder", p.Playing && p.FireActive, true);
            Is("normal zil yangını kesemez", Err(() => p.Play(null, cfg)), "FireActiveException");
            p.Stop(); Is("durdurulur", p.Playing, false);
            TalkTests(p, cfg);
        }

        static byte[] Tone(int from, int samples, double amp)
        {
            var b = new byte[samples * 2];
            for (var i = 0; i < samples; i++) BitConverter.GetBytes((short)(amp * 32767 * Math.Sin(2 * Math.PI * 3000 * (from + i) / 16000))).CopyTo(b, i * 2);
            return b;
        }

        static void TalkTests(AudioPlayer p, AppConfig cfg)
        {
            var live = new AudioPlayer.LiveSource(); var f = new float[160];
            live.Write(Tone(0, 800, .5), 800); live.Read(f, 0, 160); Is("50 ms birikince henüz başlamaz", f.All(x => x == 0), true);
            live.Write(Tone(800, 800, .5), 800); live.Read(f, 0, 160); Is("100 ms birikince başlar", f.Any(x => x != 0), true);
            for (var i = 0; i < 5; i++) live.Write(Tone(0, 1600, .5), 1600); Is("biriken ses atılır, geride kalmaz", live.BufferedMs <= 400, true);

            // Uçtan uca: gerçek TCP + gerçek hoparlör çıkışı. Çok kısık 3 kHz ton verilir, çıkış geri dinlenip gecikme ölçülür.
            var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); l.Start();
            var phone = new System.Net.Sockets.TcpClient(); phone.Connect((System.Net.IPEndPoint)l.LocalEndpoint);
            var server = l.AcceptTcpClient().GetStream(); server.ReadTimeout = 3000;
            var clock = System.Diagnostics.Stopwatch.StartNew(); double toneAt = -1, heardAt = -1;
            using (var cap = new NAudio.Wave.WasapiLoopbackCapture())
            {
                cap.DataAvailable += (s, e) =>
                {
                    var wf = cap.WaveFormat; int n = e.BytesRecorded / wf.BlockAlign; double re = 0, im = 0;
                    for (var i = 0; i < n; i++) { var x = BitConverter.ToSingle(e.Buffer, i * wf.BlockAlign); var a = 2 * Math.PI * 3000 * i / wf.SampleRate; re += x * Math.Cos(a); im += x * Math.Sin(a); }
                    if (n > 0 && toneAt >= 0 && heardAt < 0 && 2 * Math.Sqrt(re * re + im * im) / n > 0.002) heardAt = clock.Elapsed.TotalMilliseconds;
                };
                cap.StartRecording();
                var ready = new ManualResetEventSlim();
                var talk = Task.Run(() => p.Talk(server, cfg, ready.Set));
                Is("hoparlör konuşmaya hazır", ready.Wait(5000), true);
                Is("ikinci konuşan reddedilir", Task.Run(() => { try { p.Talk(new MemoryStream(), cfg, () => { }); return "kabul"; } catch (InvalidOperationException ex) { return ex.Message; } }).Result, "Şu anda başka biri konuşuyor.");
                var start = clock.ElapsedMilliseconds;
                for (var i = 0; i < 75; i++) // 1,5 sn: önce sessizlik, 25. parçadan sonra ton
                {
                    if (i == 25) toneAt = clock.Elapsed.TotalMilliseconds;
                    phone.GetStream().Write(Tone(i * 320, 320, i < 25 ? 0 : 0.01), 0, 640);
                    while (clock.ElapsedMilliseconds < start + (i + 1) * 20) Thread.Sleep(1);
                }
                phone.Close();
                Is("telefon kapatınca konuşma biter", talk.Wait(2000) && !p.Playing, true);
                cap.StopRecording();
            }
            Console.WriteLine($"     (ağdan hoparlöre gecikme: {heardAt - toneAt:0} ms)");
            Is("ses hoparlörden gerçekten çıkar", heardAt > 0, true);

            phone = new System.Net.Sockets.TcpClient(); phone.Connect((System.Net.IPEndPoint)l.LocalEndpoint);
            var cut = l.AcceptTcpClient().GetStream(); var on = new ManualResetEventSlim();
            var second = Task.Run(() => p.Talk(cut, cfg, on.Set)); on.Wait(5000);
            p.Stop(); Is("Durdur konuşmayı da keser", second.Wait(2000) && !p.Playing, true);
            l.Stop();
        }

        // ---------- interop_test.py için komut satırından yönetilen uç ----------
        static void Serve(string[] a)
        {
            var cfg = Cfg(Bell("09:00", "Zil ğüş")); cfg.OutputDevice = "Amfi";
            void Say(object o) { lock (Console.Out) Console.WriteLine(JsonConvert.SerializeObject(o)); }
            Log.Written += m => Say(new { log = m });
            var approve = true;
            var rc = new RemoteControl(new RemoteHost
            {
                GetConfig = () => cfg,
                SetConfig = j => cfg = ConfigStore.Merge(cfg, j),
                Ring = (s, who) => { if (s == "yok") throw new Exception("ses yok"); Say(new { ring = s ?? "varsayılan" }); },
                Fire = who => Say(new { fire = who }),
                Stop = () => Say(new { stopped = true }),
                Talk = (who, audio, ready) =>
                {
                    ready();
                    var b = new byte[4096]; long sum = 0, total = 0; var end = "bitti";
                    try { for (int n; (n = audio.Read(b, 0, b.Length)) > 0; total += n) for (var i = 0; i < n; i++) sum += b[i]; } catch (IOException) { end = "koptu"; }
                    Say(new { talk = end, total, sum });
                },
                AskPairing = (n, d) => d(approve),
            }, ConfigStore.FilePath("paired.json"))
            { UdpPort = int.Parse(a[1]), TcpPort = int.Parse(a[2]), PeerUdpPort = int.Parse(a[3]), DeviceName = "CSharp PC", ProbeInterval = TimeSpan.FromSeconds(1) };
            rc.Start();
            Say(new { ready = true });
            for (string line; (line = Console.ReadLine()) != null;)
            {
                var p = line.Split(new[] { ' ' }, 2);
                try
                {
                    switch (p[0])
                    {
                        case "code": Say(new { result = rc.CreatePairCode() }); break;
                        case "export": Say(new { result = rc.CreateExportCode(cfg) }); break;
                        case "approve": approve = p[1] == "1"; Say(new { result = approve }); break;
                        case "pair": Say(new { result = rc.PairWithCode(p[1], _ => { })?.Name }); break;
                        case "import": Say(new { result = rc.ImportConfig(p[1], _ => { }, out var host), host }); break;
                        case "send": Say(new { result = rc.Send(rc.Devices.Last(), JObject.Parse(p[1])) }); break;
                        case "devices": Say(new { result = rc.Devices.Select(d => new { d.Name, d.Online, d.Ip }) }); break;
                        case "badip": foreach (var d in rc.Devices) d.Ip = "127.0.0.9"; Say(new { result = true }); break;
                        case "refresh": rc.Refresh(); Say(new { result = true }); break;
                        case "cfg": Say(new { result = cfg }); break;
                    }
                }
                catch (Exception ex) { Say(new { error = ex.GetType().Name + ": " + ex.Message }); }
            }
            rc.Dispose();
        }

        // ---------- Asıl pencereyi (gizli) başka portta çalıştırır; programın açık bir kopyasıyla çakışmaz ----------
        static void App(int port)
        {
            var wav = Path.Combine(ConfigStore.Dir, "sessiz.wav");
            using (var w = new NAudio.Wave.WaveFileWriter(wav, new NAudio.Wave.WaveFormat(44100, 16, 1))) w.Write(new byte[44100], 0, 44100);
            var c = Cfg(); c.DefaultSound = wav; ConfigStore.Save(c);
            File.WriteAllText(ConfigStore.FilePath("paired_devices.json"), "[{peer_id:'p',name:'Deneme Telefon',token:'tok',last_known_ip:'127.0.0.1'}]");
            Log.Written += m => { lock (Console.Out) Console.WriteLine("  günlük: " + m); };
            using (var m = new MainForm(false))
            {
                m.Remote.UdpPort = port; m.Remote.PeerUdpPort = port; m.Remote.TcpPort = port + 1; m.Remote.Start();
                Task.Run(() => { Console.ReadLine(); m.BeginInvoke(new Action(Application.ExitThread)); });
                Console.WriteLine("hazır");
                Application.Run();
            }
            foreach (var r in RingHistory.Load()) Console.WriteLine($"  geçmiş: {r.Label} | {r.Kind} | {(r.Success ? "çaldı" : r.Error)}");
        }

        // ---------- Ekranların görüntüsünü alır (servisler kapalı) ----------
        static void Shots(string outDir)
        {
            Application.EnableVisualStyles();
            Directory.CreateDirectory(outDir);
            var c = Cfg(Bell("08:30", "1. Ders Başlangıcı"), Bell("09:10", "1. Teneffüs"), Bell("12:30", "Öğle Arası"), Bell("17:30", "Paydos"), Bell("18:15", "Etüt Başlangıcı"), Bell("19:45", "Etüt Bitişi"));
            c.DefaultSound = typeof(Tests).Assembly.Location; // yalnızca "dosya var" görünsün diye
            c.Entries.ForEach(e => e.Days = new List<int> { 0, 1, 2, 3, 4 });
            c.Entries[1].Enabled = false;
            c.Holidays.Add(new Holiday { Date = "2026-11-10", Label = "Atatürk'ü Anma", Yearly = true, Ring = true, RingTime = "09:05", KeepSchedule = true });
            c.Holidays.Add(new Holiday { Date = "2027-01-01", Label = "Yılbaşı", Yearly = true });
            ConfigStore.Save(c);
            File.WriteAllText(ConfigStore.FilePath("paired_devices.json"), "[{peer_id:'a',name:'Android Telefon',token:'t',last_known_ip:'192.168.1.24'}]");
            RingHistory.Add("1. Ders Başlangıcı", "entry"); RingHistory.Add("Öğle Arası", "entry", "Kaçırıldı (12:30)");
            void Shot(Form f, string name, int waitMs = 200)
            {
                f.StartPosition = FormStartPosition.Manual; f.Location = new Point(-4000, -4000); f.ShowInTaskbar = false; f.Show();
                for (var i = 0; i < waitMs / 20; i++) { Application.DoEvents(); Thread.Sleep(20); }
                using (var b = new Bitmap(f.Width, f.Height)) { f.DrawToBitmap(b, new Rectangle(Point.Empty, f.Size)); b.Save(Path.Combine(outDir, name + ".png")); }
            }
            using (var m = new MainForm(false))
            {
                var tabs = m.Tabs;
                for (var i = 0; i < tabs.TabCount; i++) { tabs.SelectedIndex = i; Shot(m, $"{i + 1}_{tabs.TabPages[i].Text.Replace(' ', '_')}"); }
            }
            // Uzak ayar penceresi gerçek bağlantı üzerinden: aynı bilgisayarda bir "telefon" ucu açılır.
            File.WriteAllText(ConfigStore.FilePath("uc.json"), "[{peer_id:'b',name:'PC',token:'t'}]");
            using (var phone = new RemoteControl(new RemoteHost { GetConfig = () => c }, ConfigStore.FilePath("uc.json")) { UdpPort = 48801, TcpPort = 48802, PeerUdpPort = 48803 })
            using (var pc = new RemoteControl(new RemoteHost(), ConfigStore.FilePath("yok.json")) { PeerUdpPort = 48801 })
            {
                phone.Start(); Thread.Sleep(300);
                Shot(new RemoteForm(pc, new PairedDevice { Name = "Android Telefon", Token = "t", Ip = "127.0.0.1", Port = 48802 }), "u1_uzak", 2000);
            }
            Shot(new EntryDialog(c.Entries[0], false), "d1_zil"); Shot(new FridayDialog(new FridayOffset(), false), "d2_cuma");
            Shot(new HolidayDialog(c.Holidays[0], false), "d3_tatil"); Shot(new PairingDialog("Android Telefon"), "d4_onay");
            Shot(new CodeDialog("Eşleştirme Kodu", "Telefondaki uygulamada \"Uzaktan\" sekmesine bu kodu girip Bağlan'a basın.", "48201753"), "d5_kod");
            Shot(new AskCodeDialog("Kod Girerek Bağlan"), "d6_kodgir");
        }
    }
}
