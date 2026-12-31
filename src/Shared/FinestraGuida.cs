using System.IO;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using SDrawLink.Common;
using static SDrawLink.Common.Lingua;

namespace SDrawLink.Ui;

/// <summary>
/// Guida del programma (F1). Il testo sta in Guida\it.md e Guida\en.md accanto al programma,
/// in un Markdown ridotto: "# titolo", "## capitolo", "### paragrafo", "- elenco", "1. passi", "> consiglio", **grassetto**.
/// Le righe tra [installer] (o [store]) e [fine] valgono solo per quella versione del programma.
/// </summary>
public sealed class FinestraGuida : Window
{
    private static FinestraGuida? _aperta;

    private readonly ListBox _indice = new();
    private readonly FlowDocumentScrollViewer _viewer = new();
    private readonly TextBlock _titolo = new();
    private readonly List<(string Titolo, Block Blocco)> _capitoli = [];

    /// <summary>Apre la guida, o la porta in primo piano se è già aperta. <paramref name="capitolo"/>: inizio del titolo del capitolo da mostrare.</summary>
    public static void Mostra(Window? owner, string? capitolo = null)
    {
        if (_aperta == null)
        {
            _aperta = new FinestraGuida();
            if (owner != null && owner.IsVisible && owner.WindowState == WindowState.Normal) { _aperta.Left = owner.Left + 40; _aperta.Top = owner.Top + 40; _aperta.WindowStartupLocation = WindowStartupLocation.Manual; }
            _aperta.Closed += (_, _) => _aperta = null;
            _aperta.Show();
        }
        if (_aperta.WindowState == WindowState.Minimized) _aperta.WindowState = WindowState.Normal;
        _aperta.Activate();
        if (capitolo != null) _aperta.VaiA(capitolo);
    }

    private FinestraGuida()
    {
        Width = 1000; Height = 720; MinWidth = 640; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Background = Res("Page");
        FontFamily = (FontFamily)Application.Current.FindResource("UiFont");
        UseLayoutRounding = true;
        TextOptions.SetTextFormattingMode(this, TextFormattingMode.Display);
        if (Application.Current.MainWindow?.Icon is ImageSource ico) Icon = ico;

        var header = new DockPanel { Margin = new Thickness(28, 20, 28, 12) };
        header.Children.Add(new Image { Source = (ImageSource)Application.Current.FindResource("Logo"), Width = 36, Height = 36, Margin = new Thickness(0, 0, 14, 0) });
        _titolo.FontFamily = (FontFamily)Application.Current.FindResource("DisplayFont");
        _titolo.FontSize = 24; _titolo.FontWeight = FontWeights.SemiBold; _titolo.Foreground = Res("Text");
        _titolo.VerticalAlignment = VerticalAlignment.Center;
        header.Children.Add(_titolo);

        _indice.BorderThickness = new Thickness(0);
        _indice.Background = Brushes.Transparent;
        _indice.Margin = new Thickness(16, 0, 8, 16);
        ScrollViewer.SetHorizontalScrollBarVisibility(_indice, ScrollBarVisibility.Disabled);
        _indice.SelectionChanged += (_, _) =>
        {
            if (_indice.SelectedIndex >= 0 && _indice.SelectedIndex < _capitoli.Count) _capitoli[_indice.SelectedIndex].Blocco.BringIntoView();
        };

        var card = new Border
        {
            Background = Res("Surface"), BorderBrush = Res("Border"), BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(12), Margin = new Thickness(8, 0, 28, 24), Padding = new Thickness(8),
            Child = _viewer,
        };
        _viewer.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
        _viewer.IsToolBarVisible = false;

        var grid = new Grid();
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        grid.RowDefinitions.Add(new RowDefinition());
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        Grid.SetColumnSpan(header, 2);
        Grid.SetRow(_indice, 1); Grid.SetRow(card, 1); Grid.SetColumn(card, 1);
        grid.Children.Add(header); grid.Children.Add(_indice); grid.Children.Add(card);
        Content = grid;

        KeyDown += (_, e) => { if (e.Key == Key.Escape) Close(); };
        Carica();
        void OnCambiata() => Dispatcher.InvokeAsync(Carica);
        Lingua.Cambiata += OnCambiata;
        Closed += (_, _) => Lingua.Cambiata -= OnCambiata;
    }

    private static Brush Res(string key) => (Brush)Application.Current.FindResource(key);

    private void VaiA(string inizio)
    {
        int i = _capitoli.FindIndex(c => c.Titolo.StartsWith(inizio, StringComparison.OrdinalIgnoreCase));
        if (i >= 0) _indice.SelectedIndex = i;
    }

    // ------------------------------------------------------------ testo
    private void Carica()
    {
        string dir = Path.Combine(AppContext.BaseDirectory, "Guida");
        string file = Path.Combine(dir, Attuale + ".md");
        if (!File.Exists(file)) file = Path.Combine(dir, "it.md");
        string testo;
        try { testo = File.ReadAllText(file, Encoding.UTF8); }
        catch (Exception ex) { testo = "# S-DrawLink\n\n" + Tr("La guida non è disponibile: {0}", ex.Message); }

        _capitoli.Clear();
        var doc = new FlowDocument
        {
            FontFamily = (FontFamily)Application.Current.FindResource("UiFont"),
            FontSize = 15, Foreground = Res("Text"), PagePadding = new Thickness(28, 16, 28, 28),
            LineHeight = 23, TextAlignment = TextAlignment.Left, ColumnWidth = 900,
        };
        Title = Tr("Guida di S-DrawLink");
        _titolo.Text = Title;

        List? lista = null;
        bool numerata = false, salta = false;
        foreach (string raw in testo.Replace("\r", "").Split('\n'))
        {
            string riga = raw.TrimEnd();
            if (riga is "[installer]" or "[store]") { salta = (riga == "[store]") != Pacchetto.DalloStore; continue; }
            if (riga == "[fine]") { salta = false; continue; }
            if (salta) continue;
            Match num = Regex.Match(riga, @"^\d+\.\s+(.*)$");
            bool voce = riga.StartsWith("- ") || num.Success;
            if (!voce) lista = null;

            if (riga.Length == 0) continue;
            if (riga.StartsWith("# "))
            {
                Title = riga[2..].Trim(); _titolo.Text = Title;
            }
            else if (riga.StartsWith("## "))
            {
                var h = new Paragraph(new Run(riga[3..].Trim()))
                {
                    FontFamily = (FontFamily)Application.Current.FindResource("DisplayFont"),
                    FontSize = 21, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, _capitoli.Count == 0 ? 4 : 26, 0, 6),
                    Foreground = Res("Text"),
                };
                doc.Blocks.Add(h);
                _capitoli.Add((riga[3..].Trim(), h));
            }
            else if (riga.StartsWith("### "))
            {
                doc.Blocks.Add(new Paragraph(new Run(riga[4..].Trim()))
                { FontSize = 16.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 12, 0, 2), Foreground = Res("AccentPressed") });
            }
            else if (riga.StartsWith("> "))
            {
                var p = new Paragraph { Margin = new Thickness(0) };
                AggiungiTesto(p.Inlines, riga[2..]);
                doc.Blocks.Add(new Section(p)
                {
                    Background = Res("AccentSofter"), BorderBrush = Res("AccentLight"), BorderThickness = new Thickness(3, 0, 0, 0),
                    Padding = new Thickness(14, 8, 14, 8), Margin = new Thickness(0, 8, 0, 8),
                });
            }
            else if (voce)
            {
                bool n = num.Success;
                if (lista == null || numerata != n)
                {
                    lista = new List { MarkerStyle = n ? TextMarkerStyle.Decimal : TextMarkerStyle.Disc, Margin = new Thickness(0, 2, 0, 8), Padding = new Thickness(24, 0, 0, 0) };
                    numerata = n;
                    doc.Blocks.Add(lista);
                }
                var p = new Paragraph { Margin = new Thickness(0, 2, 0, 2) };
                AggiungiTesto(p.Inlines, n ? num.Groups[1].Value : riga[2..]);
                lista.ListItems.Add(new ListItem(p));
            }
            else
            {
                var p = new Paragraph { Margin = new Thickness(0, 4, 0, 6) };
                AggiungiTesto(p.Inlines, riga);
                doc.Blocks.Add(p);
            }
        }
        _viewer.Document = doc;
        _indice.ItemsSource = null;
        _indice.ItemsSource = _capitoli.Select(c => new TextBlock { Text = c.Titolo, TextWrapping = TextWrapping.Wrap, FontSize = 14, Margin = new Thickness(6, 7, 6, 7), Foreground = Res("Text") }).ToList();
    }

    /// <summary>**grassetto** e `codice` dentro una riga.</summary>
    private static void AggiungiTesto(InlineCollection target, string text)
    {
        foreach (Match m in Regex.Matches(text, @"\*\*(.+?)\*\*|`(.+?)`|([^*`]+|[*`])"))
        {
            if (m.Groups[1].Success) target.Add(new Bold(new Run(m.Groups[1].Value)));
            else if (m.Groups[2].Success) target.Add(new Run(m.Groups[2].Value) { FontFamily = new FontFamily("Consolas"), Background = Res("SurfaceAlt") });
            else target.Add(new Run(m.Groups[3].Value));
        }
    }
}
