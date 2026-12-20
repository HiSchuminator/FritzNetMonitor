using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FritzNetMonitor;

/// <summary>Inhalt des Detailfensters (rechts) für ein Gerät.</summary>
public class DetailInfo
{
    public string Title { get; set; } = "";
    public string Subtitle { get; set; } = "";
    public string Status { get; set; } = "";
    public string Level { get; set; } = "off";          // ok | warn | bad | off (für das Status-Badge)
    public MapNode IconNode { get; set; } = new();
    public string Key { get; set; } = "";                // zum Wiederfinden nach einer Aktualisierung
    public string Kind { get; set; } = "";               // net | smart | map
    public NetDevice? Net { get; set; }
    public SmartDevice? Smart { get; set; }
    public List<(string Label, Func<Task> Run)> Actions { get; } = new();
    public List<(string Section, List<(string K, string V)> Rows)> Sections { get; } = new();

    public DetailInfo Add(string section, params (string K, string? V)[] rows)
    {
        var list = rows.Where(r => !string.IsNullOrWhiteSpace(r.V)).Select(r => (r.K, r.V!)).ToList();
        if (list.Count > 0) Sections.Add((section, list));
        return this;
    }
}

public static class DetailBuilder
{
    static string YesNo(bool b) => b ? "Ja" : "Nein";

    static string LeaseText(string s)
    {
        if (!int.TryParse(s, out var sec) || sec <= 0) return "";
        var t = TimeSpan.FromSeconds(sec);
        return t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} min" : $"{t.Minutes} min";
    }

    static string Wan(string s) => s.ToLowerInvariant() switch
    {
        "granted" => "Erlaubt", "denied" => "Gesperrt", "" => "", _ => s
    };

    // ---------- Netzwerkgerät ----------
    public static DetailInfo FromNet(NetDevice d, List<ShareEntry> shares)
    {
        var node = new MapNode { Kind = NodeKind.Client, Name = d.Name, Model = d.Model };
        if (d.Connection == "Powerline") node.Kind = NodeKind.Powerline;
        var info = new DetailInfo
        {
            Title = d.DisplayName,
            Subtitle = d.Room.Length > 0 ? d.Room + (d.Model.Length > 0 ? " · " + d.Model : "") : d.Model.Length > 0 ? d.Model : d.Connection,
            Status = d.IsNew ? "Neu · " + d.StatusText : d.StatusText, Level = d.IsNew ? "warn" : d.Level, IconNode = node,
            Key = d.Key, Kind = "net", Net = d
        };
        node.Name = d.DisplayName;
        info.Add("Eigene Angaben",
            ("Eigener Name", d.Alias), ("Raum", d.Room), ("Gruppe", d.Group), ("Notiz", d.Note),
            ("Erstmals gesehen", d.FirstSeen == default ? null : d.FirstSeen.ToString("dd.MM.yyyy HH:mm")),
            ("Hinweis", d.IsNew ? "Neues Gerät – noch nicht als bekannt markiert" : null));
        if (d.IsNew) info.Add("Einschätzung (neues Gerät)", ("Bewertung", Extras.Assess(d)));
        info.Add("Allgemein",
            ("Name", d.Name), ("Anzeigename", d.FriendlyName != d.Name ? d.FriendlyName : null),
            ("Modell", d.Model), ("Status", d.StatusText), ("Gastnetz", d.IsGuest ? "Ja" : null));
        info.Add("Netzwerk",
            ("IP-Adresse", d.Ip), ("MAC-Adresse", d.Mac + (DeviceId.IsRandomMac(d.Mac) ? "  (zufällige MAC)" : "")),
            ("Adressvergabe", d.AddressSource), ("Lease verbleibend", LeaseText(d.Lease)));
        info.Add("Verbindung", ("Art", d.Connection), ("Details", d.Detail));
        if (d.Signal != null || d.Ssid.Length > 0)
            info.Add("WLAN", ("Netz (SSID)", d.Ssid), ("Frequenzband", d.Band),
                ("Signalstärke", d.Signal is int sg ? $"{NetDevice.SignalBars(sg)}  {sg} % ({d.SignalQuality})" : null), ("Datenrate", d.WlanSpeed));
        if (DeviceId.Cache.TryGetValue(d.Key, out var idr))
        {
            var ports = idr.OpenPorts.Count > 0 ? string.Join("\n", idr.OpenPorts) : (d.IsOnline ? "Keine der geprüften Dienste offen" : "Gerät offline – keine Prüfung möglich");
            info.Add("Identifikation (Stand " + idr.At.ToString("HH:mm") + ")",
                ("Vermutung", idr.Guess), ("Hersteller (MAC)", idr.Vendor), ("Rechnername", idr.HostName),
                ("Weboberfläche", idr.Web), ("Webserver", idr.Server), ("Offene Dienste", ports),
                ("Hinweise", idr.Hints.Count > 0 ? string.Join("\n", idr.Hints) : null));
        }
        info.Add("Internet & Updates",
            ("Internetzugang", Wan(d.WanAccess)),
            ("Firmware-Update", d.UpdateAvailable == "1" ? "Verfügbar" : null),
            ("Weboberfläche", d.Url));
        var mine = shares.Where(s => s.Ip == d.Ip).ToList();
        var shareRows = new List<(string, string?)>
        {
            ("Dateifreigabe (SMB)", d.Smb == true ? "Wird angeboten" : d.Smb == false ? "Nicht erreichbar" : null),
            ("Freigaben-Login", d.HasLogin ? "Gespeichert" : null)
        };
        foreach (var s in mine)
            shareRows.Add((s.Share, s.Available ? "Erreichbar" + (s.Latency.Length > 0 ? " · " + s.Latency : "") : s.Remark.Length > 0 ? s.Remark : "Kein Zugriff"));
        info.Add("Freigaben", shareRows.ToArray());
        return info;
    }

    // ---------- Smart-Home / Zigbee ----------
    public static DetailInfo FromSmart(SmartDevice s)
    {
        var node = new MapNode { Name = s.Name, Smart = s, Kind = s.Radio == "DECT" ? NodeKind.Dect : NodeKind.Zigbee };
        var info = new DetailInfo
        {
            Title = s.DisplayName, Subtitle = (s.Room.Length > 0 ? s.Room + " · " : "") + s.Radio + " · " + s.Type,
            Status = s.StatusText, Level = s.Level, IconNode = node, Key = s.Ain, Kind = "smart", Smart = s
        };
        {   // Auf einen Blick: die wichtigsten Werte und Kosten
            double price = AppSettingsStore.Current.PricePerKwh; var gl = new List<(string, string?)>();
            if (s.PowerW is double pw) gl.Add(("Leistung jetzt", $"{pw:0.#} W" + (price > 0 ? $"  ·  ≈ {PowerView.Money(pw / 1000 * price)} pro Stunde" : "")));
            double? kd = s.KwhToday ?? (s.PowerW != null ? PowerView.Kwh(s.Key, DateTime.Today, DateTime.Now) : null);
            if (kd != null) gl.Add(("Verbrauch heute", $"{kd:0.00} kWh" + (price > 0 ? $"  ·  {PowerView.Money(kd.Value * price)}" : "")));
            if (s.KwhMonth is double km) gl.Add(("Verbrauch diesen Monat", $"{km:0.0} kWh" + (price > 0 ? $"  ·  {PowerView.Money(km * price)}" : "")));
            if (s.PowerW != null && s.Type != "Stromzähler") { var k30 = PowerView.Kwh(s.Key, DateTime.Now.AddDays(-30), DateTime.Now); if (k30 > 0) gl.Add(("Letzte 30 Tage", $"{k30:0.0} kWh" + (price > 0 ? $"  ·  {PowerView.Money(k30 * price)}" : ""))); }
            if (s.TIst is double ti) gl.Add(("Temperatur", $"{ti:0.0} °C"));
            if (s.Battery.Length > 0) gl.Add(("Batterie", s.Battery + (s.BatteryLow ? " – schwach" : "")));
            info.Add("Auf einen Blick", gl.ToArray());
        }
        info.Add("Eigene Angaben", ("Eigener Name", s.Alias), ("Raum", s.Room), ("Notiz", s.Note),
            ("Erstmals gesehen", s.FirstSeen == default ? null : s.FirstSeen.ToString("dd.MM.yyyy HH:mm")),
            ("Hinweis", s.IsNew ? "Neues Gerät – noch nicht als bekannt markiert" : null));
        info.Add("Allgemein", ("Name", s.Name), ("Typ", s.Type), ("Funk", s.Radio), ("Status", s.StatusText), ("Fähigkeiten", Caps.Text(s.Caps) is { Length: > 0 } ct ? ct : null), ("Steuerung durch die App", Products.HasDriver(s) ? "ja" : (s.Caps != Cap.None ? "noch nicht vorhanden – nur Anzeige" : null)));
        info.Add("Gerät", ("Hersteller", s.Manufacturer), ("Modell", s.Product), ("Firmware", s.Firmware), ("Kennung (AIN)", s.Ain));
        var vals = new List<(string, string?)> { ("Batterie", s.Battery.Length > 0 ? s.Battery + (s.BatteryLow ? " – schwach" : "") : null) };
        int i = 1;
        foreach (var v in s.Values.Split(" · ", StringSplitOptions.RemoveEmptyEntries)) vals.Add(($"Messwert {i++}", v));
        if (s.HasSwitch && s.SwitchOn != null) vals.Add(("Schaltzustand", s.SwitchOn == true ? "An" : "Aus"));
        if (s.HasThermostat)
        {
            vals.Add(("Soll-Temperatur", s.TSoll is double t ? t.ToString("0.0") + " °C" : "Aus / Frostschutz"));
            if (s.TIst != null) vals.Add(("Ist-Temperatur", s.TIst.Value.ToString("0.0") + " °C"));
            if (s.Komfort != null) vals.Add(("Komforttemperatur", s.Komfort.Value.ToString("0.0") + " °C"));
            if (s.Absenk != null) vals.Add(("Absenktemperatur", s.Absenk.Value.ToString("0.0") + " °C"));
            if (s.WindowOpen) vals.Add(("Fenster", "offen erkannt"));
            if (s.NextChange != null) vals.Add(("Nächster Wechsel (Heizplan)", s.NextChange.Value.ToString("ddd HH:mm") + (s.NextTemp != null ? " auf " + s.NextTemp.Value.ToString("0.0") + " °C" : "")));
        }
        info.Add("Zustand", vals.ToArray());
        if (s.Details.Count > 0) info.Add(s.Radio == "OBI-Cloud" ? "Angaben aus dem OBI-Konto" : "Weitere Angaben", s.Details.Select(x => (x.Label, (string?)x.Value)).ToArray());
        return info;
    }

    // ---------- Knoten der Netzwerk-Karte ----------
    public static DetailInfo FromMap(MapNode n, List<ShareEntry> shares)
    {
        DetailInfo info;
        if (n.Net != null) info = FromNet(n.Net, shares);
        else if (n.Smart != null) info = FromSmart(n.Smart);
        else
        {
            info = new DetailInfo
            {
                Title = n.Name, Subtitle = n.Model, Status = n.Online ? "Online" : "Offline", Level = n.Online ? "ok" : "off",
                Key = n.Id, Kind = "map"
            };
            info.Add("Allgemein", ("Name", n.Name), ("Modell", n.Model), ("Status", info.Status));
            info.Add("Netzwerk", ("IP-Adresse", n.Ip), ("MAC-Adresse", n.Mac));
        }
        var keepNet = info.Net; var keepSmart = info.Smart;
        info.IconNode = n;
        info.Key = n.Id; info.Kind = "map"; info.Net = keepNet; info.Smart = keepSmart;

        string role = n.Kind switch
        {
            NodeKind.Box => "FRITZ!Box (Mesh-Master)", NodeKind.Repeater => "Mesh-Repeater", NodeKind.Powerline => "Powerline-Adapter",
            NodeKind.Zigbee => "Zigbee-Gerät", NodeKind.Dect => "DECT-Gerät", _ => "Endgerät"
        };
        var children = n.Children.Select(c => c.Name).Where(x => x.Length > 0).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        info.Add("Mesh / Topologie",
            ("Rolle", role),
            ("Verbunden mit", n.ParentName),
            ("Verbindungsart", string.IsNullOrEmpty(n.Conn) ? null : n.Conn),
            ("Verbindungsdetails", n.LinkInfo),
            ("Firmware", n.Firmware),
            ("Angeschlossene Geräte", children.Count > 0 ? children.Count.ToString() : null),
            ("Geräte", children.Count > 0 ? string.Join(", ", children) : null));
        return info;
    }

    // ---------- Darstellung ----------
    public static void Render(StackPanel body, DetailInfo info)
    {
        body.Children.Clear();
        if (info.Actions.Count > 0)
        {
            body.Children.Add(new TextBlock
            {
                Text = "AKTIONEN", FontSize = 11, FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)Application.Current.FindResource("Muted"), Margin = new Thickness(0, 14, 0, 6)
            });
            var wrap = new WrapPanel();
            foreach (var (label, run) in info.Actions)
            {
                var b = new Button { Content = label, Style = (Style)Application.Current.FindResource("Ghost"), Padding = new Thickness(10, 4, 10, 4), Margin = new Thickness(0, 0, 6, 6) };
                b.Click += async (_, _) => { b.IsEnabled = false; try { await run(); } finally { b.IsEnabled = true; } };
                wrap.Children.Add(b);
            }
            body.Children.Add(wrap);
        }
        foreach (var (section, rows) in info.Sections)
        {
            body.Children.Add(new TextBlock
            {
                Text = section.ToUpperInvariant(), FontSize = 11, FontWeight = FontWeights.SemiBold,
                Foreground = (Brush)Application.Current.FindResource("Muted"), Margin = new Thickness(0, 16, 0, 6)
            });
            foreach (var (k, v) in rows)
            {
                var g = new Grid { Margin = new Thickness(0, 0, 0, 5) };
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(128) });
                g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                g.Children.Add(new TextBlock { Text = k, Foreground = (Brush)Application.Current.FindResource("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 8, 0) });
                var val = new TextBlock { Text = v, TextWrapping = TextWrapping.Wrap, FontWeight = FontWeights.Medium, ToolTip = "Rechtsklick: kopieren" };
                val.ContextMenu = new ContextMenu();
                var copy = new MenuItem { Header = "Kopieren" };
                copy.Click += (_, _) => { try { Clipboard.SetText(v); } catch { } };
                val.ContextMenu.Items.Add(copy);
                Grid.SetColumn(val, 1);
                g.Children.Add(val);
                body.Children.Add(g);
            }
        }
    }
}
