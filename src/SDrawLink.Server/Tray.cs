using System.Diagnostics;
using Microsoft.Win32;
using SDrawLink.Common;
using WinForms = System.Windows.Forms;
using static SDrawLink.Common.Lingua;

namespace SDrawLink.ServerApp;

/// <summary>Icona di S-DrawLink nell'area di notifica, accanto all'orologio.</summary>
internal sealed class Tray : IDisposable
{
    private readonly WinForms.NotifyIcon _icon;
    private readonly WinForms.ToolStripMenuItem _open, _disconnect, _guide, _exit;

    public event Action? OpenRequested;
    public event Action? DisconnectRequested;
    public event Action? ExitRequested;
    public event Action? GuideRequested;

    public Tray()
    {
        System.Drawing.Icon? ico = null;
        try { ico = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule!.FileName); }
        catch { }

        var menu = new WinForms.ContextMenuStrip();
        _open = new WinForms.ToolStripMenuItem { Font = new System.Drawing.Font(WinForms.Control.DefaultFont, System.Drawing.FontStyle.Bold) };
        _open.Click += (_, _) => OpenRequested?.Invoke();
        _disconnect = new WinForms.ToolStripMenuItem { Enabled = false };
        _disconnect.Click += (_, _) => DisconnectRequested?.Invoke();
        _guide = new WinForms.ToolStripMenuItem();
        _guide.Click += (_, _) => GuideRequested?.Invoke();
        _exit = new WinForms.ToolStripMenuItem();
        _exit.Click += (_, _) => ExitRequested?.Invoke();
        menu.Items.Add(_open);
        menu.Items.Add(_disconnect);
        menu.Items.Add(_guide);
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add(_exit);
        Retranslate();

        _icon = new WinForms.NotifyIcon
        {
            Icon = ico ?? System.Drawing.SystemIcons.Application,
            Text = "S-DrawLink",
            ContextMenuStrip = menu,
            Visible = true,
        };
        _icon.MouseClick += (_, e) => { if (e.Button == WinForms.MouseButtons.Left) OpenRequested?.Invoke(); };
    }

    /// <summary>Testi del menu nella lingua scelta.</summary>
    public void Retranslate()
    {
        _open.Text = Tr("Apri S-DrawLink");
        _disconnect.Text = Tr("Disconnetti il Surface");
        _guide.Text = Tr("Guida");
        _exit.Text = Tr("Esci da S-DrawLink");
    }

    /// <summary>Testo del suggerimento (max 63 caratteri) e stato del menu.</summary>
    public void Update(string status, bool connected)
    {
        string text = "S-DrawLink · " + status;
        _icon.Text = text.Length > 63 ? text[..63] : text;
        _disconnect.Enabled = connected;
    }

    public void Notify(string title, string text) =>
        _icon.ShowBalloonTip(4000, title, text, WinForms.ToolTipIcon.Info);

    public void Dispose()
    {
        _icon.Visible = false;
        _icon.Dispose();
    }
}

/// <summary>
/// Avvio automatico all'accesso a Windows: registro dell'utente (versione con installer, nessun permesso
/// di amministratore) oppure attività di avvio dichiarata nel pacchetto (versione del Microsoft Store).
/// </summary>
internal static class AutoStart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "S-DrawLink";
    private const string OldValueName = "PenLink"; // versioni fino alla 0.4

    public static bool IsEnabled()
    {
        if (Pacchetto.DalloStore) return Negozio.AvvioAttivo();
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey);
            return key?.GetValue(ValueName) is string;
        }
        catch { return false; }
    }

    public static void Set(bool enabled)
    {
        if (Pacchetto.DalloStore)
        {
            bool ok = Negozio.ImpostaAvvio(enabled).GetAwaiter().GetResult();
            if (enabled && !ok)
                System.Windows.MessageBox.Show(Tr("Windows non permette di attivare l'avvio automatico da qui. Attivalo in Impostazioni › App › Avvio."), "S-DrawLink",
                    System.Windows.MessageBoxButton.OK, System.Windows.MessageBoxImage.Information);
            return;
        }
        try
        {
            using var key = Registry.CurrentUser.CreateSubKey(RunKey, true);
            if (enabled)
            {
                string exe = Environment.ProcessPath ?? Process.GetCurrentProcess().MainModule!.FileName;
                key.SetValue(ValueName, $"\"{exe}\" --background");
            }
            else if (key.GetValue(ValueName) != null) key.DeleteValue(ValueName, false);
            Log.Info($"Avvio automatico {(enabled ? "attivato" : "disattivato")}");
        }
        catch (Exception ex) { Log.Error("Avvio automatico", ex); }
    }

    /// <summary>Se la cartella del programma è stata spostata, aggiorna il percorso registrato.</summary>
    public static void Refresh()
    {
        if (Pacchetto.DalloStore) return;
        bool old = false;
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(RunKey, true);
            if (key?.GetValue(OldValueName) != null) { key.DeleteValue(OldValueName, false); old = true; }
        }
        catch { }
        if (old || IsEnabled()) Set(true);
    }
}
