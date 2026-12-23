using System;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Security;
using System.Text;
using System.Threading;
using Microsoft.Win32;

namespace ZilTakip
{
    /// <summary>
    /// Tek kopya kilidi. Eski Python sürümüyle aynı yerel portu kullanır, böylece iki sürüm birlikte açılıp zili çift çalamaz.
    /// </summary>
    public class SingleInstance : IDisposable
    {
        const int DefaultPort = 51823;
        readonly int _port;
        TcpListener _l;
        public event Action ShowRequested;

        public SingleInstance(int port = DefaultPort) { _port = port; }

        public bool Acquire()
        {
            // ExclusiveAddressUse şart: Windows'ta SO_REUSEADDR ikinci kopyanın da aynı portu almasına izin verir.
            var l = new TcpListener(IPAddress.Loopback, _port) { ExclusiveAddressUse = true };
            try { l.Start(); } catch (SocketException) { return false; }
            _l = l;
            new Thread(() =>
            {
                while (true)
                    try
                    {
                        using (var c = l.AcceptTcpClient())
                        {
                            c.ReceiveTimeout = 1000;
                            var b = new byte[16];
                            if (Encoding.ASCII.GetString(b, 0, c.GetStream().Read(b, 0, 16)) == "SHOW") ShowRequested?.Invoke();
                        }
                    }
                    catch (IOException) { }
                    catch (Exception ex) when (ex is SocketException || ex is ObjectDisposedException || ex is InvalidOperationException) { return; }
            }) { IsBackground = true, Name = "Tek kopya" }.Start();
            return true;
        }

        public static void ShowRunning(int port = DefaultPort)
        {
            try { using (var c = new TcpClient("127.0.0.1", port)) c.GetStream().Write(Encoding.ASCII.GetBytes("SHOW"), 0, 4); }
            catch (SocketException) { }
        }

        public void Dispose() => _l?.Stop();
    }

    public static class WindowsSetup
    {
        const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run", RunName = "CeselsanZilTakipProgrami";
        const string TaskName = "CeselsanZilTakipProgrami_Watchdog", FirewallRule = "Ceselsan Zil Takip";
        static string Exe => Process.GetCurrentProcess().MainModule.FileName;
        static string RunValue => $"\"{Exe}\" --tray";

        // ---------- Otomatik başlatma + kapanırsa yeniden açma ----------
        public static bool AutostartEnabled
        {
            get { using (var k = Registry.CurrentUser.OpenSubKey(RunKey)) return (k?.GetValue(RunName) as string) == RunValue; }
        }

        public static void SetAutostart(bool on)
        {
            using (var k = Registry.CurrentUser.CreateSubKey(RunKey))
                if (on) k.SetValue(RunName, RunValue); else k.DeleteValue(RunName, false);
            if (!on) { RunTool("schtasks", $"/delete /tn {TaskName} /f", out _); return; }
            var xml = Path.Combine(Path.GetTempPath(), "zil_takip_gorev.xml");
            File.WriteAllText(xml, WatchdogXml(Exe), Encoding.Unicode);
            try { if (RunTool("schtasks", $"/create /tn {TaskName} /xml \"{xml}\" /f", out var output) != 0) throw new InvalidOperationException("Görev Zamanlayıcı görevi oluşturulamadı: " + output.Trim()); }
            finally { File.Delete(xml); }
        }

        // XML şart: komut satırı seçenekleri pilde çalışmayı ve 72 saat sonra kapatmayı kapatamıyor.
        public static string WatchdogXml(string exe) => $@"<?xml version=""1.0"" encoding=""UTF-16""?>
<Task version=""1.2"" xmlns=""http://schemas.microsoft.com/windows/2004/02/mit/task"">
  <Triggers><TimeTrigger><StartBoundary>2026-01-01T00:00:00</StartBoundary><Repetition><Interval>PT1M</Interval></Repetition></TimeTrigger></Triggers>
  <Settings>
    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>
    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries><StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>
    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit><Priority>5</Priority>
  </Settings>
  <Actions><Exec><Command>{SecurityElement.Escape(exe)}</Command><Arguments>--watchdog-check</Arguments></Exec></Actions>
</Task>";

        // ---------- Güvenlik duvarı ----------
        public static bool FirewallAllowed() => RunTool("netsh", $"advfirewall firewall show rule name=\"{FirewallRule}\" verbose", out var o) == 0
            && o.IndexOf(Exe, StringComparison.OrdinalIgnoreCase) >= 0;

        /// <summary>Yalnızca kullanıcı düğmeye basınca çağrılır; Windows yönetici onayı ister. Kural yalnızca yerel alt ağa açıktır.</summary>
        public static bool AllowFirewall()
        {
            // Önce bu exe'nin eski kuralları silinir: Windows uyarısında "İptal" denmişse oluşan engel kuralı izne baskın gelir.
            var rule = $"netsh advfirewall firewall add rule name=\"{FirewallRule}\" dir=in action=allow program=\"{Exe}\" enable=yes profile=any remoteip=localsubnet";
            try
            {
                using (var p = Process.Start(new ProcessStartInfo("cmd.exe", $"/c netsh advfirewall firewall delete rule name=all dir=in program=\"{Exe}\" & {rule}") { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden }))
                    p.WaitForExit();
            }
            catch (System.ComponentModel.Win32Exception) { return false; } // kullanıcı onay vermedi
            return FirewallAllowed();
        }

        static int RunTool(string exe, string args, out string output)
        {
            using (var p = Process.Start(new ProcessStartInfo(exe, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true }))
            {
                var err = p.StandardError.ReadToEndAsync();
                output = p.StandardOutput.ReadToEnd() + err.Result;
                p.WaitForExit();
                return p.ExitCode;
            }
        }

        // ---------- Uyku ----------
        [DllImport("kernel32.dll")] static extern uint SetThreadExecutionState(uint flags);

        /// <summary>Boşta kalınca uykuya geçmeyi engeller (ekran kapanabilir). Pencerenin iş parçacığından çağrılmalıdır.</summary>
        public static void KeepAwake(bool on) => SetThreadExecutionState(0x80000000 | (on ? 1u : 0u));
    }
}
