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
    WanInfo? _wan;
    readonly ChangeWatcher _watcher = new();
    bool _trayHintShown;

    static Brush Br(string hex) => (Brush)new BrushConverter().ConvertFromString(hex)!;

    // ================= Aktualisierung der Zusatzdaten =================
    async Task RefreshExtrasAsync()
    {
        if (_client == null) return;
        try
        {
            var wlan = await _client.GetWlanClientsAsync();
            foreach (var d in _netAll)
            {
                d.Ssid = ""; d.Band = ""; d.Signal = null; d.WlanSpeed = "";
                var w = wlan.FirstOrDefault(x => x.Mac == d.Mac.ToUpperInvariant());
                if (w == null) continue;
                d.Ssid = w.Ssid; d.Band = w.Band; d.Signal = w.Signal;
                d.WlanSpeed = w.Speed + (w.SpeedMax.Length > 0 ? " (max. " + w.SpeedMax + ")" : "");
            }
        }
        catch { }
        try
        {
            _wan = await _client.GetWanAsync(); AppEnv.SetInternet(_wan.Connected);
            _wan.Docsis = await _client.GetDocsisAsync();
        }
        catch { }
        await RefreshWlanEnvAsync();
        await RefreshSecurityAsync();
        await MergeBoxLogAsync();
        var gs = await _client.GetGuestAsync();
        _guestOn = gs?.on; _guestSsid = gs?.ssid ?? "";
    }

    bool? _guestOn; string _guestSsid = "";

    /// <summary>Tray-Menü: Gastzugang umschalten (mit Rückfrage).</summary>
    async void ToggleGuestAccess()
    {
        if (_client == null || _guestOn == null) return;
        bool on = _guestOn.Value;
        if (!Confirm(on ? $"Gastzugang „{_guestSsid}“ ausschalten?\n\nAngemeldete Gäste werden getrennt."
                        : $"Gastzugang „{_guestSsid}“ einschalten?\n\nDas Gastnetz ist dann für Besucher erreichbar.")) return;
        await Safe(async () => { await _client.SetGuestAsync(!on); _guestOn = !on; });
    }

    void InitQuickAccess()
    {
        Tray.OnlineProvider = () => _netAll.Where(d => d.IsOnline).Select(d => d.DisplayName).OrderBy(x => x, StringComparer.OrdinalIgnoreCase).ToList();
        Tray.GuestState = () => _guestOn;
        Tray.ToggleGuest = () => Dispatcher.Invoke(ToggleGuestAccess);
        Tray.ToggleWidget = () => Dispatcher.Invoke(() => Widget_Click(this, new RoutedEventArgs()));
    }

    /// <summary>Nach Abruf: Namen/Räume/„Neu“ anwenden, Verlauf speichern, Änderungen melden, Anzeigen füllen.</summary>
    void FinishRefresh()
    {
        var fresh = MetaStore.Sync(_netAll, _zigAll);
        ApplyNetFilter();
        ZigGrid.Items.Refresh();
        History.Record(_netAll, _zigAll, _wan);
        AssignUplinks();
        _watcher.Check(_netAll, _zigAll, _wan, fresh);
        RenderInet();
        RenderHistory();
        RenderAnalysis();
        UpdateBoxButton();
        var online = _netAll.Count(d => d.IsOnline);
        Tray.SetTooltip($"FRITZ!Box · {online} online" + (_wan != null && _wan.Status.Length > 0 ? " · Internet " + (_wan.Connected ? "ok" : "getrennt") : ""));
        SubText.Text = $"Verbunden mit {_host}" + (_wan != null && _wan.Status.Length > 0 ? " · Internet: " + (_wan.Connected ? "verbunden" : "GETRENNT") : "");
    }

    void ReapplyMeta()
    {
        MetaStore.Sync(_netAll, _zigAll);
        ApplyNetFilter(); ZigGrid.Items.Refresh();
        RenderMap(); RefreshDetail(); RenderHistory();
    }

    // ================= Geräte bearbeiten / Aktionen =================
    void DeviceEdit_Click(object sender, RoutedEventArgs e)
    {
        if (NetGrid.SelectedItem is NetDevice d) EditMeta(d.Key, d.DisplayName, d.Name.Length > 0 ? d.Name : d.Ip);
    }

    void EditMeta(string key, string title, string original)
    {
        var m = MetaStore.Get(key);
        string alias = m.Alias, room = m.Room, note = m.Note; bool imp = m.Important;
        var adapters = new List<(string key, string name)>();
        var tree = BuildTree();
        if (tree != null)
        {
            void W(MapNode n) { foreach (var c in n.Children) { if ((c.Kind == NodeKind.Powerline || c.Kind == NodeKind.Repeater) && c.Net != null && c.Net.Key != key) adapters.Add((c.Net.Key, c.Name)); W(c); } }
            W(tree);
        }
        MetaDialog.ViaResult = null;
        if (!MetaDialog.Show(this, title, original, ref alias, ref room, ref note, ref imp, adapters, m.Via)) return;
        MetaStore.SetInfo(key, alias, room, note, imp);
        if (MetaDialog.ViaResult != null) { MetaStore.SetVia(key, MetaDialog.ViaResult); _uplinkFor = null; }
        ReapplyMeta();
    }

    /// <summary>Wake-on-LAN (z. B. für ein NAS): nach Rückfrage senden und danach prüfen, ob das Gerät online kommt.</summary>
    async void WakeDevice(NetDevice d)
    {
        if (d.Mac.Length == 0) { MessageBox.Show(this, "Für dieses Gerät ist keine MAC-Adresse bekannt.", "Wake-on-LAN"); return; }
        if (!Confirm($"Wake-on-LAN-Signal an „{d.DisplayName}“ senden?\n\nDas Gerät muss Wake-on-LAN unterstützen und aktiviert haben.")) return;
        bool sent = false;
        await Safe(async () => { await DeviceId.WakeAsync(d.Mac); sent = true; });
        if (!sent) return;
        Tray.Notify("Aufwecken gesendet", $"{d.DisplayName}: Ich prüfe in 30 Sekunden, ob das Gerät online ist.");
        for (int i = 0; i < 3; i++)
        {
            await Task.Delay(TimeSpan.FromSeconds(i == 0 ? 30 : 45));
            await RefreshAsync();
            var nd = _netAll.FirstOrDefault(x => x.Key == d.Key);
            if (nd?.IsOnline == true) { Tray.Notify("Gerät ist online", nd.DisplayName + " ist jetzt erreichbar."); return; }
        }
        Tray.Notify("Keine Antwort", $"{d.DisplayName} ist nach dem Aufwecken nicht online. Ist Wake-on-LAN im Gerät (BIOS/Netzwerkkarte) aktiviert?", true);
    }

    /// <summary>Rechtsklick auf einen Powerline-Adapter/Repeater: Geräte zuordnen (auch ausgeschaltete).</summary>
    void AssignToAdapter(MapNode adapter)
    {
        if (adapter.Net == null) { MessageBox.Show(this, "Dieses Gerät hat keinen eindeutigen Schlüssel – Zuordnung nicht möglich.", "Geräte zuordnen"); return; }
        string ak = adapter.Net.Key;
        var childKeys = adapter.Children.Where(c => c.Net != null).Select(c => c.Net!.Key).ToHashSet();
        var devs = _netAll.Where(d => d.Key != ak && d.Key.Length > 0 && !IsAdapterDevice(d) && !d.IsGuest)
            .Select(d => (d.Key, d.DisplayName, d.IsOnline, assigned: d.ViaKey == ak || (d.ViaKey.Length == 0 && childKeys.Contains(d.Key)))).ToList();
        var res = AssignDialog.Show(this, adapter.Name, devs);
        if (res == null) return;
        foreach (var (key, on) in res)
        {
            var dv = _netAll.First(x => x.Key == key);
            if (on) MetaStore.SetVia(key, ak);
            else if (dv.ViaKey == ak) MetaStore.SetVia(key, "");
            else if (childKeys.Contains(key)) MetaStore.SetVia(key, "-");   // war automatisch zugeordnet, soll aber direkt an der Box hängen
        }
        _uplinkFor = null; ReapplyMeta(); AddAnalysisRefresh();
    }

    static bool IsAdapterDevice(NetDevice d) => System.Text.RegularExpressions.Regex.IsMatch(d.Name + " " + d.Model, "powerline|repeater|fritz!box|dlan", System.Text.RegularExpressions.RegexOptions.IgnoreCase);

    void AddAnalysisRefresh() { try { RenderAnalysis(); } catch { } }

    void ToggleImportant(string key)
    {
        var m = MetaStore.Get(key);
        MetaStore.SetInfo(key, m.Alias, m.Room, m.Note, !m.Important);
        ReapplyMeta();
    }

    bool NeedClient()
    {
        if (_client != null) return true;
        MessageBox.Show(this, "Im Demo-Modus ist keine Verbindung zur FRITZ!Box vorhanden – diese Aktion ist nur mit echter Box möglich.", "Demo", MessageBoxButton.OK, MessageBoxImage.Information);
        return false;
    }

    bool Confirm(string text) =>
        MessageBox.Show(this, text, "Bitte bestätigen", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;

    async Task Safe(Func<Task> act)
    {
        try { await act(); }
        catch (Exception ex) { AppEnv.Log("Aktion fehlgeschlagen: " + ex.GetType().Name + ": " + ex.Message + " | " + (ex.StackTrace ?? "").Replace("\r", " ").Replace("\n", " ")); MessageBox.Show(this, "Aktion fehlgeschlagen: " + ex.Message, "Fehler", MessageBoxButton.OK, MessageBoxImage.Warning); }
    }

    void BuildActions(DetailInfo info)
    {
        info.Actions.Clear();
        if (info.Net is NetDevice d)
        {
            info.Actions.Add(("✎ Bearbeiten", () => { EditMeta(d.Key, d.DisplayName, d.Name.Length > 0 ? d.Name : d.Ip); return Task.CompletedTask; }));
            if (d.IsNew) info.Actions.Add(("✓ Als bekannt markieren", () => { MetaStore.MarkKnown(d.Key); ReapplyMeta(); return Task.CompletedTask; }));
            info.Actions.Add((d.IsImportant ? "☆ Nicht mehr wichtig" : "★ Als wichtig markieren", () => { ToggleImportant(d.Key); return Task.CompletedTask; }));
            info.Actions.Add(("🔍 Identifizieren", async () =>
            {
                DetailStatus.Text = "Prüfe …";
                await DeviceId.ProbeAsync(d);
                ShowDetail(_detail!.Kind == "map" && _mapRoot != null && FindNode(_mapRoot, _detail.Key) is MapNode mn ? DetailBuilder.FromMap(mn, _shareAll) : DetailBuilder.FromNet(d, _shareAll));
            }));
            if (d.Key.Length > 0) info.Actions.Add(("📅 Verlauf (30 Tage)", () => { ShowDeviceHistory(d); return Task.CompletedTask; }));
            if (d.Mac.Length > 0)
                info.Actions.Add(("⏻ Aufwecken (WoL)", () => { WakeDevice(d); return Task.CompletedTask; }));
            if (d.Ip.Length > 0 && !d.IsGuest)
            {
                bool denied = d.WanAccess.Equals("denied", StringComparison.OrdinalIgnoreCase);
                info.Actions.Add((denied ? "🌐 Internet erlauben" : "⛔ Internet sperren", () => { ToggleBlock(d); return Task.CompletedTask; }));
            }
            info.Actions.Add(("👥 Gruppe …", () => { EditGroup(d); return Task.CompletedTask; }));
        }
        else if (info.Smart is SmartDevice s)
        {
            info.Actions.Add(("✎ Bearbeiten", () => { EditMeta(s.Key, s.DisplayName, s.Name); return Task.CompletedTask; }));
            if (s.IsNew) info.Actions.Add(("✓ Als bekannt markieren", () => { MetaStore.MarkKnown(s.Key); ReapplyMeta(); return Task.CompletedTask; }));
            info.Actions.Add((s.IsImportant ? "☆ Nicht mehr wichtig" : "★ Als wichtig markieren", () => { ToggleImportant(s.Key); return Task.CompletedTask; }));
            foreach (var pa in Products.ActionsFor(s, AppSettingsStore.Current.ExperimentalControl))
            {
                var act = pa; info.Actions.Add((act.Label, () => Safe(() => act.Run(this))));
            }
        }
    }

    // ================= Einstellungen =================
    void Settings_Click(object sender, RoutedEventArgs e) => ShowSettings();

    SettingsView? _settingsView; string _tabBeforeSettings = "";

    SettingsView EnsureSettings()
    {
        if (_settingsView == null)
        {
            _settingsView = new SettingsView(this, new SettingsActions
            {
                NetDevices = () => _netAll.ToList(),
                MarkAllKnown = () => { MetaStore.MarkAllKnown(); ReapplyMeta(); },
                ClearHistory = () => { History.Clear(); RenderHistory(); },
                CheckUpdate = () => Dispatcher.BeginInvoke(new Action(CheckUpdateNow)),
                RunWizard = () => Dispatcher.BeginInvoke(new Action(async () => { var r = FirstRunWizard.Run(this); if (r != null) { HostBox.Text = r.Host; UserBox.Text = r.User; PwBox.Password = r.Password; RememberBox.IsChecked = r.Remember; await ConnectAsync(false); } })),
                ProviderReport = ProviderReport_Click,
                Backup = () => Backup.ExportInteractive(this),
                ExportPack = () => Dispatcher.BeginInvoke(new Action(() => Transfer.ExportInteractive(this))),
                ImportPack = () => Dispatcher.BeginInvoke(new Action(() => Transfer.ImportInteractive(this))),
                Restore = () => Dispatcher.BeginInvoke(new Action(() => Backup.RestoreInteractive(this))),
                Boxes = () => Dispatcher.BeginInvoke(new Action(() => BoxOverview.Show(this)))
            });
            SettingsHost.Content = _settingsView;
        }
        return _settingsView;
    }

    void ShowSettings()
    {
        if (MainView.Visibility != Visibility.Visible) return;
        var cur = (Tabs.SelectedItem as TabItem)?.Name ?? "";
        if (cur != "SettingsTab") _tabBeforeSettings = cur;
        Tabs.SelectedItem = SettingsTab;
    }

    // ================= Export =================
    void Export_Click(object sender, RoutedEventArgs e)
    {
        ExportMenu.PlacementTarget = ExportButton;
        ExportMenu.Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom;
        ExportMenu.IsOpen = true;
    }

    static string Stamp => DateTime.Now.ToString("yyyyMMdd_HHmm");

    string? AskSave(string name, string filter)
    {
        var dlg = new Microsoft.Win32.SaveFileDialog { FileName = name, Filter = filter, InitialDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) };
        return dlg.ShowDialog(this) == true ? dlg.FileName : null;
    }

    byte[]? MapPngBytes()
    {
        if (double.IsNaN(MapCanvas.Width) || MapCanvas.Width < 1) return null;
        MapCanvas.Measure(new Size(MapCanvas.Width, MapCanvas.Height));
        MapCanvas.Arrange(new Rect(0, 0, MapCanvas.Width, MapCanvas.Height));
        var rtb = new RenderTargetBitmap((int)MapCanvas.Width, (int)MapCanvas.Height, 96, 96, PixelFormats.Pbgra32);
        var bg = new System.Windows.Shapes.Rectangle { Width = MapCanvas.Width, Height = MapCanvas.Height, Fill = Brushes.White };
        bg.Measure(new Size(bg.Width, bg.Height)); bg.Arrange(new Rect(0, 0, bg.Width, bg.Height));
        rtb.Render(bg); rtb.Render(MapCanvas);
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
        using var ms = new MemoryStream(); enc.Save(ms); return ms.ToArray();
    }

    void ExportPng_Click(object sender, RoutedEventArgs e)
    {
        var bytes = MapPngBytes();
        if (bytes == null) { MessageBox.Show(this, "Die Karte ist noch nicht gezeichnet."); return; }
        var f = AskSave($"Netzwerkkarte_{Stamp}.png", "PNG-Bild (*.png)|*.png"); if (f == null) return;
        File.WriteAllBytes(f, bytes);
        MessageBox.Show(this, "Gespeichert:\n" + f, "Export");
    }

    static string Csv(string? s)
    {
        s ??= "";
        if (s.Length > 0 && "=+-@".Contains(s[0])) s = "'" + s;     // Schutz vor Formel-Interpretation in Excel
        return s.IndexOfAny(new[] { ';', '"', '\n', '\r' }) >= 0 ? "\"" + s.Replace("\"", "\"\"") + "\"" : s;
    }

    void ExportCsv_Click(object sender, RoutedEventArgs e)
    {
        var f = AskSave($"Geraeteliste_{Stamp}.csv", "CSV (Excel) (*.csv)|*.csv"); if (f == null) return;
        WriteCsv(f);
        MessageBox.Show(this, "Gespeichert:\n" + f, "Export");
    }

    void WriteCsv(string f)
    {
        var sb = new StringBuilder();
        sb.AppendLine("Name;Eigener Name;Raum;Status;Typ;IP-Adresse;MAC;Verbindung;Details;WLAN-Signal %;Band;Hersteller;Notiz;Erstmals gesehen;Neu");
        foreach (var d in _netAll)
        {
            DeviceId.Cache.TryGetValue(d.Key, out var id);
            sb.AppendLine(string.Join(";", new[] { d.Name, d.Alias, d.Room, d.StatusText, "Netzwerk", d.Ip, d.Mac, d.Connection, d.Detail, d.Signal?.ToString() ?? "", d.Band, id?.Vendor ?? "", d.Note, d.FirstSeen == default ? "" : d.FirstSeen.ToString("dd.MM.yyyy HH:mm"), d.IsNew ? "ja" : "" }.Select(Csv)));
        }
        foreach (var s in _zigAll)
            sb.AppendLine(string.Join(";", new[] { s.Name, s.Alias, s.Room, s.StatusText, s.Radio + " · " + s.Type, "", s.Ain, s.Radio, s.Values, "", "", s.Manufacturer, s.Note, s.FirstSeen == default ? "" : s.FirstSeen.ToString("dd.MM.yyyy HH:mm"), s.IsNew ? "ja" : "" }.Select(Csv)));
        File.WriteAllText(f, sb.ToString(), new UTF8Encoding(true));
    }

    void ExportHtml_Click(object sender, RoutedEventArgs e)
    {
        var f = AskSave($"Netzwerkbericht_{Stamp}.html", "HTML-Seite (*.html)|*.html"); if (f == null) return;
        WriteHtml(f);
        MessageBox.Show(this, "Gespeichert:\n" + f, "Export");
    }

    void WriteHtml(string f)
    {
        string H(string? s) => WebUtility.HtmlEncode(s ?? "");
        var sb = new StringBuilder();
        sb.Append("<!DOCTYPE html><html lang=\"de\"><head><meta charset=\"utf-8\"><title>Netzwerkbericht</title><style>");
        sb.Append("body{font-family:Segoe UI,Arial,sans-serif;margin:32px;color:#111827;background:#F5F7FB}h1{margin:0 0 4px}h2{margin:28px 0 8px}.m{color:#6B7280}");
        sb.Append(".k{display:flex;gap:14px;margin:16px 0}.k div{background:#fff;border:1px solid #E5E7EB;border-radius:12px;padding:12px 20px}.k b{display:block;font-size:26px}");
        sb.Append("table{border-collapse:collapse;width:100%;background:#fff;border:1px solid #E5E7EB;border-radius:8px}th,td{padding:7px 10px;border-bottom:1px solid #F0F1F4;text-align:left;font-size:13px}th{background:#F9FAFB}");
        sb.Append(".on{color:#15803D}.off{color:#6B7280}.new{color:#C2410C;font-weight:600}img{max-width:100%;border:1px solid #E5E7EB;border-radius:10px;background:#fff}</style></head><body>");
        sb.Append($"<h1>Netzwerkbericht</h1><div class=\"m\">{H(_host)} · erstellt am {DateTime.Now:dd.MM.yyyy HH:mm}</div>");
        sb.Append($"<div class=\"k\"><div><b>{_netAll.Count(d => d.IsOnline)}</b>Geräte online</div><div><b>{_netAll.Count(d => !d.IsOnline)}</b>offline</div><div><b>{_zigAll.Count}</b>Smart-Home</div>");
        if (_wan != null && _wan.Status.Length > 0) sb.Append($"<div><b>{(_wan.Connected ? "online" : "getrennt")}</b>Internet</div>");
        sb.Append("</div>");
        var png = MapPngBytes();
        if (png != null) sb.Append("<h2>Netzwerk-Karte</h2><img alt=\"Netzwerk-Karte\" src=\"data:image/png;base64," + Convert.ToBase64String(png) + "\">");
        sb.Append("<h2>Netzwerkgeräte</h2><table><tr><th>Status</th><th>Name</th><th>Raum</th><th>IP</th><th>MAC</th><th>Verbindung</th><th>WLAN</th><th>Notiz</th></tr>");
        foreach (var d in _netAll)
            sb.Append($"<tr><td class=\"{(d.IsOnline ? "on" : "off")}\">{(d.IsOnline ? "● online" : "○ offline")}</td><td>{H(d.DisplayName)}{(d.IsNew ? " <span class=\"new\">NEU</span>" : "")}</td><td>{H(d.Room)}</td><td>{H(d.Ip)}</td><td>{H(d.Mac)}</td><td>{H(d.Detail)}</td><td>{H(d.SignalText)} {H(d.Band)}</td><td>{H(d.Note)}</td></tr>");
        sb.Append("</table>");
        if (_zigAll.Count > 0)
        {
            sb.Append("<h2>Smart Home / Zigbee</h2><table><tr><th>Status</th><th>Name</th><th>Raum</th><th>Funk</th><th>Typ</th><th>Batterie</th><th>Werte</th></tr>");
            foreach (var s in _zigAll)
                sb.Append($"<tr><td>{H(s.StatusText)}</td><td>{H(s.DisplayName)}</td><td>{H(s.Room)}</td><td>{H(s.Radio)}</td><td>{H(s.Type)}</td><td>{H(s.Battery)}</td><td>{H(s.Values)}</td></tr>");
            sb.Append("</table>");
        }
        sb.Append("</body></html>");
        File.WriteAllText(f, sb.ToString(), new UTF8Encoding(false));
    }

    /// <summary>Testhilfe: --export-test &lt;Ordner&gt; schreibt CSV und HTML und beendet die App.</summary>
    void ExportTest(string dir)
    {
        Directory.CreateDirectory(dir);
        WriteCsv(Path.Combine(dir, "test.csv"));
        WriteHtml(Path.Combine(dir, "test.html"));
        Application.Current.Shutdown();
    }
}
