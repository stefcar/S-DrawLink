using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using SDrawLink.Common;
using SDrawLink.Protocol;

namespace SDrawLink.ServerApp;

/// <summary>Lettura e scrittura degli appunti di Windows (testo e immagini) per la condivisione PC ↔ Surface.</summary>
internal static class ClipboardSync
{
    public static (ClipboardKind Kind, byte[] Data)? Read()
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (Clipboard.ContainsText())
                {
                    string text = Clipboard.GetText();
                    return string.IsNullOrEmpty(text) ? null : (ClipboardKind.Text, System.Text.Encoding.UTF8.GetBytes(text));
                }
                if (Clipboard.ContainsImage())
                {
                    var img = Clipboard.GetImage();
                    if (img == null) return null;
                    var enc = new PngBitmapEncoder();
                    enc.Frames.Add(BitmapFrame.Create(img));
                    using var ms = new MemoryStream();
                    enc.Save(ms);
                    return (ClipboardKind.Png, ms.ToArray());
                }
                return null;
            }
            catch (System.Runtime.InteropServices.COMException) { Thread.Sleep(50); } // appunti occupati da un altro programma
            catch (Exception ex) { Log.Warn("Lettura appunti: " + ex.Message); return null; }
        }
        return null;
    }

    public static void Write(ClipboardKind kind, byte[] data)
    {
        for (int attempt = 0; attempt < 3; attempt++)
        {
            try
            {
                if (kind == ClipboardKind.Text) Clipboard.SetText(System.Text.Encoding.UTF8.GetString(data));
                else
                {
                    using var ms = new MemoryStream(data);
                    var dec = new PngBitmapDecoder(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
                    Clipboard.SetImage(dec.Frames[0]);
                }
                return;
            }
            catch (System.Runtime.InteropServices.COMException) { Thread.Sleep(50); }
            catch (Exception ex) { Log.Warn("Scrittura appunti: " + ex.Message); return; }
        }
    }

    /// <summary>Impronta del contenuto, per non rimandare indietro ciò che si è appena ricevuto.</summary>
    public static int Hash(byte[] data)
    {
        var h = new HashCode();
        h.AddBytes(data);
        return h.ToHashCode();
    }
}
