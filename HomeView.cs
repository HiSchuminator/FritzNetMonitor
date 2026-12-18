using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace FritzNetMonitor;

/// <summary>Startseite „Zuhause“: Kacheln mit dem Wichtigsten auf einen Blick (Internet, Geräte, Smart Home, Heizung, Kameras).</summary>
public class HomeView : ScrollViewer
{
    public Action<string>? Go;
    public Func<string> Greeting = () => "Zuhause";

    readonly StackPanel _p = new() { Margin = new Thickness(0, 4, 8, 16) };
    static Brush R(string k) => (Brush)Application.Current.FindResource(k);
    static readonly Brush Green = new SolidColorBrush(Color.FromRgb(0x2F, 0xB1, 0x71)), Amber = new SolidColorBrush(Color.FromRgb(0xF5, 0xA5, 0x24)),
        Red = new SolidColorBrush(Color.FromRgb(0xE5, 0x48, 0x4D)), Blue = new SolidColorBrush(Color.FromRgb(0x0A, 0x84, 0xFF));
    static Brush Tint(Brush b, double a) { var c = ((SolidColorBrush)b).Color; var t = new SolidColorBrush(Color.FromArgb((byte)(a * 255), c.R, c.G, c.B)); t.Freeze(); return t; }

    public HomeView() { Content = _p; VerticalScrollBarVisibility = ScrollBarVisibility.Auto; }

    static TextBlock Txt(string t, double size = 13, bool bold = false, string? brush = null) => new()
    {
        Text = t, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = TextWrapping.Wrap,
        Foreground = brush != null ? R(brush) : R("Text")
    };

    static Border Card(UIElement c, string? go = null, Action<string>? nav = null, Thickness? margin = null)
    {
        var b = new Border { Style = (Style)Application.Current.FindResource("CardBorder"), Padding = new Thickness(18, 16, 18, 16), Margin = margin ?? new Thickness(6), Child = c };
        if (go != null && nav != null) { b.Cursor = System.Windows.Input.Cursors.Hand; b.MouseLeftButtonUp += (_, _) => nav(go); }
        return b;
    }

    static FrameworkElement IconChip(string glyph, Brush color)
    {
        return new Border
        {
            Width = 34, Height = 34, CornerRadius = new CornerRadius(11), Background = Tint(color, 0.14), HorizontalAlignment = HorizontalAlignment.Left,
            Child = new TextBlock { Text = glyph, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 17, Foreground = color, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
        };
    }

    Border Tile(string glyph, Brush color, string label, string value, string unit, string sub, string go, List<double>? spark = null)
    {
        var s = new StackPanel();
        var head = new StackPanel { Orientation = Orientation.Horizontal };
        head.Children.Add(IconChip(glyph, color));
        var lab = Txt(label, 13, false, "Muted"); lab.Margin = new Thickness(10, 0, 0, 0); lab.VerticalAlignment = VerticalAlignment.Center; head.Children.Add(lab);
        s.Children.Add(head);
        var v = new TextBlock { Margin = new Thickness(0, 12, 0, 0) };
        v.Inlines.Add(new System.Windows.Documents.Run(value) { FontSize = 30, FontWeight = FontWeights.SemiBold });
        if (unit.Length > 0) v.Inlines.Add(new System.Windows.Documents.Run("  " + unit) { FontSize = 13, Foreground = R("Muted") });
        v.Foreground = R("Text"); s.Children.Add(v);
        var sb = Txt(sub, 12, false, "Muted"); sb.Margin = new Thickness(0, 2, 0, 0); s.Children.Add(sb);
        if (spark != null && spark.Count >= 2) s.Children.Add(Spark(spark, color));
        return Card(s, go, Go);
    }

    /// <summary>Kleine Verlaufskurve (letzte 24 Stunden) mit leicht getönter Fläche darunter.</summary>
    static FrameworkElement Spark(List<double> v, Brush color)
    {
        double min = v.Min(), max = v.Max(); if (max - min < 1e-9) { min -= 1; max += 1; }
        const double W = 100, H = 30;
        var pts = v.Select((y, i) => new Point(W * i / (v.Count - 1), H - 3 - (H - 6) * (y - min) / (max - min))).ToList();
        var line = new PathFigure { StartPoint = pts[0], IsClosed = false };
        line.Segments.Add(new PolyLineSegment(pts.Skip(1), true));
        var area = new PathFigure { StartPoint = new Point(0, H), IsClosed = true };
        area.Segments.Add(new LineSegment(pts[0], false)); area.Segments.Add(new PolyLineSegment(pts.Skip(1), false)); area.Segments.Add(new LineSegment(new Point(W, H), false));
        var g = new Grid { Height = 34, Margin = new Thickness(0, 10, 0, 0) };
        g.Children.Add(new Path { Data = new PathGeometry(new[] { area }), Fill = Tint(color, 0.12), Stretch = Stretch.Fill });
        g.Children.Add(new Path { Data = new PathGeometry(new[] { line }), Stroke = color, StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, Stretch = Stretch.Fill });
        return g;
    }

    static List<double> Series(Func<Snap, double?> f)
    {
        var from = DateTime.Now.AddHours(-24);
        var all = History.All.Where(s => s.T >= from).Select(s => f(s)).Where(x => x.HasValue).Select(x => x!.Value).ToList();
        if (all.Count > 60) { int step = (int)Math.Ceiling(all.Count / 60.0); all = all.Where((_, i) => i % step == 0).ToList(); }
        return all;
    }

    static string FmtMbit(long? bps) => bps is long v && v > 0 ? (v / 1_000_000.0).ToString(v >= 100_000_000 ? "0" : "0.#") : "–";

    static string Uptime(long? s)
    {
        if (s is not long v || v <= 0) return "";
        var t = TimeSpan.FromSeconds(v);
        return t.TotalDays >= 1 ? $"Online seit {(int)t.TotalDays} Tg. {t.Hours} Std." : $"Online seit {t.Hours} Std. {t.Minutes} Min.";
    }

    public void Update(WanInfo? wan, List<NetDevice> net, List<SmartDevice> zig, List<CamEntry> cams, Dictionary<string, BitmapSource> images, Func<CamEntry, bool?> camOnline)
    {
        _p.Children.Clear();

        bool inetOk = wan?.Connected == true;
        int online = net.Count(d => d.IsOnline), wlan = net.Count(d => d.IsOnline && d.Connection.Contains("WLAN", StringComparison.OrdinalIgnoreCase));
        int zigBad = zig.Count(d => !d.IsPresent || d.BatteryLow), zigOk = zig.Count(d => d.IsPresent && !d.BatteryLow);
        bool allGood = inetOk && zigBad == 0;

        // Kopf: Gruß und Gesamtzustand
        var head = new DockPanel { Margin = new Thickness(6, 0, 6, 12) };
        var pill = new Border { CornerRadius = new CornerRadius(16), Padding = new Thickness(12, 6, 12, 6), VerticalAlignment = VerticalAlignment.Center, Background = Tint(allGood ? Green : (inetOk ? Amber : Red), 0.14) };
        var pr = new StackPanel { Orientation = Orientation.Horizontal };
        pr.Children.Add(new Ellipse { Width = 8, Height = 8, Fill = allGood ? Green : (inetOk ? Amber : Red), Margin = new Thickness(0, 0, 7, 0), VerticalAlignment = VerticalAlignment.Center });
        pr.Children.Add(new TextBlock { Text = allGood ? "Alles in Ordnung" : !inetOk ? "Kein Internet" : zigBad + (zigBad == 1 ? " Gerät braucht Aufmerksamkeit" : " Geräte brauchen Aufmerksamkeit"), FontWeight = FontWeights.SemiBold, Foreground = allGood ? Green : (inetOk ? Amber : Red) });
        pill.Child = pr; DockPanel.SetDock(pill, Dock.Right); head.Children.Add(pill);
        var hs = new StackPanel();
        var h = DateTime.Now.Hour;
        hs.Children.Add(Txt(h < 11 ? "Guten Morgen" : h < 18 ? "Guten Tag" : "Guten Abend", 22, true));
        hs.Children.Add(Txt(DateTime.Now.ToString("dddd, d. MMMM", System.Globalization.CultureInfo.GetCultureInfo("de-DE")) + (Greeting().Length > 0 ? " · " + Greeting() : ""), 13, false, "Muted"));
        head.Children.Add(hs);
        _p.Children.Add(head);

        // Kennzahl-Kacheln
        var tiles = new UniformGrid { Columns = 4, Margin = new Thickness(0) };
        tiles.Children.Add(Tile("", inetOk ? Green : Red, "Internet", inetOk ? "Online" : "Offline", "", wan == null ? "Keine Daten" : (inetOk ? Uptime(wan.UptimeSec) : wan.LastError.Length > 0 ? wan.LastError : wan.Status), "InetTab", Series(s => s.Inet == null ? null : s.Inet == true ? 1 : 0)));
        tiles.Children.Add(Tile("", Blue, "Anschluss", FmtMbit(wan?.MaxDown), "Mbit/s", wan?.MaxUp is long u && u > 0 ? "Upload " + FmtMbit(u) + " Mbit/s" : "Download-Rate der Leitung", "HistTab", Series(s => s.Down is long d ? d * 8 / 1e6 : null)));
        tiles.Children.Add(Tile("", online > 0 ? Blue : Amber, "Geräte online", online.ToString(), "von " + net.Count, wlan + " per WLAN", "NetTab", Series(s => s.On.Count)));
        tiles.Children.Add(Tile("", zigBad == 0 ? Green : Amber, "Smart Home", zigOk.ToString(), "verbunden", zigBad == 0 ? "Keine Probleme" : zigBad + (zigBad == 1 ? " Gerät mit Problem" : " Geräte mit Problem"), "ZigTab", Series(s => s.Th is { Count: > 0 } t ? t.Values.Where(a => a.Length > 0).Select(a => a[0]).Average() : null)));
        var meters = zig.Where(d => d.IsPresent && d.PowerW != null && d.Type != "Stromzähler").ToList();
        if (meters.Count > 0)
        {
            tiles.Columns = 5;
            double totW = meters.Sum(d => d.PowerW!.Value);
            double today = meters.Sum(d => d.KwhToday ?? PowerView.Kwh(d.Key, DateTime.Today, DateTime.Now));
            double price = AppSettingsStore.Current.PricePerKwh;
            double m30 = meters.Sum(d => PowerView.Kwh(d.Key, DateTime.Now.AddDays(-30), DateTime.Now));
            string sub = $"heute {today:0.0#} kWh" + (price > 0 ? $" · {PowerView.Money(today * price)}" : "");
            if (price > 0) sub += $"\njetzt ≈ {PowerView.Money(totW / 1000 * price)} pro Stunde · 30 Tage {PowerView.Money(m30 * price)}";
            var ptile = Tile("\uE945", Amber, "Stromverbrauch", totW.ToString("0"), "W", sub, "PowerTab", Series(s => s.Pw is { Count: > 0 } pw ? pw.Values.Sum() : null));
            ptile.ToolTip = price > 0 ? $"Kosten mit Ihrem Arbeitspreis von {price:0.00} € je kWh (Einstellungen → Strompreis).\nLetzte 30 Tage: {m30:0.#} kWh = {m30 * price:0.00} €" + (m30 > 0.5 ? $"\nHochgerechnet aufs Jahr: etwa {m30 * price * 365 / 30:0} €" : "") + "\nDer Grundpreis ist nicht enthalten." : "Tragen Sie in den Einstellungen Ihren Strompreis ein, dann zeigt die Kachel auch Kosten.";
            tiles.Children.Add(ptile);
        }
        _p.Children.Add(tiles);

        // Zweite Reihe: Heizung, Kameras, Geräte
        var row = new Grid { Margin = new Thickness(0, 6, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.05, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.4, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.2, GridUnitType.Star) });
        var heat = HeatCard(zig); Grid.SetColumn(heat, 0); row.Children.Add(heat);
        var cam = CamCard(cams, images, camOnline); Grid.SetColumn(cam, 1); row.Children.Add(cam);
        var dev = DeviceCard(net); Grid.SetColumn(dev, 2); row.Children.Add(dev);
        _p.Children.Add(row);
    }

    UIElement CardHead(string title, string link, string go)
    {
        var d = new DockPanel { Margin = new Thickness(0, 0, 0, 12) };
        var l = new TextBlock { Text = link + " ›", Foreground = Blue, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Cursor = System.Windows.Input.Cursors.Hand };
        l.MouseLeftButtonUp += (_, _) => Go?.Invoke(go);
        DockPanel.SetDock(l, Dock.Right); d.Children.Add(l); d.Children.Add(Txt(title, 15, true));
        return d;
    }

    static Path Arc(double cx, double cy, double r, double fromDeg, double sweepDeg, Brush stroke, double th)
    {
        Point P(double deg) => new(cx + r * Math.Cos(deg * Math.PI / 180), cy + r * Math.Sin(deg * Math.PI / 180));
        sweepDeg = Math.Max(0.01, Math.Min(sweepDeg, 359.9));
        var fig = new PathFigure { StartPoint = P(fromDeg), IsClosed = false };
        fig.Segments.Add(new ArcSegment(P(fromDeg + sweepDeg), new Size(r, r), 0, sweepDeg > 180, SweepDirection.Clockwise, true));
        return new Path { Data = new PathGeometry(new[] { fig }), Stroke = stroke, StrokeThickness = th, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
    }

    Border HeatCard(List<SmartDevice> zig)
    {
        var s = new StackPanel();
        s.Children.Add(CardHead("Heizung", "Details", "HeatTab"));
        var th = zig.Where(d => d.HasThermostat && d.IsPresent).ToList();
        if (th.Count == 0)
        {
            s.Children.Add(Txt("Keine Heizkörperregler gefunden. Sobald ein Thermostat an der FRITZ!Box angelernt ist, erscheint es hier.", 13, false, "Muted"));
            return Card(s, "HeatTab", Go);
        }
        var ist = th.Where(d => d.TIst.HasValue).Select(d => d.TIst!.Value).ToList();
        var soll = th.Where(d => d.TSoll.HasValue && d.TSoll < 100).Select(d => d.TSoll!.Value).ToList();
        double? tI = ist.Count > 0 ? ist.Average() : null, tS = soll.Count > 0 ? soll.Average() : null;
        const double lo = 8, hi = 28; double Frac(double v) => Math.Max(0, Math.Min(1, (v - lo) / (hi - lo)));
        var g = new Grid { Width = 170, Height = 170, HorizontalAlignment = HorizontalAlignment.Center };
        var cv = new Canvas { Width = 170, Height = 170 };
        cv.Children.Add(Arc(85, 85, 70, 135, 270, R("GhostBg"), 12));
        if (tI is double ti)
        {
            var col = new SolidColorBrush(ti < 17 ? Color.FromRgb(0x0A, 0x84, 0xFF) : ti < 21 ? Color.FromRgb(0xFF, 0x9F, 0x43) : Color.FromRgb(0xFF, 0x6B, 0x3D));
            cv.Children.Add(Arc(85, 85, 70, 135, 270 * Frac(ti), col, 12));
        }
        if (tS is double ts)
        {
            double a = (135 + 270 * Frac(ts)) * Math.PI / 180;
            var dot = new Ellipse { Width = 16, Height = 16, Fill = Brushes.White, Stroke = R("Text"), StrokeThickness = 2.5 };
            Canvas.SetLeft(dot, 85 + 70 * Math.Cos(a) - 8); Canvas.SetTop(dot, 85 + 70 * Math.Sin(a) - 8); cv.Children.Add(dot);
        }
        g.Children.Add(cv);
        var mid = new StackPanel { VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center };
        mid.Children.Add(new TextBlock { Text = tI is double t1 ? t1.ToString("0.0") + "°" : "–", FontSize = 34, FontWeight = FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Center, Foreground = R("Text") });
        mid.Children.Add(Txt(tS is double t2 ? "Soll " + t2.ToString("0.0") + "°" : "Soll aus", 12, false, "Muted"));
        mid.Children[1].SetValue(HorizontalAlignmentProperty, HorizontalAlignment.Center);
        g.Children.Add(mid); s.Children.Add(g);
        var cap = Txt(th.Count == 1 ? th[0].DisplayName : th.Count + " Heizkörperregler (Durchschnitt)", 12, false, "Muted");
        cap.HorizontalAlignment = HorizontalAlignment.Center; cap.Margin = new Thickness(0, 8, 0, 0); s.Children.Add(cap);
        return Card(s, "HeatTab", Go);
    }

    Border CamCard(List<CamEntry> cams, Dictionary<string, BitmapSource> images, Func<CamEntry, bool?> online)
    {
        var s = new StackPanel();
        s.Children.Add(CardHead("Kameras", cams.Count > 0 ? "Alle" : "Einrichten", "CamTab"));
        if (cams.Count == 0) { s.Children.Add(Txt("Noch keine Kamera eingerichtet. Unter „Kameras“ lassen sich ONVIF-Kameras (z. B. Tapo) suchen und hinzufügen.", 13, false, "Muted")); return Card(s, "CamTab", Go); }
        var ug = new UniformGrid { Columns = Math.Min(2, cams.Count) };
        foreach (var c in cams.Take(4))
        {
            var box = new Grid { Height = 130, Margin = new Thickness(0, 0, 8, 8) };
            var bg = new Border { CornerRadius = new CornerRadius(12), Background = new SolidColorBrush(Color.FromRgb(0x2C, 0x3E, 0x50)), ClipToBounds = true };
            if (images.TryGetValue(c.Id, out var img)) bg.Background = new ImageBrush(img) { Stretch = Stretch.UniformToFill };
            else bg.Child = new TextBlock { Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 30, Foreground = new SolidColorBrush(Color.FromArgb(120, 255, 255, 255)), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            box.Children.Add(bg);
            var tag = new Border { CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(Color.FromArgb(150, 0, 0, 0)), Padding = new Thickness(9, 3, 9, 3), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(8), Child = new TextBlock { Text = c.DisplayName, Foreground = Brushes.White, FontSize = 12 } };
            box.Children.Add(tag);
            var on = online(c);
            var st = new Border { CornerRadius = new CornerRadius(9), Background = on == false ? Red : Green, Padding = new Thickness(8, 2, 8, 2), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(8), Child = new TextBlock { Text = on == false ? "OFFLINE" : "ONLINE", Foreground = Brushes.White, FontSize = 10.5, FontWeight = FontWeights.SemiBold } };
            box.Children.Add(st);
            ug.Children.Add(box);
        }
        s.Children.Add(ug);
        return Card(s, "CamTab", Go);
    }

    Border DeviceCard(List<NetDevice> net)
    {
        var s = new StackPanel();
        s.Children.Add(CardHead("Geräte", "Alle", "NetTab"));
        var list = net.OrderByDescending(d => d.IsOnline).ThenBy(d => d.DisplayName, StringComparer.CurrentCultureIgnoreCase).Take(7).ToList();
        if (list.Count == 0) s.Children.Add(Txt("Noch keine Geräte erkannt.", 13, false, "Muted"));
        foreach (var d in list)
        {
            var r = new DockPanel { Margin = new Thickness(0, 0, 0, 10) };
            var av = new Grid { Width = 32, Height = 32, Margin = new Thickness(0, 0, 10, 0) };
            av.Children.Add(new Border { CornerRadius = new CornerRadius(16), Background = R("GhostBg"), Child = new TextBlock { Text = (d.DisplayName.Length > 0 ? d.DisplayName.Substring(0, 1) : "?").ToUpperInvariant(), FontWeight = FontWeights.SemiBold, Foreground = R("Muted"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center } });
            av.Children.Add(new Ellipse { Width = 10, Height = 10, Fill = d.IsOnline ? Green : R("Muted"), Stroke = R("Card"), StrokeThickness = 2, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, -2, -2) });
            r.Children.Add(av);
            var right = Txt(d.IsOnline ? d.Connection : "offline", 12, false, "Muted"); right.VerticalAlignment = VerticalAlignment.Center; right.MaxWidth = 90; right.TextTrimming = TextTrimming.CharacterEllipsis; right.TextWrapping = TextWrapping.NoWrap; DockPanel.SetDock(right, Dock.Right); r.Children.Add(right);
            var nm = Txt(d.DisplayName, 13); nm.TextTrimming = TextTrimming.CharacterEllipsis; nm.TextWrapping = TextWrapping.NoWrap; nm.VerticalAlignment = VerticalAlignment.Center; r.Children.Add(nm);
            s.Children.Add(r);
        }
        return Card(s, "NetTab", Go);
    }
}
