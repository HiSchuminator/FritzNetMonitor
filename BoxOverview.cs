using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FritzNetMonitor;

/// <summary>Übersicht über alle FRITZ!Boxen (Standard + weitere Profile) auf einen Blick.</summary>
public static class BoxOverview
{
    class BoxInfo
    {
        public string Profile = "", Name = "", Host = "", Error = "";
        public int Online, Offline, WlanWeak, SmartBad;
        public bool? Internet;
        public double? SyncDown, SyncUp;
        public List<string> Issues = new();
    }

    static async Task<BoxInfo> Probe(string profile)
    {
        var info = new BoxInfo { Profile = profile };
        var dir = profile.Length == 0 ? AppEnv.BaseDir : Path.Combine(AppEnv.BaseDir, "profiles", profile);
        Settings cs = new(); AppSettings ps = new();
        try { var f = Path.Combine(dir, "settings.json"); if (File.Exists(f)) cs = JsonSerializer.Deserialize<Settings>(File.ReadAllText(f)) ?? new(); } catch { }
        try { var f = Path.Combine(dir, "appsettings.json"); if (File.Exists(f)) ps = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(f)) ?? new(); } catch { }
        info.Name = ps.BoxName.Length > 0 ? ps.BoxName : (profile.Length == 0 ? "Standard-Box" : profile);
        info.Host = cs.Host;
        if (cs.User.Length == 0) { info.Error = "Noch nicht eingerichtet."; return info; }
        if (SecretStore.IsLocked) { info.Error = "Gesperrt – bitte die App neu starten und das Master-Kennwort eingeben."; return info; }
        string? pw = null;
        try { pw = SecretStore.Read((profile.Length == 0 ? "FritzNetMonitor:" : $"FritzNetMonitor[{profile}]:") + "fritz"); } catch { }
        if (string.IsNullOrEmpty(pw)) { info.Error = "Kein Kennwort gespeichert – die Box öffnen und anmelden."; return info; }
        try
        {
            using var c = new FritzClient(cs.Host, cs.User, pw);
            var net = await c.GetNetworkDevicesAsync();
            info.Online = net.Count(d => d.IsOnline); info.Offline = net.Count(d => !d.IsOnline);
            try { var wlan = await c.GetWlanClientsAsync(); info.WlanWeak = wlan.Count(w => w.Signal is int s && s < 30); } catch { }
            try
            {
                var wan = await c.GetWanAsync(); wan.Docsis = await c.GetDocsisAsync();
                info.Internet = wan.Connected; info.SyncDown = wan.MaxDown / 1e6; info.SyncUp = wan.MaxUp / 1e6;
                if (!wan.Connected) info.Issues.Add("Internet getrennt" + (wan.LastError.Length > 0 ? " (" + wan.LastError + ")" : ""));
                var ds = wan.Docsis;
                if (ds is { Available: true })
                {
                    var q = ds.Ds.Where(x => x.Quality != null).Select(x => x.Quality!.Value).DefaultIfEmpty(99).Min();
                    if (q < 33) info.Issues.Add($"Kabel: Signalqualität schwach ({q:0.#} dB)");
                    if (ds.Ds.Any(x => x.Power is double p && (p < -10 || p > 10))) info.Issues.Add("Kabel: Downstream-Pegel außerhalb des Richtwerts");
                }
            }
            catch { }
            try
            {
                var smart = await c.GetSmartDevicesAsync();
                info.SmartBad = smart.Count(d => !d.IsPresent || d.BatteryLow);
                if (info.SmartBad > 0) info.Issues.Add($"Smart Home: {info.SmartBad} Gerät(e) mit Problem");
            }
            catch { }
            if (info.WlanWeak > 0) info.Issues.Add($"WLAN: {info.WlanWeak} Gerät(e) mit schwachem Signal");
        }
        catch (Exception ex) { info.Error = "Keine Verbindung: " + ex.Message; }
        return info;
    }

    public static void Show(Window owner)
    {
        var profiles = new List<string> { "" }; profiles.AddRange(Profiles.Load());
        var win = new Window
        {
            Title = "Alle FRITZ!Boxen", Width = 1000, Height = 640, Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner, ShowInTaskbar = false
        };
        win.SetResourceReference(Window.BackgroundProperty, "Bg"); win.SetResourceReference(Window.ForegroundProperty, "Text");
        var root = new DockPanel { Margin = new Thickness(20) };
        var head = new DockPanel { Margin = new Thickness(0, 0, 0, 12) }; DockPanel.SetDock(head, Dock.Top);
        var refresh = Dlg.Btn("↻ Aktualisieren"); refresh.Margin = new Thickness(0); DockPanel.SetDock(refresh, Dock.Right);
        head.Children.Add(refresh);
        var t = new StackPanel();
        t.Children.Add(new TextBlock { Text = "Alle FRITZ!Boxen", FontSize = 22, FontWeight = FontWeights.SemiBold });
        var sub = Wiz.Text("Zustand aller eingerichteten Boxen im Überblick (nur lesend).", muted: true, size: 12.5, margin: new Thickness(0, 2, 0, 0));
        t.Children.Add(sub); head.Children.Add(t);
        root.Children.Add(head);
        var wrap = new WrapPanel();
        root.Children.Add(new ScrollViewer { Content = wrap, VerticalScrollBarVisibility = ScrollBarVisibility.Auto });
        win.Content = root;

        Border Card(string profile)
        {
            var b = new Border { Width = 300, Margin = new Thickness(0, 0, 14, 14), Padding = new Thickness(16), CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(1) };
            b.SetResourceReference(Border.BackgroundProperty, "Card"); b.SetResourceReference(Border.BorderBrushProperty, "Line");
            b.Child = new TextBlock { Text = "Lade …", Foreground = Brushes.Gray };
            return b;
        }
        var cards = profiles.ToDictionary(p => p, Card);
        foreach (var c in cards.Values) wrap.Children.Add(c);

        async Task Load()
        {
            refresh.IsEnabled = false;
            foreach (var c in cards.Values) c.Child = new TextBlock { Text = "Lade …", Foreground = Brushes.Gray };
            await Task.WhenAll(profiles.Select(async p =>
            {
                BoxInfo i;
                try { i = await Task.Run(() => Probe(p)); } catch (Exception ex) { i = new BoxInfo { Profile = p, Name = p.Length == 0 ? "Standard-Box" : p, Error = ex.Message }; }
                cards[p].Child = Render(i, owner, win);
            }));
            sub.Text = "Zustand aller eingerichteten Boxen im Überblick (nur lesend) · Stand " + DateTime.Now.ToString("HH:mm:ss");
            refresh.IsEnabled = true;
        }
        refresh.Click += async (_, _) => await Load();
        win.Loaded += async (_, _) => await Load();
        win.ShowDialog();
    }

    static UIElement Render(BoxInfo i, Window owner, Window win)
    {
        var p = new StackPanel();
        var top = new DockPanel();
        bool cur = string.Equals(i.Profile, AppEnv.Profile, StringComparison.OrdinalIgnoreCase);
        var dot = new System.Windows.Shapes.Ellipse { Width = 12, Height = 12, Margin = new Thickness(0, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        dot.Fill = i.Error.Length > 0 ? Brushes.Gray : i.Internet == false || i.Issues.Count > 0 ? new SolidColorBrush(Color.FromRgb(0xF5, 0x9E, 0x0B)) : new SolidColorBrush(Color.FromRgb(0x16, 0xA3, 0x4A));
        if (i.Internet == false) dot.Fill = new SolidColorBrush(Color.FromRgb(0xDC, 0x26, 0x26));
        DockPanel.SetDock(dot, Dock.Left);
        top.Children.Add(dot);
        top.Children.Add(new TextBlock { Text = i.Name + (cur ? "  (diese Sitzung)" : ""), FontSize = 16, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        p.Children.Add(top);
        p.Children.Add(Wiz.Text(i.Host, muted: true, size: 12, margin: new Thickness(20, 0, 0, 8)));
        if (i.Error.Length > 0) p.Children.Add(Wiz.Text(i.Error, muted: true, size: 12.5));
        else
        {
            p.Children.Add(Wiz.Text($"Internet: {(i.Internet == true ? "verbunden" : i.Internet == false ? "getrennt" : "unbekannt")}" + (i.SyncDown > 0 ? $" · {i.SyncDown:0} / {i.SyncUp:0} Mbit/s" : ""), margin: new Thickness(0, 0, 0, 2)));
            p.Children.Add(Wiz.Text($"Geräte: {i.Online} online, {i.Offline} offline", margin: new Thickness(0, 0, 0, 6)));
            if (i.Issues.Count == 0) { var ok = Wiz.Text("✓ Keine Auffälligkeiten", size: 12.5); ok.Foreground = new SolidColorBrush(Color.FromRgb(0x16, 0xA3, 0x4A)); p.Children.Add(ok); }
            foreach (var s in i.Issues.Take(4)) { var w = Wiz.Text("⚠ " + s, size: 12.5, margin: new Thickness(0, 0, 0, 3)); w.Foreground = new SolidColorBrush(Color.FromRgb(0xB4, 0x53, 0x09)); p.Children.Add(w); }
        }
        var open = Dlg.Btn(cur ? "Diese Box ist geöffnet" : "Öffnen"); open.Margin = new Thickness(0, 10, 0, 0); open.HorizontalAlignment = HorizontalAlignment.Left; open.IsEnabled = !cur;
        open.Click += (_, _) => { Profiles.Open(i.Profile); };
        p.Children.Add(open);
        return p;
    }
}
