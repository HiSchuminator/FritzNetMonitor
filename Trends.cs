using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FritzNetMonitor;

/// <summary>Kabel-Trend: vergleicht die letzten Tage mit den Tagen davor und warnt vor einer schleichenden Verschlechterung (Vorwarnung, bevor es zu Ausfällen kommt).</summary>
public static class CableTrend
{
    public record Day(DateTime Date, double? MerMin, long UncorrAdd, double? UsMax, double? DsMin, double? DsMax, int Count);

    /// <summary>Tageswerte der letzten 30 Tage aus dem Verlauf. Zählerstände werden pro Tag als Zuwachs gerechnet (Neustarts der Box = Zähler fällt, wird übersprungen).</summary>
    public static List<Day> Days()
    {
        var list = new List<Day>();
        foreach (var g in History.All.Where(s => s.Mer != null || s.Uncorr != null).GroupBy(s => s.T.Date).OrderBy(g => g.Key))
        {
            var snaps = g.OrderBy(s => s.T).ToList();
            long add = 0; long? prev = null;
            foreach (var s in snaps)
            {
                if (s.Uncorr == null) continue;
                if (prev != null && s.Uncorr >= prev) add += s.Uncorr.Value - prev.Value;
                prev = s.Uncorr;
            }
            var mer = snaps.Where(s => s.Mer != null).Select(s => s.Mer!.Value).ToList();
            var us = snaps.Where(s => s.UsMax != null).Select(s => s.UsMax!.Value).ToList();
            var dmin = snaps.Where(s => s.DsMin != null).Select(s => s.DsMin!.Value).ToList();
            var dmax = snaps.Where(s => s.DsMax != null).Select(s => s.DsMax!.Value).ToList();
            list.Add(new Day(g.Key, mer.Count > 0 ? mer.Min() : null, add, us.Count > 0 ? us.Average() : null,
                dmin.Count > 0 ? dmin.Min() : null, dmax.Count > 0 ? dmax.Max() : null, snaps.Count));
        }
        return list;
    }

    /// <summary>Tageswerte aus dem Langzeitspeicher, überlagert von den genaueren Werten der letzten 30 Tage.</summary>
    public static List<Day> LongDays()
    {
        var map = new SortedDictionary<DateTime, Day>();
        foreach (var a in Daily.All.Values) map[a.D.Date] = new Day(a.D.Date, a.Mer, a.Unc, a.Us, a.DsMin, a.DsMax, a.N);
        foreach (var d in Days()) map[d.Date] = d;
        return map.Values.ToList();
    }

    /// <summary>Vergleicht die letzten 14 Tage mit den Wochen 5–17 davor – schleichende Veränderung über Monate.</summary>
    public static Finding? LongTermFinding()
    {
        var all = LongDays().Where(d => d.Count >= 12).ToList(); var today = DateTime.Today;
        var recent = all.Where(d => d.Date > today.AddDays(-15)).ToList();
        var older = all.Where(d => d.Date <= today.AddDays(-35) && d.Date > today.AddDays(-125)).ToList();
        if (recent.Count < 5 || older.Count < 14) return null;
        double aR = recent.Average(d => (double)d.UncorrAdd), aB = older.Average(d => (double)d.UncorrAdd);
        var mR = recent.Where(d => d.MerMin != null).Select(d => d.MerMin!.Value).ToList(); var mB = older.Where(d => d.MerMin != null).Select(d => d.MerMin!.Value).ToList();
        string mer = mR.Count > 0 && mB.Count > 0 ? $", die schlechteste Signalqualität von Ø {mB.Average():0.#} dB auf Ø {mR.Average():0.#} dB" : "";
        bool worseMer = mR.Count > 0 && mB.Count > 0 && mB.Average() - mR.Average() >= 2;
        if ((aR >= 200 && aR >= aB * 1.8 + 50) || worseMer)
            return new Finding(aR >= 500 || (worseMer && mR.Average() < 32) ? 2 : 1, "Kabel-Trend", $"Langzeit: Seit Monaten verschlechtert sich die Leitung – die Fehlerzahl stieg von Ø {aB:N0} auf Ø {aR:N0} pro Tag{mer}. Mit diesen Werten lässt sich beim Anbieter eine Leitungsprüfung verlangen.");
        return new Finding(0, "Kabel-Trend", $"Langzeit: Keine schleichende Verschlechterung über {older.Count + recent.Count} Tage erkennbar (Ø {aB:N0} → Ø {aR:N0} Fehler pro Tag).");
    }

    public static List<Finding> Findings()
    {
        var f = new List<Finding>();
        var lt = LongTermFinding(); if (lt != null && lt.Sev > 0) f.Add(lt);
        var all = LongDays().Where(d => d.Count >= 12).ToList();    // mindestens ca. 1 Stunde Daten am Tag
        var today = DateTime.Today;
        var recent = all.Where(d => d.Date > today.AddDays(-4)).ToList();                       // letzte 3 Tage + heute
        var baseline = all.Where(d => d.Date <= today.AddDays(-4) && d.Date > today.AddDays(-18)).ToList();
        if (recent.Count < 2 || baseline.Count < 3) return f;   // zu wenig Daten für einen Vergleich

        double aR = recent.Average(d => (double)d.UncorrAdd), aB = baseline.Average(d => (double)d.UncorrAdd);
        string fe = $"Ø {aR:N0} pro Tag in den letzten {recent.Count} Tagen gegenüber Ø {aB:N0} in den {baseline.Count} Tagen davor";
        if (aR >= 300 && aR >= aB * 2 + 100) f.Add(new(2, "Kabel-Trend", $"Vorwarnung: Die nicht korrigierbaren Kabelfehler nehmen deutlich zu ({fe}). Wenn das anhält, drohen Aussetzer – Stecker/Splitter prüfen und frühzeitig den Kabelanbieter informieren."));
        else if (aR >= 100 && aR >= aB * 1.5 + 30) f.Add(new(1, "Kabel-Trend", $"Die nicht korrigierbaren Kabelfehler steigen leicht ({fe})."));

        var mR = recent.Where(d => d.MerMin != null).Select(d => d.MerMin!.Value).ToList();
        var mB = baseline.Where(d => d.MerMin != null).Select(d => d.MerMin!.Value).ToList();
        if (mR.Count > 0 && mB.Count > 0)
        {
            double r = mR.Average(), b = mB.Average();
            if (b - r >= 1.5) f.Add(new(r < 32 ? 2 : 1, "Kabel-Trend", $"Die schlechteste Signalqualität sinkt ({b:0.#} dB → {r:0.#} dB im Tagesminimum). {(r < 32 ? "Vorwarnung: nähert sich dem Bereich, in dem Aussetzer auftreten." : "Noch unkritisch, aber beobachten.")}"));
        }
        var uR = recent.Where(d => d.UsMax != null).Select(d => d.UsMax!.Value).ToList();
        var uB = baseline.Where(d => d.UsMax != null).Select(d => d.UsMax!.Value).ToList();
        if (uR.Count > 0 && uB.Count > 0 && uR.Average() - uB.Average() >= 2)
            f.Add(new(1, "Kabel-Trend", $"Der Upstream-Pegel steigt ({uB.Average():0.#} → {uR.Average():0.#} dBmV). Das kann auf wachsende Dämpfung oder eine lockere Verbindung hindeuten."));
        var dR = recent.Where(d => d.DsMin != null && d.DsMax != null).Select(d => (d.DsMin!.Value + d.DsMax!.Value) / 2).ToList();
        var dB = baseline.Where(d => d.DsMin != null && d.DsMax != null).Select(d => (d.DsMin!.Value + d.DsMax!.Value) / 2).ToList();
        if (dR.Count > 0 && dB.Count > 0 && Math.Abs(dR.Average() - dB.Average()) >= 3)
            f.Add(new(1, "Kabel-Trend", $"Der mittlere Downstream-Pegel hat sich um {Math.Abs(dR.Average() - dB.Average()):0.#} dB verschoben ({dB.Average():0.#} → {dR.Average():0.#} dBmV)."));

        if (f.Count == 0) f.Add(new(0, "Kabel-Trend", $"Keine Verschlechterung der Kabelwerte erkennbar (Vergleich der letzten {recent.Count} Tage mit den {baseline.Count} Tagen davor)."));
        return f;
    }
}

/// <summary>Verlauf eines einzelnen Geräts: wann war es online (30 Tage × 24 Stunden).</summary>
public static class DeviceHistory
{
    /// <summary>Anzahl Wechsel online↔offline in den letzten Tagen.</summary>
    public static int Changes(string key, int days)
    {
        if (key.Length == 0) return 0;
        int n = 0; bool? last = null;
        foreach (var s in History.All.Where(s => s.T >= DateTime.Now.AddDays(-days)).OrderBy(s => s.T))
        {
            bool on = s.On.Contains(key);
            if (last != null && on != last) n++;
            last = on;
        }
        return n;
    }

    static Color Lerp(Color a, Color b, double t) => Color.FromRgb((byte)(a.R + (b.R - a.R) * t), (byte)(a.G + (b.G - a.G) * t), (byte)(a.B + (b.B - a.B) * t));

    public static void Show(Window owner, string name, string key)
    {
        var snaps = History.All.OrderBy(s => s.T).ToList();
        var w = new Window
        {
            Title = "Verlauf: " + name, Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner, Width = 860, Height = 820,
            Background = (Brush)Application.Current.FindResource("Bg"), FontFamily = owner.FontFamily
        };
        w.SetResourceReference(Control.ForegroundProperty, "Text");
        var root = new StackPanel { Margin = new Thickness(22, 18, 22, 14) };
        var muted = (Brush)Application.Current.FindResource("Muted");
        root.Children.Add(new TextBlock { Text = name, FontSize = 22, FontWeight = FontWeights.SemiBold });
        root.Children.Add(new TextBlock { Text = "Wann war das Gerät in den letzten 30 Tagen online? (aus dem Verlauf, solange die App lief)", Foreground = muted, Margin = new Thickness(0, 2, 0, 12) });

        if (key.Length == 0 || snaps.Count < 6)
        {
            root.Children.Add(new TextBlock { Text = "Noch nicht genug Verlaufsdaten vorhanden.", Foreground = muted });
            w.Content = root; w.ShowDialog(); return;
        }

        // Zellen: Tag × Stunde
        var today = DateTime.Today; const int Days = 30;
        var tot = new int[Days, 24]; var on = new int[Days, 24];
        int allSnaps = 0, allOn = 0; DateTime? lastChange = null; bool? lastState = null; string lastDir = "";
        foreach (var s in snaps)
        {
            int di = (today - s.T.Date).Days; if (di < 0 || di >= Days) continue;
            bool isOn = s.On.Contains(key);
            tot[di, s.T.Hour]++; if (isOn) on[di, s.T.Hour]++;
            allSnaps++; if (isOn) allOn++;
            if (lastState != null && lastState != isOn) { lastChange = s.T; lastDir = isOn ? "online" : "offline"; }
            lastState = isOn;
        }
        int changes7 = Changes(key, 7);

        // typische Stunden
        var avgHour = new double[24];
        for (int h = 0; h < 24; h++)
        {
            double sum = 0; int cnt = 0;
            for (int d = 0; d < Days; d++) if (tot[d, h] > 0) { sum += (double)on[d, h] / tot[d, h]; cnt++; }
            avgHour[h] = cnt == 0 ? -1 : sum / cnt;
        }
        string pattern;
        if (avgHour.All(x => x >= 0.9)) pattern = "rund um die Uhr online";
        else if (avgHour.Where(x => x >= 0).All(x => x <= 0.1)) pattern = "fast nie online";
        else
        {
            var ranges = new List<string>(); int start = -1;
            for (int h = 0; h <= 24; h++)
            {
                bool hi = h < 24 && avgHour[h] >= 0.6;
                if (hi && start < 0) start = h;
                if (!hi && start >= 0) { ranges.Add($"{start:00}–{h:00} Uhr"); start = -1; }
            }
            pattern = ranges.Count == 0 ? "unregelmäßig online" : "meist online: " + string.Join(", ", ranges);
        }

        void Line(string t) => root.Children.Add(new TextBlock { Text = t, Margin = new Thickness(0, 0, 0, 3), TextWrapping = TextWrapping.Wrap });
        Line($"Online-Anteil: {100.0 * allOn / Math.Max(1, allSnaps):0} % der erfassten Zeit");
        Line($"Typisches Muster: {pattern}");
        Line($"Wechsel online/offline in den letzten 7 Tagen: {changes7}" + (changes7 >= 8 ? "  (häufig – möglicherweise instabile Verbindung oder Energiesparmodus)" : ""));
        if (lastChange != null) Line($"Letzter Wechsel: {lastChange:dd.MM.yyyy HH:mm} → {lastDir}");
        root.Children.Add(new Border { Height = 8 });

        // Raster
        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(78) });
        for (int h = 0; h < 24; h++) grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        for (int d = 0; d < Days; d++) grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(17) });
        for (int h = 0; h < 24; h += 2)
        {
            var t = new TextBlock { Text = h.ToString("00"), FontSize = 10.5, Foreground = muted, Margin = new Thickness(1, 0, 0, 2) };
            Grid.SetColumn(t, h + 1); Grid.SetColumnSpan(t, 2); grid.Children.Add(t);
        }
        var offC = (Color)ColorConverter.ConvertFromString("#FCA5A5"); var midC = (Color)ColorConverter.ConvertFromString("#FCD34D"); var onC = (Color)ColorConverter.ConvertFromString("#16A34A");
        for (int d = 0; d < Days; d++)
        {
            var date = today.AddDays(-d);
            var lbl = new TextBlock { Text = d == 0 ? "heute" : date.ToString("ddd dd.MM."), FontSize = 11, Foreground = muted, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(lbl, d + 1); grid.Children.Add(lbl);
            for (int h = 0; h < 24; h++)
            {
                double? fr = tot[d, h] > 0 ? (double)on[d, h] / tot[d, h] : null;
                var cell = new Border
                {
                    Margin = new Thickness(0.5), CornerRadius = new CornerRadius(2),
                    Background = fr == null ? Brushes.Transparent : new SolidColorBrush(fr.Value < 0.5 ? Lerp(offC, midC, fr.Value * 2) : Lerp(midC, onC, (fr.Value - 0.5) * 2)),
                    BorderBrush = fr == null ? new SolidColorBrush(Color.FromArgb(40, 128, 128, 128)) : Brushes.Transparent, BorderThickness = new Thickness(fr == null ? 1 : 0),
                    ToolTip = fr == null ? $"{date:dd.MM.} {h:00}:00 – keine Daten (App lief nicht)" : $"{date:dd.MM.} {h:00}:00 – {fr * 100:0} % online"
                };
                Grid.SetRow(cell, d + 1); Grid.SetColumn(cell, h + 1); grid.Children.Add(cell);
            }
        }
        root.Children.Add(grid);
        var leg = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 8, 0, 0) };
        void Sw(Brush b, string t, bool border = false) { leg.Children.Add(new Border { Width = 14, Height = 14, Background = b, CornerRadius = new CornerRadius(2), Margin = new Thickness(0, 0, 5, 0), BorderBrush = muted, BorderThickness = new Thickness(border ? 1 : 0) }); leg.Children.Add(new TextBlock { Text = t, Foreground = muted, FontSize = 12, Margin = new Thickness(0, 0, 16, 0) }); }
        Sw(new SolidColorBrush(onC), "online"); Sw(new SolidColorBrush(offC), "offline"); Sw(new SolidColorBrush(midC), "teils online"); Sw(Brushes.Transparent, "keine Daten (App lief nicht)", true);
        root.Children.Add(leg);
        w.Content = new ScrollViewer { Content = root, VerticalScrollBarVisibility = ScrollBarVisibility.Auto };
        w.ShowDialog();
    }
}

public partial class MainWindow
{
    /// <summary>Karte "Kabel-Trend": tägliche Werte der letzten 14 Tage.</summary>
    void AddTrendCard()
    {
        var days = CableTrend.Days().Where(d => d.Date >= DateTime.Today.AddDays(-13)).ToList();
        if (days.Count < 3) return;
        var muted = (Brush)FindResource("Muted");
        var p = new StackPanel();
        p.Children.Add(new TextBlock { Text = "Kabel-Trend", FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 2) });
        p.Children.Add(new TextBlock { Text = "Tageswerte der letzten Tage – so fällt eine schleichende Verschlechterung früh auf", Foreground = muted, FontSize = 12, Margin = new Thickness(0, 0, 0, 8) });
        var g = new Grid();
        string[] heads = { "Tag", "Neue nicht korrigierbare Fehler", "", "Schlechteste Qualität", "Upstream Ø" };
        double[] widths = { 90, 0, 120, 130, 110 };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(120) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(100) });
        g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        string[] h2 = { "Tag", "Neue nicht korrigierbare Fehler", "", "Schlechteste Qualität", "Upstream Ø" };
        for (int c = 0; c < 5; c++) if (h2[c].Length > 0) { var t = new TextBlock { Text = h2[c], Foreground = muted, FontSize = 12, Margin = new Thickness(0, 0, 0, 4) }; Grid.SetColumn(t, c); if (c == 1) Grid.SetColumnSpan(t, 2); g.Children.Add(t); }
        double max = Math.Max(1, days.Max(d => (double)d.UncorrAdd));
        int row = 1;
        foreach (var d in days)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            void Cell(int col, UIElement e) { Grid.SetRow(e, row); Grid.SetColumn(e, col); g.Children.Add(e); }
            Cell(0, new TextBlock { Text = d.Date == DateTime.Today ? "heute" : d.Date.ToString("ddd dd.MM."), Foreground = muted, Margin = new Thickness(0, 2, 0, 2) });
            var bar = new Border { Height = 10, CornerRadius = new CornerRadius(5), HorizontalAlignment = HorizontalAlignment.Left, Background = Br(d.UncorrAdd >= 500 ? "#DC2626" : d.UncorrAdd >= 100 ? "#F59E0B" : "#16A34A"), Margin = new Thickness(0, 2, 8, 2) };
            var host = new Grid(); host.SizeChanged += (_, e) => bar.Width = d.UncorrAdd <= 0 ? 2 : Math.Max(3, (e.NewSize.Width - 10) * d.UncorrAdd / max); host.Children.Add(bar);
            Cell(1, host);
            Cell(2, new TextBlock { Text = d.UncorrAdd.ToString("N0"), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 2, 14, 2) });
            Cell(3, new TextBlock { Text = d.MerMin != null ? $"{d.MerMin:0.#} dB" : "–", Margin = new Thickness(0, 2, 0, 2) });
            Cell(4, new TextBlock { Text = d.UsMax != null ? $"{d.UsMax:0.#} dBmV" : "–", Margin = new Thickness(0, 2, 0, 2) });
            row++;
        }
        p.Children.Add(g);
        var tr = CableTrend.Findings();
        if (tr.Count > 0) p.Children.Add(new TextBlock { Text = tr[0].Text, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0), Foreground = tr[0].Sev >= 2 ? Br("#B45309") : (Brush)FindResource("Text") });
        p.Children.Add(new TextBlock { Text = "Der Tageswert ist der Zuwachs des Fehlerzählers, solange die App lief. Tage ohne ausreichende Daten fehlen.", Foreground = muted, FontSize = 11.5, Margin = new Thickness(0, 6, 0, 0), TextWrapping = TextWrapping.Wrap });
        AnalysisPanel.Children.Add(PlainCard(p));
    }

    void ShowDeviceHistory(NetDevice d) => DeviceHistory.Show(this, d.DisplayName, d.Key);
    void DeviceHistory_Click(object sender, RoutedEventArgs e) { if (NetGrid.SelectedItem is NetDevice d) ShowDeviceHistory(d); }
}
