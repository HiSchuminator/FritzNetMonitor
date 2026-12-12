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
            _wan = await _client.GetWanAsync();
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
        catch (Exception ex) { MessageBox.Show(this, "Aktion fehlgeschlagen: " + ex.Message, "Fehler", MessageBoxButton.OK, MessageBoxImage.Warning); }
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
            if (s.HasSwitch && s.IsPresent)
            {
                bool on = s.SwitchOn == true;
                info.Actions.Add((on ? "⏻ Ausschalten" : "⏻ Einschalten", () => Safe(async () =>
                {
                    if (!NeedClient()) return;
                    if (!Confirm($"„{s.DisplayName}“ {(on ? "ausschalten" : "einschalten")}?\n\nAngeschlossene Geräte werden {(on ? "vom Strom getrennt" : "mit Strom versorgt")}.")) return;
                    await _client!.SetSwitchAsync(s.Ain, !on);
                    await Task.Delay(1500);
                    await RefreshAsync();
                })));
            }
            if (s.HasThermostat && s.IsPresent)
            {
                info.Actions.Add(("🌡 Temperatur setzen …", () => { SetTemperature(s); return Task.CompletedTask; }));
                info.Actions.Add(("❄ Heizung aus (Frostschutz)", () => { ThermostatOff(s); return Task.CompletedTask; }));
            }
        }
    }

    // ---------- Heizkörperregler: Soll-Temperatur (Detailbereich und Rechtsklick auf der Karte) ----------
    void SetTemperature(SmartDevice s) => _ = Safe(async () =>
    {
        if (!NeedClient()) return;
        var txt = Prompt.Ask(this, "Soll-Temperatur", $"Soll-Temperatur für „{s.DisplayName}“ in °C (8 – 28):", s.TSoll?.ToString("0.0") ?? "20");
        if (txt == null) return;
        if (!double.TryParse(txt.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var t) || t < 8 || t > 28)
        { MessageBox.Show(this, "Bitte einen Wert zwischen 8 und 28 °C eingeben."); return; }
        if (!Confirm($"Soll-Temperatur von „{s.DisplayName}“ auf {t:0.0} °C setzen?")) return;
        await _client!.SetThermostatAsync(s.Ain, t);
        EventLog.Add("Smart Home", $"{s.DisplayName}: Soll-Temperatur auf {t:0.0} °C gesetzt", false);
        await Task.Delay(1500);
        await RefreshAsync();
    });

    void ThermostatOff(SmartDevice s) => _ = Safe(async () =>
    {
        if (!NeedClient()) return;
        if (!Confirm($"Heizung „{s.DisplayName}“ ausschalten (Frostschutz)?\n\nDer Raum kühlt dann aus; zum Heizen die Soll-Temperatur wieder setzen.")) return;
        await _client!.SetThermostatAsync(s.Ain, null);
        EventLog.Add("Smart Home", $"{s.DisplayName}: Heizung ausgeschaltet", false);
        await Task.Delay(1500);
        await RefreshAsync();
    });

    // ================= Navigation & Raumplan =================
    PlanView? _plan;

    void InitPlan()
    {
        _plan = new PlanView { OwnerWindow = this };
        _plan.ShowKey = key =>
        {
            var d = _netAll.FirstOrDefault(x => x.Key == key);
            if (d != null) { ShowDetail(DetailBuilder.FromNet(d, _shareAll)); return; }
            var s = _zigAll.FirstOrDefault(x => x.Key == key);
            if (s != null) ShowDetail(DetailBuilder.FromSmart(s));
        };
        PlanHost.Content = _plan;
    }

    void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton rb && rb.Tag is string name && FindName(name) is TabItem t && Tabs != null) Tabs.SelectedItem = t;
    }

    void SelectTab(string name)
    {
        if (FindName(name) is TabItem t) Tabs.SelectedItem = t;
    }

    void Tabs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (e.OriginalSource != Tabs) return;                    // nur das TabControl selbst, nicht Combos/Listen darin
        var name = (Tabs.SelectedItem as TabItem)?.Name;
        if (name != null && name != "HelpTab" && PageTitles.ContainsKey(name) && AppSettingsStore.Current.LastPage != name) { AppSettingsStore.Current.LastPage = name; AppSettingsStore.Save(); }
        foreach (var rb in new[] { NavMap, NavPlan, NavNet, NavZig, NavHeat, NavPower, NavInet, NavHist, NavAna, NavLog, NavDrive })
        {
            bool on = (string?)rb.Tag == name;
            if (rb.IsChecked != on) rb.IsChecked = on;
        }
        // Kennzahlen nur dort, wo sie nützen; mehr Platz für Plan, Diagramme und Analyse
        StatRow.Visibility = name is "MapTab" or "NetTab" or "ZigTab" ? Visibility.Visible : Visibility.Collapsed;
        if (name == "PlanTab") _plan?.Redraw();
        if (name == "HelpTab") EnsureHelp();
        SetPageTitle(name);
    }

    LogView? _log; PowerView? _power;

    void InitViews()
    {
        _log = new LogView { OwnerWindow = this }; LogHost.Content = _log;
        _power = new PowerView(); PowerHost.Content = _power;
        InitHeat();
    }

    void UpdatePlan() { _plan?.Update(_netAll, _zigAll, _mapRoot); _power?.Update(_zigAll); UpdateHeat(); _log?.Refresh(); }

    /// <summary>Demo: einfachen Grundriss zeichnen und mit Beispielpositionen laden.</summary>
    void LoadDemoPlan()
    {
        var path = Path.Combine(Path.GetTempPath(), "FritzNetMonitor-demoplan.png");
        const int W = 1400, H = 840;
        var dv = new DrawingVisual();
        using (var dc = dv.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, W, H));
            var wall = new Pen(new SolidColorBrush(Color.FromRgb(55, 65, 81)), 7);
            var thin = new Pen(new SolidColorBrush(Color.FromRgb(107, 114, 128)), 4);
            dc.DrawRectangle(null, wall, new Rect(30, 30, W - 60, H - 60));
            dc.DrawLine(thin, new Point(560, 30), new Point(560, 330)); dc.DrawLine(thin, new Point(560, 420), new Point(560, H - 30));
            dc.DrawLine(thin, new Point(30, 440), new Point(380, 440)); dc.DrawLine(thin, new Point(450, 440), new Point(560, 440));
            dc.DrawLine(thin, new Point(900, 30), new Point(900, 250)); dc.DrawLine(thin, new Point(900, 340), new Point(900, 560));
            dc.DrawLine(thin, new Point(560, 560), new Point(W - 30, 560));
            void Lbl(string t, double x, double y) => dc.DrawText(new FormattedText(t, System.Globalization.CultureInfo.GetCultureInfo("de-DE"), FlowDirection.LeftToRight,
                new Typeface("Segoe UI"), 22, new SolidColorBrush(Color.FromRgb(156, 163, 175)), 1.0), new Point(x, y));
            Lbl("Büro", 1100, 60); Lbl("Küche", 640, 60); Lbl("Wohnzimmer", 150, 60); Lbl("Flur", 640, 590); Lbl("Schlafen", 150, 480); Lbl("Bad", 1060, 600);
        }
        var rtb = new RenderTargetBitmap(W, H, 96, 96, PixelFormats.Pbgra32); rtb.Render(dv);
        var enc = new PngBitmapEncoder(); enc.Frames.Add(BitmapFrame.Create(rtb));
        using (var fs = File.Create(path)) enc.Save(fs);
        _plan?.LoadDemoFloor(path);
    }

    // ================= Mini-Widget =================
    WidgetWindow? _widget;

    void Widget_Click(object sender, RoutedEventArgs e)
    {
        if (_widget != null) { _widget.Close(); return; }
        OpenWidget();
    }

    void OpenWidget()
    {
        _widget = new WidgetWindow
        {
            OpenMain = () => { Show(); if (WindowState == WindowState.Minimized) WindowState = WindowState.Maximized; Activate(); },
        };
        _widget.Closed2 = () => { _widget = null; AppSettingsStore.Current.WidgetOpen = false; AppSettingsStore.Save(); UpdateWidgetButton(); };
        AppSettingsStore.Current.WidgetOpen = true; AppSettingsStore.Save();
        _widget.Show();
        UpdateWidget(); UpdateWidgetButton();
    }

    void UpdateWidgetButton() { WidgetButton.Content = _widget != null ? "🖼  Widget · angezeigt" : "🖼  Widget · aus"; }

    void UpdateWidget()
    {
        _widget?.UpdateData(_netAll.Count(d => d.IsOnline), _netAll.Count(d => !d.IsOnline), _wan,
            _netAll.Where(d => !d.IsOnline && d.IsImportant).Select(d => d.DisplayName).ToList(), DateTime.Now);
    }

    // ================= Hilfe =================
    void Help_Click(object sender, RoutedEventArgs e) => ShowHelp();

    HelpView? _help;
    string _tabBeforeHelp = "";

    /// <summary>Hilfe in der App anzeigen, passend zum aktuellen Bereich (F1 / Hilfe-Button).</summary>
    void ShowHelp(string anchor = "")
    {
        if (MainView.Visibility != Visibility.Visible) { ShowHelpInBrowser(anchor); return; }
        EnsureHelp();
        var cur = (Tabs.SelectedItem as TabItem)?.Name ?? "";
        if (anchor.Length == 0)
            anchor = cur switch
            {
                "MapTab" => "karte", "PlanTab" => "raumplan", "NetTab" => "geraete", "ZigTab" => "smart", "InetTab" => "internet",
                "HistTab" => "verlauf", "AnalysisTab" => "analyse", "DriveTab" => "laufwerke", _ => ""
            };
        if (cur != "HelpTab") _tabBeforeHelp = cur;
        Tabs.SelectedItem = HelpTab;
        if (anchor.Length > 0) _help.Goto(anchor);
    }

    /// <summary>Hilfe-Seite aus der Exe in den Temp-Ordner schreiben und im Standardbrowser öffnen.</summary>
    void ShowHelpInBrowser(string anchor = "")
    {
        try
        {
            using var s = typeof(MainWindow).Assembly.GetManifestResourceStream("Hilfe.html");
            if (s == null) { MessageBox.Show(this, "Die Hilfedatei ist in dieser Version nicht enthalten."); return; }
            var dir = Path.Combine(Path.GetTempPath(), "FritzNetMonitor"); Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, "Hilfe.html");
            using (var f = File.Create(file)) s.CopyTo(f);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file + (anchor.Length > 0 ? "#" + anchor : "")) { UseShellExecute = true });
        }
        catch (Exception ex) { MessageBox.Show(this, "Hilfe konnte nicht geöffnet werden: " + ex.Message); }
    }

    // ================= Mehrere FRITZ!Boxen =================
    /// <summary>Anzeigename der Box: eigener Name, sonst Modell aus dem Mesh, sonst Profilname bzw. "FRITZ!Box".</summary>
    string BoxDisplayName()
    {
        var own = AppSettingsStore.Current.BoxName.Trim();
        if (own.Length > 0) return own;
        var mm = _meshJson == null ? null : System.Text.RegularExpressions.Regex.Match(_meshJson, "\"device_model\"\\s*:\\s*\"(FRITZ!Box[^\"]*)\"");
        if (mm is { Success: true }) return mm.Groups[1].Value;
        return AppEnv.Profile.Length > 0 ? AppEnv.Profile : "FRITZ!Box";
    }

    void UpdateBoxButton()
    {
        var n = BoxDisplayName();
        BoxButton.Content = new TextBlock { Text = "📡  " + n + " ▾", TextTrimming = TextTrimming.CharacterEllipsis };
        BoxButton.ToolTip = n + (_host != null && _host.Length > 0 ? " (" + _host + ")" : "") + " – Box wechseln oder umbenennen";
    }

    void Box_Click(object sender, RoutedEventArgs e)
    {
        var m = new ContextMenu { PlacementTarget = BoxButton, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        string cur = AppEnv.Profile.Length == 0 ? "Standard" : AppEnv.Profile;
        m.Items.Add(new MenuItem { Header = "Aktuell: " + BoxDisplayName() + " (" + _host + ")", IsEnabled = false });
        var ren = new MenuItem { Header = "Box umbenennen …" };
        ren.Click += (_, _) =>
        {
            var nn = Prompt.Ask(this, "Box umbenennen", "Anzeigename dieser FRITZ!Box (leer = automatisch):", AppSettingsStore.Current.BoxName);
            if (nn == null) return;
            AppSettingsStore.Current.BoxName = nn.Trim(); AppSettingsStore.Save(); UpdateBoxButton();
        };
        m.Items.Add(ren);
        var ov = new MenuItem { Header = "Alle Boxen im Überblick …" };
        ov.Click += (_, _) => BoxOverview.Show(this);
        m.Items.Add(ov);
        m.Items.Add(new Separator());
        if (AppEnv.Profile.Length > 0)
        { var mi = new MenuItem { Header = "Standard-Box öffnen" }; mi.Click += (_, _) => Profiles.Open(""); m.Items.Add(mi); }
        foreach (var p in Profiles.Load().Where(x => !x.Equals(AppEnv.Profile, StringComparison.OrdinalIgnoreCase)))
        { var name = p; var mi = new MenuItem { Header = name + " öffnen" }; mi.Click += (_, _) => Profiles.Open(name); m.Items.Add(mi); }
        m.Items.Add(new Separator());
        var add = new MenuItem { Header = "Weitere FRITZ!Box hinzufügen …" };
        add.Click += (_, _) =>
        {
            var name = Prompt.Ask(this, "Weitere FRITZ!Box", "Name für die neue Box (z. B. Büro oder Ferienhaus):", "");
            if (string.IsNullOrWhiteSpace(name)) return;
            name = new string(name.Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_').ToArray()).Trim();
            if (name.Length == 0) return;
            Profiles.Add(name); Profiles.Open(name);
        };
        m.Items.Add(add);
        if (AppEnv.Profile.Length > 0)
        {
            var rm = new MenuItem { Header = "Dieses Profil aus der Liste entfernen" };
            rm.Click += (_, _) =>
            {
                if (!Confirm($"Profil „{AppEnv.Profile}“ aus der Liste entfernen?\n\nDie gespeicherten Daten bleiben auf dem PC erhalten und können im Ordner %AppData%\\FritzNetMonitor\\profiles gelöscht werden.")) return;
                Profiles.Remove(AppEnv.Profile);
            };
            m.Items.Add(rm);
        }
        m.IsOpen = true;
    }

    // ================= Provider-Bericht =================
    void ProviderReport_Click()
    {
        var prev = DateTime.Now.AddMonths(-1);
        var a = MessageBox.Show(this, $"Provider-Bericht für {prev:MMMM yyyy} (Vormonat) erstellen?\n\nJa = Vormonat, Nein = laufender Monat ({DateTime.Now:MMMM yyyy}).", "Provider-Bericht", MessageBoxButton.YesNoCancel, MessageBoxImage.Question);
        if (a == MessageBoxResult.Cancel) return;
        var d = a == MessageBoxResult.Yes ? prev : DateTime.Now;
        try
        {
            var file = ProviderReport.Save(d.Year, d.Month, _host);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(file) { UseShellExecute = true });
            _ = OfferPdfAsync(file);
        }
        catch (Exception ex) { MessageBox.Show(this, "Der Bericht konnte nicht erstellt werden: " + ex.Message); }
    }

    /// <summary>Zum Monatswechsel den Bericht des Vormonats automatisch speichern.</summary>
    void AutoProviderReportIfDue()
    {
        var s = AppSettingsStore.Current;
        if (_demo || !s.AutoProviderReport) return;
        var prev = DateTime.Now.AddMonths(-1); var key = prev.ToString("yyyy-MM");
        if (s.LastProviderReport.Length == 0) { s.LastProviderReport = key; AppSettingsStore.Save(); return; }   // erster Start: ab dem nächsten Monatswechsel
        if (string.CompareOrdinal(s.LastProviderReport, key) >= 0) return;
        try
        {
            var file = ProviderReport.Save(prev.Year, prev.Month, _host);
            s.LastProviderReport = key; AppSettingsStore.Save();
            Tray.Notify("Provider-Bericht gespeichert", $"{prev:MMMM yyyy}: {file}");
        }
        catch (Exception ex) { AppEnv.Log("Provider-Bericht: " + ex.Message); }
    }

    // ================= Wochenbericht =================
    void AutoReportIfDue()
    {
        var s = AppSettingsStore.Current;
        if (_demo || !s.AutoReport) return;
        if (s.LastReport == default) { s.LastReport = DateTime.Now; AppSettingsStore.Save(); return; }   // erster Start: Zeitraum beginnt jetzt
        if (DateTime.Now - s.LastReport < TimeSpan.FromDays(7)) return;
        try
        {
            var dir = s.ReportDir.Length > 0 ? s.ReportDir : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "FritzNetMonitor-Berichte");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, $"Netzwerkbericht_{(AppEnv.Profile.Length > 0 ? AppEnv.Profile + "_" : "")}{DateTime.Now:yyyyMMdd}.html");
            WriteHtml(file);
            s.LastReport = DateTime.Now; AppSettingsStore.Save();
            Tray.Notify("Wochenbericht gespeichert", file);
        }
        catch (Exception ex) { AppEnv.Log("Wochenbericht: " + ex.Message); }
    }

    // ================= Einstellungen =================
    void Settings_Click(object sender, RoutedEventArgs e) =>
        SettingsDialog.Show(this, () => { }, () => { MetaStore.MarkAllKnown(); ReapplyMeta(); }, () => { History.Clear(); RenderHistory(); }, () => Dispatcher.BeginInvoke(new Action(CheckUpdateNow)), () => Dispatcher.BeginInvoke(new Action(async () => { var r = FirstRunWizard.Run(this); if (r != null) { HostBox.Text = r.Host; UserBox.Text = r.User; PwBox.Password = r.Password; RememberBox.IsChecked = r.Remember; await ConnectAsync(false); } })), ProviderReport_Click, new SettingsExtras { Backup = () => Backup.ExportInteractive(this), Restore = () => Dispatcher.BeginInvoke(new Action(() => Backup.RestoreInteractive(this))), Boxes = () => Dispatcher.BeginInvoke(new Action(() => BoxOverview.Show(this))) });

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
