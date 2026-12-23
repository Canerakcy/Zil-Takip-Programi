using System;
using System.IO;
using System.Linq;
using System.Windows.Forms;

namespace ZilTakip
{
    static class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            var watchdog = args.Contains("--watchdog-check"); // Görev Zamanlayıcı dakikada bir bununla yoklar
            if (watchdog && File.Exists(MainForm.ExitFlag)) return;
            using (var instance = new SingleInstance())
            {
                if (!instance.Acquire()) { if (!watchdog) SingleInstance.ShowRunning(); return; }
                try { File.Delete(MainForm.ExitFlag); } catch (IOException) { }
                Application.EnableVisualStyles();
                Application.SetCompatibleTextRenderingDefault(false);
                // Arayüzdeki beklenmedik bir hata zilleri durdurmasın: kaydet ve devam et.
                Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                Application.ThreadException += (s, e) => Log.Write("HATA: Beklenmeyen hata: " + e.Exception);
                AppDomain.CurrentDomain.UnhandledException += (s, e) => Log.Write("HATA: Program çöktü: " + e.ExceptionObject);
                using (var form = new MainForm(true, watchdog || args.Contains("--tray")))
                {
                    WindowsSetup.KeepAwake(ConfigStore.Load(_ => { }).KeepAwake);
                    instance.ShowRequested += () => form.BeginInvoke(new Action(form.ShowWindow));
                    Application.Run(form);
                }
            }
        }
    }
}
