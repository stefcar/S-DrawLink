using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;

namespace SDrawLink.Common;

/// <summary>
/// Testi nella lingua scelta. L'italiano è scritto nei sorgenti e fa da chiave;
/// l'inglese sta in Lingue\en.json accanto al programma: "testo italiano": "traduzione".
/// </summary>
public static class Lingua
{
    public static readonly (string Codice, string Nome)[] Disponibili = [("it", "Italiano"), ("en", "English")];
    public static string Cartella { get; set; } = Path.Combine(AppContext.BaseDirectory, "Lingue");
    private static readonly CultureInfo _sistema = CultureInfo.CurrentUICulture;

    /// <summary>"it" oppure "en".</summary>
    public static string Attuale { get; private set; } = "it";
    private static Dictionary<string, string> _testi = [];

    /// <summary>Cambia quando si sceglie un'altra lingua: le finestre aperte si aggiornano.</summary>
    public static event Action? Cambiata;

    public static bool Esiste(string? c) => Disponibili.Any(l => l.Codice == c);

    /// <summary>Lingua di Windows se disponibile, altrimenti inglese.</summary>
    public static string DiWindows => _sistema.TwoLetterISOLanguageName == "it" ? "it" : "en";

    /// <summary>Lingua scelta durante l'installazione (registro), se c'è.</summary>
    public static string? DaInstallazione()
    {
        try
        {
            foreach (var root in new[] { Microsoft.Win32.Registry.CurrentUser, Microsoft.Win32.Registry.LocalMachine })
            {
                using var k = root.OpenSubKey(@"Software\S-DrawLink");
                if (k?.GetValue("Lingua") is string s && Esiste(s)) return s;
            }
        }
        catch { }
        return null;
    }

    /// <param name="scelta">"auto", null oppure il codice di una lingua</param>
    public static void Imposta(string? scelta)
    {
        string c = Esiste(scelta) ? scelta! : DaInstallazione() ?? DiWindows;
        _testi = c == "it" ? [] : Leggi(Path.Combine(Cartella, c + ".json"));
        bool diversa = c != Attuale;
        Attuale = c;
        var cult = CultureInfo.GetCultureInfo(c == "it" ? "it-IT" : "en-US");
        CultureInfo.DefaultThreadCurrentUICulture = cult;
        CultureInfo.CurrentUICulture = cult;
        if (diversa) Cambiata?.Invoke();
    }

    private static Dictionary<string, string> Leggi(string f)
    {
        try { return JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(f, Encoding.UTF8)) ?? []; }
        catch (Exception e) { Log.Warn($"Traduzioni non leggibili ({f}): {e.Message}"); return []; } // resta l'italiano
    }

    /// <summary>Traduce un testo italiano; con valori, usa {0}, {1}… come string.Format.</summary>
    public static string Tr(string it, params object?[] valori)
    {
        string t = _testi.GetValueOrDefault(it) ?? it;
        if (valori.Length == 0) return t;
        try { return string.Format(CultureInfo.CurrentCulture, t, valori); }
        catch (FormatException) { return string.Format(CultureInfo.CurrentCulture, it, valori); }
    }
}

/// <summary>Versione installata dal Microsoft Store (pacchetto MSIX) o con l'installer.</summary>
public static class Pacchetto
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern int GetCurrentPackageFamilyName(ref int length, StringBuilder? name);

    private static readonly Lazy<string?> _famiglia = new(() =>
    {
        try
        {
            int len = 0;
            if (GetCurrentPackageFamilyName(ref len, null) != 122 /* ERROR_INSUFFICIENT_BUFFER */) return null;
            var sb = new StringBuilder(len);
            return GetCurrentPackageFamilyName(ref len, sb) == 0 ? sb.ToString() : null;
        }
        catch { return null; }
    });

    /// <summary>Vero se il programma gira come app del Microsoft Store.</summary>
    public static bool DalloStore => _famiglia.Value != null;
    public static string? Famiglia => _famiglia.Value;

    /// <summary>Cartella dei dati del pacchetto (ApplicationData.LocalFolder).</summary>
    public static string CartellaDati => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Packages", Famiglia!, "LocalState");
}
