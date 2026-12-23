using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ZilTakip
{
    // JSON alan adları Python ve Android sürümleriyle aynıdır. Tanımadığımız alanlar
    // (ör. Android'in "start_on_boot"u) Extra'da taşınır ki uzaktan düzenlerken kaybolmasın.
    public abstract class JsonModel
    {
        [JsonExtensionData] public IDictionary<string, JToken> Extra = new Dictionary<string, JToken>();
    }

    public class BellEntry : JsonModel
    {
        [JsonProperty("id")] public string Id = Guid.NewGuid().ToString();
        [JsonProperty("label")] public string Label = "Zil";
        [JsonProperty("time")] public string Time = "08:00";
        [JsonProperty("days", ObjectCreationHandling = ObjectCreationHandling.Replace)] public List<int> Days = new List<int>(); // 0=Pazartesi
        [JsonProperty("sound")] public string Sound = "default";
        [JsonProperty("enabled")] public bool Enabled = true;
    }

    public class DailyVakit : JsonModel
    {
        [JsonProperty("enabled")] public bool Enabled;
        [JsonProperty("sound")] public string Sound;
    }

    public class FridayOffset : JsonModel
    {
        [JsonProperty("id")] public string Id = Guid.NewGuid().ToString();
        [JsonProperty("minutes")] public int Minutes = 15;
        [JsonProperty("direction")] public string Direction = "before";
        [JsonProperty("label")] public string Label = "";
        [JsonProperty("sound")] public string Sound;
        [JsonProperty("enabled")] public bool Enabled = true;

        [JsonIgnore] public bool After => Direction == "after";
        [JsonIgnore] public string DisplayLabel => string.IsNullOrWhiteSpace(Label)
            ? $"Cuma Namazı - {Minutes} dk {(After ? "sonra" : "kala")}" : Label;
    }

    public class PrayerTimes : JsonModel
    {
        [JsonProperty("enabled")] public bool Enabled = true;
        [JsonProperty("city")] public string City = "İstanbul";
        [JsonProperty("country")] public string Country = "Turkey";
        [JsonProperty("daily")] public Dictionary<string, DailyVakit> Daily;
        [JsonProperty("friday_offsets")] public List<FridayOffset> FridayOffsets;
        [JsonProperty("en_ustte_goster")] public bool TopMost;
    }

    public class Holiday : JsonModel
    {
        [JsonProperty("date")] public string Date = ""; // YYYY-AA-GG
        [JsonProperty("label")] public string Label = "";
        [JsonProperty("yearly")] public bool Yearly;
        [JsonProperty("ring")] public bool Ring;
        [JsonProperty("ring_time")] public string RingTime;
        [JsonProperty("ring_sound")] public string RingSound;
        [JsonProperty("keep_schedule")] public bool KeepSchedule;

        public bool Matches(DateTime day) =>
            Date == day.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            || (Yearly && Date.Length >= 10 && Date.Substring(5) == day.ToString("MM-dd", CultureInfo.InvariantCulture));
    }

    public class AppConfig : JsonModel
    {
        [JsonProperty("output_device")] public string OutputDevice;
        [JsonProperty("default_sound")] public string DefaultSound;
        [JsonProperty("volume")] public double Volume = 1.0;
        [JsonProperty("entries", ObjectCreationHandling = ObjectCreationHandling.Replace)] public List<BellEntry> Entries = new List<BellEntry>();
        [JsonProperty("prayer_times")] public PrayerTimes Prayer = new PrayerTimes();
        [JsonProperty("minimize_to_tray")] public bool MinimizeToTray = true;
        [JsonProperty("start_with_windows")] public bool StartWithWindows;
        [JsonProperty("keep_awake")] public bool KeepAwake = true;
        [JsonProperty("holidays", ObjectCreationHandling = ObjectCreationHandling.Replace)] public List<Holiday> Holidays = new List<Holiday>();
        [JsonProperty("fire_button_sound")] public string FireSound;
    }

    public static class ConfigStore
    {
        public static readonly string[] VakitKeys = { "imsak", "gunes", "ogle", "ikindi", "aksam", "yatsi" };
        public static readonly Dictionary<string, string> VakitLabels = new Dictionary<string, string>
        {
            ["imsak"] = "İmsak", ["gunes"] = "Güneş", ["ogle"] = "Öğle",
            ["ikindi"] = "İkindi", ["aksam"] = "Akşam", ["yatsi"] = "Yatsı",
        };

        // Yalnızca bulunduğu bilgisayarda anlamlı alanlar: uzaktan/içe aktarmayla değişmez.
        static readonly string[] LocalOnly = { "output_device", "minimize_to_tray", "start_with_windows", "keep_awake" };

        public static string Dir
        {
            get
            {
                var d = Path.Combine(Environment.GetEnvironmentVariable("APPDATA")
                    ?? Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ZilTakipProgrami");
                Directory.CreateDirectory(d);
                return d;
            }
        }

        public static string FilePath(string name) => Path.Combine(Dir, name);

        public static bool TryTime(string s, out TimeSpan t)
        {
            t = default;
            if (!DateTime.TryParseExact((s ?? "").Trim(), new[] { "H:mm", "HH:mm" },
                CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)) return false;
            t = d.TimeOfDay;
            return true;
        }

        static string NormTime(string s) => TryTime(s, out var t) ? t.ToString(@"hh\:mm") : s;

        /// <summary>Eski sürümlerin şemalarını taşır, eksikleri tamamlar. Geçersiz veride istisna fırlatır.</summary>
        public static AppConfig Parse(JObject raw)
        {
            raw = (JObject)raw.DeepClone();
            Migrate(raw);
            foreach (var key in new[] { "entries", "holidays", "volume" }) // null gelirse varsayılana düş
                if (raw[key]?.Type == JTokenType.Null) raw.Remove(key);
            var c = raw.ToObject<AppConfig>();
            var p = c.Prayer ?? (c.Prayer = new PrayerTimes());
            p.Daily = p.Daily ?? new Dictionary<string, DailyVakit>();
            foreach (var k in VakitKeys)
                if (!p.Daily.TryGetValue(k, out var v) || v == null) p.Daily[k] = new DailyVakit();
            p.FridayOffsets = p.FridayOffsets ?? new List<FridayOffset>();
            p.City = p.City ?? "";
            if (string.IsNullOrWhiteSpace(p.Country)) p.Country = "Turkey";
            c.Volume = Math.Max(0, Math.Min(1, c.Volume));
            c.Entries.RemoveAll(e => e == null);
            c.Holidays.RemoveAll(h => h?.Date == null);
            foreach (var e in c.Entries)
            {
                e.Id = e.Id ?? Guid.NewGuid().ToString();
                e.Days = e.Days ?? new List<int>();
                e.Time = NormTime(e.Time);
            }
            foreach (var h in c.Holidays) h.RingTime = NormTime(h.RingTime);
            return c;
        }

        // Python config_store.complete_config ile aynı göçler: friday_prayer -> alerts -> vakitler/sela -> bugünkü şema.
        static void Migrate(JObject c)
        {
            var old = c["friday_prayer"] as JObject;
            c.Remove("friday_prayer");
            if (!(c["prayer_times"] is JObject pt)) c["prayer_times"] = pt = new JObject();
            if (pt["city"] == null && old?["city"] != null) pt["city"] = old["city"];
            if (pt["country"] == null && old?["country"] != null) pt["country"] = old["country"];
            if (!(pt["daily"] is JObject) || !(pt["friday_offsets"] is JArray))
            {
                var daily = new JObject();
                var friday = new JArray();
                bool On(JToken s) => (bool?)s["sesli"] == true || (bool?)s["gorsel"] == true;
                JObject Offset(JToken s, string minutesKey, string label, bool enabled) => new JObject
                {
                    ["id"] = Guid.NewGuid().ToString(), ["minutes"] = (int?)s[minutesKey] ?? 0,
                    ["direction"] = (string)s["direction"] ?? "before", ["label"] = label, ["enabled"] = enabled,
                    ["sound"] = (string)s["sound"] == "default" ? null : (string)s["sound"],
                };
                if (old?["offsets"] is JArray offs && offs.Count > 0)
                    foreach (var o in offs) friday.Add(Offset(o, "minutes", (string)o["label"] ?? "", (bool?)o["enabled"] ?? true));
                else if (pt["alerts"] is JArray alerts)
                    foreach (var a in alerts)
                    {
                        if ((bool?)a["friday_only"] == true)
                            friday.Add(Offset(a, "minutes", (string)a["label"] ?? "", (bool?)a["enabled"] ?? true));
                        else if (On(a) && VakitKeys.Contains((string)a["vakit"]))
                            daily[(string)a["vakit"]] = new JObject { ["enabled"] = (bool?)a["enabled"] ?? true, ["sound"] = a["sound"] };
                    }
                else if (pt["vakitler"] != null || pt["sela"] != null)
                {
                    foreach (var v in (pt["vakitler"] as JObject ?? new JObject()).Properties())
                        if (On(v.Value)) daily[v.Name] = new JObject { ["enabled"] = true, ["sound"] = v.Value["sound"] };
                    if (pt["sela"] is JObject sela && On(sela))
                        friday.Add(Offset(sela, "minutes_before", "Sela", (bool?)pt["cuma_sela"] ?? false));
                }
                else friday = JArray.FromObject(new[]
                {
                    new FridayOffset { Minutes = 30, Label = "Cuma Namazı - 30 dk kala" },
                    new FridayOffset { Minutes = 15, Label = "Cuma Namazı - 15 dk kala" },
                    new FridayOffset { Minutes = 30, Direction = "after", Enabled = false, Label = "Cuma Namazı Sonrası - Mesaiye Dönüş (30 dk sonra)" },
                });
                pt["daily"] = daily;
                pt["friday_offsets"] = friday;
            }
            foreach (var k in new[] { "vakitler", "sela", "cuma_sela", "alerts", "gorsel_sonrasi_sesli", "kerahat_hatirlat", "temkin_suresi_dk" })
                pt.Remove(k);
        }

        /// <summary>Uzaktan gelen ayarı mevcut ayarın üzerine işler: gelmeyen alanlar ve bu bilgisayara özgü alanlar korunur.</summary>
        public static AppConfig Merge(AppConfig current, JObject incoming)
        {
            var result = JObject.FromObject(current);
            foreach (var p in incoming.Properties())
            {
                if (LocalOnly.Contains(p.Name)) continue;
                if (p.Name == "prayer_times" && p.Value is JObject pt)
                    foreach (var q in pt.Properties()) { if (q.Name != "en_ustte_goster") result["prayer_times"][q.Name] = q.Value; }
                else result[p.Name] = p.Value;
            }
            return Parse(result);
        }

        public static AppConfig Clone(AppConfig c) => JObject.FromObject(c).ToObject<AppConfig>();

        public static AppConfig Load(Action<string> log)
        {
            var path = FilePath("config.json");
            if (!File.Exists(path) && !File.Exists(path + ".bak")) return Parse(new JObject());
            foreach (var p in new[] { path, path + ".bak" })
            {
                try
                {
                    var c = Parse(JObject.Parse(File.ReadAllText(p, Encoding.UTF8)));
                    if (p != path) log("UYARI: Ayar dosyası bozuktu, son yedekten geri yüklendi.");
                    return c;
                }
                catch (Exception ex) { log($"HATA: {Path.GetFileName(p)} okunamadı: {ex.Message}"); }
                try { if (File.Exists(p)) File.Copy(p, FilePath($"config.bozuk-{DateTime.Now:yyyyMMdd-HHmmss}.json"), true); } catch (IOException) { }
            }
            log("HATA: Ayarlar okunamadı, varsayılanlarla açıldı. Bozuk dosya ayar klasöründe saklandı.");
            return Parse(new JObject());
        }

        public static void Save(AppConfig c) => WriteAtomic(FilePath("config.json"), JsonConvert.SerializeObject(c, Formatting.Indented), true);

        /// <summary>Elektrik kesilse bile dosya ya eski ya yeni haliyle kalır.</summary>
        public static void WriteAtomic(string path, string text, bool backup = false)
        {
            var tmp = path + ".tmp";
            using (var fs = new FileStream(tmp, FileMode.Create, FileAccess.Write))
            {
                var bytes = new UTF8Encoding(false).GetBytes(text);
                fs.Write(bytes, 0, bytes.Length);
                fs.Flush(true);
            }
            if (File.Exists(path)) File.Replace(tmp, path, backup ? path + ".bak" : null);
            else File.Move(tmp, path);
        }
    }

    public static class Log
    {
        static readonly object Gate = new object();
        public static event Action<string> Written;
        public static string Dir { get { var d = ConfigStore.FilePath("logs"); Directory.CreateDirectory(d); return d; } }

        public static void Write(string message)
        {
            lock (Gate)
            {
                try
                {
                    var path = Path.Combine(Dir, "zil_takip.log");
                    if (File.Exists(path) && new FileInfo(path).Length > 1_000_000)
                    {
                        File.Delete(path + ".3");
                        for (var i = 2; i >= 1; i--) if (File.Exists($"{path}.{i}")) File.Move($"{path}.{i}", $"{path}.{i + 1}");
                        File.Move(path, path + ".1");
                    }
                    File.AppendAllText(path, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {message}\r\n");
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { } // log yazılamaması zili durdurmasın
            }
            Written?.Invoke(message);
        }
    }

    public class RingRecord
    {
        [JsonProperty("time")] public DateTime Time;
        [JsonProperty("label")] public string Label;
        [JsonProperty("kind")] public string Kind;
        [JsonProperty("success")] public bool Success = true;
        [JsonProperty("error", NullValueHandling = NullValueHandling.Ignore)] public string Error;
    }

    public static class RingHistory
    {
        const int MaxEntries = 5000;
        static readonly object Gate = new object();
        static string FilePath => ConfigStore.FilePath("ring_history.jsonl");

        public static void Add(string label, string kind, string error = null)
        {
            lock (Gate)
            {
                try
                {
                    File.AppendAllText(FilePath, JsonConvert.SerializeObject(
                        new RingRecord { Time = DateTime.Now, Label = label, Kind = kind, Success = error == null, Error = error },
                        new JsonSerializerSettings { DateFormatString = "yyyy-MM-ddTHH:mm:ss" }) + "\n");
                    if (new FileInfo(FilePath).Length > 5_000_000)
                        ConfigStore.WriteAtomic(FilePath, string.Join("\n", ((IEnumerable<string>)File.ReadAllLines(FilePath)).Reverse().Take(MaxEntries).Reverse()) + "\n");
                }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException) { }
            }
        }

        public static List<RingRecord> Load()
        {
            var list = new List<RingRecord>();
            lock (Gate)
            {
                if (!File.Exists(FilePath)) return list;
                foreach (var line in File.ReadAllLines(FilePath))
                    try { if (line.Trim() != "") list.Add(JsonConvert.DeserializeObject<RingRecord>(line)); }
                    catch (JsonException) { }
            }
            return list;
        }
    }
}
