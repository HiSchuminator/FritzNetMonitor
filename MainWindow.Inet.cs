using System.IO;
using System.Net;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace FritzNetMonitor;

public partial class MainWindow
{
    // ================= Internet & Kabel =================
    static string Rate(long? bytesPerSec) => bytesPerSec is long b ? (b * 8 / 1_000_000.0).ToString("0.0") + " Mbit/s" : "–";
    static string Bits(long? bitsPerSec) => bitsPerSec is long b && b > 0 ? (b / 1_000_000.0).ToString("0") + " Mbit/s" : "–";
    static string Vol(long? b) => b is long v ? (v >= 1L << 30 ? (v / (double)(1L << 30)).ToString("0.0") + " GB" : (v / (double)(1L << 20)).ToString("0") + " MB") : "–";
    static string Uptime(long? s)
    {
        if (s is not long v) return "–";
        var t = TimeSpan.FromSeconds(v);
        return t.TotalDays >= 1 ? $"{(int)t.TotalDays} Tage {t.Hours} h" : $"{(int)t.TotalHours} h {t.Minutes} min";
    }

    static string AccessName(string t)
    {
        var l = (t ?? "").ToLowerInvariant();
        return l.Contains("cable") ? "Kabel (DOCSIS)" : l.Contains("fiber") || l.Contains("fibre") ? "Glasfaser" : l.Contains("dsl") ? "DSL"
             : l.Contains("ethernet") ? "Ethernet (externes Modem)" : l.Contains("mobile") || l.Contains("lte") ? "Mobilfunk" : t ?? "";
    }

    Border Card(string title, params (string K, string V)[] rows)
    {
        var p = new StackPanel();
        p.Children.Add(new TextBlock { Text = title, FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 8) });
        foreach (var (k, v) in rows.Where(r => r.V.Length > 0 && r.V != "–"))
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 4) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.Children.Add(new TextBlock { Text = k, Foreground = (Brush)FindResource("Muted") });
            var val = new TextBlock { Text = v, FontWeight = FontWeights.Medium, TextWrapping = TextWrapping.Wrap };
            Grid.SetColumn(val, 1); g.Children.Add(val); p.Children.Add(g);
        }
        return new Border { Style = (Style)FindResource("CardBorder"), Padding = new Thickness(18, 14, 18, 12), Margin = new Thickness(0, 0, 0, 12), Child = p };
    }

    void RenderInet()
    {
        InetPanel.Children.Clear();
        if (_wan == null) { InetPanel.Children.Add(new TextBlock { Text = "Keine Internetdaten verfügbar.", Foreground = (Brush)FindResource("Muted") }); return; }
        var w = _wan;
        if (w.Error.Length > 0 && w.Status.Length == 0)
        {
            InetPanel.Children.Add(new TextBlock { Text = "Internetstatus nicht abrufbar: " + w.Error, Foreground = Br("#B91C1C"), TextWrapping = TextWrapping.Wrap });
            return;
        }
        var err = w.LastError is "" or "ERROR_NONE" ? "" : w.LastError;
        InetPanel.Children.Add(Ui.Hero(w.Connected ? "🌐" : "⛔", w.Connected ? "Verbindung steht" : "Keine Verbindung", w.Connected ? Uptime(w.UptimeSec) : (err.Length > 0 ? err : w.Status),
            w.Connected ? Ui.Green : Ui.Red, w.ExternalIp is "" or "0.0.0.0" ? "" : "IP " + w.ExternalIp, w.RateDown != null ? "⬇ " + Rate(w.RateDown) : "", w.RateUp != null ? "⬆ " + Rate(w.RateUp) : ""));
        InetPanel.Children.Add(Card("Internetverbindung",
            ("Status", w.Connected ? "● Verbunden" : "● GETRENNT (" + w.Status + ")"),
            ("Online seit", w.Connected ? Uptime(w.UptimeSec) : ""),
            ("Öffentliche IP-Adresse", w.ExternalIp is "" or "0.0.0.0" ? "" : w.ExternalIp),
            ("Zugangsart", AccessName(w.AccessType)), ("Leitung (physisch)", w.LinkStatus == "Up" ? "Verbunden (Up)" : w.LinkStatus),
            ("Letzter Fehler", err),
            ("Aktuell Empfang / Senden", w.RateDown != null || w.RateUp != null ? Rate(w.RateDown) + "  /  " + Rate(w.RateUp) : ""),
            ("Maximale Rate Empfang / Senden", w.MaxDown != null ? Bits(w.MaxDown) + "  /  " + Bits(w.MaxUp) : ""),
            ("Datenmenge seit Verbindung", w.TotalDown != null ? Vol(w.TotalDown) + " empfangen · " + Vol(w.TotalUp) + " gesendet" : "")));

        AddSpeedCard();
        var dx = w.Docsis;
        if (dx == null || !dx.Available)
        {
            InetPanel.Children.Add(new TextBlock
            {
                Text = "Keine Kabel-Signalwerte (DOCSIS) verfügbar – bei DSL-/Glasfaser-Boxen oder fehlender Berechtigung ist das normal." + (dx?.Error.Length > 0 ? " (" + dx.Error + ")" : ""),
                Foreground = (Brush)FindResource("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(2, 0, 0, 0)
            });
            return;
        }
        string Range(IEnumerable<DocsisChannel> c, Func<DocsisChannel, double?> f, string unit)
        {
            var v = c.Select(f).Where(x => x != null).Select(x => x!.Value).ToList();
            return v.Count == 0 ? "" : v.Min() == v.Max() ? $"{v[0]:0.#} {unit}" : $"{v.Min():0.#} … {v.Max():0.#} {unit}";
        }
        var dsP = dx.Ds.Select(c => c.Power).Where(x => x != null).Select(x => x!.Value).ToList();
        var usP = dx.Us.Select(c => c.Power).Where(x => x != null).Select(x => x!.Value).ToList();
        bool dsOk = dsP.Count == 0 || (dsP.Min() >= -10 && dsP.Max() <= 10);
        bool usOk = usP.Count == 0 || usP.Max() <= 52;
        long uncorr = dx.Ds.Sum(c => c.NonCorrErr ?? 0), corr = dx.Ds.Sum(c => c.CorrErr ?? 0);
        InetPanel.Children.Add(Card("Kabel-Signalqualität (DOCSIS)",
            ("Bewertung", dsOk && usOk ? "✔ Pegel im üblichen Bereich" : "⚠ Pegel außerhalb des üblichen Bereichs – ggf. Provider/Hausanschluss prüfen"),
            ("Downstream-Kanäle", dx.Ds.Count.ToString()), ("Pegel Downstream", Range(dx.Ds, c => c.Power, "dBmV")),
            ("Signalqualität (MER/MSE)", Range(dx.Ds, c => c.Quality, "dB")),
            ("Upstream-Kanäle", dx.Us.Count.ToString()), ("Pegel Upstream", Range(dx.Us, c => c.Power, "dBmV")),
            ("Korrigierte Fehler", dx.Ds.Any(c => c.CorrErr != null) ? corr.ToString("N0") : ""),
            ("Nicht korrigierbare Fehler", dx.Ds.Any(c => c.NonCorrErr != null) ? uncorr.ToString("N0") + (uncorr > 0 ? "  (steigt der Wert stetig, deutet das auf Störungen hin)" : "") : ""),
            ("Richtwerte", "Downstream ca. −10 … +10 dBmV, Upstream höchstens ca. 52 dBmV. Nur grobe Orientierung.")));

        var rows = dx.Ds.Select(c => new { Richtung = "Down", Typ = c.Type, Frequenz = c.Frequency, Modulation = c.Modulation, Pegel = c.Power?.ToString("0.#") ?? "", Qualität = c.Quality?.ToString("0.#") ?? "", Fehler = c.NonCorrErr?.ToString() ?? "" })
            .Concat(dx.Us.Select(c => new { Richtung = "Up", Typ = c.Type, Frequenz = c.Frequency, Modulation = c.Modulation, Pegel = c.Power?.ToString("0.#") ?? "", Qualität = "", Fehler = "" })).ToList();
        var grid = new DataGrid { ItemsSource = rows, MaxHeight = 320, AutoGenerateColumns = true, IsReadOnly = true };
        InetPanel.Children.Add(new Border { Style = (Style)FindResource("CardBorder"), Padding = new Thickness(14), Child = grid, Margin = new Thickness(0, 0, 0, 12) });
        AddCableHistory();
    }

    int _cableRange;

    /// <summary>Verlauf des Kabelsignals: belegt Störungen mit Uhrzeit (z. B. für den Kabelanbieter).</summary>
    void AddCableHistory()
    {
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 8) };
        var combo = new ComboBox { Width = 140, SelectedIndex = _cableRange };
        foreach (var t in new[] { "Letzte 24 Stunden", "Letzte 7 Tage", "Letzte 30 Tage" }) combo.Items.Add(t);
        DockPanel.SetDock(combo, Dock.Right); head.Children.Add(combo);
        head.Children.Add(new TextBlock { Text = "Verlauf Kabelsignal", FontWeight = FontWeights.SemiBold, FontSize = 15, VerticalAlignment = VerticalAlignment.Center });
        var p = new StackPanel();
        p.Children.Add(head);
        var charts = new List<(Canvas cv, Action draw)>();
        void Chart(string title, Action<Canvas, TimeSpan> draw)
        {
            p.Children.Add(new TextBlock { Text = title, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 8, 0, 2), FontSize = 12 });
            var cv = new Canvas { Height = 130, Background = Brushes.White };
            TimeSpan Span() => _cableRange == 1 ? TimeSpan.FromDays(7) : _cableRange == 2 ? TimeSpan.FromDays(30) : TimeSpan.FromHours(24);
            cv.SizeChanged += (_, _) => draw(cv, Span());
            charts.Add((cv, () => draw(cv, Span())));
            p.Children.Add(cv);
        }
        Chart("Downstream-Pegel in dBmV (niedrigster und höchster Kanal)", (cv, s) =>
            History.DrawSeries(cv, s, "dBmV", false, (x => x.DsMin, "#2563EB", "min"), (x => x.DsMax, "#0D9488", "max")));
        Chart("Upstream-Pegel in dBmV (höchster Kanal)", (cv, s) =>
            History.DrawSeries(cv, s, "dBmV", false, (x => x.UsMax, "#CA8A04", "max")));
        Chart("Signalqualität in dB (schlechtester Kanal, höher = besser)", (cv, s) =>
            History.DrawSeries(cv, s, "dB", false, (x => x.Mer, "#7C3AED", "min")));
        Chart("Neue nicht korrigierbare Fehler je Messung (Anstiege = Störungen)", (cv, s) =>
            History.DrawSeries(cv, s, "", true, (x => x.Uncorr is long u ? u : null, "#DC2626", "Fehler")));
        Chart("Datenrate in Mbit/s (Empfang / Senden, Momentwert)", (cv, s) =>
            History.DrawSeries(cv, s, "Mbit/s", false, (x => x.Down is long d ? d * 8 / 1e6 : null, "#2563EB", "Empf."), (x => x.Up is long u ? u * 8 / 1e6 : null, "#F97316", "Senden")));
        combo.SelectionChanged += (_, _) => { _cableRange = combo.SelectedIndex; foreach (var (_, d) in charts) d(); };
        InetPanel.Children.Add(new Border { Style = (Style)FindResource("CardBorder"), Padding = new Thickness(16), Child = p });
    }

    // ================= Verlauf =================
    TimeSpan HistSpan => HistRange.SelectedIndex switch { 1 => TimeSpan.FromDays(7), 2 => TimeSpan.FromDays(30), _ => TimeSpan.FromHours(24) };

    void HistRange_Changed(object sender, SelectionChangedEventArgs e) { if (IsLoaded) RenderHistory(); }
    void HistChart_SizeChanged(object sender, SizeChangedEventArgs e) => History.DrawChart(HistChart, HistSpan);

    void RenderHistory()
    {
        if (!IsLoaded) return;
        var span = HistSpan;
        History.DrawChart(HistChart, span);
        var names = _netAll.Where(d => d.Key.Length > 0).GroupBy(d => d.Key).ToDictionary(g => g.Key, g => g.First().DisplayName);
        foreach (var s in _zigAll) names[s.Key] = s.DisplayName;
        var imp = new HashSet<string>(_netAll.Where(d => d.IsImportant).Select(d => d.Key).Concat(_zigAll.Where(s => s.IsImportant).Select(s => s.Key)));
        foreach (var k in imp) if (names.ContainsKey(k)) names[k] = "★ " + names[k];
        HistList.Children.Clear();
        var list = History.Compute(span, names).OrderByDescending(a => imp.Contains(a.Key)).ToList();
        int n = History.All.Count(s => s.T >= DateTime.Now - span);
        HistNote.Text = n == 0 ? "Der Verlauf füllt sich mit jeder Aktualisierung (alle 5 Minuten, solange die App läuft – auch im Infobereich)."
            : $"{n} Messpunkte · grün = online, grau = offline, leer = App war nicht aktiv. Sortiert nach geringster Verfügbarkeit.";
        foreach (var a in list)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 5) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(210) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
            g.Children.Add(new TextBlock { Text = a.Name, TextTrimming = TextTrimming.CharacterEllipsis, ToolTip = a.Name, VerticalAlignment = VerticalAlignment.Center });
            var strip = new Viewbox { Stretch = Stretch.Fill, Height = 14, Child = History.Strip(a, span, 1000), Margin = new Thickness(8, 0, 12, 0) };
            Grid.SetColumn(strip, 1); g.Children.Add(strip);
            var info = new TextBlock
            {
                Text = $"{a.Pct:0} %  ·  {a.Changes} Wechsel" + (a.LastOn is DateTime t && a.Pct < 100 ? "  ·  zuletzt " + t.ToString(span.TotalHours <= 24 ? "HH:mm" : "dd.MM. HH:mm") : ""),
                Foreground = a.Pct < 90 ? Br("#B45309") : (Brush)FindResource("Muted"), VerticalAlignment = VerticalAlignment.Center, FontSize = 12
            };
            Grid.SetColumn(info, 2); g.Children.Add(info);
            HistList.Children.Add(g);
        }
    }
}
