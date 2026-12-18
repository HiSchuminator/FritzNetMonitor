using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

using System.Windows.Threading;

namespace FritzNetMonitor;

/// <summary>Netzüberwachung in der App: Gerätewächter, Verbindungsqualität (jede Minute) und Wochenbericht. Die Logik steckt in Watch.cs (gleich im NAS-Dienst).</summary>
public partial class MainWindow
{
    WatchLog? _wlog; DeviceWatch? _dwatch; NetQuality? _nq; DispatcherTimer? _wtimer; bool _probing;
    string WeeklyFile => System.IO.Path.Combine(AppEnv.Dir, "watch-weekly.txt");

    void InitWatch()
    {
        if (AppEnv.Demo)
        {
            var dd = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fnm-demo-watch"); try { if (Directory.Exists(dd)) Directory.Delete(dd, true); Directory.CreateDirectory(dd); } catch { }
            _wlog = new WatchLog(dd); _dwatch = new DeviceWatch(dd); _nq = new NetQuality(dd, "fritz.box"); var r = new Random(7); var t0 = DateTime.Now.AddHours(-24);
            for (int i = 0; i < 24 * 12; i++) { bool out_ = i is >= 150 and <= 154; double? ms = out_ ? null : 11 + r.NextDouble() * 9 + (i is > 200 and < 210 ? 60 : 0); _nq.Add(new NetQuality.Sample(t0.AddMinutes(i * 5), 1, ms, ms)); }
            return;
        }
        try
        {
            _wlog = new WatchLog(AppEnv.Dir); _dwatch = new DeviceWatch(AppEnv.Dir); _nq = new NetQuality(AppEnv.Dir, _host);
            _wtimer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(60) }; _wtimer.Tick += async (_, _) => await WatchTickAsync(); _wtimer.Start();
        }
        catch (Exception ex) { AppEnv.Log("Überwachung: " + ex.Message); }
    }

    void Publish(IEnumerable<WatchEvent> evs)
    {
        var list = evs.ToList(); if (list.Count == 0) return;
        _wlog?.Add(list);
        foreach (var e in list)
        {
            EventLog.Add(e.Kind == "Verbindung" ? "Internet" : e.Kind == "Anwesenheit" ? "Smart Home" : e.Kind, e.Title + ": " + e.Text, e.Warn);
            if (e.Warn) Tray.Notify(e.Title, e.Text, true, e.Title.StartsWith("Neues Gerät") || e.Title.StartsWith("Gerät") ? "NetTab" : "AnalysisTab");
        }
    }

    /// <summary>Nach jeder Abfrage der Geräteliste: Gerätewächter.</summary>
    void WatchDevices()
    {
        if (_dwatch == null || _netAll.Count == 0) return;
        try { Publish(_dwatch.Update(_netAll, DateTime.Now)); } catch (Exception ex) { AppEnv.Log("Gerätewächter: " + ex.Message); }
    }

    async Task WatchTickAsync()
    {
        if (_nq == null || _probing) return; _probing = true; _nq.Gateway = string.IsNullOrWhiteSpace(_host) ? "fritz.box" : _host;
        try
        {
            Publish(await _nq.ProbeAsync(DateTime.Now));
            var last = DateTime.MinValue; try { if (File.Exists(WeeklyFile)) DateTime.TryParse(File.ReadAllText(WeeklyFile).Trim(), null, System.Globalization.DateTimeStyles.RoundtripKind, out last); } catch { }
            if (WeeklyReport.Due(DateTime.Now, last) && (_nq.Samples.Count > 0))
            {
                SendWeekly(); File.WriteAllText(WeeklyFile, DateTime.Now.ToString("o"));
            }
        }
        catch (Exception ex) { AppEnv.Log("Verbindungsqualität: " + ex.Message); }
        finally { _probing = false; }
    }

    /// <summary>Messdaten der Überwachung als Text für die lokale KI, damit Fragen zur Vergangenheit („gestern Abend“) beantwortet werden können. Nur Zahlen und Ereignistexte, keine Zugangsdaten.</summary>
    string WatchFacts()
    {
        if (_nq == null) return "";
        var now = DateTime.Now; var sb = new System.Text.StringBuilder("\nVerlauf der Überwachung (Messung jede Minute, solange die App lief):\n");
        foreach (var (name, h) in new[] { ("letzte 24 Stunden", 24), ("letzte 7 Tage", 168) })
        {
            var s = _nq.Summarize(now.AddHours(-h), now);
            if (s.N >= 5) sb.AppendLine($"- {name}: {s.Outages} Internet-Aussetzer ({DeviceWatch.Fmt(s.OutageTime)}), Antwortzeit Ø {s.AvgMs:0} ms, 95 % unter {s.P95Ms:0} ms, Verlust Internet {s.LossNetPct:0.0} %, Verlust zur FRITZ!Box {s.LossGwPct:0.0} %");
        }
        var hours = _nq.Series(now.AddHours(-24), now, 24).Where(x => x.Ms != null).OrderByDescending(x => x.Ms).Take(3).Select(x => $"{x.T:HH}:00 Uhr {x.Ms:0} ms").ToList();
        if (hours.Count > 0) sb.AppendLine("- langsamste Stunden der letzten 24 h: " + string.Join(", ", hours));
        var ev = (_wlog?.All ?? new List<WatchEvent>()).Where(e => e.T >= now.AddDays(-7)).OrderByDescending(e => e.T).Take(12).ToList();
        foreach (var e in ev) sb.AppendLine($"- {e.T:dd.MM. HH:mm} {e.Title}: {e.Text}");
        return sb.ToString();
    }

    string WeeklyText() => WeeklyReport.Build(DateTime.Now, _wlog ?? new WatchLog(AppEnv.Dir), _nq, _dwatch);

    void SendWeekly()
    {
        var txt = WeeklyText(); AppEnv.Log("Wochenbericht erstellt");
        EventLog.Add("Internet", "Wochenbericht erstellt", false, txt);
        PhoneAlert.Send("FritzNetMonitor Wochenbericht", txt.Length > 900 ? txt[..900] + " …" : txt, false);
    }

    /// <summary>Karte in der Analyse: Verbindungsqualität der letzten 24 Stunden, Gerätewächter und Wochenbericht.</summary>
    void AddWatchCard()
    {
        if (_nq == null) return;
        var p = new StackPanel();
        p.Children.Add(new TextBlock { Text = "Verbindungsqualität und Wochenbericht", FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 2) });
        p.Children.Add(new TextBlock { Text = "Die App misst jede Minute die Antwortzeit zur FRITZ!Box und zum Internet (solange sie läuft) und merkt sich, welche Geräte sonst immer online sind.", Foreground = (Brush)FindResource("Muted"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
        var now = DateTime.Now; var s = _nq.Summarize(now.AddHours(-24), now);
        if (s.N < 5) p.Children.Add(new TextBlock { Text = "Noch zu wenige Messwerte – die Messung läuft ab jetzt jede Minute.", TextWrapping = TextWrapping.Wrap });
        else
        {
            var col = s.Outages > 0 ? Ui.Red : s.LossNetPct > 2 ? Ui.Amber : Ui.Green;
            p.Children.Add(new TextBlock { Text = (s.Outages == 0 ? "Keine Aussetzer in 24 Stunden" : $"{s.Outages} Aussetzer, zusammen {DeviceWatch.Fmt(s.OutageTime)}") + $" · Antwortzeit Ø {s.AvgMs:0} ms (95 % unter {s.P95Ms:0} ms) · Verlust {s.LossNetPct:0.0} %", Foreground = col, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            var ser = _nq.Series(now.AddHours(-24), now, 48); double max = Math.Max(30, ser.Where(x => x.Ms != null).Select(x => x.Ms!.Value).DefaultIfEmpty(30).Max());
            var strip = new System.Windows.Controls.Primitives.UniformGrid { Rows = 1, Height = 46, Margin = new Thickness(0, 8, 0, 2) };
            foreach (var (t, ms, loss) in ser)
            {
                var cell = new Grid { Margin = new Thickness(1, 0, 1, 0), ToolTip = $"{t:HH:mm}: " + (ms == null ? "keine Antwort" : $"{ms:0} ms") + (loss > 0 ? $", Verlust {loss:0} %" : "") };
                var bar = new Border { VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = new CornerRadius(2), Height = ms == null ? 46 : Math.Max(3, 46 * Math.Min(1, ms.Value / max)), Background = ms == null ? Ui.Red : loss > 0 ? Ui.Amber : (ms > 80 ? Ui.Amber : Ui.Blue) };
                cell.Children.Add(bar); strip.Children.Add(cell);
            }
            p.Children.Add(strip);
            p.Children.Add(new TextBlock { Text = $"Je Balken 30 Minuten, Höhe = Antwortzeit (bis {max:0} ms), rot = keine Antwort. Die Ursache steht im Ereignisprotokoll („lokal“ oder „beim Anbieter“).", FontSize = 11.5, Foreground = (Brush)FindResource("Muted"), TextWrapping = TextWrapping.Wrap });
        }
        var ps = AppSettingsStore.Current;
        if (ps.PresenceKeys.Count > 0 && ps.PresenceState.Length > 0)
            p.Children.Add(new TextBlock { Text = ps.PresenceState == "home" ? "Anwesenheit: Jemand ist zu Hause." : $"Anwesenheit: Alle Anwesenheits-Geräte sind weg (seit {ps.PresenceSince:HH:mm} Uhr). Bei offenen Fenstern oder hoher Heizung gibt es eine Meldung.", Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap });
        else p.Children.Add(new TextBlock { Text = "Anwesenheit: Wähle unter Heizung → „Anwesenheits-Geräte wählen“ die Handys aus. Sind alle weg, warnt die App vor offenen Fenstern und hoher Heizung.", Foreground = (Brush)FindResource("Muted"), FontSize = 12, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap });
        var reg = _dwatch?.Devices.Values.Count(r => _dwatch.IsRegular(r, now)) ?? 0;
        p.Children.Add(new TextBlock { Text = $"Gerätewächter: {reg} Geräte sind sonst fast immer online und werden überwacht. Fehlt eines länger als 2 Stunden, melden wir es.", Margin = new Thickness(0, 8, 0, 6), TextWrapping = TextWrapping.Wrap });
        var report = new TextBlock { TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed, Margin = new Thickness(0, 6, 0, 0), FontFamily = new FontFamily("Consolas") };
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var show = new Button { Content = "Wochenbericht ansehen", Style = (Style)FindResource("Ghost"), Padding = new Thickness(12, 6, 12, 6) };
        show.Click += (_, _) => { report.Text = WeeklyText(); report.Visibility = report.Visibility == Visibility.Visible ? Visibility.Collapsed : Visibility.Visible; };
        var send = new Button { Content = "Jetzt aufs Handy senden", Style = (Style)FindResource("Ghost"), Padding = new Thickness(12, 6, 12, 6), Margin = new Thickness(8, 0, 0, 0), ToolTip = "Nur möglich, wenn unter Einstellungen die Handy-Benachrichtigung (ntfy) eingeschaltet ist" };
        send.Click += (_, _) => { if (!AppSettingsStore.Current.PhoneAlerts) { MessageBox.Show(this, "Die Handy-Benachrichtigung ist ausgeschaltet. Einschalten unter Einstellungen → Benachrichtigungen (ntfy).", "Wochenbericht", MessageBoxButton.OK, MessageBoxImage.Information); return; } SendWeekly(); };
        row.Children.Add(show); row.Children.Add(send); p.Children.Add(row); p.Children.Add(report);
        p.Children.Add(new TextBlock { Text = "Der Wochenbericht kommt automatisch montags ab 8 Uhr aufs Handy (wenn ntfy eingeschaltet ist).", FontSize = 11.5, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 6, 0, 0) });
        AnalysisPanel.Children.Add(PlainCard(p));
    }
}
