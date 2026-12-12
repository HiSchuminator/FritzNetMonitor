using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FritzNetMonitor;

public partial class MainWindow
{
    string _scanStatus = "";

    static double? LeadingNumber(string s)
    {
        var m = System.Text.RegularExpressions.Regex.Match(s ?? "", @"\d+");
        return m.Success ? double.Parse(m.Value) : null;
    }

    /// <summary>Mittleres WLAN-Signal des Geräts über die letzten Messungen (ca. 1 Stunde).</summary>
    static double? RecentSignal(string key)
    {
        var v = History.All.OrderByDescending(s => s.T).Take(12).Select(s => s.Sig != null && s.Sig.TryGetValue(key, out var x) ? (double?)x : null)
            .Where(x => x != null).Select(x => x!.Value).ToList();
        return v.Count >= 6 ? v.Average() : null;
    }

    void RenderAnalysis()
    {
        if (!IsLoaded) return;
        AnalysisPanel.Children.Clear();
        AddProblemCards();

        // ---------- WLAN ----------
        var wl = _netAll.Where(d => d.IsOnline && d.Signal != null).OrderBy(d => d.Signal).ToList();
        int g24 = wl.Count(d => d.Band.StartsWith("2")), g5 = wl.Count(d => d.Band.StartsWith("5")), weak = wl.Count(d => d.Signal < 40);
        AnalysisPanel.Children.Add(Card("WLAN-Auswertung",
            ("Geräte direkt an der FRITZ!Box", wl.Count.ToString()),
            ("auf 2,4 GHz / auf 5 GHz", $"{g24} / {g5}"),
            ("Schwaches Signal (unter 40 %)", weak == 0 ? "keine" : weak + (weak == 1 ? " Gerät" : " Geräte")),
            ("Hinweis", "Gemessen wird, wie stark die FRITZ!Box das Gerät empfängt. Geräte an Repeatern erscheinen hier nicht.")));
        if (wl.Count > 0)
        {
            var rows = wl.Select(d =>
            {
                var avg = RecentSignal(d.Key);
                string tip = d.Signal < 40 ? (avg is double a && a < 40 ? "dauerhaft schwach – Standort oder Repeater prüfen" : "schwach")
                    : d.Band.StartsWith("2") && d.Signal >= 60 ? "2,4 GHz trotz gutem Signal – 5 GHz wäre schneller, falls das Gerät es kann" : "in Ordnung";
                return new { Gerät = d.DisplayName, Raum = d.Room, Band = d.Band, Signal = d.SignalText, Datenrate = d.WlanSpeed, Bewertung = tip };
            }).ToList();
            AnalysisPanel.Children.Add(new Border { Style = (Style)FindResource("CardBorder"), Padding = new Thickness(14), Margin = new Thickness(0, 0, 0, 12),
                Child = new DataGrid { ItemsSource = rows, AutoGenerateColumns = true, IsReadOnly = true, MaxHeight = 300 } });
        }

        // ---------- Sicherheit ----------
        var online = _netAll.Where(d => d.IsOnline).ToList();
        string Names(IEnumerable<NetDevice> l) { var n = l.Select(d => d.DisplayName).ToList(); return n.Count == 0 ? "" : string.Join(", ", n.Take(8)) + (n.Count > 8 ? $" … (+{n.Count - 8})" : ""); }
        var guests = online.Where(d => d.IsGuest).ToList();
        var blocked = _netAll.Where(d => d.WanAccess.Equals("denied", StringComparison.OrdinalIgnoreCase)).ToList();
        var news = _netAll.Where(d => d.IsNew).Cast<object>().Count() + _zigAll.Count(s => s.IsNew);
        var upd = _netAll.Where(d => d.UpdateAvailable == "1").ToList();
        int rnd = online.Count(d => DeviceId.IsRandomMac(d.Mac));
        var risky = new List<string>();
        foreach (var d in _netAll)
            if (DeviceId.Cache.TryGetValue(d.Key, out var r))
            {
                var bad = r.OpenPorts.Where(p => p.StartsWith("23 ") || p.StartsWith("22 ") || p.StartsWith("3389 ")).Select(p => p.Split('·')[1].Trim()).ToList();
                if (bad.Count > 0) risky.Add($"{d.DisplayName} ({string.Join(", ", bad)})");
            }
        var scanned = _netAll.Count(d => DeviceId.Cache.ContainsKey(d.Key));
        AnalysisPanel.Children.Add(Card("Sicherheitsüberblick",
            ("Geräte online", online.Count.ToString()),
            ("Neue, nicht bestätigte Geräte", news == 0 ? "keine" : news.ToString()),
            ("Geräte im Gastnetz", guests.Count == 0 ? "keine" : Names(guests)),
            ("Internetzugang gesperrt", blocked.Count == 0 ? "keine Sperren" : Names(blocked)),
            ("Firmware-Update verfügbar", upd.Count == 0 ? "bei keinem Gerät gemeldet" : Names(upd)),
            ("Zufällige MAC-Adressen", rnd == 0 ? "" : $"{rnd} Geräte (Smartphones/neuere PCs – normal, aber schwer zuzuordnen)"),
            ("Dienste mit Fernzugriff offen", scanned == 0 ? "noch nicht geprüft" : risky.Count == 0 ? $"bei keinem der {scanned} geprüften Geräte" : string.Join("; ", risky)),
            ("Hinweis", "SSH, Telnet und Remotedesktop sind nur ein Risiko, wenn sie nicht gewollt sind. Prüfung nur im eigenen Netz.")));

        var scanBtn = new Button { Content = "🔍 Alle Online-Geräte prüfen", Padding = new Thickness(14, 6, 14, 6), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 6) };
        var status = new TextBlock { Text = _scanStatus, Foreground = (Brush)FindResource("Muted"), Margin = new Thickness(2, 0, 0, 12) };
        scanBtn.Click += async (_, _) =>
        {
            scanBtn.IsEnabled = false;
            var todo = _netAll.Where(d => d.IsOnline && d.Ip.Length > 0 && !d.IsGuest).ToList();
            int done = 0;
            using var gate = new SemaphoreSlim(4);
            await Task.WhenAll(todo.Select(async d =>
            {
                await gate.WaitAsync();
                try { await DeviceId.ProbeAsync(d); }
                catch { }
                finally { gate.Release(); status.Text = $"Prüfe … {++done} von {todo.Count}"; }
            }));
            _scanStatus = $"Zuletzt geprüft: {DateTime.Now:HH:mm} · {todo.Count} Geräte";
            RenderAnalysis();
        };
        AnalysisPanel.Children.Add(scanBtn);
        AnalysisPanel.Children.Add(status);
    }
}
