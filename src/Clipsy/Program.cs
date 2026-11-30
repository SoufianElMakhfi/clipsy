namespace Clipsy;

internal static class Program
{
    public const string ShowSettingsEvent = @"Local\Clipsy.ShowSettings";

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(int processId);

    [STAThread]
    static void Main(string[] args)
    {
        // Neustart nach Update: warten, bis die alte Version beendet ist (sonst greift die Einzel-Instanz-Sperre)
        if (args.Length == 2 && args[0] == "--after-update" && int.TryParse(args[1], out int oldPid))
        {
            try { using var old = System.Diagnostics.Process.GetProcessById(oldPid); old.WaitForExit(20000); } catch { }
        }

        using var mutex = new Mutex(true, @"Local\Clipsy.SingleInstance", out bool first);
        if (!first)
        {
            // Läuft schon → dort das Zahnrad öffnen (z. B. Doppelklick auf die EXE oder Startmenü)
            try
            {
                AllowSetForegroundWindow(-1); // laufende Instanz darf ihr Fenster nach vorne holen
                using var ev = EventWaitHandle.OpenExisting(ShowSettingsEvent);
                ev.Set();
            }
            catch { }
            return;
        }

        Application.ThreadException += (_, e) => Log.Write($"UI-Fehler: {e.Exception}");
        AppDomain.CurrentDomain.UnhandledException += (_, e) => Log.Write($"Absturz: {e.ExceptionObject}");

        Application.SetHighDpiMode(HighDpiMode.PerMonitorV2);
        Application.EnableVisualStyles();
        Application.SetCompatibleTextRenderingDefault(false);
        Application.SetColorMode(SystemColorMode.System); // hell/dunkel wie Windows
        Log.Write($"Clipsy {Updater.Current.ToString(3)} gestartet");

        // Hauptweg fürs Update: beim Start installieren, bevor irgendetwas aufnimmt
        if (AppSettings.Load().AutoUpdate && Updater.InstallStagedAtStartup())
        {
            try
            {
                System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!)
                    { UseShellExecute = false, ArgumentList = { "--after-update", Environment.ProcessId.ToString() } });
                return;
            }
            catch (Exception ex) { Log.Write($"Neustart nach Update fehlgeschlagen: {ex.Message}"); }
        }
        Task.Run(Updater.CleanupOld);
        Application.Run(new TrayApp());
    }
}
