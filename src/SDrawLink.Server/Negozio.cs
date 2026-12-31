using System.Runtime.CompilerServices;
using Windows.ApplicationModel;
using Windows.ApplicationModel.Activation;
using SDrawLink.Common;

namespace SDrawLink.ServerApp;

/// <summary>
/// Quello che cambia quando S-DrawLink è installato dal Microsoft Store.
/// Da chiamare solo se <see cref="Pacchetto.DalloStore"/>: fuori dal pacchetto queste funzioni di Windows non esistono.
/// </summary>
internal static class Negozio
{
    public const string IdAvvio = "SDrawLinkAvvio"; // lo stesso di AppxManifest.xml

    /// <summary>Vero se Windows ha avviato il programma all'accesso (attività di avvio del pacchetto).</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool AvviatoConWindows()
    {
        try { return AppInstance.GetActivatedEventArgs()?.Kind == ActivationKind.StartupTask; }
        catch (Exception e) { Log.Error("Tipo di avvio", e); return false; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static bool AvvioAttivo()
    {
        try { return StartupTask.GetAsync(IdAvvio).AsTask().GetAwaiter().GetResult().State is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy; }
        catch (Exception e) { Log.Error("Stato avvio automatico", e); return false; }
    }

    /// <summary>Falso se l'avvio è stato disattivato da Impostazioni › App › Avvio: solo l'utente può riattivarlo da lì.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static async Task<bool> ImpostaAvvio(bool si)
    {
        try
        {
            var t = await StartupTask.GetAsync(IdAvvio);
            if (!si) { t.Disable(); return true; }
            var s = t.State == StartupTaskState.Disabled ? await t.RequestEnableAsync() : t.State;
            return s is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;
        }
        catch (Exception e) { Log.Error("Avvio automatico", e); return false; }
    }
}
