using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Shapes;

namespace FritzNetMonitor;

/// <summary>Gemeinsame Bausteine für das Kachel-Design (Status-Karten, Pillen, Hero-Leiste).</summary>
public static class Ui
{
    public static readonly Brush Green = Fz(0x2F, 0xB1, 0x71), Amber = Fz(0xF5, 0xA5, 0x24), Red = Fz(0xE5, 0x48, 0x4D), Blue = Fz(0x0A, 0x84, 0xFF), Gray = Fz(0x8E, 0x9A, 0xAB);
    static Brush Fz(byte r, byte g, byte b) { var x = new SolidColorBrush(Color.FromRgb(r, g, b)); x.Freeze(); return x; }
    public static Brush R(string k) => (Brush)Application.Current.FindResource(k);
    public static Brush Tint(Brush b, double a) { var c = ((SolidColorBrush)b).Color; var t = new SolidColorBrush(Color.FromArgb((byte)(a * 255), c.R, c.G, c.B)); t.Freeze(); return t; }

    public static TextBlock T(string t, double size = 13, bool bold = false, string? brush = null, bool wrap = true) => new()
    {
        Text = t, FontSize = size, FontWeight = bold ? FontWeights.SemiBold : FontWeights.Normal, TextWrapping = wrap ? TextWrapping.Wrap : TextWrapping.NoWrap,
        TextTrimming = wrap ? TextTrimming.None : TextTrimming.CharacterEllipsis, Foreground = R(brush ?? "Text")
    };

    public static Border Pill(string text, Brush color, string? tip = null) => new()
    {
        ToolTip = tip,
        CornerRadius = new CornerRadius(10), Padding = new Thickness(8, 2, 8, 2), Margin = new Thickness(0, 0, 6, 0), Background = Tint(color, 0.15),
        Child = new TextBlock { Text = text, FontSize = 11.5, Foreground = color, FontWeight = FontWeights.SemiBold }
    };

    /// <summary>Karte mit farbigem Statusrand links (edge = null: ohne).</summary>
    public static Border Card(UIElement child, Brush? edge = null, double pad = 14, Thickness? margin = null)
    {
        var b = new Border { Style = (Style)Application.Current.FindResource("CardBorder"), Padding = new Thickness(pad), Margin = margin ?? new Thickness(6), Child = child };
        if (edge != null) { b.BorderBrush = edge; b.BorderThickness = new Thickness(4, 1, 1, 1); }
        return b;
    }

    public static Border Icon(string emoji, Brush color, double size = 38) => new()
    {
        Width = size, Height = size, CornerRadius = new CornerRadius(size * .3), Background = Tint(color, 0.14), VerticalAlignment = VerticalAlignment.Top,
        Child = new TextBlock { Text = emoji, FontSize = size * .5, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center }
    };

    /// <summary>Große Statusleiste oben auf einer Seite: Symbol, Überschrift, Untertitel und Chips.</summary>
    public static Border Hero(string icon, string title, string sub, Brush color, params string[] chips)
    {
        var g = new Grid(); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var ic = new TextBlock { Text = icon, FontSize = 30, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center }; g.Children.Add(ic);
        var tx = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(tx, 1);
        tx.Children.Add(new TextBlock { Text = title, FontSize = 18, FontWeight = FontWeights.SemiBold, Foreground = Brushes.White });
        if (sub.Length > 0) tx.Children.Add(new TextBlock { Text = sub, FontSize = 12.5, Foreground = new SolidColorBrush(Color.FromArgb(0xE6, 255, 255, 255)), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        g.Children.Add(tx);
        var cp = new WrapPanel { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, MaxWidth = 420 }; Grid.SetColumn(cp, 2);
        foreach (var c in chips.Where(x => x.Length > 0))
            cp.Children.Add(new Border { CornerRadius = new CornerRadius(12), Padding = new Thickness(10, 3, 10, 3), Margin = new Thickness(6, 2, 0, 2), Background = new SolidColorBrush(Color.FromArgb(0x38, 255, 255, 255)), Child = new TextBlock { Text = c, FontSize = 12, Foreground = Brushes.White } });
        g.Children.Add(cp);
        var c0 = ((SolidColorBrush)color).Color;
        var bg = new LinearGradientBrush(c0, Color.FromRgb((byte)(c0.R * .72), (byte)(c0.G * .72), (byte)(c0.B * .72)), 0);
        return new Border { CornerRadius = new CornerRadius(16), Padding = new Thickness(20, 16, 20, 16), Margin = new Thickness(6, 0, 6, 8), Background = bg, Child = g };
    }

    public static Button ToggleBtn(string text, string tip, Action a)
    {
        var b = new Button { Content = text, ToolTip = tip, Style = (Style)Application.Current.FindResource("Ghost"), Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(14, 0, 0, 0) };
        b.Click += (_, _) => a(); return b;
    }
}

/// <summary>Netzwerkgeräte als Kacheln (Alternative zur Tabelle).</summary>
public class DeviceTiles : ScrollViewer
{
    public Action<NetDevice>? Select, Edit, Wake;
    public Action<NetDevice, FrameworkElement>? Menu;
    readonly WrapPanel _w = new() { Margin = new Thickness(0, 0, 4, 10) };
    NetDevice? _sel;
    public DeviceTiles() { Content = _w; VerticalScrollBarVisibility = ScrollBarVisibility.Auto; }

    static string Glyph(NetDevice d)
    {
        var s = (d.Name + " " + d.Model + " " + d.Alias).ToLowerInvariant();
        if (s.Contains("tv") || s.Contains("fernseh")) return "📺";
        if (s.Contains("nas") || s.Contains("synology") || s.Contains("diskstation")) return "💾";
        if (s.Contains("drucker") || s.Contains("printer") || s.Contains("hp ")) return "🖨";
        if (s.Contains("iphone") || s.Contains("galaxy") || s.Contains("phone") || s.Contains("handy") || s.Contains("pixel")) return "📱";
        if (s.Contains("laptop") || s.Contains("notebook") || s.Contains("pc") || s.Contains("desktop")) return "💻";
        if (s.Contains("repeater") || s.Contains("powerline") || s.Contains("fritz")) return "📡";
        if (s.Contains("kamera") || s.Contains("cam") || s.Contains("tapo")) return "📷";
        return d.Connection.Contains("WLAN", StringComparison.OrdinalIgnoreCase) ? "📶" : "🖧";
    }

    public void Update(IEnumerable<NetDevice> list)
    {
        _w.Children.Clear();
        foreach (var d in list)
        {
            bool weak = d.IsOnline && d.Signal != null && d.Signal < 40;
            var edge = !d.IsOnline ? Ui.Gray : weak ? Ui.Amber : Ui.Green;
            var tx = new StackPanel();
            var name = Ui.T(d.DisplayName, 14, true, null, false); tx.Children.Add(name);
            var sub = string.Join(" · ", new[] { d.Room, d.Model, d.Ip }.Where(x => !string.IsNullOrWhiteSpace(x)));
            tx.Children.Add(Ui.T(sub, 11.5, false, "Muted", false));
            var pills = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            pills.Children.Add(Ui.Pill(d.IsOnline ? "online" : "offline", d.IsOnline ? Ui.Green : Ui.Gray, d.IsOnline ? "Das Gerät ist gerade im Netzwerk erreichbar." : "Das Gerät ist ausgeschaltet oder nicht im Netz. Zuletzt bekannte Angaben werden grau dargestellt."));
            var link = d.Connection.Length > 0 ? d.Connection : "";
            if (d.IsOnline && d.Signal != null) pills.Children.Add(Ui.Pill($"{(d.Band.Length > 0 ? d.Band + " · " : "")}{d.SignalText}", weak ? Ui.Amber : Ui.Blue, weak ? "WLAN-Empfang an der FRITZ!Box ist schwach (unter 40 %). Standort des Geräts oder einen Repeater prüfen." : "Funkband und Empfangsstärke, mit der die FRITZ!Box das Gerät hört. Ab etwa 60 % ist es gut."));
            else if (d.IsOnline && link.Length > 0) pills.Children.Add(Ui.Pill(link, Ui.Blue, "Art des Anschlusses: LAN = Kabel, Powerline = über die Stromleitung."));
            if (d.IsNew) pills.Children.Add(Ui.Pill("neu", Ui.Blue, "Dieses Gerät wurde zum ersten Mal im Netz gesehen. Prüfen Sie, ob Sie es kennen."));
            if (d.IsImportant) pills.Children.Add(Ui.Pill("★", Ui.Amber, "Als wichtig markiert: Sie werden gewarnt, wenn das Gerät ausfällt."));
            if (d.IsGuest) pills.Children.Add(Ui.Pill("Gast", Ui.Gray, "Das Gerät ist im Gastnetz und sieht Ihre anderen Geräte nicht."));
            if (d.UpdateAvailable == "1") pills.Children.Add(Ui.Pill("Update", Ui.Amber, "Für dieses Gerät gibt es ein neues Programm (Firmware). Updates schließen Sicherheitslücken."));
            tx.Children.Add(pills);
            if (d.Uplink.Length > 0) { var up = Ui.T("über " + d.Uplink, 11, false, "Muted", false); up.ToolTip = "Das Gerät hängt nicht direkt an der FRITZ!Box, sondern an diesem Repeater oder Powerline-Adapter."; tx.Children.Add(up); }
            var row = new Grid(); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var ic = Ui.Icon(Glyph(d), edge, 38); ic.Margin = new Thickness(0, 0, 10, 0); row.Children.Add(ic); Grid.SetColumn(tx, 1); row.Children.Add(tx);
            if (!d.IsOnline && d.Mac.Length > 0)
            {
                var wk = new Button { Content = "⏻", ToolTip = "Aufwecken (Wake-on-LAN)", Style = (Style)Application.Current.FindResource("Ghost"), Padding = new Thickness(8, 2, 8, 2), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top };
                var dd = d; wk.Click += (_, e) => { Wake?.Invoke(dd); }; Grid.SetColumn(wk, 1); row.Children.Add(wk);
            }
            var card = Ui.Card(row, edge, 12, new Thickness(5));
            card.Width = 292; card.Opacity = d.IsOnline ? 1 : .72; card.Cursor = Cursors.Hand;
            if (ReferenceEquals(d, _sel)) card.Background = Ui.Tint(Ui.Blue, 0.08);
            var dev = d;
            card.MouseLeftButtonDown += (_, e) => { _sel = dev; Select?.Invoke(dev); if (e.ClickCount == 2) Edit?.Invoke(dev); foreach (Border b in _w.Children) b.Background = Ui.R("Card"); card.Background = Ui.Tint(Ui.Blue, 0.08); };
            card.MouseRightButtonUp += (_, _) => { _sel = dev; Select?.Invoke(dev); Menu?.Invoke(dev, card); };
            _w.Children.Add(card);
        }
        if (_w.Children.Count == 0) _w.Children.Add(Ui.T("Keine Geräte für diesen Filter.", 13, false, "Muted"));
    }
}

/// <summary>Smart-Home-Geräte (Steckdosen, Thermostate, Sensoren) als Kacheln.</summary>
public class SmartTiles : ScrollViewer
{
    public Action<SmartDevice>? Select, Toggle;
    public Action<SmartDevice, FrameworkElement>? Menu;
    readonly WrapPanel _w = new() { Margin = new Thickness(0, 0, 4, 10) };
    public SmartTiles() { Content = _w; VerticalScrollBarVisibility = ScrollBarVisibility.Auto; }

    public void Update(IEnumerable<SmartDevice> list)
    {
        _w.Children.Clear();
        foreach (var d in list)
        {
            var edge = !d.IsPresent ? Ui.Red : d.BatteryLow ? Ui.Amber : Ui.Green;
            string glyph = d.HasThermostat ? "🌡" : d.HasSwitch ? "🔌" : d.Type.Contains("Taster", StringComparison.OrdinalIgnoreCase) ? "🔘" : d.Type.Contains("Lampe", StringComparison.OrdinalIgnoreCase) || d.Type.Contains("Leucht", StringComparison.OrdinalIgnoreCase) ? "💡" : "🧩";
            var tx = new StackPanel();
            tx.Children.Add(Ui.T(d.DisplayName, 14, true, null, false));
            tx.Children.Add(Ui.T(string.Join(" · ", new[] { d.Room, d.Product.Length > 0 ? d.Product : d.Type }.Where(x => !string.IsNullOrWhiteSpace(x))), 11.5, false, "Muted", false));
            string big = d.PowerW != null ? $"{d.PowerW:0} W" : d.HasThermostat && d.TIst != null ? $"{d.TIst:0.0} °C".Replace('.', ',') : "";
            if (big.Length > 0)
            {
                var line = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 4, 0, 0) };
                line.Children.Add(Ui.T(big, 22, true, null, false));
                var cap = Ui.T(d.PowerW != null ? "aktuell" : "gemessen", 11.5, false, "Muted", false); cap.Margin = new Thickness(6, 0, 0, 3); cap.VerticalAlignment = VerticalAlignment.Bottom; line.Children.Add(cap);
                tx.Children.Add(line);
                if (d.PowerW is double pw && AppSettingsStore.Current.PricePerKwh > 0)
                {
                    // Kosten nach dem Arbeitspreis aus den Einstellungen: jetzt je Stunde, heute und letzte 30 Tage
                    double pr = AppSettingsStore.Current.PricePerKwh, td = d.KwhToday ?? PowerView.Kwh(d.Key, DateTime.Today, DateTime.Now), m30 = PowerView.Kwh(d.Key, DateTime.Now.AddDays(-30), DateTime.Now);
                    var parts = new List<string> { $"jetzt ≈ {PowerView.Money(pw / 1000 * pr)} pro Stunde" };
                    parts.Add($"heute {td:0.0#} kWh · {PowerView.Money(td * pr)}");
                    if (d.KwhMonth is double km) parts.Add($"Monat {km:0.0#} kWh · {PowerView.Money(km * pr)}"); else parts.Add($"30 Tage {m30:0.#} kWh · {PowerView.Money(m30 * pr)}");
                    var cl = Ui.T(string.Join("\n", parts), 11.5, false, "Muted", false); cl.Margin = new Thickness(0, 2, 0, 0);
                    cl.ToolTip = $"Berechnet mit Ihrem Arbeitspreis von {pr:0.00} € je kWh (Einstellungen → Strompreis). Der Grundpreis ist nicht enthalten.";
                    tx.Children.Add(cl);
                }
                if (d.HasThermostat)
                {
                    var soll = d.TSoll is double so ? $"Eingestellt (Soll): {so:0.0} °C".Replace('.', ',') : "Eingestellt (Soll): aus (Frostschutz)";
                    var sl = Ui.T(soll, 12.5, true, d.TSoll == null ? null : null); sl.Foreground = d.TSoll == null ? Ui.Blue : Ui.R("Text"); tx.Children.Add(sl);
                }
            }
            else if (d.Values.Length > 0) tx.Children.Add(Ui.T(d.Values, 12.5, false, "Text", false));
            var pills = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
            pills.Children.Add(Ui.Pill(d.StatusText, edge, !d.IsPresent ? "Die FRITZ!Box erreicht das Gerät nicht: Batterie, Reichweite oder Strom prüfen." : d.BatteryLow ? "Die Batterie ist fast leer. Bald wechseln." : "Das Gerät ist mit der FRITZ!Box verbunden und antwortet."));
            if (d.HasSwitch && d.SwitchOn != null) pills.Children.Add(Ui.Pill(d.SwitchOn == true ? "an" : "aus", d.SwitchOn == true ? Ui.Green : Ui.Gray, "Schaltzustand der Steckdose. Mit dem Schalter rechts oben umschalten."));
            if (d.Battery.Length > 0) pills.Children.Add(Ui.Pill("🔋 " + d.Battery, d.BatteryLow ? Ui.Amber : Ui.Gray, "Ladestand der Batterie des Geräts."));
            if (d.WindowOpen) pills.Children.Add(Ui.Pill("Fenster offen", Ui.Amber, "Der Regler hat ein offenes Fenster erkannt (starker Temperaturabfall) und heizt solange nicht."));
            if (d.Radio.Length > 0) pills.Children.Add(Ui.Pill(d.Radio, Ui.Gray, "Funkstandard, über den das Gerät mit der FRITZ!Box spricht (DECT oder Zigbee)."));
            if (d.IsNew) pills.Children.Add(Ui.Pill("neu", Ui.Blue));
            tx.Children.Add(pills);
            var row = new Grid(); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var ic = Ui.Icon(glyph, edge, 38); ic.Margin = new Thickness(0, 0, 10, 0); row.Children.Add(ic); Grid.SetColumn(tx, 1); row.Children.Add(tx);
            var dev = d;
            if (d.HasSwitch && d.IsPresent)
            {
                var on = d.SwitchOn == true;
                var sw = new Border { Width = 40, Height = 22, CornerRadius = new CornerRadius(11), Background = on ? Ui.Green : Ui.Gray, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Cursor = Cursors.Hand, ToolTip = on ? "Ausschalten" : "Einschalten" };
                sw.Child = new Ellipse { Width = 16, Height = 16, Fill = Brushes.White, HorizontalAlignment = on ? HorizontalAlignment.Right : HorizontalAlignment.Left, Margin = new Thickness(3, 0, 3, 0) };
                sw.MouseLeftButtonUp += (_, e) => { e.Handled = true; Toggle?.Invoke(dev); };
                Grid.SetColumn(sw, 1); row.Children.Add(sw);
            }
            var card = Ui.Card(row, edge, 12, new Thickness(5)); card.Width = 292; card.Cursor = Cursors.Hand; card.Opacity = d.IsPresent ? 1 : .75;
            card.MouseLeftButtonDown += (_, _) => Select?.Invoke(dev);
            card.MouseRightButtonUp += (_, _) => { Select?.Invoke(dev); Menu?.Invoke(dev, card); };
            _w.Children.Add(card);
        }
        if (_w.Children.Count == 0) _w.Children.Add(Ui.T("Keine Smart-Home-Geräte.", 13, false, "Muted"));
    }
}
