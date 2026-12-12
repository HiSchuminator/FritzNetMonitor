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
    }

    /// <summary>Nach Abruf: Namen/Räume/„Neu“ anwenden, Verlauf speichern, Änderungen melden, Anzeigen füllen.</summary>
    void FinishRefresh()
    {
        var fresh = MetaStore.Sync(_netAll, _zigAll);
        ApplyNetFilter();
        ZigGrid.Items.Refresh();
        History.Record(_netAll, _zigAll, _wan);
        _watcher.Check(_netAll, _zigAll, _wan, fresh);
        RenderInet();
        RenderHistory();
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
        InetPanel.Children.Add(new Border { Style = (Style)FindResource("CardBorder"), Padding = new Thickness(14), Child = grid });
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
        HistList.Children.Clear();
        var list = History.Compute(span, names);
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
        if (!MetaDialog.Show(this, title, original, ref alias, ref room, ref note, ref imp)) return;
        MetaStore.SetInfo(key, alias, room, note, imp);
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
            info.Actions.Add(("🔍 Identifizieren", async () =>
            {
                DetailStatus.Text = "Prüfe …";
                await DeviceId.ProbeAsync(d);
                ShowDetail(_detail!.Kind == "map" && _mapRoot != null && FindNode(_mapRoot, _detail.Key) is MapNode mn ? DetailBuilder.FromMap(mn, _shareAll) : DetailBuilder.FromNet(d, _shareAll));
            }));
            if (d.Mac.Length > 0)
                info.Actions.Add(("⏻ Aufwecken (WoL)", () => Safe(async () =>
                {
                    if (!Confirm($"Wake-on-LAN-Signal an „{d.DisplayName}“ senden?\n\nDas Gerät muss Wake-on-LAN unterstützen und aktiviert haben.")) return;
                    await DeviceId.WakeAsync(d.Mac);
                    MessageBox.Show(this, "Signal gesendet.", "Wake-on-LAN");
                })));
            if (d.Ip.Length > 0 && !d.IsGuest)
            {
                bool denied = d.WanAccess.Equals("denied", StringComparison.OrdinalIgnoreCase);
                info.Actions.Add((denied ? "🌐 Internet erlauben" : "⛔ Internet sperren", () => Safe(async () =>
                {
                    if (!NeedClient()) return;
                    if (!Confirm(denied ? $"Internetzugang für „{d.DisplayName}“ ({d.Ip}) wieder erlauben?"
                                        : $"Internetzugang für „{d.DisplayName}“ ({d.Ip}) sperren?\n\nDas Gerät bleibt im Heimnetz, kommt aber nicht mehr ins Internet. Rückgängig über dieselbe Schaltfläche.")) return;
                    await _client!.SetWanAccessAsync(d.Ip, denied);
                    d.WanAccess = denied ? "granted" : "denied";
                    RefreshDetail();
                })));
            }
        }
        else if (info.Smart is SmartDevice s)
        {
            info.Actions.Add(("✎ Bearbeiten", () => { EditMeta(s.Key, s.DisplayName, s.Name); return Task.CompletedTask; }));
            if (s.IsNew) info.Actions.Add(("✓ Als bekannt markieren", () => { MetaStore.MarkKnown(s.Key); ReapplyMeta(); return Task.CompletedTask; }));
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
                info.Actions.Add(("🌡 Temperatur setzen …", () => Safe(async () =>
                {
                    if (!NeedClient()) return;
                    var txt = Prompt.Ask(this, "Soll-Temperatur", "Soll-Temperatur in °C (8 – 28):", s.TSoll?.ToString("0.0") ?? "20");
                    if (txt == null) return;
                    if (!double.TryParse(txt.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var t) || t < 8 || t > 28)
                    { MessageBox.Show(this, "Bitte einen Wert zwischen 8 und 28 °C eingeben."); return; }
                    if (!Confirm($"Soll-Temperatur von „{s.DisplayName}“ auf {t:0.0} °C setzen?")) return;
                    await _client!.SetThermostatAsync(s.Ain, t);
                    await Task.Delay(1500);
                    await RefreshAsync();
                })));
            }
        }
    }

    // ================= Einstellungen =================
    void Settings_Click(object sender, RoutedEventArgs e) =>
        SettingsDialog.Show(this, () => { }, () => { MetaStore.MarkAllKnown(); ReapplyMeta(); }, () => { History.Clear(); RenderHistory(); });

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
