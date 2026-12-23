using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Threading;

namespace ZilTakip
{
    public class Occurrence
    {
        public DateTime At;
        public string Label, Sound, Kind;
    }

    public static class Schedule
    {
        /// <summary>Bir günün bütün zilleri. timings null ise namaz vakitleri henüz alınamamıştır.</summary>
        public static IEnumerable<Occurrence> ForDay(AppConfig cfg, DateTime day, IDictionary<string, string> timings)
        {
            day = day.Date;
            var holiday = cfg.Holidays.FirstOrDefault(h => h.Matches(day));
            if (holiday != null)
            {
                if (holiday.Ring && ConfigStore.TryTime(holiday.RingTime, out var ht))
                    yield return new Occurrence { At = day + ht, Label = string.IsNullOrWhiteSpace(holiday.Label) ? "Özel tatil zili" : holiday.Label, Sound = holiday.RingSound, Kind = "holiday" };
                if (!holiday.KeepSchedule) yield break;
            }
            var weekday = ((int)day.DayOfWeek + 6) % 7; // Pazartesi=0
            foreach (var e in cfg.Entries)
                if (e.Enabled && e.Days.Contains(weekday) && ConfigStore.TryTime(e.Time, out var t))
                    yield return new Occurrence { At = day + t, Label = e.Label, Sound = e.Sound, Kind = "entry" };

            if (!cfg.Prayer.Enabled || timings == null) yield break;
            foreach (var kv in cfg.Prayer.Daily)
                if (kv.Value.Enabled && timings.TryGetValue(kv.Key, out var s) && ConfigStore.TryTime(s, out var vt))
                    yield return new Occurrence { At = day + vt, Label = ConfigStore.VakitLabels.TryGetValue(kv.Key, out var l) ? l : kv.Key, Sound = kv.Value.Sound, Kind = "prayer" };
            if (weekday == 4 && timings.TryGetValue("ogle", out var os) && ConfigStore.TryTime(os, out var ogle))
                foreach (var o in cfg.Prayer.FridayOffsets)
                    if (o.Enabled)
                        yield return new Occurrence { At = day + ogle + TimeSpan.FromMinutes(o.After ? o.Minutes : -o.Minutes), Label = o.DisplayLabel, Sound = o.Sound, Kind = "friday" };
        }

        /// <summary>(from, to] aralığına düşen ziller, zaman sırasıyla.</summary>
        public static List<Occurrence> Between(AppConfig cfg, DateTime from, DateTime to, Func<DateTime, IDictionary<string, string>> timings)
        {
            var list = new List<Occurrence>();
            for (var d = from.Date; d <= to.Date; d = d.AddDays(1))
                list.AddRange(ForDay(cfg, d, timings(d)).Where(o => o.At > from && o.At <= to));
            return list.OrderBy(o => o.At).ToList();
        }

        public static bool NeedsTimings(AppConfig c) => c.Prayer.Enabled && c.Prayer.City.Trim() != ""
            && (c.Prayer.Daily.Values.Any(v => v.Enabled) || c.Prayer.FridayOffsets.Any(o => o.Enabled));
    }

    /// <summary>
    /// Her saniye "son kontrolden bu yana hangi zillerin vakti geldi?" diye bakar. Böylece
    /// takılma/uyku sırasında vakti geçen zil sessizce kaybolmaz: kısa gecikmede çalar,
    /// uzunsa "kaçırıldı" diye kaydedilir.
    /// </summary>
    public class BellScheduler
    {
        public static readonly TimeSpan Grace = TimeSpan.FromMinutes(2);

        readonly Func<AppConfig> _config;
        readonly Func<DateTime, IDictionary<string, string>> _timings;
        readonly Action<Occurrence> _ring, _missed;
        readonly string _statePath;
        DateTime _last, _holidayNotice;
        Thread _thread;
        volatile bool _stop;

        public BellScheduler(Func<AppConfig> config, Func<DateTime, IDictionary<string, string>> timings,
            Action<Occurrence> ring, Action<Occurrence> missed, DateTime now, string statePath = null)
        {
            _config = config; _timings = timings; _ring = ring; _missed = missed; _statePath = statePath;
            // Çöküp yeniden açılırsak son 2 dakikanın zili çalar, ama zaten çalmış olan tekrar çalmaz.
            _last = now - Grace;
            try
            {
                if (statePath != null && File.Exists(statePath)
                    && DateTime.TryParseExact(File.ReadAllText(statePath).Trim(), "s", CultureInfo.InvariantCulture, DateTimeStyles.None, out var fired)
                    && fired > _last && fired <= now) _last = fired;
            }
            catch (IOException) { }
        }

        public void Start()
        {
            _thread = new Thread(() =>
            {
                while (!_stop)
                {
                    try { Tick(DateTime.Now); } catch (Exception ex) { Log.Write("Zamanlayıcı hatası: " + ex.Message); }
                    Thread.Sleep(1000);
                }
            }) { IsBackground = true, Name = "Zamanlayıcı", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }

        public void Stop() => _stop = true;

        public void Tick(DateTime now)
        {
            if (now < _last)
            {
                // Saat az geri alındıysa (saat eşitleme) çalmış zilleri tekrar çalma; çok geri alındıysa yeni saate uy.
                if (_last - now > TimeSpan.FromMinutes(10)) _last = now;
                return;
            }
            var from = now - _last > TimeSpan.FromDays(1) ? now.AddDays(-1) : _last;
            var cfg = _config();
            var due = Schedule.Between(cfg, from, now, _timings);
            _last = now;
            if (due.Count > 0 && _statePath != null)
                try { File.WriteAllText(_statePath, due.Last().At.ToString("s", CultureInfo.InvariantCulture)); } catch (IOException) { }
            foreach (var o in due)
                if (now - o.At <= Grace) _ring(o); else _missed(o);

            if (_holidayNotice != now.Date)
            {
                _holidayNotice = now.Date;
                var h = cfg.Holidays.FirstOrDefault(x => x.Matches(now));
                if (h != null)
                    Log.Write($"Bugün tatil ({(h.Label == "" ? "Tatil günü" : h.Label)}) - normal program "
                        + (h.KeepSchedule ? "yine çalışacak" : "çalmayacak") + (h.Ring ? $", {h.RingTime} saatinde özel zil çalacak." : "."));
            }
        }
    }
}
