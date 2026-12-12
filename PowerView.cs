using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FritzNetMonitor;

/// <summary>Stromverbrauch der Smart-Home-Steckdosen mit Messfunktion (aus dem Verlauf berechnet) inkl. Kosten.</summary>
public class PowerView : ScrollViewer
{
    readonly StackPanel _p = new() { Margin = new Thickness(0, 4, 4, 12) };
    readonly TextBox _price = new() { Width = 80, Height = 30, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 0, 6, 0), HorizontalContentAlignment = HorizontalAlignment.Right };
    List<SmartDevice> _smart = new();
    static Brush B(string h) => (Brush)new BrushConverter().ConvertFromString(h)!;
    static Brush Muted => (Brush)Application.Current.FindResource("Muted");

    public PowerView()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto; Content = _p;
        _price.Text = AppSettingsStore.Current.PricePerKwh.ToString("0.00");
        _price.LostFocus += (_, _) =>
        {
            if (double.TryParse(_price.Text.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) && v >= 0 && v < 5)
            { AppSettingsStore.Current.PricePerKwh = v; AppSettingsStore.Save(); }
            Render();
        };
    }

    public void Update(List<SmartDevice> smart) { _smart = smart; Render(); }

    /// <summary>kWh im Zeitraum: Leistungsmittel zwischen zwei Messpunkten × Zeit (Lücken der App werden nicht mitgerechnet).</summary>
    static double Kwh(string key, DateTime from, DateTime to)
    {
        double wh = 0; Snap? prev = null;
        foreach (var s in History.All)
        {
            if (s.T < from || s.T > to || s.Pw == null || !s.Pw.TryGetValue(key, out var w)) { prev = null; continue; }
            if (prev?.Pw != null && prev.Pw.TryGetValue(key, out var pw) && s.T - prev.T <= History.MaxGap)
                wh += (w + pw) / 2 * (s.T - prev.T).TotalHours;
            prev = s;
        }
        return wh / 1000;
    }

    void Render()
    {
        _p.Children.Clear();
        double price = AppSettingsStore.Current.PricePerKwh;
        var meters = _smart.Where(s => s.PowerW != null).ToList();

        var head = new DockPanel { Margin = new Thickness(2, 0, 0, 10) };
        var pr = new StackPanel { Orientation = Orientation.Horizontal };
        pr.Children.Add(new TextBlock { Text = "Strompreis (€/kWh): ", VerticalAlignment = VerticalAlignment.Center, Foreground = Muted });
        pr.Children.Add(_price);
        DockPanel.SetDock(pr, Dock.Right); head.Children.Add(pr);
        head.Children.Add(new TextBlock { Text = "Stromverbrauch der Steckdosen", FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        _p.Children.Add(head);

        if (meters.Count == 0)
        {
            _p.Children.Add(Wrap(new TextBlock
            {
                Text = "Keine Steckdosen mit Messfunktion gefunden. Sobald eine DECT-Steckdose (z. B. FRITZ!DECT 200/210) angelernt ist, erscheinen hier Leistung, Verbrauch und Kosten.",
                Foreground = Muted, TextWrapping = TextWrapping.Wrap
            }));
            return;
        }

        var now = DateTime.Now; var today = now.Date;
        var rows = meters.Select(m => new
        {
            m,
            Now = m.PowerW ?? 0,
            D = Kwh(m.Key, today, now), W7 = Kwh(m.Key, now.AddDays(-7), now), W30 = Kwh(m.Key, now.AddDays(-30), now)
        }).ToList();
        double tNow = rows.Sum(r => r.Now), tD = rows.Sum(r => r.D), t7 = rows.Sum(r => r.W7), t30 = rows.Sum(r => r.W30);

        // Kennzahlen
        var cards = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Margin = new Thickness(-4, 0, -4, 8) };
        void Card(string label, string value, string sub)
        {
            var sp = new StackPanel();
            sp.Children.Add(new TextBlock { Text = label, Foreground = Muted, FontSize = 12 });
            sp.Children.Add(new TextBlock { Text = value, FontSize = 24, FontWeight = FontWeights.SemiBold });
            sp.Children.Add(new TextBlock { Text = sub, Foreground = Muted, FontSize = 12 });
            cards.Children.Add(new Border { Style = (Style)Application.Current.FindResource("CardBorder"), Margin = new Thickness(4), Padding = new Thickness(16, 12, 16, 12), Child = sp });
        }
        Card("Aktuell", $"{tNow:0.#} W", $"{rows.Count} Steckdose(n)");
        Card("Heute", $"{tD:0.00} kWh", $"≈ {tD * price:0.00} €");
        Card("Letzte 7 Tage", $"{t7:0.0} kWh", $"≈ {t7 * price:0.00} €");
        Card("Letzte 30 Tage", $"{t30:0.0} kWh", $"≈ {t30 * price:0.00} € · Hochrechnung Jahr ≈ {t30 * 12.17 * price:0} €");
        _p.Children.Add(cards);

        var grid = new DataGrid { AutoGenerateColumns = false, IsReadOnly = true, HeadersVisibility = DataGridHeadersVisibility.Column, CanUserAddRows = false, MaxHeight = 260 };
        void Col(string h, string path, double w, string? fmt = null) =>
            grid.Columns.Add(new DataGridTextColumn { Header = h, Binding = new System.Windows.Data.Binding(path) { StringFormat = fmt }, Width = w <= 0 ? new DataGridLength(1, DataGridLengthUnitType.Star) : w });
        Col("Steckdose", "Name", 0); Col("Raum", "Room", 110); Col("Jetzt (W)", "Now", 90, "0.#"); Col("Heute (kWh)", "D", 100, "0.00"); Col("7 Tage (kWh)", "W7", 100, "0.0"); Col("30 Tage (kWh)", "W30", 110, "0.0"); Col("Kosten 30 Tage (€)", "Cost", 140, "0.00");
        grid.ItemsSource = rows.Select(r => new { Name = r.m.DisplayName, r.m.Room, r.Now, r.D, r.W7, r.W30, Cost = r.W30 * price }).ToList();
        _p.Children.Add(Wrap(grid));

        // Verbrauch je Tag (14 Tage)
        var chart = new StackPanel();
        chart.Children.Add(new TextBlock { Text = "Verbrauch je Tag (alle Steckdosen)", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
        var days = Enumerable.Range(0, 14).Select(i => today.AddDays(-i)).Reverse()
            .Select(d => (d, kwh: rows.Sum(r => Kwh(r.m.Key, d, d.AddDays(1))))).ToList();
        double max = Math.Max(0.01, days.Max(x => x.kwh));
        foreach (var (d, kwh) in days)
        {
            var g = new Grid { Margin = new Thickness(0, 1, 0, 1) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(110) });
            g.Children.Add(new TextBlock { Text = d == today ? "heute" : d.ToString("ddd dd.MM."), Foreground = Muted });
            var bar = new Border { Height = 12, CornerRadius = new CornerRadius(6), Background = B("#F59E0B"), HorizontalAlignment = HorizontalAlignment.Left };
            var host = new Grid(); host.SizeChanged += (_, e) => bar.Width = kwh <= 0 ? 0 : Math.Max(3, (e.NewSize.Width - 10) * kwh / max); host.Children.Add(bar);
            Grid.SetColumn(host, 1); g.Children.Add(host);
            var v = new TextBlock { Text = kwh > 0 ? $"{kwh:0.00} kWh · {kwh * price:0.00} €" : "–", Foreground = Muted, HorizontalAlignment = HorizontalAlignment.Right }; Grid.SetColumn(v, 2); g.Children.Add(v);
            chart.Children.Add(g);
        }
        chart.Children.Add(new TextBlock { Text = "Berechnet aus den Leistungswerten bei jeder Aktualisierung (alle 5 Minuten). Zeiten, in denen die App nicht lief, fehlen. Der Wert ist eine gute Schätzung, kein geeichter Zähler.", Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
        _p.Children.Add(Wrap(chart));
    }

    static Border Wrap(UIElement e) => new() { Style = (Style)Application.Current.FindResource("CardBorder"), Padding = new Thickness(14), Margin = new Thickness(0, 0, 0, 12), Child = e };
}
