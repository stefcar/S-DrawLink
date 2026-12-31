using System.Windows;
using System.Windows.Threading;
using SDrawLink.Common;
using SDrawLink.Server;
using static SDrawLink.Common.Lingua;

namespace SDrawLink.ServerApp;

public partial class App : Application
{
    private const string MutexName = "SDrawLink.Server.SingleInstance";
    private const string ShowEventName = "SDrawLink.Server.Show";
    private Mutex? _single;
    private EventWaitHandle? _showEvent;

    protected override void OnStartup(StartupEventArgs e)
    {
        bool background = e.Args.Any(a => a.Equals("--background", StringComparison.OrdinalIgnoreCase))
                          || (Pacchetto.DalloStore && Negozio.AvviatoConWindows());
        Lingua.Imposta(JsonStore.Load<ServerSettings>(ServerHost.SettingsFile).Language);

        // Operazioni del monitor virtuale eseguite con privilegi elevati (attività pianificate / UAC): niente finestra.
        string? vdd = e.Args.FirstOrDefault(a => a.StartsWith("--vdd-", StringComparison.OrdinalIgnoreCase));
        if (vdd != null && SDrawLink.Server.VirtualDisplay.Supportato)
        {
            Log.Init("server-vdd");
            int code = vdd.ToLowerInvariant() switch
            {
                "--vdd-setup" => SDrawLink.Server.VirtualDisplay.ElevatedSetup(),
                "--vdd-on" => SDrawLink.Server.VirtualDisplay.ElevatedOn(),
                "--vdd-off" => SDrawLink.Server.VirtualDisplay.ElevatedOff(),
                _ => 2,
            };
            Shutdown(code);
            return;
        }

        _single = new Mutex(true, MutexName, out bool first);
        if (!first)
        {
            // S-DrawLink è già in esecuzione (magari in background): gli chiedo di mostrarsi ed esco.
            if (!background)
            {
                try { EventWaitHandle.OpenExisting(ShowEventName).Set(); }
                catch { MessageBox.Show(Tr("S-DrawLink è già aperto su questo PC."), "S-DrawLink", MessageBoxButton.OK, MessageBoxImage.Information); }
            }
            Shutdown();
            return;
        }

        Log.Init("server");
        DispatcherUnhandledException += OnUiException;
        AppDomain.CurrentDomain.UnhandledException += (_, ev) => Log.Error("Eccezione non gestita", ev.ExceptionObject as Exception);
        base.OnStartup(e);

        var window = new MainWindow();
        MainWindow = window;
        if (background) Log.Info("Avviato in background (accesso a Windows)");
        else window.ShowFromTray();

        // Una seconda apertura del programma riporta in primo piano questa finestra.
        _showEvent = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName);
        var evt = _showEvent;
        new Thread(() =>
        {
            while (true)
            {
                try { evt.WaitOne(); } catch { return; }
                Dispatcher.InvokeAsync(window.ShowFromTray);
            }
        }) { IsBackground = true, Name = "S-DrawLink show" }.Start();
    }

    private void OnUiException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Errore interfaccia", e.Exception);
        MessageBox.Show(Tr("Si è verificato un errore:\n\n{0}\n\nI dettagli sono nel log (Informazioni › Apri cartella dei log).", e.Exception.Message), "S-DrawLink", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _single?.Dispose();
        base.OnExit(e);
    }
}
