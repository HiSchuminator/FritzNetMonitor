using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FritzNetMonitor;

/// <summary>Stromverbrauch der Smart-Home-Steckdosen mit Messfunktion (aus dem Verlauf berechnet) inkl. Kosten.</summary>
public class PowerView : ScrollViewer
{
    /// <summary>Klick auf eine Kachel öffnet die Detailangaben des Geräts.</summary>
    public event Action<SmartDevice>? DetailRequested;
    void Clickable(FrameworkElement card, SmartDevice d) { card.Cursor = System.Windows.Input.Cursors.Hand; card.ToolTip ??= "Klicken für die Detailangaben"; card.MouseLeftButtonUp += (_, e) => { if (!e.Handled) DetailRequested?.Invoke(d); }; }

    readonly StackPanel _p = new() { Margin = new Thickness(0, 4, 4, 12) };
    readonly TextBox _price = new() { Width = 80, Height = 30, VerticalContentAlignment = VerticalAlignment.Center, Padding = new Thickness(6, 0, 6, 0), HorizontalContentAlignment = HorizontalAlignment.Right };
    List<SmartDevice> _smart = new();
    static Brush B(string h) => (Brush)new BrushConverter().ConvertFromString(h)!;
    static Brush Muted => (Brush)Application.Current.FindResource("Muted");

    public PowerView()
    {
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto; Content = _p;
        _price.Text = AppSettingsStore.Current.PricePerKwh.ToString("0.00"); _price.ToolTip = "Ihr Preis pro Kilowattstunde (steht auf der Stromrechnung, z. B. 0,35). Daraus berechnet die App alle Kosten.";
        _price.LostFocus += (_, _) =>
        {
            if (double.TryParse(_price.Text.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v) && v >= 0 && v < 5)
            { AppSettingsStore.Current.PricePerKwh = v; AppSettingsStore.Save(); }
            Render();
        };
    }

    public void Update(List<SmartDevice> smart) { _smart = smart; Render(); }

    /// <summary>kWh im Zeitraum: Leistungsmittel zwischen zwei Messpunkten × Zeit (Lücken der App werden nicht mitgerechnet).</summary>
    internal static double Kwh(string key, DateTime from, DateTime to)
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

    /// <summary>Kwh und erfasste Stunden im Zeitraum.</summary>
    static (double kwh, double hours) Cover(string key, DateTime from, DateTime to)
    {
        double wh = 0, h = 0; Snap? prev = null;
        foreach (var s in History.All)
        {
            if (s.T < from || s.T > to || s.Pw == null || !s.Pw.TryGetValue(key, out var w)) { prev = null; continue; }
            if (prev?.Pw != null && prev.Pw.TryGetValue(key, out var pw) && s.T - prev.T <= History.MaxGap)
            { var dt = (s.T - prev.T).TotalHours; wh += (w + pw) / 2 * dt; h += dt; }
            prev = s;
        }
        return (wh / 1000, h);
    }

    /// <summary>Betrag lesbar: unter 10 Cent in Cent, sonst in Euro.</summary>
    internal static string Money(double eur) => Math.Abs(eur) < 0.1 ? $"{eur * 100:0.0#} ct" : $"{eur:0.00} €";

    /// <summary>Prognose für Monat und Jahr aus der mittleren Leistung, Grundlast (Standby) und Trend gegenüber der Vorwoche.</summary>
    Border Forecast(List<SmartDevice> meters, double price)
    {
        var now = DateTime.Now; var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = "Prognose", FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 2) });
        var rows = meters.Select(m =>
        {
            var c7 = Cover(m.Key, now.AddDays(-7), now); var c30 = Cover(m.Key, now.AddDays(-30), now);
            var c = c7.hours >= 24 ? c7 : c30;                       // lieber die letzten 7 Tage, sonst alles Verfügbare
            double avgW = c.hours > 1 ? c.kwh * 1000 / c.hours : 0;
            var vals = History.All.Where(s => s.T >= now.AddDays(-30) && s.Pw != null && s.Pw.ContainsKey(m.Key)).Select(s => s.Pw![m.Key]).OrderBy(x => x).ToList();
            double baseW = vals.Count >= 20 ? vals[(int)(vals.Count * 0.1)] : 0;   // 10-%-Quantil = Grundlast
            var prevWeek = Cover(m.Key, now.AddDays(-14), now.AddDays(-7));
            return (m, avgW, hours: c.hours, baseW, w7: c7, prevWeek);
        }).Where(r => r.hours > 1).ToList();
        if (rows.Count == 0)
        {
            sp.Children.Add(new TextBlock { Text = "Noch zu wenig Messdaten für eine Prognose (mindestens ein paar Stunden Verlauf nötig).", Foreground = Muted });
            return Wrap(sp);
        }
        double totW = rows.Sum(r => r.avgW), maxHours = rows.Max(r => r.hours);
        double monthKwh = totW * 24 * 30.4 / 1000, yearKwh = totW * 8760 / 1000;
        sp.Children.Add(new TextBlock { Text = $"Datenbasis: {(maxHours >= 24 ? (maxHours / 24).ToString("0.#") + " Tage" : maxHours.ToString("0") + " Stunden")} erfasst" + (maxHours < 72 ? " – die Prognose ist noch ungenau und wird mit der Zeit besser." : "."), Foreground = Muted, FontSize = 12, Margin = new Thickness(0, 0, 0, 8) });

        var big = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Margin = new Thickness(-4, 0, -4, 6) };
        void K(string l, string v, string s) { var p = new StackPanel(); p.Children.Add(new TextBlock { Text = l, Foreground = Muted, FontSize = 12 }); p.Children.Add(new TextBlock { Text = v, FontSize = 20, FontWeight = FontWeights.SemiBold }); p.Children.Add(new TextBlock { Text = s, Foreground = Muted, FontSize = 12 }); big.Children.Add(new Border { Margin = new Thickness(4), Padding = new Thickness(4, 2, 4, 2), Child = p }); }
        K("Pro Monat (≈)", $"{monthKwh:0.0} kWh", $"≈ {monthKwh * price:0.00} €");
        K("Pro Jahr (≈)", $"{yearKwh:0} kWh", $"≈ {yearKwh * price:0} €");
        double baseTot = rows.Sum(r => r.baseW);
        K("Grundlast (Standby)", $"{baseTot:0.#} W", $"≈ {baseTot * 8.76 * price:0} € pro Jahr");
        sp.Children.Add(big);

        // laufender Monat
        var som = new DateTime(now.Year, now.Month, 1); int dim = DateTime.DaysInMonth(now.Year, now.Month);
        double sofar = rows.Sum(r => Cover(r.m.Key, som, now).kwh);
        double restH = (som.AddMonths(1) - now).TotalHours;
        double eom = sofar + totW * restH / 1000;
        sp.Children.Add(new TextBlock { Text = $"Laufender Monat: bisher {sofar:0.0} kWh ({sofar * price:0.00} €), bis Monatsende voraussichtlich {eom:0.0} kWh ≈ {eom * price:0.00} €.", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 3) });
        double w7 = rows.Sum(r => r.w7.kwh), p7 = rows.Sum(r => r.prevWeek.kwh), hw7 = rows.Min(r => r.w7.hours), hp7 = rows.Min(r => r.prevWeek.hours);
        if (hw7 >= 100 && hp7 >= 100 && p7 > 0.05)
        {
            double ch = (w7 / p7 - 1) * 100;
            sp.Children.Add(new TextBlock { Text = $"Trend: Die letzten 7 Tage lagen {Math.Abs(ch):0} % {(ch >= 0 ? "über" : "unter")} der Woche davor ({w7:0.0} kWh gegenüber {p7:0.0} kWh).", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 3) });
        }
        // teuerste Verbraucher & Standby
        var top = rows.OrderByDescending(r => r.avgW).Take(3).Where(r => r.avgW > 0.5).ToList();
        if (top.Count > 0 && totW > 0)
            sp.Children.Add(new TextBlock { Text = "Größte Verbraucher: " + string.Join(", ", top.Select(r => $"{r.m.DisplayName} ({r.avgW:0.#} W Ø, ≈ {r.avgW * 8.76 * price:0} €/Jahr, {100 * r.avgW / totW:0} %)")) + ".", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 3) });
        var sb = rows.Where(r => r.baseW >= 0.5 && r.avgW > 0 && r.baseW / r.avgW >= 0.6).OrderByDescending(r => r.baseW).ToList();
        if (sb.Count > 0)
            sp.Children.Add(new TextBlock { Text = "Dauerlast: " + string.Join(", ", sb.Select(r => $"{r.m.DisplayName} zieht ständig mindestens {r.baseW:0.#} W (≈ {r.baseW * 8.76 * price:0} € pro Jahr)")) + ". Wer das Gerät nicht dauernd braucht, spart durch Abschalten – oder ist es ein Gerät, das ohnehin durchlaufen muss (z. B. NAS, Router).", TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 3), Foreground = Muted });
        sp.Children.Add(new TextBlock { Text = "Hochrechnung aus der mittleren Leistung der erfassten Zeit; tatsächliche Werte schwanken mit der Nutzung.", Foreground = Muted, FontSize = 11.5, Margin = new Thickness(0, 4, 0, 0) });
        return Wrap(sp);
    }

    void Render()
    {
        _p.Children.Clear();
        double price = AppSettingsStore.Current.PricePerKwh; _price.Text = price.ToString("0.00");
        var meters = _smart.Where(s => s.PowerW != null && s.Type != "Stromzähler").ToList();

        var head = new DockPanel { Margin = new Thickness(2, 0, 0, 10) };
        var pr = new StackPanel { Orientation = Orientation.Horizontal };
        pr.Children.Add(new TextBlock { Text = "Strompreis (€/kWh): ", VerticalAlignment = VerticalAlignment.Center, Foreground = Muted });
        (_price.Parent as System.Windows.Controls.Panel)?.Children.Remove(_price);   // sonst: „bereits logisches Kind eines anderen Elements“ beim zweiten Aufbau
        pr.Children.Add(_price);
        DockPanel.SetDock(pr, Dock.Right); head.Children.Add(pr);
        head.Children.Add(new TextBlock { Text = "Stromverbrauch der Steckdosen", FontSize = 16, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
        _p.Children.Add(head);
        if (AppSettingsStore.Current.BasePricePerMonth > 0) _p.Children.Add(new TextBlock { Text = $"Grundpreis des Anbieters: {AppSettingsStore.Current.BasePricePerMonth:0.00} € im Monat ({AppSettingsStore.Current.BasePricePerMonth * 12:0.00} € im Jahr) – fix, nicht in den Gerätekosten unten enthalten.", Foreground = Muted, FontSize = 12, Margin = new Thickness(2, -4, 0, 8), TextWrapping = TextWrapping.Wrap });

        // Stromzähler (OBI Energy Tracker, Shelly, Tasmota, MQTT): messen meist das ganze Haus und sind deshalb nicht in der Summe der Steckdosen
        var houses = _smart.Where(s => s.Type == "Stromzähler").ToList();
        if (houses.Count > 0)
        {
            _p.Children.Add(new TextBlock { Text = "Stromzähler (Hausanschluss)", FontSize = 16, FontWeight = FontWeights.SemiBold, Margin = new Thickness(2, 4, 0, 8) });
            var hw = new WrapPanel { Margin = new Thickness(-4, 0, -4, 12) };
            var nowH = DateTime.Now;
            foreach (var z in houses.OrderBy(z => z.DisplayName))
            {
                var edge = z.IsPresent ? Ui.Blue : Ui.Red; var sp = new StackPanel(); var hd = new DockPanel();
                var pill = Ui.Pill(z.IsPresent ? "aktuell" : "keine aktuelle Meldung", edge); DockPanel.SetDock(pill, Dock.Right); hd.Children.Add(pill);
                hd.Children.Add(new TextBlock { Text = z.DisplayName, FontWeight = FontWeights.SemiBold, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
                sp.Children.Add(hd); sp.Children.Add(new TextBlock { Text = z.Radio, Foreground = Muted, FontSize = 11.5 });
                var big = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 4) };
                big.Children.Add(new TextBlock { Text = z.PowerW is double w0 ? $"{w0:0.#}" : "–", FontSize = 30, FontWeight = FontWeights.Bold });
                big.Children.Add(new TextBlock { Text = " W jetzt", FontSize = 13, Foreground = Muted, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 5) });
                sp.Children.Add(big);
                double kd = z.KwhToday ?? Kwh(z.Key, nowH.Date, nowH); double? km = z.KwhMonth;
                var g2 = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1 };
                void Mini2(string l, string v) { var s2 = new StackPanel(); s2.Children.Add(new TextBlock { Text = l, Foreground = Muted, FontSize = 11 }); s2.Children.Add(new TextBlock { Text = v, FontWeight = FontWeights.SemiBold, FontSize = 13 }); g2.Children.Add(s2); }
                Mini2("Heute", $"{kd:0.00} kWh\n{Money(kd * price)}");
                if (km != null) Mini2("Dieser Monat", $"{km:0.0} kWh\n{Money(km.Value * price)}");
                sp.Children.Add(g2);
                if (z.PowerW is double w1) sp.Children.Add(new TextBlock { Text = $"jetzt ≈ {Money(w1 / 1000 * price)} pro Stunde", Foreground = Muted, FontSize = 11.5, Margin = new Thickness(0, 4, 0, 0) });
                if (z.Note.Length > 0) sp.Children.Add(new TextBlock { Text = z.Note, Foreground = Muted, FontSize = 11, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
                var card = Ui.Card(sp, edge, 14, new Thickness(4)); card.Width = 292; Clickable(card, z); hw.Children.Add(card);
            }
            _p.Children.Add(hw);
        }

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
            D = m.KwhToday ?? Kwh(m.Key, today, now), W7 = Kwh(m.Key, now.AddDays(-7), now), W30 = Kwh(m.Key, now.AddDays(-30), now)
        }).ToList();
        double tNow = rows.Sum(r => r.Now), tD = rows.Sum(r => r.D), t7 = rows.Sum(r => r.W7), t30 = rows.Sum(r => r.W30);

        // Kennzahlen
        var cards = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Margin = new Thickness(-4, 0, -4, 8) };
        void Card(string label, string value, string sub, string glyph, Brush color, string tip)
        {
            var sp = new StackPanel();
            var h = new StackPanel { Orientation = Orientation.Horizontal };
            h.Children.Add(Ui.Icon(glyph, color, 30)); var l = new TextBlock { Text = label, Foreground = Muted, FontSize = 12.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0) }; h.Children.Add(l);
            sp.Children.Add(h);
            sp.Children.Add(new TextBlock { Text = value, FontSize = 26, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 8, 0, 0) });
            sp.Children.Add(new TextBlock { Text = sub, Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap });
            var c = Ui.Card(sp, null, 14, new Thickness(4)); c.ToolTip = tip; cards.Children.Add(c);
        }
        Card("Aktuell", $"{tNow:0.#} W", $"{rows.Count} Steckdose(n) · ≈ {Money(tNow / 1000 * price)} pro Stunde", "⚡", Ui.Blue, "Leistung, die alle messenden Steckdosen in diesem Moment zusammen ziehen. 1000 W = 1 kW.");
        Card("Heute", $"{tD:0.00} kWh", $"≈ {Money(tD * price)}", "📅", Ui.Green, "Verbrauch seit Mitternacht in Kilowattstunden (kWh) und die Kosten bei Ihrem Strompreis oben rechts.");
        Card("Letzte 7 Tage", $"{t7:0.0} kWh", $"≈ {Money(t7 * price)}", "🗓", Ui.Amber, "Verbrauch der letzten sieben Tage. Zeiten, in denen die App nicht lief, fehlen.");
        Card("Letzte 30 Tage", $"{t30:0.0} kWh", $"≈ {Money(t30 * price)} · Hochrechnung Jahr ≈ {t30 * 12.17 * price:0} €", "📈", Ui.Red, "Verbrauch der letzten 30 Tage. Die Jahreszahl rechnet diesen Wert auf zwölf Monate hoch und ist nur ein Richtwert.");
        _p.Children.Add(cards);
        _p.Children.Add(Forecast(meters, price));

        var tiles = new WrapPanel { Margin = new Thickness(-4, 0, -4, 8) };
        double maxNow = Math.Max(1, rows.Max(r => r.Now));
        foreach (var r in rows.OrderByDescending(r => r.Now))
        {
            bool on = r.Now > 1;
            var edge = !r.m.IsPresent ? Ui.Red : on ? Ui.Blue : Ui.Gray;
            var sp = new StackPanel();
            var hd = new DockPanel();
            var pill = Ui.Pill(!r.m.IsPresent ? "nicht erreichbar" : r.m.SwitchOn == false ? "aus" : on ? "verbraucht" : "Standby", edge);
            pill.ToolTip = "Zeigt, ob an der Steckdose gerade Strom fließt. „Standby“ heißt: angeschlossen, aber kaum Verbrauch (unter 1 W).";
            DockPanel.SetDock(pill, Dock.Right); hd.Children.Add(pill);
            hd.Children.Add(new TextBlock { Text = r.m.DisplayName, FontWeight = FontWeights.SemiBold, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
            sp.Children.Add(hd);
            if (r.m.Room.Length > 0) sp.Children.Add(new TextBlock { Text = r.m.Room, Foreground = Muted, FontSize = 11.5 });
            var big = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
            big.Children.Add(new TextBlock { Text = $"{r.Now:0.#}", FontSize = 30, FontWeight = FontWeights.Bold });
            big.Children.Add(new TextBlock { Text = " W jetzt", FontSize = 13, Foreground = Muted, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 5) });
            big.ToolTip = "Momentane Leistung in Watt. Der Balken darunter vergleicht mit der stärksten Steckdose.";
            sp.Children.Add(big);
            var bar = new Grid { Height = 8, Margin = new Thickness(0, 4, 0, 8) };
            bar.Children.Add(new Border { CornerRadius = new CornerRadius(4), Background = Ui.Tint(Ui.Gray, 0.2) });
            var fill = new Border { CornerRadius = new CornerRadius(4), Background = edge, HorizontalAlignment = HorizontalAlignment.Left };
            bar.SizeChanged += (_, e) => fill.Width = Math.Max(r.Now > 0 ? 4 : 0, e.NewSize.Width * r.Now / maxNow); bar.Children.Add(fill);
            sp.Children.Add(bar);
            var g3 = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1 };
            void Mini(string l, string v, string tip) { var s = new StackPanel { ToolTip = tip }; s.Children.Add(new TextBlock { Text = l, Foreground = Muted, FontSize = 11 }); s.Children.Add(new TextBlock { Text = v, FontWeight = FontWeights.SemiBold, FontSize = 13 }); g3.Children.Add(s); }
            Mini("Heute", $"{r.D:0.00} kWh\n{Money(r.D * price)}", "Verbrauch dieser Steckdose seit Mitternacht und was das kostet (Arbeitspreis aus den Einstellungen).");
            Mini("7 Tage", $"{r.W7:0.0} kWh\n{Money(r.W7 * price)}", "Verbrauch der letzten sieben Tage und die Kosten.");
            Mini("30 Tage", $"{r.W30:0.0} kWh\n{Money(r.W30 * price)}", "Verbrauch der letzten 30 Tage und die Kosten.");
            sp.Children.Add(g3);
            var cost = new TextBlock { Text = $"jetzt ≈ {Money(r.Now / 1000 * price)} pro Stunde · 30 Tage ≈ {Money(r.W30 * price)}", Foreground = Muted, FontSize = 11.5, Margin = new Thickness(0, 4, 0, 0), ToolTip = "Kosten der letzten 30 Tage: Verbrauch × Strompreis." };
            sp.Children.Add(cost);
            var card = Ui.Card(sp, edge, 14, new Thickness(4)); card.Width = 292; Clickable(card, r.m); tiles.Children.Add(card);
        }
        _p.Children.Add(tiles);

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
            var v = new TextBlock { Text = kwh > 0 ? $"{kwh:0.00} kWh · {Money(kwh * price)}" : "–", Foreground = Muted, HorizontalAlignment = HorizontalAlignment.Right }; Grid.SetColumn(v, 2); g.Children.Add(v);
            chart.Children.Add(g);
        }
        chart.Children.Add(new TextBlock { Text = "Berechnet aus den Leistungswerten bei jeder Aktualisierung (alle 5 Minuten). Zeiten, in denen die App nicht lief, fehlen. Der Wert ist eine gute Schätzung, kein geeichter Zähler.", Foreground = Muted, FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) });
        _p.Children.Add(Wrap(chart));
        _p.Children.Add(Wrap(MonthChart(rows.Select(r => r.m.Key).ToList(), price)));
    }

    /// <summary>Verbrauch und Kosten je Kalendermonat (bis zu 12 Monate), laufender Monat mit Hochrechnung.</summary>
    static UIElement MonthChart(List<string> keys, double price)
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = "Verbrauch und Kosten je Monat", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 6) });
        var now = DateTime.Now; var first = History.All.Count > 0 ? History.All.Min(s => s.T) : now;
        var cur = new DateTime(now.Year, now.Month, 1);
        var months = Enumerable.Range(0, 12).Select(i => cur.AddMonths(-i)).Reverse().Where(m => m.AddMonths(1) > first).ToList();
        var data = months.Select(m =>
        {
            var to = m.AddMonths(1) > now ? now : m.AddMonths(1);
            double k = keys.Sum(key => Kwh(key, m, to)), h = keys.Sum(key => Cover(key, m, to).hours) / Math.Max(1, keys.Count);
            double span = (to - m).TotalHours; double cov = span > 0 ? Math.Min(1, h / span) : 0;
            return (m, k, cov, running: m == cur);
        }).ToList();
        double max = Math.Max(0.01, data.Count > 0 ? data.Max(x => x.k) : 0.01);
        foreach (var (m, k, cov, running) in data)
        {
            var g = new Grid { Margin = new Thickness(0, 1, 0, 1) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(250) });
            g.Children.Add(new TextBlock { Text = m.ToString("MMM yyyy"), Foreground = Muted });
            var bar = new Border { Height = 12, CornerRadius = new CornerRadius(6), Background = B(running ? "#FBBF24" : "#F59E0B"), HorizontalAlignment = HorizontalAlignment.Left };
            var host = new Grid(); host.SizeChanged += (_, e) => bar.Width = k <= 0 ? 0 : Math.Max(3, (e.NewSize.Width - 10) * k / max); host.Children.Add(bar);
            Grid.SetColumn(host, 1); g.Children.Add(host);
            string note = k <= 0 ? "–" : $"{k:0.0} kWh · {k * price:0.00} €" + (cov < 0.9 ? $" (nur {cov * 100:0} % erfasst)" : "") + (running ? " bisher" : "");
            var v = new TextBlock { Text = note, Foreground = Muted, HorizontalAlignment = HorizontalAlignment.Right, ToolTip = "Kilowattstunden und Kosten zum Strompreis oben rechts. „Erfasst“ = Anteil des Monats, in dem die App Messwerte aufgezeichnet hat; fehlende Zeiten sind nicht hochgerechnet." };
            Grid.SetColumn(v, 2); g.Children.Add(v); sp.Children.Add(g);
        }
        if (data.Count == 0) sp.Children.Add(new TextBlock { Text = "Noch keine Messdaten.", Foreground = Muted });
        sp.Children.Add(new TextBlock { Text = "Die Monatswerte wachsen mit der Laufzeit der App: nach einem Jahr sind es zwölf Balken. Zeiten, in denen die App nicht lief, fehlen und sind unter „erfasst“ ausgewiesen.", Foreground = Muted, FontSize = 11.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0) });
        return sp;
    }

    static Border Wrap(UIElement e) => new() { Style = (Style)Application.Current.FindResource("CardBorder"), Padding = new Thickness(14), Margin = new Thickness(0, 0, 0, 12), Child = e };
}
