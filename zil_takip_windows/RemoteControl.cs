using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ZilTakip
{
    public class PairedDevice
    {
        [JsonProperty("peer_id")] public string PeerId = Guid.NewGuid().ToString("N");
        [JsonProperty("name")] public string Name = "Bilinmeyen Cihaz";
        [JsonProperty("token")] public string Token;
        [JsonProperty("last_known_ip")] public string Ip;
        [JsonProperty("control_port")] public int Port = RemoteControl.DefaultTcpPort;
        [JsonIgnore] public bool Online;
        [JsonIgnore] public DateTime LastSeen;
        [JsonIgnore] public int Misses;
        [JsonIgnore] public DateTime NextSearch;
        [JsonIgnore] public bool NeedsRefresh = true; // karşı taraf bizim güncel IP'mizi bilmiyor olabilir
    }

    /// <summary>Uygulamanın uzaktan komutlara verdiği karşılıklar. İstisna fırlatırsa karşı tarafa hata olarak döner.</summary>
    public class RemoteHost
    {
        public Func<AppConfig> GetConfig;
        public Action<JObject> SetConfig;
        public Action<string, string> Ring;  // ses, cihaz adı
        public Action<string> Fire;          // cihaz adı
        public Action Stop;
        public Action<string, Stream, Action> Talk; // cihaz adı, ham ses akışı, "hoparlör hazır" bildirimi; konuşma bitene kadar bloklar
        public Action<string, Action<bool>> AskPairing; // cihaz adı, karar
    }

    /// <summary>
    /// Android ve Python sürümleriyle aynı protokol: UDP 47601 keşif/eşleştirme, TCP 47602 satır satır JSON komut.
    /// Bağlantının sürekliliği burada sağlanır: dinleyiciler ölmez, cihazlar düzenli yoklanır, adres değişince iki taraf da tazelenir.
    /// </summary>
    public class RemoteControl : IDisposable
    {
        public const int DefaultUdpPort = 47601, DefaultTcpPort = 47602;
        const int ApprovalSeconds = 30, SearchSeconds = 20, MaxLine = 8 * 1024 * 1024;
        static readonly TimeSpan CodeLife = TimeSpan.FromMinutes(5);

        // Testte iki uç aynı bilgisayarda çalışabilsin diye değiştirilebilir.
        public int UdpPort = DefaultUdpPort, PeerUdpPort = DefaultUdpPort, TcpPort = DefaultTcpPort;
        public TimeSpan ProbeInterval = TimeSpan.FromSeconds(15);

        readonly RemoteHost _host;
        readonly string _path;
        readonly object _gate = new object();
        readonly List<PairedDevice> _devices = new List<PairedDevice>();
        readonly AutoResetEvent _wake = new AutoResetEvent(false);
        Socket _udp;
        TcpListener _tcp;
        volatile bool _stop;
        long _rebindAt; // bilerek kapattığımız dinleyiciler hata sayılmasın

        string _pairCode, _exportCode; DateTime _pairUntil, _exportUntil; int _wrongCodes;
        JObject _exportConfig;
        string _pendingKey; // onay bekleyen istek: kod|adres

        public string DeviceName = Environment.MachineName;
        public event Action DevicesChanged;

        public RemoteControl(RemoteHost host, string devicesPath)
        {
            _host = host; _path = devicesPath;
            try { if (File.Exists(_path)) _devices = (JsonConvert.DeserializeObject<List<PairedDevice>>(File.ReadAllText(_path)) ?? _devices).Where(d => d?.Token != null).ToList(); }
            catch (Exception ex) when (ex is IOException || ex is JsonException) { Log.Write("HATA: Eşleşmiş cihaz listesi okunamadı: " + ex.Message); }
        }

        public List<PairedDevice> Devices { get { lock (_gate) return _devices.ToList(); } }

        // ---------- Yaşam döngüsü ----------
        public void Start()
        {
            NetworkChange.NetworkAddressChanged += OnNetworkChanged;
            Run("Uzaktan UDP", () => KeepAlive("UDP", ListenUdp));
            Run("Uzaktan TCP", () => KeepAlive("TCP", ListenTcp));
            Run("Cihaz yoklama", Monitor);
        }

        public void Dispose()
        {
            _stop = true;
            NetworkChange.NetworkAddressChanged -= OnNetworkChanged;
            CloseListeners();
            _wake.Set();
        }

        void OnNetworkChanged(object s, EventArgs e) => Refresh();

        /// <summary>Ağ değişti ya da bilgisayar uykudan döndü: dinleyicileri yeniden kur, cihazları hemen yokla.</summary>
        public void Refresh()
        {
            lock (_gate) foreach (var d in _devices) { d.NeedsRefresh = true; d.NextSearch = DateTime.MinValue; }
            Interlocked.Exchange(ref _rebindAt, DateTime.UtcNow.Ticks);
            CloseListeners();
            _wake.Set();
        }

        void CloseListeners()
        {
            try { _udp?.Close(); } catch (SocketException) { }
            try { _tcp?.Stop(); } catch (SocketException) { }
        }

        static void Run(string name, Action a) => new Thread(() => a()) { IsBackground = true, Name = name }.Start();

        void KeepAlive(string name, Action listen)
        {
            var failing = false;
            while (!_stop)
            {
                try { listen(); failing = false; }
                catch (Exception ex)
                {
                    if (_stop) return;
                    if (DateTime.UtcNow.Ticks - Interlocked.Read(ref _rebindAt) < TimeSpan.TicksPerSecond * 2) failing = false;
                    else if (!failing) { failing = true; Log.Write($"HATA: Uzaktan erişim ({name}) dinleyicisi durdu, yeniden kuruluyor: {ex.Message}"); }
                    Thread.Sleep(failing ? 3000 : 300);
                }
            }
        }

        // ---------- UDP: keşif ve eşleştirme ----------
        static Socket NewUdp(IPAddress bind, int port)
        {
            var s = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp) { EnableBroadcast = true };
            // Windows, yanıtımız ulaşmadığında bir sonraki okumada "bağlantı sıfırlandı" hatası verir (WSAECONNRESET);
            // eski sürümün dinleyicisi bu yüzden kalıcı olarak ölüyordu. SIO_UDP_CONNRESET ile kapatılır.
            s.IOControl(unchecked((int)0x9800000C), new byte[4], null);
            s.Bind(new IPEndPoint(bind, port));
            return s;
        }

        static byte[] Pack(object o) => Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(o) + "\n");

        static JObject Unpack(byte[] b, int n)
        {
            try { return JObject.Parse(Encoding.UTF8.GetString(b, 0, n)); } catch (JsonException) { return null; }
        }

        void ListenUdp()
        {
            using (var s = NewUdp(IPAddress.Any, UdpPort))
            {
                _udp = s;
                var buf = new byte[65536];
                while (!_stop)
                {
                    EndPoint ep = new IPEndPoint(IPAddress.Any, 0);
                    int n;
                    try { n = s.ReceiveFrom(buf, ref ep); }
                    catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset || ex.SocketErrorCode == SocketError.MessageSize) { continue; }
                    var msg = Unpack(buf, n);
                    if (msg == null) continue;
                    try { HandleUdp(msg, (IPEndPoint)ep); }
                    catch (Exception ex) { Log.Write("Eşleştirme mesajı işlenemedi: " + ex.Message); }
                }
            }
        }

        void Reply(object o, IPEndPoint to)
        {
            try { _udp.SendTo(Pack(o), to); }
            catch (Exception ex) when (ex is SocketException || ex is ObjectDisposedException) { }
        }

        void HandleUdp(JObject msg, IPEndPoint from)
        {
            var code = (string)msg["code"];
            var name = (string)msg["name"] ?? "Bilinmeyen Cihaz";
            switch ((string)msg["type"])
            {
                case "locate_request":
                    PairedDevice known;
                    lock (_gate) known = _devices.FirstOrDefault(d => d.Token == (string)msg["token"]);
                    if (known != null) Reply(new { v = 1, type = "locate_response", control_port = TcpPort, host_name = DeviceName }, from);
                    break;

                case "pair_request":
                    var key = code + "|" + from;
                    lock (_gate)
                    {
                        if (_pendingKey == key) { Reply(new { v = 1, type = "pair_ack" }, from); return; } // ilk ack kaybolmuş
                        if (!CodeOk(ref _pairCode, _pairUntil, code)) return;
                        _pairCode = null;
                        _pendingKey = key;
                    }
                    Reply(new { v = 1, type = "pair_ack" }, from);
                    AskAndAnswer(name, from);
                    break;

                case "config_export_request":
                    // Kod burada tüketilmez, ayar TCP ile teslim edilince tüketilir: kaybolan ack yeniden istenebilir.
                    lock (_gate) if (!CodeOk(ref _exportCode, _exportUntil, code)) return;
                    Reply(new { v = 1, type = "config_export_ack", control_port = TcpPort, host_name = DeviceName }, from);
                    break;
            }
        }

        bool CodeOk(ref string active, DateTime until, string given)
        {
            if (active == null) return false;
            if (DateTime.UtcNow > until) { active = null; return false; }
            if (active == given) return true;
            if (++_wrongCodes >= 50) { active = null; Log.Write("UYARI: Çok sayıda yanlış kod denendi, kod iptal edildi."); }
            return false;
        }

        void AskAndAnswer(string name, IPEndPoint from)
        {
            var decided = 0;
            void Decide(bool ok)
            {
                if (Interlocked.Exchange(ref decided, 1) != 0) return;
                object answer = new { v = 1, type = "pair_response", approved = false };
                if (ok)
                {
                    var peer = new PairedDevice { Name = name, Token = Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"), Ip = from.Address.ToString(), Online = true, LastSeen = DateTime.Now, NeedsRefresh = false };
                    AddDevice(peer);
                    answer = new { v = 1, type = "pair_response", approved = true, host_name = DeviceName, token = peer.Token, control_port = TcpPort };
                    Log.Write($"'{name}' bu bilgisayarla eşleşti.");
                }
                Run("Eşleşme yanıtı", () =>
                {
                    // Tek UDP paketi kaybolursa telefon kendini eşleşmemiş sanırdı; karşı taraf fazlasını yok sayar.
                    for (var i = 0; i < 4; i++) { Reply(answer, from); Thread.Sleep(1000); }
                    lock (_gate) _pendingKey = null;
                });
            }
            Run("Eşleşme zaman aşımı", () => { Thread.Sleep(ApprovalSeconds * 1000); Decide(false); });
            _host.AskPairing(name, Decide);
        }

        static string NewCode()
        {
            using (var rng = new RNGCryptoServiceProvider())
            {
                var b = new byte[4];
                rng.GetBytes(b);
                return (10000000 + BitConverter.ToUInt32(b, 0) % 90000000).ToString();
            }
        }

        public string CreatePairCode() { lock (_gate) { _wrongCodes = 0; _pairUntil = DateTime.UtcNow + CodeLife; return _pairCode = NewCode(); } }
        public string CreateExportCode(AppConfig c) { lock (_gate) { _wrongCodes = 0; _exportUntil = DateTime.UtcNow + CodeLife; _exportConfig = JObject.FromObject(c); return _exportCode = NewCode(); } }
        public void CancelExportCode() { lock (_gate) { _exportCode = null; _exportConfig = null; } }

        // ---------- Cihaz listesi ----------
        void AddDevice(PairedDevice p)
        {
            lock (_gate)
            {
                // Yeniden kurulan telefonun ölü kaydını temizle; hâlâ yanıt veren kaydın anahtarını karşı taraf kullanıyor olabilir, ona dokunma.
                _devices.RemoveAll(d => d.Name == p.Name && d.Ip == p.Ip && !d.Online);
                _devices.Add(p);
                SaveDevices();
            }
            DevicesChanged?.Invoke();
        }

        void RemoveByToken(string token)
        {
            lock (_gate) { _devices.RemoveAll(d => d.Token == token); SaveDevices(); }
            DevicesChanged?.Invoke();
        }

        void SaveDevices()
        {
            try { ConfigStore.WriteAtomic(_path, JsonConvert.SerializeObject(_devices, Formatting.Indented)); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { Log.Write("HATA: Eşleşmiş cihazlar kaydedilemedi: " + ex.Message); }
        }

        public void Remove(PairedDevice p)
        {
            RemoveByToken(p.Token);
            Run("Eşleştirme kaldırma", () => { try { Send(p, new JObject { ["cmd"] = "unpair" }); } catch (Exception) { /* cihaz kapalıysa haber verilemez */ } });
        }

        void Seen(PairedDevice p, string ip)
        {
            bool changed;
            lock (_gate)
            {
                changed = !p.Online || p.Ip != ip;
                if (p.Ip != ip) { p.Ip = ip; if (_devices.Contains(p)) SaveDevices(); }
                p.Online = true; p.Misses = 0; p.LastSeen = DateTime.Now;
            }
            if (changed) DevicesChanged?.Invoke();
        }

        // ---------- Süreklilik: düzenli yoklama ----------
        void Monitor()
        {
            while (!_stop)
            {
                foreach (var d in Devices)
                {
                    if (_stop) return;
                    try { Probe(d); } catch (Exception ex) when (ex is SocketException || ex is IOException || ex is ObjectDisposedException) { }
                }
                _wake.WaitOne(ProbeInterval);
            }
        }

        void Probe(PairedDevice d)
        {
            var ip = d.Ip == null ? null : Ask(d, new[] { d.Ip }, 1500);
            if (ip == null && DateTime.Now >= d.NextSearch)
            {
                ip = Locate(d);
                // Kapalı bir telefon için ağı sürekli taramayalım.
                d.NextSearch = DateTime.Now.AddMinutes(ip == null ? 1 : 0);
            }
            if (ip == null)
            {
                if (++d.Misses >= 3 && d.Online) { d.Online = false; d.NeedsRefresh = true; DevicesChanged?.Invoke(); }
                return;
            }
            Seen(d, ip);
            if (!d.NeedsRefresh) return;
            // Kimlik doğrulamalı her bağlantı karşı tarafın kayıtlı IP'mizi güncellemesini sağlar; "ping"i tanımaması önemsizdir.
            try { SendTo(d, ip, new JObject { ["cmd"] = "ping" }, out _); d.NeedsRefresh = false; }
            catch (RejectedException) { d.NeedsRefresh = false; }
        }

        /// <summary>Verilen adreslere "bu anahtar sende mi?" diye sorar, yanıt verenin IP'sini döndürür.</summary>
        string Ask(PairedDevice d, IEnumerable<string> ips, int ms)
        {
            using (var s = NewUdp(IPAddress.Any, 0))
            {
                var data = Pack(new { v = 1, type = "locate_request", token = d.Token });
                var until = Environment.TickCount + ms;
                var buf = new byte[4096];
                for (var round = 0; round < 2; round++)
                {
                    foreach (var ip in ips) try { s.SendTo(data, new IPEndPoint(IPAddress.Parse(ip), PeerUdpPort)); } catch (SocketException) { }
                    var roundEnd = round == 0 ? until - ms / 2 : until;
                    for (int left; (left = roundEnd - Environment.TickCount) > 0;)
                    {
                        if (!s.Poll(left * 1000, SelectMode.SelectRead)) break;
                        EndPoint ep = new IPEndPoint(IPAddress.Any, 0);
                        var m = Unpack(buf, s.ReceiveFrom(buf, ref ep));
                        if ((string)m?["type"] != "locate_response") continue;
                        d.Port = (int?)m["control_port"] ?? DefaultTcpPort;
                        return ((IPEndPoint)ep).Address.ToString();
                    }
                }
                return null;
            }
        }

        string Locate(PairedDevice d)
        {
            using (var b = new Broadcaster(PeerUdpPort))
            {
                var data = Pack(new { v = 1, type = "locate_request", token = d.Token });
                for (var i = 0; i < 3; i++)
                {
                    b.Send(data);
                    var until = Environment.TickCount + 700;
                    while (b.Receive(until, out var m, out var ep))
                        if ((string)m["type"] == "locate_response")
                        {
                            d.Port = (int?)m["control_port"] ?? DefaultTcpPort;
                            return ep.Address.ToString();
                        }
                }
            }
            // Ekranı kapalı telefonlar ve bazı modemler yayın paketlerini süzer; aynı alt ağdaki adreslere tek tek sor.
            return Ask(d, Broadcaster.Neighbours(), 2000);
        }

        /// <summary>Yayını her ağ kartından ayrı ayrı gönderir. Windows tek kart seçer; VPN/sanal kart varsa yayın Wi-Fi'ye hiç çıkmayabilir.</summary>
        sealed class Broadcaster : IDisposable
        {
            readonly List<(Socket S, IPAddress Directed)> _socks = new List<(Socket, IPAddress)>();
            readonly int _port;
            readonly byte[] _buf = new byte[65536];

            public Broadcaster(int port)
            {
                _port = port;
                foreach (var (ip, mask) in Addresses())
                    try { _socks.Add((NewUdp(ip, 0), Combine(ip, mask))); } catch (SocketException) { }
                if (_socks.Count == 0) _socks.Add((NewUdp(IPAddress.Any, 0), IPAddress.Broadcast));
            }

            static IEnumerable<(IPAddress, IPAddress)> Addresses() =>
                from nic in NetworkInterface.GetAllNetworkInterfaces()
                where nic.OperationalStatus == OperationalStatus.Up && nic.NetworkInterfaceType != NetworkInterfaceType.Loopback
                from a in nic.GetIPProperties().UnicastAddresses
                where a.Address.AddressFamily == AddressFamily.InterNetwork && a.IPv4Mask != null && !a.IPv4Mask.Equals(IPAddress.Any)
                select (a.Address, a.IPv4Mask);

            static IPAddress Combine(IPAddress ip, IPAddress mask) =>
                new IPAddress(ip.GetAddressBytes().Zip(mask.GetAddressBytes(), (a, m) => (byte)(a | ~m)).ToArray());

            public static List<string> Neighbours() => Addresses()
                .Where(a => a.Item2.GetAddressBytes()[2] == 255 && !a.Item1.ToString().StartsWith("169.254.")) // yalnızca /24 ve daha küçük ağlar
                .SelectMany(a => { var p = a.Item1.GetAddressBytes(); return Enumerable.Range(1, 254).Select(i => $"{p[0]}.{p[1]}.{p[2]}.{i}"); })
                .Distinct().ToList();

            public void Send(byte[] data)
            {
                foreach (var (s, directed) in _socks)
                    foreach (var to in new[] { IPAddress.Broadcast, directed })
                        try { s.SendTo(data, new IPEndPoint(to, _port)); } catch (SocketException) { }
            }

            public bool Receive(int untilTick, out JObject msg, out IPEndPoint from)
            {
                msg = null; from = null;
                for (int left; (left = untilTick - Environment.TickCount) > 0;)
                {
                    var ready = _socks.Select(x => x.S).ToList();
                    Socket.Select(ready, null, null, left * 1000);
                    foreach (var s in ready)
                    {
                        EndPoint ep = new IPEndPoint(IPAddress.Any, 0);
                        try { msg = Unpack(_buf, s.ReceiveFrom(_buf, ref ep)); } catch (SocketException) { continue; }
                        from = (IPEndPoint)ep;
                        if (msg != null) return true;
                    }
                }
                return false;
            }

            public void Dispose() { foreach (var (s, _) in _socks) s.Close(); }
        }

        // ---------- Biz bağlanan taraf ----------
        /// <summary>Koda sahip cihazla eşleşir. Bloklar; arka planda çağırın.</summary>
        public PairedDevice PairWithCode(string code, Action<string> status)
        {
            using (var b = new Broadcaster(PeerUdpPort))
            {
                var req = Pack(new { v = 1, type = "pair_request", code, name = DeviceName });
                var until = Environment.TickCount + SearchSeconds * 1000;
                var acked = false;
                status("Aranıyor...");
                while (until - Environment.TickCount > 0)
                {
                    if (!acked) b.Send(req);
                    var step = Math.Min(until, Environment.TickCount + 2000);
                    while (b.Receive(step, out var m, out var ep))
                    {
                        if ((string)m["type"] == "pair_ack" && !acked)
                        {
                            acked = true;
                            step = until = Environment.TickCount + (ApprovalSeconds + 5) * 1000;
                            status("İstek ulaştı, karşı cihazda onay bekleniyor...");
                        }
                        else if ((string)m["type"] == "pair_response")
                        {
                            if ((bool?)m["approved"] != true || m["token"] == null) { status("Karşı cihaz isteği reddetti."); return null; }
                            var p = new PairedDevice { Name = (string)m["host_name"] ?? "Bilinmeyen Cihaz", Token = (string)m["token"], Ip = ep.Address.ToString(), Port = (int?)m["control_port"] ?? DefaultTcpPort, Online = true, LastSeen = DateTime.Now };
                            AddDevice(p);
                            status($"'{p.Name}' ile eşleşti.");
                            return p;
                        }
                    }
                }
                status(acked ? "Zaman aşımı - karşı cihazda onaylanmadı." : "Kod bulunamadı. İki cihaz aynı ağda mı, kodun süresi doldu mu?");
                return null;
            }
        }

        /// <summary>Koda sahip cihazın ayarlarını bir kereliğine alır. Bloklar.</summary>
        public JObject ImportConfig(string code, Action<string> status, out string hostName)
        {
            hostName = null;
            using (var b = new Broadcaster(PeerUdpPort))
            {
                var req = Pack(new { v = 1, type = "config_export_request", code, name = DeviceName });
                status("Aranıyor...");
                for (var i = 0; i < SearchSeconds / 2; i++)
                {
                    b.Send(req);
                    var step = Environment.TickCount + 2000;
                    while (b.Receive(step, out var m, out var ep))
                    {
                        if ((string)m["type"] != "config_export_ack") continue;
                        using (var c = new Line(ep.Address.ToString(), (int?)m["control_port"] ?? DefaultTcpPort))
                        {
                            c.Write(new JObject { ["type"] = "export_config", ["code"] = code });
                            var r = c.Read();
                            if ((bool?)r["ok"] != true || !(r["config"] is JObject cfg)) { status("Ayarlar alınamadı: " + ((string)r["error"] ?? "geçersiz yanıt")); return null; }
                            hostName = (string)r["host_name"] ?? "Bilinmeyen Cihaz";
                            return cfg;
                        }
                    }
                }
                status("Kod bulunamadı. İki cihaz aynı ağda mı, kodun süresi doldu mu?");
                return null;
            }
        }

        public class RejectedException : Exception { public RejectedException() : base("Cihaz eşleştirmeyi tanımıyor (karşı tarafta kaldırılmış olabilir).") { } }

        /// <summary>Komut gönderir. Kayıtlı adres yanıt vermezse cihazı ağda bulup yeniden dener.</summary>
        public JObject Send(PairedDevice p, JObject cmd)
        {
            var repeatable = (string)cmd["cmd"] == "get_config" || (string)cmd["cmd"] == "set_config" || (string)cmd["cmd"] == "stop";
            Exception last = null;
            for (var attempt = 0; attempt < 2; attempt++)
            {
                var ip = attempt == 0 && p.Ip != null ? p.Ip : Locate(p);
                if (ip == null) continue;
                var sent = false;
                try
                {
                    var r = SendTo(p, ip, cmd, out sent);
                    Seen(p, ip);
                    return r;
                }
                catch (Exception ex) when (ex is IOException || ex is SocketException || ex is JsonException || ex is RejectedException)
                {
                    last = ex;
                    // "Zil çal" gitmiş ama yanıtı kaybolmuşsa yeniden göndermek zili iki kez çaldırırdı.
                    if (sent && !repeatable) break;
                }
            }
            throw (Exception)(last as RejectedException) ?? new IOException(last == null ? "Cihaz ağda bulunamadı." : "Cihaza ulaşılamadı: " + last.Message, last);
        }

        static JObject SendTo(PairedDevice p, string ip, JObject cmd, out bool sent)
        {
            sent = false;
            using (var c = new Line(ip, p.Port))
            {
                c.Write(new JObject { ["type"] = "auth", ["token"] = p.Token });
                if ((bool?)c.Read()["ok"] != true) throw new RejectedException();
                var full = new JObject(cmd) { ["type"] = "cmd" };
                sent = true;
                c.Write(full);
                return c.Read();
            }
        }

        /// <summary>Satır satır JSON konuşan TCP bağlantısı.</summary>
        sealed class Line : IDisposable
        {
            readonly TcpClient _c;
            readonly Stream _s;

            public Line(string ip, int port)
            {
                _c = new TcpClient();
                var ar = _c.BeginConnect(ip, port, null, null);
                if (!ar.AsyncWaitHandle.WaitOne(3000)) { _c.Close(); throw new IOException("Bağlantı zaman aşımı."); }
                try { _c.EndConnect(ar); } catch { _c.Close(); throw; }
                _s = Setup(_c, 8000);
            }

            public Line(TcpClient c) { _c = c; _s = Setup(c, 30000); }

            static Stream Setup(TcpClient c, int ms)
            {
                c.NoDelay = true;
                var s = c.GetStream();
                s.ReadTimeout = ms; s.WriteTimeout = ms;
                return new BufferedStream(s, 8192);
            }

            public void Write(JObject o)
            {
                var b = Pack(o);
                _s.Write(b, 0, b.Length);
                _s.Flush();
            }

            public JObject Read()
            {
                var ms = new MemoryStream();
                for (int b; (b = _s.ReadByte()) != '\n'; ms.WriteByte((byte)b))
                {
                    if (b < 0) throw new IOException("Bağlantı karşı taraftan kapatıldı.");
                    if (ms.Length > MaxLine) throw new IOException("Mesaj çok büyük.");
                }
                return JObject.Parse(Encoding.UTF8.GetString(ms.ToArray()));
            }

            public NetworkStream Raw => _c.GetStream();
            public void Dispose() => _c.Close();
        }

        // ---------- Biz yönetilen taraf ----------
        void ListenTcp()
        {
            var l = new TcpListener(IPAddress.Any, TcpPort) { ExclusiveAddressUse = true };
            _tcp = l;
            try
            {
                l.Start(16);
                while (!_stop)
                {
                    TcpClient c;
                    try { c = l.AcceptTcpClient(); }
                    catch (SocketException ex) when (ex.SocketErrorCode == SocketError.ConnectionReset) { continue; }
                    Run("Uzaktan komut", () => Serve(c));
                }
            }
            finally { l.Stop(); }
        }

        void Serve(TcpClient client)
        {
            try
            {
                using (var c = new Line(client))
                {
                    var hello = c.Read();
                    if ((string)hello["type"] == "export_config")
                    {
                        JObject cfg = null;
                        lock (_gate) if (CodeOk(ref _exportCode, _exportUntil, (string)hello["code"])) { cfg = _exportConfig; _exportCode = null; _exportConfig = null; }
                        c.Write(cfg == null ? new JObject { ["ok"] = false, ["error"] = "Kod geçersiz ya da süresi dolmuş." }
                            : new JObject { ["ok"] = true, ["config"] = cfg, ["host_name"] = DeviceName });
                        if (cfg != null) Log.Write("Ayarlar kodla başka bir cihaza gönderildi.");
                        return;
                    }
                    if ((string)hello["type"] != "auth") return;
                    PairedDevice p;
                    lock (_gate) p = _devices.FirstOrDefault(d => d.Token == (string)hello["token"]);
                    c.Write(new JObject { ["ok"] = p != null });
                    if (p == null) return;
                    Seen(p, ((IPEndPoint)client.Client.RemoteEndPoint).Address.ToString());
                    var cmd = c.Read();
                    if ((string)cmd["cmd"] == "talk") Talk(c, p); else c.Write(Execute(cmd, p));
                }
            }
            catch (Exception ex) when (ex is IOException || ex is SocketException || ex is JsonException || ex is ObjectDisposedException || ex is InvalidOperationException)
            {
                if (!_stop) Log.Write("Uzaktan bağlantı yarıda kaldı: " + ex.Message);
            }
        }

        /// <summary>"ok" yanıtından sonra aynı bağlantıdan ham mikrofon sesi akar (16 kHz, 16 bit, tek kanal).</summary>
        void Talk(Line c, PairedDevice p)
        {
            var started = false;
            try
            {
                var audio = c.Raw;
                audio.ReadTimeout = 3000; // telefon sessizken de ses yollar; 3 sn hiç veri yoksa bağlantı kopmuştur
                _host.Talk(p.Name, audio, () => { c.Write(new JObject { ["ok"] = true }); started = true; });
            }
            catch (Exception ex)
            {
                if (started) Log.Write("HATA: Canlı konuşma kesildi: " + ex.Message);
                else c.Write(new JObject { ["ok"] = false, ["error"] = ex.Message });
            }
        }

        JObject Execute(JObject msg, PairedDevice p)
        {
            var ok = new JObject { ["ok"] = true };
            try
            {
                switch ((string)msg["cmd"])
                {
                    case "ping": return ok;
                    case "ring_now": _host.Ring((string)msg["sound"], p.Name); return ok;
                    case "fire_button": _host.Fire(p.Name); return ok;
                    case "stop": _host.Stop(); Log.Write($"'{p.Name}' zili uzaktan durdurdu."); return ok;
                    case "get_config": ok["data"] = JObject.FromObject(_host.GetConfig()); return ok;
                    case "set_config":
                        if (!(msg["config"] is JObject cfg)) return new JObject { ["ok"] = false, ["error"] = "Geçersiz ayar verisi." };
                        _host.SetConfig(cfg);
                        Log.Write($"'{p.Name}' ayarları uzaktan değiştirdi.");
                        return ok;
                    case "unpair":
                        RemoveByToken(p.Token);
                        Log.Write($"'{p.Name}' eşleştirmeyi kaldırdı.");
                        return ok;
                    default: return new JObject { ["ok"] = false, ["error"] = "Bilinmeyen komut: " + msg["cmd"] };
                }
            }
            catch (Exception ex) { return new JObject { ["ok"] = false, ["error"] = ex.Message }; }
        }
    }
}
