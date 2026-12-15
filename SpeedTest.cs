using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FritzNetMonitor;

public class SpeedResult
{
    public DateTime T { get; set; }
    public double Down { get; set; }      // Mbit/s
    public double Up { get; set; }
    public double PingMs { get; set; }
}

/// <summary>Geschwindigkeitstest gegen Cloudflare (speed.cloudflare.com), nur auf Knopfdruck. Ergebnisse in speed.jsonl.</summary>
public static class SpeedTest
{
    static string FilePath => Path.Combine(AppEnv.Dir, "speed.jsonl");
    static List<SpeedResult>? _all;
    public static List<SpeedResult> All => _all ??= Load();
    static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(40) };

    static List<SpeedResult> Load()
    {
        var l = new List<SpeedResult>();
        if (AppEnv.Demo) return l;
        try { if (File.Exists(FilePath)) foreach (var line in File.ReadLines(FilePath)) try { var r = JsonSerializer.Deserialize<SpeedResult>(line); if (r != null) l.Add(r); } catch { } } catch { }
        return l.Where(r => DateTime.Now - r.T < TimeSpan.FromDays(90)).ToList();
    }

    public static void Demo()
    {
        var l = All; l.Clear(); var rnd = new Random(5);
        for (int i = 9; i >= 0; i--) l.Add(new SpeedResult { T = DateTime.Now.AddHours(-i * 7), Down = 880 - rnd.Next(0, 160) - (i % 4 == 0 ? 220 : 0), Up = 46 + rnd.Next(-6, 3), PingMs = 11 + rnd.Next(0, 8) });
    }

    public static async Task<SpeedResult> RunAsync(Action<string> progress)
    {
        if (!AppEnv.InternetUp) throw new Exception("Kein Internet laut FRITZ!Box – der Geschwindigkeitstest braucht eine Internetverbindung.");
        var r = new SpeedResult { T = DateTime.Now };
        progress("Latenz …");
        var pings = new List<double>();
        for (int i = 0; i < 4; i++)
        {
            var sw = Stopwatch.StartNew();
            using var resp = await Http.GetAsync("https://speed.cloudflare.com/cdn-cgi/trace");
            await resp.Content.ReadAsStringAsync();
            pings.Add(sw.Elapsed.TotalMilliseconds);
        }
        pings.Sort(); r.PingMs = Math.Round(pings[pings.Count / 2], 0);

        progress("Download …");
        long bytes = 0; var swd = Stopwatch.StartNew();
        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(8)))
        {
            async Task Worker()
            {
                var buf = new byte[81920];
                while (!cts.IsCancellationRequested)
                {
                    try
                    {
                        using var resp = await Http.GetAsync("https://speed.cloudflare.com/__down?bytes=25000000", HttpCompletionOption.ResponseHeadersRead, cts.Token);
                        await using var s = await resp.Content.ReadAsStreamAsync(cts.Token);
                        int n; while ((n = await s.ReadAsync(buf, cts.Token)) > 0) Interlocked.Add(ref bytes, n);
                    }
                    catch (OperationCanceledException) { break; }
                }
            }
            await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => Worker()));
        }
        r.Down = Math.Round(bytes * 8 / 1e6 / Math.Max(0.5, swd.Elapsed.TotalSeconds), 1);

        progress("Upload …");
        long sent = 0; var swu = Stopwatch.StartNew();
        var payload = new byte[4_000_000]; new Random(1).NextBytes(payload);
        using (var cts = new CancellationTokenSource(TimeSpan.FromSeconds(6)))
        {
            async Task Worker()
            {
                while (!cts.IsCancellationRequested)
                {
                    try
                    {
                        using var resp = await Http.PostAsync("https://speed.cloudflare.com/__up", new ByteArrayContent(payload), cts.Token);
                        Interlocked.Add(ref sent, payload.Length);
                    }
                    catch (OperationCanceledException) { break; }
                }
            }
            await Task.WhenAll(Enumerable.Range(0, 3).Select(_ => Worker()));
        }
        r.Up = Math.Round(sent * 8 / 1e6 / Math.Max(0.5, swu.Elapsed.TotalSeconds), 1);

        All.Add(r);
        if (!AppEnv.Demo) { try { File.AppendAllText(FilePath, JsonSerializer.Serialize(r) + Environment.NewLine); } catch { } }
        return r;
    }
}

public partial class MainWindow
{
    bool _speedBusy; string _speedMsg = "";

    /// <summary>Karte „Geschwindigkeitstest“ im Bereich Internet &amp; Kabel.</summary>
    void AddSpeedCard()
    {
        var p = new StackPanel();
        p.Children.Add(new TextBlock { Text = "Geschwindigkeitstest", FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 4) });
        p.Children.Add(new TextBlock
        {
            Text = "Misst Latenz, Download und Upload dieses PCs über den Dienst speed.cloudflare.com (nur auf Knopfdruck, es werden Testdaten übertragen, keine persönlichen Angaben). Ergebnisse werden gespeichert und zeigen, ob das Internet zu den Kabelwerten passt.",
            Foreground = (Brush)FindResource("Muted"), TextWrapping = TextWrapping.Wrap, FontSize = 12, Margin = new Thickness(0, 0, 0, 8)
        });
        var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 8) };
        var btn = new Button { Content = _speedBusy ? "Test läuft …" : "▶ Test starten", IsEnabled = !_speedBusy, Padding = new Thickness(14, 7, 14, 7) };
        var msg = new TextBlock { Text = _speedMsg, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), Foreground = (Brush)FindResource("Muted") };
        btn.Click += async (_, _) =>
        {
            if (_demo) { MessageBox.Show(this, "Im Demo-Modus nicht verfügbar.", "Geschwindigkeitstest"); return; }
            _speedBusy = true; btn.IsEnabled = false; btn.Content = "Test läuft …";
            try
            {
                var r = await SpeedTest.RunAsync(m => Dispatcher.Invoke(() => msg.Text = m));
                _speedMsg = $"Ergebnis: ↓ {r.Down:0.#} Mbit/s   ↑ {r.Up:0.#} Mbit/s   Latenz {r.PingMs:0} ms";
            }
            catch (Exception ex) { _speedMsg = "Test fehlgeschlagen: " + ex.Message; }
            _speedBusy = false; RenderInet();
        };
        row.Children.Add(btn); row.Children.Add(msg); p.Children.Add(row);

        var res = SpeedTest.All.OrderByDescending(r => r.T).Take(5).ToList();
        if (res.Count == 0)
            p.Children.Add(new TextBlock { Text = "Noch keine Messung gespeichert. Starten Sie den Test – die letzten 5 Ergebnisse erscheinen dann hier.", Foreground = (Brush)FindResource("Muted"), FontSize = 12.5, Margin = new Thickness(0, 2, 0, 0) });
        if (res.Count > 0)
        {
            p.Children.Add(new TextBlock { Text = $"Letzte {res.Count} Messung{(res.Count == 1 ? "" : "en")}", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 4, 0, 4), ToolTip = "Die fünf neuesten Ergebnisse, neueste oben. Ältere Messungen bleiben gespeichert und gehen in den Verlauf ein." });
            double maxD = Math.Max(1, res.Max(r => r.Down));
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(140) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(90) });
            int i = 0;
            foreach (var r in res)
            {
                g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                void Put(UIElement e, int c) { Grid.SetRow(e, i); Grid.SetColumn(e, c); g.Children.Add(e); }
                Put(new TextBlock { Text = r.T.ToString("dd.MM. HH:mm"), Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 3, 0, 3) }, 0);
                var bar = new Border { Height = 12, CornerRadius = new CornerRadius(6), Background = Br("#2563EB"), HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
                var host = new Grid(); host.SizeChanged += (_, e) => bar.Width = Math.Max(4, e.NewSize.Width * r.Down / maxD); host.Children.Add(bar);
                Put(host, 1);
                Put(new TextBlock { Text = $"↓ {r.Down:0.#}", FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 3, 0, 3), ToolTip = "Download in Mbit/s: wie schnell Daten aus dem Internet zu diesem PC kommen. Der Balken vergleicht mit der besten der fünf Messungen." }, 2);
                Put(new TextBlock { Text = $"↑ {r.Up:0.#} · {r.PingMs:0} ms", Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(0, 3, 0, 3), ToolTip = "Upload in Mbit/s (Senden ins Internet) und Latenz in Millisekunden (Antwortzeit; unter 30 ms ist gut)." }, 3);
                i++;
            }
            p.Children.Add(g);
            if (_wan?.MaxDown is long md && md > 0)
            {
                double avg = res.Average(r => r.Down), booked = md / 1e6;
                p.Children.Add(new TextBlock { Text = $"Mittel der letzten Messungen: {avg:0} Mbit/s · Sync-Rate der Box: {booked:0} Mbit/s ({avg / booked * 100:0} %). Tests per WLAN sind meist langsamer als per LAN.", Foreground = (Brush)FindResource("Muted"), FontSize = 12, Margin = new Thickness(0, 8, 0, 0), TextWrapping = TextWrapping.Wrap });
            }
        }
        InetPanel.Children.Add(new Border { Style = (Style)FindResource("CardBorder"), Padding = new Thickness(16), Child = p, Margin = new Thickness(0, 12, 0, 12) });
    }
}
