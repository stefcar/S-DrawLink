using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using SDrawLink.Common;

namespace SDrawLink.ClientApp;

/// <summary>Apre/chiude la tastiera touch di Windows sul Surface.</summary>
internal static class TouchKeyboard
{
    [ComImport, Guid("37c994e7-432b-4834-a2f7-dce1f13b834b"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ITipInvocation
    {
        void Toggle(IntPtr hwnd);
    }

    [DllImport("user32.dll")]
    private static extern IntPtr GetDesktopWindow();

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowW(string lpClassName, string? lpWindowName);

    public static void Toggle()
    {
        try
        {
            if (FindWindowW("IPTip_Main_Window", null) == IntPtr.Zero)
            {
                string tabTip = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles), @"microsoft shared\ink\TabTip.exe");
                if (File.Exists(tabTip))
                {
                    Process.Start(new ProcessStartInfo(tabTip) { UseShellExecute = true });
                    Thread.Sleep(300);
                }
            }
            var type = Type.GetTypeFromCLSID(new Guid("4ce576fa-83dc-4F88-951c-9d0782b4e376"));
            if (type == null) return;
            var tip = (ITipInvocation)Activator.CreateInstance(type)!;
            tip.Toggle(GetDesktopWindow());
            Marshal.ReleaseComObject(tip);
        }
        catch (Exception ex)
        {
            Log.Warn("Tastiera touch non disponibile: " + ex.Message);
        }
    }
}
