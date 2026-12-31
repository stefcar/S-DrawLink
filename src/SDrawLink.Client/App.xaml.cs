using System.Windows;
using System.Windows.Threading;
using SDrawLink.Client;
using SDrawLink.Common;
using static SDrawLink.Common.Lingua;

namespace SDrawLink.ClientApp;

public partial class App : Application
{
    public const string SettingsFile = "surface.json";
    public static ClientSettings Settings { get; private set; } = new();

    protected override void OnStartup(StartupEventArgs e)
    {
        // Ridondante con la configurazione di runtime, ma garantisce lo stack WM_POINTER anche se il file .runtimeconfig manca.
        AppContext.SetSwitch("Switch.System.Windows.Input.Stylus.EnablePointerSupport", true);
        Log.Init("surface");
        Settings = JsonStore.Load<ClientSettings>(SettingsFile);
        SaveSettings();
        Lingua.Imposta(Settings.Language);
        DispatcherUnhandledException += OnUiException;
        AppDomain.CurrentDomain.UnhandledException += (_, ev) => Log.Error("Eccezione non gestita", ev.ExceptionObject as Exception);
        base.OnStartup(e);
        new ConnectWindow().Show();
    }

    public static void SaveSettings() => JsonStore.Save(SettingsFile, Settings);

    /// <summary>Lingua scelta, come si mostra nei menu: "Automatica (English)", "Italiano"…</summary>
    public static string LanguageLabel
    {
        get
        {
            string nome = Lingua.Disponibili.First(l => l.Codice == Lingua.Attuale).Nome;
            return Lingua.Esiste(Settings.Language) ? Tr("Lingua: {0}", nome) : Tr("Lingua: automatica ({0})", nome);
        }
    }

    /// <summary>Automatica → Italiano → English → Automatica…</summary>
    public static void NextLanguage()
    {
        Settings.Language = Settings.Language switch { "it" => "en", "en" => "auto", _ => "it" };
        SaveSettings();
        Lingua.Imposta(Settings.Language);
    }

    private void OnUiException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("Errore interfaccia", e.Exception);
        MessageBox.Show(Tr("Si è verificato un errore:\n\n{0}\n\nI dettagli sono nel file di log di S-DrawLink.", e.Exception.Message), "S-DrawLink", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }
}
