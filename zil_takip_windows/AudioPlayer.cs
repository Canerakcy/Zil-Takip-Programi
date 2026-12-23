using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using NAudio.CoreAudioApi;
using NAudio.Vorbis;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace ZilTakip
{
    public class FireActiveException : Exception { public FireActiveException() : base("Yangın sesi çaldığı için bu zil çalınmadı.") { } }

    public class AudioPlayer
    {
        readonly object _gate = new object();
        IWavePlayer _out;
        WaveStream _reader;
        bool _fire;
        VolumeSampleProvider _volume; float _fullVolume;
        Stream _talk;

        public bool FireActive { get { lock (_gate) return _fire; } }
        public bool Playing { get { lock (_gate) return _out != null || _talk != null; } }
        public bool Talking { get { lock (_gate) return _talk != null; } }

        public static List<string> Devices()
        {
            using (var e = new MMDeviceEnumerator())
                return e.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).Select(d => d.FriendlyName).ToList();
        }

        // Eski sürüm bazı adları 31 karakterde kesik kaydediyordu; o kayıtlar da eşleşsin.
        public static bool NameMatches(string saved, string actual) =>
            saved == actual || (saved.Length >= 31 && actual.StartsWith(saved, StringComparison.Ordinal));

        static MMDevice FindDevice(string name)
        {
            using (var e = new MMDeviceEnumerator())
            {
                if (!string.IsNullOrEmpty(name))
                {
                    var d = e.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active).FirstOrDefault(x => NameMatches(name, x.FriendlyName));
                    if (d != null) return d;
                    Log.Write($"UYARI: Seçili hoparlör bulunamadı ({name}), sistem varsayılanından çalınıyor.");
                }
                if (!e.HasDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia)) throw new InvalidOperationException("Bilgisayarda etkin hoparlör yok.");
                return e.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            }
        }

        /// <summary>Kaydın kendi sesi; yoksa ya da dosya bulunamıyorsa varsayılan ses.</summary>
        public static string ResolveSound(string sound, string defaultSound)
        {
            var own = string.IsNullOrWhiteSpace(sound) || sound == "default" ? null : sound;
            if (own != null && File.Exists(own)) return own;
            if (!string.IsNullOrWhiteSpace(defaultSound) && File.Exists(defaultSound))
            {
                if (own != null) Log.Write($"UYARI: Ses dosyası bulunamadı ({own}), varsayılan ses çalınıyor.");
                return defaultSound;
            }
            throw new FileNotFoundException(own != null || !string.IsNullOrWhiteSpace(defaultSound)
                ? $"Ses dosyası bulunamadı: {own ?? defaultSound}"
                : "Çalınacak ses dosyası seçilmemiş. 'Ses' sayfasından bir ses seçin.");
        }

        public static WaveStream Open(string path)
        {
            if (path.EndsWith(".ogg", StringComparison.OrdinalIgnoreCase)) return new VorbisWaveReader(path);
            try { return new AudioFileReader(path); }
            catch (Exception) when (!path.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)) { return new MediaFoundationReader(path); }
        }

        /// <summary>Çalmaya başlar. Dosya ya da hoparlör açılamazsa istisna fırlatır; dönmüşse ses gerçekten başlamıştır.</summary>
        public void Play(string sound, AppConfig cfg, bool fire = false)
        {
            var path = ResolveSound(sound, cfg.DefaultSound);
            lock (_gate)
            {
                if (_fire && !fire) throw new FireActiveException();
                StopLocked();
                WaveStream reader = null;
                IWavePlayer output = null;
                VolumeSampleProvider volume;
                try
                {
                    reader = Open(path);
                    var samples = reader as ISampleProvider ?? reader.ToSampleProvider();
                    if (fire) samples = new Loop(reader, samples);
                    output = new WasapiOut(FindDevice(cfg.OutputDevice), AudioClientShareMode.Shared, false, 200);
                    volume = new VolumeSampleProvider(samples);
                    output.Init(volume);
                    volume.Volume = _talk == null ? (float)cfg.Volume : (float)cfg.Volume * Ducked;
                    output.PlaybackStopped += (s, e) =>
                    {
                        if (e.Exception != null) Log.Write("HATA: Ses yarıda kesildi: " + e.Exception.Message);
                        lock (_gate) if (ReferenceEquals(_out, s)) StopLocked();
                    };
                    output.Play();
                }
                catch { output?.Dispose(); reader?.Dispose(); throw; }
                _out = output; _reader = reader; _fire = fire; _volume = volume; _fullVolume = (float)cfg.Volume;
            }
        }

        /// <summary>Çalan sesi de canlı konuşmayı da keser.</summary>
        public void Stop() { lock (_gate) { StopLocked(); _talk?.Close(); } }

        // ---------- Canlı konuşma ----------
        const float Ducked = 0.12f; // konuşurken çalan zil/yangın sesi bu orana kısılır, konuşma bitince geri açılır
        public static readonly WaveFormat TalkFormat = new WaveFormat(16000, 16, 1);

        /// <summary>
        /// Telefondan gelen ham sesi (16 kHz, 16 bit, tek kanal) geldiği anda çalar; akış bitene ya da Stop çağrılana kadar bloklar.
        /// Hoparlör açılınca started çağrılır; açılamazsa istisna fırlatır.
        /// </summary>
        public void Talk(Stream source, AppConfig cfg, Action started)
        {
            lock (_gate)
            {
                if (_talk != null) throw new InvalidOperationException("Şu anda başka biri konuşuyor.");
                _talk = source;
                if (_volume != null) _volume.Volume = _fullVolume * Ducked;
            }
            try
            {
                var live = new LiveSource();
                using (var output = new WasapiOut(FindDevice(cfg.OutputDevice), AudioClientShareMode.Shared, true, 50))
                {
                    output.Init(new VolumeSampleProvider(live) { Volume = (float)cfg.Volume });
                    output.Play();
                    started();
                    var b = new byte[3200];
                    var held = 0; // tek sayıda bayt gelirse yarım kalan örnek
                    try
                    {
                        for (int n; (n = source.Read(b, held, b.Length - held)) > 0;)
                        {
                            if (output.PlaybackState != PlaybackState.Playing) throw new InvalidOperationException("Hoparlör bağlantısı kesildi.");
                            n += held;
                            live.Write(b, n / 2);
                            held = n % 2;
                            if (held == 1) b[0] = b[n - 1];
                        }
                        System.Threading.Thread.Sleep(live.BufferedMs + 80); // son sözcük kesilmesin
                    }
                    catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException) { } // telefon koptu ya da Durdur'a basıldı
                }
            }
            finally
            {
                lock (_gate) { _talk = null; if (_volume != null) _volume.Volume = _fullVolume; }
            }
        }

        /// <summary>Wi-Fi dalgalanmasını örten küçük tampon. Birikirse eskisini atar; konuşma hiçbir zaman geriden gelmez.</summary>
        public class LiveSource : ISampleProvider
        {
            const int Start = 16 * 100, Max = 16 * 400; // örnek: 100 ms birikince başla, 400 ms'yi geçince 100 ms'ye in
            readonly Queue<float> _q = new Queue<float>();
            bool _flowing;
            public WaveFormat WaveFormat { get; } = WaveFormat.CreateIeeeFloatWaveFormat(16000, 1);
            public int BufferedMs { get { lock (_q) return _q.Count / 16; } }

            public void Write(byte[] pcm, int samples)
            {
                lock (_q)
                {
                    for (var i = 0; i < samples; i++) _q.Enqueue(BitConverter.ToInt16(pcm, i * 2) / 32768f);
                    if (_q.Count > Max) while (_q.Count > Start) _q.Dequeue();
                }
            }

            public int Read(float[] buffer, int offset, int count)
            {
                lock (_q)
                {
                    if (_q.Count >= Start) _flowing = true;
                    for (var i = 0; i < count; i++)
                    {
                        if (_q.Count == 0) _flowing = false;
                        buffer[offset + i] = _flowing ? _q.Dequeue() : 0f;
                    }
                }
                return count; // sessizlikte de çalmayı sürdür
            }
        }

        void StopLocked()
        {
            var o = _out; var r = _reader;
            _out = null; _reader = null; _fire = false; _volume = null;
            if (o == null) return;
            // Dispose çalma iş parçacığını bekler; o iş parçacığı PlaybackStopped'ta bu kilidi isteyebilir. Ayrı yerde kapat.
            System.Threading.Tasks.Task.Run(() => { try { o.Stop(); o.Dispose(); r.Dispose(); } catch (Exception ex) { Log.Write("Ses kapatılırken hata: " + ex.Message); } });
        }

        class Loop : ISampleProvider
        {
            readonly WaveStream _stream; readonly ISampleProvider _source;
            public Loop(WaveStream stream, ISampleProvider source) { _stream = stream; _source = source; }
            public WaveFormat WaveFormat => _source.WaveFormat;
            public int Read(float[] buffer, int offset, int count)
            {
                var total = 0;
                var rewound = false;
                while (total < count)
                {
                    var n = _source.Read(buffer, offset + total, count - total);
                    if (n > 0) { total += n; rewound = false; continue; }
                    if (rewound) break; // boş dosyada sonsuz döngüye girme
                    _stream.Position = 0; rewound = true;
                }
                return total;
            }
        }
    }
}
