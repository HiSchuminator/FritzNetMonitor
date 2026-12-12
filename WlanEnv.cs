using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FritzNetMonitor;

public class WlanBand
{
    public string Id = "", Label = "";
    public int OwnChannel;                      // Kanal der eigenen FRITZ!Box (0 = unbekannt)
    public string Width = "";                   // Kanalbreite in MHz, falls bekannt
    public List<(int ch, int rssi)> Env = new();   // fremde Netzwerke: Kanal und Signalstärke 0–5
    public Dictionary<int, double> Scores = new();
    public int Best;                            // günstigster Kanal
}

/// <summary>Funkumgebung der FRITZ!Box (Nachbarnetze je Kanal) und Kanalempfehlung. SSIDs und MAC-Adressen der Nachbarn werden nicht übernommen.</summary>
public class WlanEnv
{
    public DateTime? ScanTime;
    public string SelectMode = "";
    public bool BandSteering;
    public List<WlanBand> Bands = new();
    public List<(int sev, string text)> Advice = new();

    static bool B(JsonElement e) => e.ValueKind == JsonValueKind.True || (e.ValueKind == JsonValueKind.String && e.GetString() == "True");
    static int I(JsonElement e) => e.ValueKind == JsonValueKind.Number ? e.GetInt32() : int.TryParse(e.GetString(), out var v) ? v : 0;

    public static WlanEnv Parse(string json)
    {
        var env = new WlanEnv();
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("data", out var d)) return env;
        if (d.TryGetProperty("channelSelectMode", out var m) && m.ValueKind == JsonValueKind.String) env.SelectMode = m.GetString() ?? "";
        if (d.TryGetProperty("bandSteering", out var bs) && bs.TryGetProperty("on", out var on)) env.BandSteering = B(on);
        if (d.TryGetProperty("lastScantime", out var ls) && long.TryParse(ls.ValueKind == JsonValueKind.Number ? ls.GetInt64().ToString() : ls.ValueKind == JsonValueKind.String ? ls.GetString() : null, out var t) && t > 0)
            env.ScanTime = DateTimeOffset.FromUnixTimeSeconds(t).LocalDateTime;
        var bands = new Dictionary<string, WlanBand>
        {
            ["24ghz"] = new() { Id = "24ghz", Label = "2,4 GHz" }, ["5ghz"] = new() { Id = "5ghz", Label = "5 GHz" }, ["6ghz"] = new() { Id = "6ghz", Label = "6 GHz" }
        };
        foreach (var kv in bands)
            if (d.TryGetProperty(kv.Key, out var bd) && bd.ValueKind == JsonValueKind.Object && bd.TryGetProperty("channels", out var chs) && chs.ValueKind == JsonValueKind.Array)
                foreach (var c in chs.EnumerateArray())
                    if (c.TryGetProperty("active", out var act) && B(act) && c.TryGetProperty("channelwidth", out var cw))
                    { kv.Value.Width = cw.ValueKind == JsonValueKind.Number ? cw.GetInt32().ToString() : cw.ValueKind == JsonValueKind.String ? cw.GetString() ?? "" : ""; break; }
        if (d.TryGetProperty("scanlist", out var sl) && sl.ValueKind == JsonValueKind.Array)
            foreach (var e in sl.EnumerateArray())
            {
                var id = e.TryGetProperty("bandId", out var b) ? b.GetString() ?? "" : "";
                if (!bands.TryGetValue(id, out var band)) continue;
                int ch = e.TryGetProperty("channel", out var c) ? I(c) : 0, rs = e.TryGetProperty("nrssi", out var r) ? I(r) : 0;
                bool envNet = e.TryGetProperty("isEnvNet", out var ie) && B(ie);
                if (envNet) band.Env.Add((ch, rs)); else if (band.OwnChannel == 0) band.OwnChannel = ch;
            }
        env.Bands = bands.Values.Where(b => b.OwnChannel > 0 || b.Env.Count > 0).ToList();
        env.Analyze();
        return env;
    }

    /// <summary>Belegung eines Kanals: Summe der Nachbarnetze, gewichtet nach Signalstärke und Überlappung.</summary>
    static double Score(WlanBand b, int ch)
    {
        double s = 0;
        foreach (var (c, rssi) in b.Env)
        {
            int dist = Math.Abs(c - ch);
            double w = b.Id == "24ghz" ? (dist <= 4 ? (5 - dist) / 5.0 : 0) : (dist == 0 ? 1.0 : dist <= 4 ? 0.3 : 0);
            s += w * (rssi + 1);
        }
        return s;
    }

    void Analyze()
    {
        if (ScanTime is DateTime st && DateTime.Now - st > TimeSpan.FromDays(3))
            Advice.Add((1, $"Die Funkumgebungsmessung der FRITZ!Box ist vom {st:dd.MM.yyyy}. Für aktuelle Werte in der FRITZ!Box unter WLAN → Funkkanal die Messung neu starten (das WLAN ist dabei kurz unterbrochen)."));
        foreach (var b in Bands)
        {
            int[] cand = b.Id == "24ghz" ? new[] { 1, 6, 11 } : b.Id == "5ghz" ? new[] { 36, 40, 44, 48, 52, 56, 60, 64, 100, 104, 108, 112, 116, 120, 124, 128, 132, 136, 140 } : Array.Empty<int>();
            if (b.Id == "6ghz") { b.Best = b.OwnChannel; continue; }
            var all = b.Id == "24ghz" ? Enumerable.Range(1, 13).ToList() : cand.Concat(b.Env.Select(e => e.ch)).Concat(b.OwnChannel > 0 ? new[] { b.OwnChannel } : Array.Empty<int>()).Distinct().OrderBy(x => x).ToList();
            foreach (var c in all) b.Scores[c] = Score(b, c);
            b.Best = cand.OrderBy(c => b.Scores.TryGetValue(c, out var sc) ? sc : Score(b, c)).ThenBy(c => Math.Abs(c - b.OwnChannel)).First();
            double cur = b.OwnChannel > 0 ? Score(b, b.OwnChannel) : 0, best = Score(b, b.Best);
            int onSame = b.Env.Count(e => e.ch == b.OwnChannel);
            string name = b.Label;
            if (b.OwnChannel == 0) continue;
            if (b.Env.Count == 0) { Advice.Add((0, $"{name}: Keine fremden Netzwerke in der Umgebung gemessen – Kanal {b.OwnChannel} ist ungestört.")); continue; }
            if (b.Best != b.OwnChannel && best + 2 <= cur * 0.7)
            {
                string how = SelectMode == "auto" ? "Die FRITZ!Box steht auf Kanal-Automatik und wählt selbst; ein fester Kanal lohnt sich nur bei dauerhaft schlechtem WLAN." : "In der FRITZ!Box unter WLAN → Funkkanal den Kanal fest einstellen.";
                string dfs = b.Id == "5ghz" && b.Best is >= 52 and <= 144 ? " Kanäle 52–144 nutzen DFS (Radarerkennung) und können kurz aussetzen." : "";
                Advice.Add((1, $"{name}: Kanal {b.OwnChannel} ist belegt ({onSame} Nachbarnetz(e) darauf, Belegungswert {cur:0.#}). Kanal {b.Best} ist deutlich freier ({best:0.#}). {how}{dfs}"));
            }
            else Advice.Add((0, $"{name}: Kanal {b.OwnChannel} ist eine gute Wahl (Belegungswert {cur:0.#}; {b.Env.Count} Nachbarnetze gemessen{(b.Best != b.OwnChannel ? $", Kanal {b.Best} wäre kaum besser" : "")})."));
        }
        if (Bands.Any(b => b.Id == "24ghz" && b.Width == "40") && Bands.First(b => b.Id == "24ghz").Env.Count >= 8)
            Advice.Add((1, "2,4 GHz: Die Kanalbreite beträgt 40 MHz bei vielen Nachbarnetzen. Eine Breite von 20 MHz ist dort oft stabiler (FRITZ!Box: WLAN → Funkkanal → Kanaleinstellungen)."));
    }

    /// <summary>Beispieldaten für den Demo-Modus.</summary>
    public static WlanEnv Demo()
    {
        var env = new WlanEnv { SelectMode = "auto", ScanTime = DateTime.Now.AddHours(-3), BandSteering = true };
        var b24 = new WlanBand { Id = "24ghz", Label = "2,4 GHz", OwnChannel = 6, Width = "40" };
        foreach (var (c, r) in new[] { (6, 4), (6, 3), (6, 1), (6, 0), (5, 2), (1, 1), (1, 0), (11, 0) }) b24.Env.Add((c, r));
        var b5 = new WlanBand { Id = "5ghz", Label = "5 GHz", OwnChannel = 52, Width = "80" };
        foreach (var (c, r) in new[] { (52, 3), (52, 1), (44, 1) }) b5.Env.Add((c, r));
        env.Bands.Add(b24); env.Bands.Add(b5); env.Analyze();
        return env;
    }
}

public partial class MainWindow
{
    WlanEnv? _wlanEnv; DateTime _wlanEnvAt;

    async Task RefreshWlanEnvAsync()
    {
        if (_client == null || (_wlanEnv != null && DateTime.Now - _wlanEnvAt < TimeSpan.FromHours(1))) return;
        try
        {
            var j = await _client.GetDataLuaAsync("chan", "scan");   // gespeicherte Messung der FRITZ!Box lesen (startet keine neue Messung)
            if (j != null) { _wlanEnv = WlanEnv.Parse(j); _wlanEnvAt = DateTime.Now; }
        }
        catch (Exception ex) { AppEnv.Log("WLAN-Umgebung: " + ex.Message); }
    }

    void AddWlanCard()
    {
        var env = _wlanEnv; if (env == null || env.Bands.Count == 0) return;
        var p = new StackPanel();
        p.Children.Add(new TextBlock { Text = "WLAN-Funkumgebung", FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 2) });
        p.Children.Add(new TextBlock { Text = "Nachbarnetze je Kanal (nach der letzten Messung der FRITZ!Box" + (env.ScanTime is DateTime t ? " vom " + t.ToString("dd.MM.yyyy HH:mm") : "") + ") und Kanalempfehlung", Foreground = (Brush)FindResource("Muted"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 10) });
        foreach (var b in env.Bands.Where(x => x.Id != "6ghz" || x.OwnChannel > 0))
        {
            p.Children.Add(new TextBlock { Text = $"{b.Label} · Kanal {b.OwnChannel}" + (b.Width.Length > 0 ? $" · {b.Width} MHz" : "") + $" · {b.Env.Count} Nachbarnetz(e)", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 4) });
            if (b.Scores.Count == 0) continue;
            var chans = b.Scores.Keys.OrderBy(x => x).ToList();
            if (b.Id == "5ghz") chans = chans.Where(c => b.Env.Any(e => e.ch == c) || c == b.OwnChannel || c == b.Best).ToList();
            double max = Math.Max(1, chans.Max(c => b.Scores[c]));
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 6) };
            foreach (var c in chans)
            {
                var col = new StackPanel { Width = 34, Margin = new Thickness(0, 0, 4, 0) };
                var barHost = new Grid { Height = 56 };
                bool own = c == b.OwnChannel, best = c == b.Best && c != b.OwnChannel;
                var bar = new Border { Height = Math.Max(3, 50 * b.Scores[c] / max), VerticalAlignment = VerticalAlignment.Bottom, CornerRadius = new CornerRadius(3),
                    Background = own ? Br("#2563EB") : best ? Br("#16A34A") : Br("#9CA3AF"), ToolTip = $"Kanal {c}: Belegungswert {b.Scores[c]:0.#}" + (own ? " (aktuell)" : best ? " (empfohlen)" : "") };
                barHost.Children.Add(bar); col.Children.Add(barHost);
                col.Children.Add(new TextBlock { Text = c.ToString(), HorizontalAlignment = HorizontalAlignment.Center, FontSize = 11, FontWeight = own || best ? FontWeights.Bold : FontWeights.Normal, Foreground = (Brush)FindResource("Muted") });
                row.Children.Add(col);
            }
            p.Children.Add(new ScrollViewer { Content = row, HorizontalScrollBarVisibility = ScrollBarVisibility.Auto, VerticalScrollBarVisibility = ScrollBarVisibility.Disabled });
        }
        p.Children.Add(new TextBlock { Text = "■ blau = Ihr Kanal   ■ grün = empfohlen   ■ grau = übrige. Höhere Balken = stärker belegt.", FontSize = 11.5, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 0, 0, 8) });
        string[] icon = { "✔", "ℹ" }; string[] col2 = { "#15803D", "#2563EB" };
        foreach (var (sev, text) in env.Advice)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 5) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.Children.Add(new TextBlock { Text = icon[Math.Min(sev, 1)], Foreground = Br(col2[Math.Min(sev, 1)]), FontWeight = FontWeights.Bold });
            var tb = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap }; Grid.SetColumn(tb, 1); g.Children.Add(tb); p.Children.Add(g);
        }
        p.Children.Add(new TextBlock { Text = "Es werden nur Kanäle und Signalstärken der Nachbarnetze ausgewertet, keine Namen. Die Empfehlung ist eine Näherung; die FRITZ!Box wählt im Automatikbetrieb selbst.", FontSize = 11.5, Foreground = (Brush)FindResource("Muted"), TextWrapping = TextWrapping.Wrap });
        AnalysisPanel.Children.Add(PlainCard(p));
    }
}
