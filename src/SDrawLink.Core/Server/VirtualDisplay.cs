using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Xml.Linq;
using SDrawLink.Common;
using static SDrawLink.Common.Lingua;

namespace SDrawLink.Server;

/// <summary>
/// "Il Surface come secondo monitor" tramite il Virtual Display Driver (progetto open source VirtualDrivers, firmato).
/// Il driver aggiunge un monitor virtuale a Windows; S-DrawLink lo configura con la risoluzione del Surface,
/// lo cattura come un monitor qualsiasi e lo spegne a fine sessione.
///
/// Accendere/spegnere il driver richiede i permessi di amministratore: alla prima volta S-DrawLink crea
/// (con una sola conferma UAC) due attività pianificate con privilegi elevati; dopo, le avvia senza chiedere nulla.
/// </summary>
public static class VirtualDisplay
{
    public const string DefaultConfigDir = @"C:\VirtualDisplayDriver";
    private const string TaskOn = @"S-DrawLink\VirtualMonitorOn";
    private const string TaskOff = @"S-DrawLink\VirtualMonitorOff";
    /// <summary>Attività create dalle versioni fino alla 0.4 (PenLink): si eliminano alla nuova configurazione.</summary>
    private static readonly string[] OldTasks = [@"PenLink\Monitor virtuale acceso", @"PenLink\Monitor virtuale spento"];
    /// <summary>
    /// Falso nella versione del Microsoft Store: lo Store non ammette app che dipendono da driver di terzi,
    /// quindi lì la funzione non c'è (niente pulsanti, niente richieste di amministratore).
    /// </summary>
    public static bool Supportato => !Pacchetto.DalloStore;

    private static string RequestFile => Path.Combine(AppPaths.DataDir, "vdd-request.txt");

    public static string ExePath => Environment.ProcessPath ?? Path.Combine(AppContext.BaseDirectory, "S-DrawLink.exe");

    /// <summary>Cartella di configurazione del driver: quella scelta dall'installatore (registro) o quella predefinita.</summary>
    public static string ConfigDir
    {
        get
        {
            try
            {
                using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SOFTWARE\MikeTheTech\VirtualDisplayDriver");
                if (key?.GetValue("VDDPATH") is string path && !string.IsNullOrWhiteSpace(path)) return path.Trim();
            }
            catch { }
            return DefaultConfigDir;
        }
    }

    public static string ConfigFile => Path.Combine(ConfigDir, "vdd_settings.xml");

    /// <summary>Esito dell'ultima verifica del driver.</summary>
    public sealed record Info(bool DeviceFound, string DeviceName, string DeviceStatus, string ConfigFile, bool ConfigExists, bool PipeActive)
    {
        public bool Usable => DeviceFound && ConfigExists;
        public string Summary =>
            !DeviceFound && !ConfigExists ? Tr("Driver non installato.")
            : !DeviceFound ? Tr("File del driver presenti, ma il dispositivo non è installato: apri \"Virtual Driver Control\" e premi Install Driver.")
            : !ConfigExists ? Tr("Dispositivo trovato ({0}, stato {1}), ma manca il file di configurazione {2}.", DeviceName, DeviceStatus, ConfigFile)
            : Tr(PipeActive ? "Driver installato: {0} (stato {1}, attivo)." : "Driver installato: {0} (stato {1}, spento).", DeviceName, DeviceStatus);
    }

    private static Info? _cached;
    private static double _cachedAt;

    /// <summary>Verifica il driver (dispositivo, configurazione, canale di controllo). Lenta (~1 s): risultato in cache per 60 s.</summary>
    public static Info Detect(bool force = false)
    {
        if (!Supportato) return new Info(false, "", "", "", false, false);
        if (!force && _cached != null && Clock.Ms - _cachedAt < 60000) return _cached;
        bool pipe = false;
        try { pipe = Directory.GetFiles(@"\\.\pipe\").Any(p => p.EndsWith("MTTVirtualDisplayPipe", StringComparison.OrdinalIgnoreCase)); } catch { }

        string devName = "", devStatus = "";
        string ps = "Get-PnpDevice -ErrorAction SilentlyContinue | Where-Object { $_.FriendlyName -match 'Virtual Display Driver|MttVDD|IddSampleDriver' -or $_.HardwareID -match 'MttVDD' } | Select-Object -First 1 | ForEach-Object { $_.FriendlyName + '|' + $_.Status }";
        var (code, output) = RunCapture("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -Command \"{ps}\"", 15000);
        var line = output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).FirstOrDefault(l => l.Contains('|'));
        if (line != null) { var parts = line.Split('|'); devName = parts[0]; devStatus = parts.Length > 1 ? parts[1] : ""; }

        string cfg = ConfigFile;
        var info = new Info(line != null, devName, devStatus, cfg, File.Exists(cfg), pipe);
        Log.Info($"Verifica monitor virtuale: {info.Summary} (config {cfg}, ps {code})");
        _cached = info;
        _cachedAt = Clock.Ms;
        return info;
    }

    /// <summary>Il driver è utilizzabile? (dispositivo presente e configurazione trovata)</summary>
    public static bool DriverInstalled => Detect().Usable;

    /// <summary>Le attività pianificate per accendere/spegnere senza conferme sono già pronte?</summary>
    public static bool TasksReady => RunHidden("schtasks.exe", $"/Query /TN \"{TaskOn}\"", 5000) == 0;

    /// <summary>Installa il driver con winget (si apre una finestra: serve la conferma dell'utente).</summary>
    public static void InstallDriver()
    {
        Process.Start(new ProcessStartInfo("cmd.exe",
            "/k winget install --id=VirtualDrivers.Virtual-Display-Driver -e && echo. && echo " + Tr("Installazione completata: puoi chiudere questa finestra.") )
        { UseShellExecute = true });
    }

    /// <summary>Prima configurazione: crea le due attività elevate (una richiesta UAC).</summary>
    public static bool Setup()
    {
        try
        {
            var p = Process.Start(new ProcessStartInfo(ExePath, "--vdd-setup") { UseShellExecute = true, Verb = "runas" });
            p?.WaitForExit(30000);
            return TasksReady;
        }
        catch (System.ComponentModel.Win32Exception) { return false; } // UAC annullato
    }

    public static bool RequestOn(int width, int height, int hz)
    {
        File.WriteAllText(RequestFile, $"{width} {height} {hz}");
        return RunHidden("schtasks.exe", $"/Run /TN \"{TaskOn}\"", 10000) == 0;
    }

    public static bool RequestOff() => RunHidden("schtasks.exe", $"/Run /TN \"{TaskOff}\"", 10000) == 0;

    // ======================= Parti eseguite con privilegi elevati =======================

    /// <summary>--vdd-setup: crea le attività pianificate (eseguito come amministratore).</summary>
    public static int ElevatedSetup()
    {
        string exe = ExePath;
        int a = RunHidden("schtasks.exe", $"/Create /TN \"{TaskOn}\" /TR \"\\\"{exe}\\\" --vdd-on\" /SC ONCE /ST 00:00 /RL HIGHEST /F", 15000);
        int b = RunHidden("schtasks.exe", $"/Create /TN \"{TaskOff}\" /TR \"\\\"{exe}\\\" --vdd-off\" /SC ONCE /ST 00:00 /RL HIGHEST /F", 15000);
        foreach (var t in OldTasks) RunHidden("schtasks.exe", $"/Delete /TN \"{t}\" /F", 10000);
        Log.Info($"Attività monitor virtuale create ({a}, {b})");
        return a == 0 && b == 0 ? 0 : 1;
    }

    /// <summary>--vdd-on: aggiunge la risoluzione del Surface, imposta un monitor e (ri)avvia il driver.</summary>
    public static int ElevatedOn()
    {
        try
        {
            var parts = File.ReadAllText(RequestFile).Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(int.Parse).ToArray();
            int w = parts[0], h = parts[1], hz = parts.Length > 2 ? parts[2] : 60;
            EnsureConfig(w, h, hz);
            string ps = "$d = Get-PnpDevice -Class Display -ErrorAction SilentlyContinue | Where-Object { $_.FriendlyName -match 'Virtual Display|MttVDD|IddSampleDriver' -or $_.HardwareID -match 'MttVDD' }; " +
                        "if ($d) { $d | Disable-PnpDevice -Confirm:$false -ErrorAction SilentlyContinue; Start-Sleep -Milliseconds 1500; $d | Enable-PnpDevice -Confirm:$false }";
            int r = RunHidden("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -Command \"{ps}\"", 30000);
            Log.Info($"Monitor virtuale acceso {w}x{h}@{hz} (esito {r})");
            return r;
        }
        catch (Exception ex) { Log.Error("Accensione monitor virtuale", ex); return 1; }
    }

    /// <summary>--vdd-off: disattiva il driver (il monitor virtuale sparisce).</summary>
    public static int ElevatedOff()
    {
        string ps = "Get-PnpDevice -Class Display -ErrorAction SilentlyContinue | Where-Object { $_.FriendlyName -match 'Virtual Display|MttVDD|IddSampleDriver' -or $_.HardwareID -match 'MttVDD' } | Disable-PnpDevice -Confirm:$false";
        int r = RunHidden("powershell.exe", $"-NoProfile -ExecutionPolicy Bypass -Command \"{ps}\"", 30000);
        Log.Info($"Monitor virtuale spento (esito {r})");
        return r;
    }

    private static void EnsureConfig(int w, int h, int hz)
    {
        var doc = XDocument.Load(ConfigFile);
        var root = doc.Root ?? throw new InvalidDataException("vdd_settings.xml vuoto");
        var monitors = root.Element("monitors") ?? new XElement("monitors");
        if (monitors.Parent == null) root.AddFirst(monitors);
        monitors.SetElementValue("count", 1);

        var res = root.Element("resolutions") ?? new XElement("resolutions");
        if (res.Parent == null) root.Add(res);
        bool present = res.Elements("resolution").Any(r =>
            (string?)r.Element("width") == w.ToString() && (string?)r.Element("height") == h.ToString());
        if (!present)
        {
            // In testa: è la risoluzione preferita che Windows sceglierà.
            res.AddFirst(new XElement("resolution",
                new XElement("width", w), new XElement("height", h), new XElement("refresh_rate", hz)));
        }
        File.Copy(ConfigFile, ConfigFile + ".penlink.bak", overwrite: true);
        doc.Save(ConfigFile);
    }

    private static (int Code, string Output) RunCapture(string file, string args, int timeoutMs)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true });
            if (p == null) return (-1, "");
            var outTask = p.StandardOutput.ReadToEndAsync();
            p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } return (-2, ""); }
            return (p.ExitCode, outTask.Result);
        }
        catch (Exception ex) { Log.Warn($"{file}: {ex.Message}"); return (-1, ""); }
    }

    private static int RunHidden(string file, string args, int timeoutMs)
    {
        try
        {
            using var p = Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true });
            if (p == null) return -1;
            p.StandardOutput.ReadToEndAsync();
            p.StandardError.ReadToEndAsync();
            if (!p.WaitForExit(timeoutMs)) { try { p.Kill(); } catch { } return -2; }
            return p.ExitCode;
        }
        catch (Exception ex) { Log.Warn($"{file}: {ex.Message}"); return -1; }
    }

    // ======================= Risoluzione del monitor (senza privilegi) =======================

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public ushort dmSpecVersion, dmDriverVersion, dmSize, dmDriverExtra;
        public uint dmFields;
        public int dmPositionX, dmPositionY;
        public uint dmDisplayOrientation, dmDisplayFixedOutput;
        public short dmColor, dmDuplex, dmYResolution, dmTTOption, dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public ushort dmLogPixels;
        public uint dmBitsPerPel, dmPelsWidth, dmPelsHeight, dmDisplayFlags, dmDisplayFrequency;
        public uint dmICMMethod, dmICMIntent, dmMediaType, dmDitherType, dmReserved1, dmReserved2, dmPanningWidth, dmPanningHeight;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool EnumDisplaySettingsW(string device, int mode, ref DEVMODE dm);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int ChangeDisplaySettingsExW(string device, ref DEVMODE dm, IntPtr hwnd, uint flags, IntPtr param);

    /// <summary>Imposta la risoluzione di un monitor (es. quello virtuale) se diversa da quella voluta.</summary>
    public static bool SetResolution(string device, int w, int h)
    {
        var dm = new DEVMODE { dmDeviceName = "", dmFormName = "" };
        dm.dmSize = (ushort)Marshal.SizeOf<DEVMODE>();
        if (!EnumDisplaySettingsW(device, -1 /* ENUM_CURRENT_SETTINGS */, ref dm)) return false;
        if (dm.dmPelsWidth == w && dm.dmPelsHeight == h) return true;
        dm.dmPelsWidth = (uint)w;
        dm.dmPelsHeight = (uint)h;
        dm.dmFields = 0x00080000 | 0x00100000; // DM_PELSWIDTH | DM_PELSHEIGHT
        int r = ChangeDisplaySettingsExW(device, ref dm, IntPtr.Zero, 0x01 /* CDS_UPDATEREGISTRY */, IntPtr.Zero);
        Log.Info($"Risoluzione {device} → {w}x{h}: esito {r}");
        return r == 0;
    }
}
