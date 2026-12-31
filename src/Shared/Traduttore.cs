using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using SDrawLink.Common;

namespace SDrawLink.Ui;

/// <summary>
/// Traduce i testi scritti nelle finestre XAML (in italiano) con le traduzioni di <see cref="Lingua"/>.
/// Ricorda il testo originale di ogni elemento, così si può cambiare lingua con la finestra aperta.
/// I testi impostati dal codice non vengono toccati: il codice li traduce da sé con Tr().
/// </summary>
public static class Traduttore
{
    private sealed class Voce { public string Originale = ""; public string Applicato = ""; }
    private static readonly ConditionalWeakTable<DependencyObject, Dictionary<DependencyProperty, Voce>> _voci = new();

    /// <summary>Traduce la finestra ora e ogni volta che cambia la lingua; <paramref name="dopo"/> riscrive i testi del codice.</summary>
    public static void Collega(Window w, Action? dopo = null)
    {
        Applica(w);
        void OnCambiata() => w.Dispatcher.InvokeAsync(() => { Applica(w); dopo?.Invoke(); });
        Lingua.Cambiata += OnCambiata;
        w.Closed += (_, _) => Lingua.Cambiata -= OnCambiata;
    }

    public static void Applica(DependencyObject root) => Visita(root, new HashSet<DependencyObject>());

    private static void Visita(object o, HashSet<DependencyObject> visti)
    {
        if (o is not DependencyObject d || !visti.Add(d)) return;

        switch (d)
        {
            case Window w:
                Testo(w, Window.TitleProperty);
                break;
            case TextBlock tb when BindingOperations.IsDataBound(tb, TextBlock.TextProperty):
                return;
            case Run run:
                Testo(run, Run.TextProperty);
                break;
            case HeaderedContentControl hc:
                if (hc.Header is string) Testo(hc, HeaderedContentControl.HeaderProperty);
                if (hc.Content is string) Testo(hc, ContentControl.ContentProperty);
                break;
            case ContentControl cc when cc.Content is string:
                Testo(cc, ContentControl.ContentProperty);
                break;
        }

        if (d is FrameworkElement fe)
        {
            if (fe.ToolTip is string) Testo(fe, FrameworkElement.ToolTipProperty);
            if (!string.IsNullOrEmpty(AutomationProperties.GetName(fe))) Testo(fe, AutomationProperties.NameProperty);
        }

        if (d is TextBlock t)
        {
            // Text="..." scritto nella finestra: si traduce la proprietà; altrimenti i singoli <Run>
            if (t.ReadLocalValue(TextBlock.TextProperty) is string) Testo(t, TextBlock.TextProperty);
            else foreach (var inline in t.Inlines.ToList()) Visita(inline, visti);
            return;
        }
        if (d is Span span)
        {
            foreach (var inline in span.Inlines.ToList()) Visita(inline, visti);
            return;
        }
        if (d is ItemsControl ic && ic.ItemsSource != null) return; // elementi dei dati, già tradotti dal codice

        foreach (var child in LogicalTreeHelper.GetChildren(d).OfType<object>().ToList()) Visita(child, visti);
    }

    private static void Testo(DependencyObject d, DependencyProperty p)
    {
        if (BindingOperations.IsDataBound(d, p)) return;
        if (d.GetValue(p) is not string attuale || attuale.Length == 0) return;

        var mappa = _voci.GetOrCreateValue(d);
        if (!mappa.TryGetValue(p, out var v) || v.Applicato != attuale)
        {
            // prima volta, oppure il codice ha cambiato il testo: questo diventa il nuovo originale
            v = new Voce { Originale = attuale };
            mappa[p] = v;
        }
        string nuovo = Lingua.Tr(v.Originale);
        v.Applicato = nuovo;
        if (nuovo != attuale) d.SetValue(p, nuovo);
    }
}
