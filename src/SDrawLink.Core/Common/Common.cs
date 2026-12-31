using System.Diagnostics;
using System.Text;
using System.Text.Json;

namespace SDrawLink.Common;

/// <summary>
/// Cartelle del programma. Dati e log stanno in %LocalAppData%\S-DrawLink (versione con installer)
/// o nella cartella del pacchetto (versione del Microsoft Store). Se la cartella del programma è
/// scrivibile (copia di prova) restano accanto all'eseguibile, in "data".
/// </summary>
public static class AppPaths
{
    public static string BaseDir { get; } = AppContext.BaseDirectory;

    private static readonly Lazy<string> _dataDir = new(ResolveDataDir);
    public static string DataDir => _dataDir.Value;

    private static string LocalAppData => Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    private static string ResolveDataDir()
    {
        if (Pacchetto.DalloStore)
        {
            string pkg = Pacchetto.CartellaDati;
            Directory.CreateDirectory(pkg);
            // primo avvio dallo Store: riprendo impostazioni e abbinamenti della versione con installer
            if (!Directory.EnumerateFiles(pkg, "*.json").Any())
                foreach (var old in new[] { Path.Combine(LocalAppData, "S-DrawLink"), Path.Combine(LocalAppData, "PenLink") })
                    if (CopyJson(old, pkg)) break;
            return pkg;
        }

        string dir = Path.Combine(BaseDir, "data");
        try
        {
            Directory.CreateDirectory(dir);
            string probe = Path.Combine(dir, ".write-test");
            File.WriteAllText(probe, "ok");
            File.Delete(probe);
            return dir;
        }
        catch
        {
            // Cartella non scrivibile (es. Programmi): uso %LocalAppData%.
            string data = Path.Combine(LocalAppData, "S-DrawLink");
            string old = Path.Combine(LocalAppData, "PenLink"); // nome delle versioni fino alla 0.4
            try { if (!Directory.Exists(data) && Directory.Exists(old)) Directory.Move(old, data); } catch { }
            Directory.CreateDirectory(data);
            return data;
        }
    }

    private static bool CopyJson(string from, string to)
    {
        try
        {
            if (!Directory.Exists(from)) return false;
            var files = Directory.GetFiles(from, "*.json");
            foreach (var f in files) File.Copy(f, Path.Combine(to, Path.GetFileName(f)), false);
            return files.Length > 0;
        }
        catch { return false; }
    }

    public static string LogDir
    {
        get
        {
            string dir = Path.Combine(DataDir, "logs");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }
}

/// <summary>Log su file, thread-safe, leggero.</summary>
public static class Log
{
    private static readonly object Gate = new();
    private static string? _file;

    public static void Init(string appName)
    {
        try
        {
            _file = Path.Combine(AppPaths.LogDir, $"{appName}-{DateTime.Now:yyyyMMdd}.log");
            Info($"===== {appName} avviato (v{typeof(Log).Assembly.GetName().Version}) =====");
        }
        catch { _file = null; }
    }

    public static void Info(string msg) => Write("INFO", msg);
    public static void Warn(string msg) => Write("WARN", msg);
    public static void Error(string msg, Exception? ex = null) => Write("ERR ", ex == null ? msg : $"{msg}: {ex}");

    private static void Write(string level, string msg)
    {
        string line = $"{DateTime.Now:HH:mm:ss.fff} {level} {msg}";
        Debug.WriteLine(line);
        if (_file == null) return;
        lock (Gate)
        {
            try { File.AppendAllText(_file, line + Environment.NewLine, Encoding.UTF8); } catch { }
        }
    }
}

/// <summary>Salvataggio/caricamento impostazioni in JSON.</summary>
public static class JsonStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    public static T Load<T>(string fileName) where T : new()
    {
        try
        {
            string path = Path.Combine(AppPaths.DataDir, fileName);
            if (File.Exists(path))
                return JsonSerializer.Deserialize<T>(File.ReadAllText(path), Options) ?? new T();
        }
        catch (Exception ex) { Log.Warn($"Impostazioni {fileName} non leggibili, uso i valori predefiniti ({ex.Message})"); }
        return new T();
    }

    public static void Save<T>(string fileName, T value)
    {
        try
        {
            string path = Path.Combine(AppPaths.DataDir, fileName);
            File.WriteAllText(path, JsonSerializer.Serialize(value, Options));
        }
        catch (Exception ex) { Log.Error($"Salvataggio {fileName} non riuscito", ex); }
    }
}

/// <summary>Orologio monotono in millisecondi (alta risoluzione).</summary>
public static class Clock
{
    private static readonly Stopwatch Sw = Stopwatch.StartNew();
    public static double Ms => Sw.Elapsed.TotalMilliseconds;
    public static long Ticks => Sw.ElapsedTicks;
}

/// <summary>Media mobile esponenziale per statistiche stabili da mostrare in UI.</summary>
public sealed class Ema
{
    private readonly double _alpha;
    private bool _has;
    public double Value { get; private set; }
    public Ema(double alpha = 0.1) => _alpha = alpha;
    public void Add(double v)
    {
        if (!_has) { Value = v; _has = true; }
        else Value += _alpha * (v - Value);
    }
    public void Reset() { _has = false; Value = 0; }
}

/// <summary>Contatore di eventi al secondo.</summary>
public sealed class RateCounter
{
    private int _count;
    private double _windowStart = Clock.Ms;
    public double PerSecond { get; private set; }
    public void Tick()
    {
        Interlocked.Increment(ref _count);
        double now = Clock.Ms;
        double elapsed = now - _windowStart;
        if (elapsed >= 1000)
        {
            PerSecond = Interlocked.Exchange(ref _count, 0) * 1000.0 / elapsed;
            _windowStart = now;
        }
    }
    public void Decay()
    {
        if (Clock.Ms - _windowStart > 2000) PerSecond = 0;
    }
}
