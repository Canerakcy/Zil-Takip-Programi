using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace ZilTakip
{
    /// <summary>
    /// Namaz vakitlerini ay ay indirir ve diskte saklar; internet kesilse de ay sonuna kadar vakitler elde kalır.
    /// Ağ erişimi arka plandadır, zamanlayıcıyı hiç bekletmez.
    /// </summary>
    public class PrayerService
    {
        // Diyanet'in "imsak"ı servisin "Fajr" alanıdır; servisin "Imsak" alanı bundan 10 dakika erkendir.
        static readonly Dictionary<string, string> Fields = new Dictionary<string, string>
        {
            ["imsak"] = "Fajr", ["gunes"] = "Sunrise", ["ogle"] = "Dhuhr", ["ikindi"] = "Asr", ["aksam"] = "Maghrib", ["yatsi"] = "Isha",
        };
        static readonly HttpClient Http = new HttpClient { Timeout = TimeSpan.FromSeconds(20) };

        readonly object _gate = new object();
        readonly string _path;
        readonly Func<string, Task<string>> _get;
        Dictionary<string, Dictionary<string, string>> _cache = new Dictionary<string, Dictionary<string, string>>();
        Timer _timer;
        DateTime _nextTry;
        bool _failing;

        public PrayerService(string cachePath, Func<string, Task<string>> get = null)
        {
            ServicePointManager.SecurityProtocol |= SecurityProtocolType.Tls12; // Windows 7'de varsayılan değil
            _path = cachePath;
            _get = get ?? (url => Http.GetStringAsync(url));
            try { if (File.Exists(_path)) _cache = JsonConvert.DeserializeObject<Dictionary<string, Dictionary<string, string>>>(File.ReadAllText(_path)) ?? _cache; }
            catch (Exception ex) when (ex is IOException || ex is JsonException) { }
        }

        static string Key(string city, string country, DateTime d) => $"{country}|{city.Trim()}|{d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}";

        public IDictionary<string, string> Get(string city, string country, DateTime day)
        {
            lock (_gate) return _cache.TryGetValue(Key(city, country, day), out var t) ? t : null;
        }

        public async Task FetchMonth(string city, string country, DateTime month)
        {
            var url = $"https://api.aladhan.com/v1/calendarByCity/{month.Year}/{month.Month}?city={Uri.EscapeDataString(city.Trim())}&country={Uri.EscapeDataString(country)}&method=13";
            var data = (JArray)JObject.Parse(await _get(url).ConfigureAwait(false))["data"];
            lock (_gate)
            {
                foreach (var d in data)
                {
                    var date = DateTime.ParseExact((string)d["date"]["gregorian"]["date"], "dd-MM-yyyy", CultureInfo.InvariantCulture);
                    _cache[Key(city, country, date)] = Fields.ToDictionary(f => f.Key, f => ((string)d["timings"][f.Value]).Split(' ')[0]);
                }
                var limit = DateTime.Today.AddDays(-2).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                foreach (var old in _cache.Keys.Where(k => string.CompareOrdinal(k.Substring(k.LastIndexOf('|') + 1), limit) < 0).ToList()) _cache.Remove(old);
                ConfigStore.WriteAtomic(_path, JsonConvert.SerializeObject(_cache));
            }
        }

        /// <summary>Bugünün ve 5 gün sonrasının vakitleri yoksa indirir; başarısızsa dakikada bir yeniden dener.</summary>
        public void Start(Func<AppConfig> config)
        {
            _timer = new Timer(async _ =>
            {
                try
                {
                    var cfg = config();
                    if (Schedule.NeedsTimings(cfg) && DateTime.Now >= _nextTry) await Ensure(cfg.Prayer.City, cfg.Prayer.Country, DateTime.Today).ConfigureAwait(false);
                }
                catch (Exception ex) { Log.Write("Namaz vakti hatası: " + ex.Message); }
                finally { try { _timer.Change(5000, Timeout.Infinite); } catch (ObjectDisposedException) { } }
            }, null, Timeout.Infinite, Timeout.Infinite);
            _timer.Change(500, Timeout.Infinite);
        }

        public async Task<bool> Ensure(string city, string country, DateTime today)
        {
            foreach (var day in new[] { today, today.AddDays(5) })
            {
                if (Get(city, country, day) != null) continue;
                try
                {
                    await FetchMonth(city, country, day).ConfigureAwait(false);
                    _failing = false;
                    Log.Write($"{city} için {day:MM.yyyy} namaz vakitleri alındı.");
                }
                catch (Exception ex)
                {
                    _nextTry = DateTime.Now.AddMinutes(1);
                    if (!_failing) Log.Write($"HATA: {city} için namaz vakitleri alınamadı, dakikada bir yeniden denenecek: {(ex.InnerException ?? ex).Message}");
                    _failing = true;
                    return Get(city, country, today) != null;
                }
            }
            return true;
        }

        public void RetryNow() => _nextTry = DateTime.MinValue;
    }
}
