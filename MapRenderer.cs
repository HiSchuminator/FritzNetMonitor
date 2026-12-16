using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace FritzNetMonitor;

public static class MapRenderer
{
    const double CW = 204, CH = 72, GX = 12, GY = 12, LH = 84, UGV = 26, PAD = 36, HDR = 26, BP = 10;
    static double _maxX, _maxY;

    static Brush B(string hex) => (Brush)new BrushConverter().ConvertFromString(hex)!;

    static (Brush brush, double[]? dash, double w) LineStyle(string conn) => ConnTypes.Style(conn);

    static int ConnOrder(string c) => ConnTypes.Order(c);

    /// <summary>Alle in der Karte vorkommenden Verbindungsarten (für die Legende), nach Anzeigereihenfolge.</summary>
    public static List<string> UsedConnections(MapNode root)
    {
        var set = new HashSet<string>();
        void Walk(MapNode n)
        {
            foreach (var c in n.Children)
            {
                set.Add(string.IsNullOrEmpty(c.Conn) ? "Sonstige" : c.Conn);
                Walk(c);
            }
        }
        Walk(root);
        return set.OrderBy(ConnTypes.Order).ThenBy(s => s).ToList();
    }

    /// <summary>Wird ausgelöst, wenn ein Gerät in der Karte angeklickt wird.</summary>
    public static event Action<MapNode>? NodeClicked;
    /// <summary>Wird ausgelöst, wenn die Geräte eines Adapters ein- oder ausgeklappt wurden (Karte neu zeichnen).</summary>
    public static event Action? Toggled;
    /// <summary>Rechtsklick auf Adapter/Repeater: Geräte zuordnen.</summary>
    public static event Action<MapNode>? AssignRequested;
    /// <summary>Rechtsklick auf ein ausgeschaltetes Gerät: Wake-on-LAN senden.</summary>
    public static event Action<MapNode>? WakeRequested;
    public static event Action<MapNode>? BlockRequested;
    public static event Action<MapNode, bool>? ThermostatRequested;   // true = Temperatur setzen, false = ausschalten
    public static event Action<MapNode>? HistoryRequested;

    const int AutoCollapseAbove = 6;   // mehr angeschlossene Geräte als hier: standardmäßig eingeklappt

    static int CountBelow(MapNode n) => n.Children.Sum(c => 1 + CountBelow(c));
    static bool CanToggle(MapNode n) => (n.Kind == NodeKind.Powerline || n.Kind == NodeKind.Repeater) && n.Children.Count > 0;

    static bool IsCollapsed(MapNode n)
    {
        if (!CanToggle(n)) return false;
        var s = AppSettingsStore.Current;
        if (s.MapExpanded.Contains(n.Id)) return false;
        if (s.MapCollapsed.Contains(n.Id)) return true;
        return CountBelow(n) > AutoCollapseAbove;
    }

    static void Toggle(MapNode n)
    {
        var s = AppSettingsStore.Current; bool was = IsCollapsed(n);
        s.MapCollapsed.Remove(n.Id); s.MapExpanded.Remove(n.Id);
        (was ? s.MapExpanded : s.MapCollapsed).Add(n.Id);
        AppSettingsStore.Save();
        Toggled?.Invoke();
    }

    static List<MapNode> Kids(MapNode n) => IsCollapsed(n) ? new List<MapNode>() : n.Children;
    static Border? _selected;
    static readonly Dictionary<Border, Brush> _origBorder = new();

    static void Select(Border card)
    {
        if (_selected != null && _origBorder.TryGetValue(_selected, out var ob)) { _selected.BorderBrush = ob; _selected.BorderThickness = new Thickness(1); }
        _selected = card;
        card.BorderBrush = B("#2563EB"); card.BorderThickness = new Thickness(2);
    }

    public static Size Render(Canvas canvas, MapNode root)
    {
        canvas.Children.Clear();
        _selected = null; _origBorder.Clear();
        _maxX = _maxY = 0;
        Layout(root, PAD, PAD);
        var size = new Size(_maxX + PAD, _maxY + PAD);
        canvas.Width = size.Width; canvas.Height = size.Height;

        DrawLines(canvas, root);
        DrawBlocks(canvas, root);
        DrawCards(canvas, root);
        return size;
    }

    // ---------- Layout ----------
    static double Layout(MapNode n, double left, double top)
    {
        n.Y = top;
        var kids = Kids(n);
        n.Branches = kids.Where(c => Kids(c).Count > 0).OrderBy(c => c.Name, StringComparer.OrdinalIgnoreCase).ToList();
        n.Blocks = kids.Where(c => Kids(c).Count == 0)
            .GroupBy(c => string.IsNullOrEmpty(c.Conn) ? "Sonstige" : c.Conn)
            .OrderBy(g => ConnOrder(g.Key))
            .Select(g => new MapBlock { Conn = g.Key, Items = g.OrderBy(i => i.Name, StringComparer.OrdinalIgnoreCase).ToList() })
            .ToList();

        // Links-nach-rechts-Baum: Kinder stehen untereinander rechts vom Knoten
        n.X = left;
        double x2 = left + CW + LH, y = top, first = 0, last = 0;
        int units = 0;
        void Track(double center) { if (units == 0) first = center; last = center; units++; }

        foreach (var b in n.Blocks)
        {
            b.Cols = Math.Clamp((int)Math.Ceiling(Math.Sqrt(b.Items.Count * 1.4)), 1, 4);
            b.Cols = Math.Min(b.Cols, b.Items.Count);
            int rows = (int)Math.Ceiling(b.Items.Count / (double)b.Cols);
            b.W = b.Cols * (CW + GX) - GX + 2 * BP;
            b.H = HDR + rows * (CH + GY) - GY + BP + 4;
            b.X = x2; b.Y = y;
            for (int i = 0; i < b.Items.Count; i++)
            {
                b.Items[i].X = b.X + BP + (i % b.Cols) * (CW + GX);
                b.Items[i].Y = b.Y + HDR + (i / b.Cols) * (CH + GY);
            }
            Track(b.Y + b.H / 2);
            _maxX = Math.Max(_maxX, b.X + b.W);
            y += b.H + UGV;
        }
        foreach (var br in n.Branches)
        {
            double h = Layout(br, x2, y);
            Track(br.Y + CH / 2);
            y += h + UGV;
        }

        double total = units == 0 ? CH : Math.Max(y - UGV - top, CH);
        n.Y = units == 0 ? top : Math.Max(top, (first + last) / 2 - CH / 2);
        _maxX = Math.Max(_maxX, left + CW);
        _maxY = Math.Max(_maxY, top + total);
        return total;
    }

    /// <summary>Kleinere der beiden Datenraten aus „123 / 456 Mbit/s (Empfang / Senden)“ (Mesh-Verbindungsdetails), sonst null.</summary>
    internal static double? LinkRate(string info)
    {
        var m = System.Text.RegularExpressions.Regex.Match(info ?? "", @"(\d+) / (\d+) Mbit/s");
        return m.Success ? Math.Min(double.Parse(m.Groups[1].Value), double.Parse(m.Groups[2].Value)) : null;
    }

    // ---------- Zeichnen ----------
    static void DrawLines(Canvas c, MapNode n)
    {
        double x1 = n.X + CW, y1 = n.Y + CH / 2, mid = x1 + LH / 2;
        void Elbow(double x2, double y2, string conn, MapNode? br = null)
        {
            var (brush, dash, w) = LineStyle(conn);
            var rate = br == null ? null : LinkRate(br.LinkInfo);          // Mesh-Verbindung mit gemessener Datenrate: nach Qualität einfärben
            if (rate != null) { brush = B(rate < 50 ? "#DC2626" : rate < 150 ? "#F59E0B" : "#16A34A"); w = Math.Max(w, 3); dash = null; }
            var fig = new PathFigure { StartPoint = new Point(x1, y1) };
            fig.Segments.Add(new LineSegment(new Point(mid, y1), true));
            fig.Segments.Add(new LineSegment(new Point(mid, y2), true));
            fig.Segments.Add(new LineSegment(new Point(x2, y2), true));
            var p = new Path
            {
                Data = new PathGeometry(new[] { fig }), Stroke = brush, StrokeThickness = w,
                StrokeLineJoin = PenLineJoin.Round, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round
            };
            if (dash != null) p.StrokeDashArray = new DoubleCollection(dash);
            if (rate != null) p.ToolTip = $"{br!.Name}: {rate:0} Mbit/s (schwächere Richtung). Rot unter 50, gelb unter 150, grün ab 150 Mbit/s.";
            c.Children.Add(p);
            if (rate != null)
            {
                var lab = new TextBlock { Text = $"{rate:0}", FontSize = 11, FontWeight = FontWeights.SemiBold, Foreground = brush, Background = Brushes.White };
                Canvas.SetLeft(lab, mid + 4); Canvas.SetTop(lab, y2 - 18); c.Children.Add(lab);
            }
        }
        foreach (var b in n.Blocks) Elbow(b.X, b.Y + b.H / 2, b.Conn);
        foreach (var br in n.Branches) { Elbow(br.X, br.Y + CH / 2, br.Conn, br); DrawLines(c, br); }
    }

    static void DrawBlocks(Canvas c, MapNode n)
    {
        foreach (var b in n.Blocks)
        {
            var (brush, _, _) = LineStyle(b.Conn);
            var box = new Border
            {
                Width = b.W, Height = b.H, CornerRadius = new CornerRadius(12),
                Background = B("#F1F5F9"), BorderBrush = brush, BorderThickness = new Thickness(1)
            };
            Canvas.SetLeft(box, b.X); Canvas.SetTop(box, b.Y);
            c.Children.Add(box);
            var label = new TextBlock
            {
                Text = $"{b.Conn}  ·  {b.Items.Count} {(b.Items.Count == 1 ? "Gerät" : "Geräte")}",
                Foreground = brush, FontWeight = FontWeights.SemiBold, FontSize = 12
            };
            Canvas.SetLeft(label, b.X + 12); Canvas.SetTop(label, b.Y + 5);
            c.Children.Add(label);
        }
        foreach (var br in n.Branches) DrawBlocks(c, br);
    }

    static void DrawCards(Canvas c, MapNode n)
    {
        AddCard(c, n);
        foreach (var b in n.Blocks) foreach (var i in b.Items) AddCard(c, i);
        foreach (var br in n.Branches) DrawCards(c, br);
    }

    static string Icon(MapNode n)
    {
        if (n.Kind == NodeKind.Box) return "🌐";
        if (n.Kind == NodeKind.Repeater) return "📡";
        if (n.Kind == NodeKind.Powerline) return "🔌";
        if (n.Kind == NodeKind.Zigbee || n.Kind == NodeKind.Dect) return "💡";
        var s = (n.Name + " " + n.Model).ToLowerInvariant();
        if (System.Text.RegularExpressions.Regex.IsMatch(s, @"iphone|ipad|android|galaxy|pixel|phone|handy|tablet|\bs\d{2}\b|\bsm-|oneplus|xiaomi|redmi|huawei|oppo")) return "📱";
        if (System.Text.RegularExpressions.Regex.IsMatch(s, @"\btv\b|fire|roku|chromecast|sonos|echo|speaker|apple-tv")) return "📺";
        if (System.Text.RegularExpressions.Regex.IsMatch(s, "drucker|printer|brother|canon|epson|hp-")) return "🖨️";
        if (System.Text.RegularExpressions.Regex.IsMatch(s, "nas|synology|diskstation|qnap|storage")) return "🗄️";
        if (System.Text.RegularExpressions.Regex.IsMatch(s, "laptop|notebook|desktop|pc|book|surface|thinkpad")) return "💻";
        return "🖥️";
    }

    static void AddCard(Canvas c, MapNode n)
    {
        bool box = n.Kind == NodeKind.Box, rep = n.Kind == NodeKind.Repeater, plc = n.Kind == NodeKind.Powerline;
        Brush bg = box ? B("#2563EB") : rep ? B("#EFF6FF") : plc ? B("#FEFCE8") : B("#FFFFFF");
        Brush fg = box ? Brushes.White : B("#1F2937");
        Brush sub = box ? B("#DBEAFE") : B("#6B7280");
        Brush dot = !n.Online ? B("#9CA3AF") : n.Warn ? B("#F59E0B") : B("#16A34A");

        var grid = new Grid();
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(52) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        grid.Children.Add(IconSet.Badge(n, 38));
        var texts = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 14, 0) };
        texts.Children.Add(new TextBlock { Text = string.IsNullOrEmpty(n.Name) ? "(ohne Name)" : n.Name, FontWeight = FontWeights.SemiBold, Foreground = fg, FontSize = 12.5, TextWrapping = TextWrapping.Wrap, LineHeight = 15, LineStackingStrategy = LineStackingStrategy.BlockLineHeight });
        var line2 = n.Ip.Length > 0 ? n.Ip : n.Model.Length > 0 ? n.Model : (n.Kind == NodeKind.Zigbee ? "Zigbee" : n.Kind == NodeKind.Dect ? "DECT" : "");
        if (n.Smart is { HasThermostat: true } th)
        {
            var soll = th.TSoll is double ts ? $"Soll {ts:0.#} °C" : "Soll: Aus";
            line2 = th.Values.Contains("°C") ? $"{soll} · Ist {th.Values}" : soll;
        }
        if (n.Room.Length > 0) line2 = n.Room + " · " + line2;
        texts.Children.Add(new TextBlock { Text = line2, FontSize = 11, Foreground = sub, TextWrapping = TextWrapping.Wrap });
        Grid.SetColumn(texts, 1);
        grid.Children.Add(texts);
        if (CanToggle(n))
        {
            bool col = IsCollapsed(n);
            var names = new List<string>(); int offl = 0; void Collect(MapNode x) { foreach (var c in x.Children) { names.Add(c.Name + (c.Online ? "" : " (offline)")); if (!c.Online) offl++; Collect(c); } }
            Collect(n);
            var pill = new Border
            {
                CornerRadius = new CornerRadius(8), Background = col ? B("#FDE047") : B("#FEF9C3"), BorderBrush = B("#CA8A04"), BorderThickness = new Thickness(1),
                Padding = new Thickness(6, 0, 6, 1), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 6, 4),
                Cursor = System.Windows.Input.Cursors.Hand,
                Child = new TextBlock { Text = (col ? "▸ " : "▾ ") + names.Count + (names.Count == 1 ? " Gerät" : " Geräte") + (offl > 0 ? " · " + offl + " offline" : ""), FontSize = 10.5, FontWeight = FontWeights.SemiBold, Foreground = B("#713F12") },
                ToolTip = (col ? "Angeschlossene Geräte anzeigen:\n" : "Angeschlossene Geräte ausblenden:\n") + string.Join("\n", names.Take(10)) + (names.Count > 10 ? $"\n… (+{names.Count - 10})" : "")
            };
            pill.MouseLeftButtonUp += (_, e) => { e.Handled = true; Toggle(n); };
            Grid.SetColumnSpan(pill, 2);
            grid.Children.Add(pill);
        }
        var d = new Ellipse { Width = 9, Height = 9, Fill = dot, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 7, 7, 0) };
        Grid.SetColumnSpan(d, 2);
        grid.Children.Add(d);

        var card = new Border
        {
            Width = CW, Height = CH, CornerRadius = new CornerRadius(10), Background = bg,
            BorderBrush = n.IsNew ? B("#F97316") : box ? B("#1D4ED8") : rep ? B("#93C5FD") : plc ? B("#FDE047") : B("#E4E8F0"),
            BorderThickness = new Thickness(n.IsNew ? 2 : 1),
            Child = grid, Opacity = n.Online ? 1 : 0.55,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 8, ShadowDepth = 1, Opacity = 0.10 },
            ToolTip = Tip(n)
        };
        _origBorder[card] = card.BorderBrush;
        card.Cursor = System.Windows.Input.Cursors.Hand;
        if (n.Kind == NodeKind.Powerline || n.Kind == NodeKind.Repeater)
        {
            var cm = new ContextMenu();
            var mi = new MenuItem { Header = "Geräte diesem " + (n.Kind == NodeKind.Powerline ? "Powerline-Adapter" : "Repeater") + " zuordnen …" };
            mi.Click += (_, _) => AssignRequested?.Invoke(n);
            cm.Items.Add(mi); card.ContextMenu = cm;
        }
        else if (n.Smart is { HasThermostat: true, IsPresent: true })
        {
            var cm = new ContextMenu();
            var mt = new MenuItem { Header = "🌡 Temperatur setzen …" }; mt.Click += (_, _) => ThermostatRequested?.Invoke(n, true); cm.Items.Add(mt);
            var mo = new MenuItem { Header = "❄ Heizung aus (Frostschutz) …" }; mo.Click += (_, _) => ThermostatRequested?.Invoke(n, false); cm.Items.Add(mo);
            card.ContextMenu = cm;
        }
        else if (n.Net != null && n.Kind != NodeKind.Box)
        {
            var cm = new ContextMenu();
            if (!n.Online && n.Net.Mac.Length > 0)
            {
                var mw = new MenuItem { Header = "⏻ Aufwecken (Wake-on-LAN) …" };
                mw.Click += (_, _) => WakeRequested?.Invoke(n); cm.Items.Add(mw);
            }
            if (n.Net.Ip.Length > 0 && !n.Net.IsGuest)
            {
                bool denied = n.Net.WanAccess.Equals("denied", StringComparison.OrdinalIgnoreCase);
                var mb = new MenuItem { Header = denied ? "🌐 Internet erlauben …" : "⛔ Internet sperren …" };
                mb.Click += (_, _) => BlockRequested?.Invoke(n); cm.Items.Add(mb);
            }
            var mh = new MenuItem { Header = "📅 Verlauf (30 Tage) …" };
            mh.Click += (_, _) => HistoryRequested?.Invoke(n); cm.Items.Add(mh);
            card.ContextMenu = cm;
        }
        card.MouseLeftButtonUp += (_, e) => { Select(card); NodeClicked?.Invoke(n); e.Handled = true; };
        Canvas.SetLeft(card, n.X); Canvas.SetTop(card, n.Y);
        c.Children.Add(card);
    }

    static string Tip(MapNode n)
    {
        var l = new List<string> { n.Name };
        if (n.Model.Length > 0) l.Add("Modell: " + n.Model);
        if (n.Room.Length > 0) l.Add("Raum: " + n.Room);
        if (n.IsNew) l.Add("● Neues Gerät – noch nicht als bekannt markiert");
        if (n.Ip.Length > 0) l.Add("IP: " + n.Ip);
        if (n.Mac.Length > 0) l.Add("MAC: " + n.Mac);
        if (n.Conn.Length > 0) l.Add("Verbindung: " + n.Conn);
        if (n.Detail.Length > 0) l.Add(n.Detail);
        l.Add("Status: " + (!n.Online ? "offline / nicht erreichbar" : n.Warn ? "Batterie schwach" : "online"));
        return string.Join("\n", l);
    }
}
