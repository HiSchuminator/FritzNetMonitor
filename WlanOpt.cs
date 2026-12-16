using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FritzNetMonitor;

/// <summary>WLAN-Optimierung: konkrete Vorschläge aus Signalstärke, Frequenzband und Funkumgebung der verbundenen Geräte.
/// Reine Regelauswertung (Richtwerte); ändert nichts an der FRITZ!Box.</summary>
public static class WlanOpt
{
    public record Tip(int Sev, string Title, string Text, List<string> Devices, List<NetDevice>? Items = null);   // Sev 0 = ok, 1 = Hinweis, 2 = Handlungsbedarf

    public static List<Tip> Analyze(WlanEnv? env, IEnumerable<NetDevice> devices)
    {
        var res = new List<Tip>();
        var wl = devices.Where(d => d.IsOnline && !d.IsGuest && d.Signal != null && d.Ssid.Length > 0).ToList();
        if (wl.Count == 0) return res;
        string N(NetDevice d) => $"{d.DisplayName} ({d.Signal} %{(d.Band.Length > 0 ? ", " + d.Band : "")})";

        var weak = wl.Where(d => d.Signal < 40).OrderBy(d => d.Signal).ToList();
        if (weak.Count > 0)
            res.Add(new(2, $"{weak.Count} Gerät(e) mit schwachem Signal",
                "Unter 40 % Signal sind Abbrüche und niedrige Geschwindigkeit wahrscheinlich. Abhilfe: Gerät näher an die FRITZ!Box oder einen Repeater stellen, oder einen Mesh-Repeater/Powerline-Adapter mit WLAN dort platzieren, wo die schwachen Geräte stehen.",
                weak.Take(8).Select(N).ToList(), weak.Take(12).ToList()));
        var mid = wl.Where(d => d.Signal is >= 40 and < 55).ToList();
        if (mid.Count >= 3)
            res.Add(new(1, $"{mid.Count} Geräte mit mittlerem Signal (40–54 %)",
                "Das funktioniert meist, hat aber wenig Reserve. Prüfen Sie, ob ein Repeater in der Mitte zwischen FRITZ!Box und diesen Geräten sinnvoll wäre.",
                mid.Take(8).Select(N).ToList(), mid.Take(12).ToList()));

        var g24 = wl.Where(d => d.Band.StartsWith("2")).ToList(); var g5 = wl.Where(d => d.Band.StartsWith("5")).ToList();
        // Geräte, die auf 2,4 GHz hängen, obwohl 5 GHz im Haus verfügbar ist und das Signal dort schwach ist: nur Hinweis
        if (g24.Count >= 8 && g5.Count > 0)
            res.Add(new(1, $"{g24.Count} Geräte teilen sich 2,4 GHz",
                "Das 2,4-GHz-Band ist langsamer und anfälliger für Störungen (Nachbarnetze, Mikrowelle, Bluetooth). Geräte, die 5 GHz können und nahe an der Box stehen, sollten dorthin wechseln – meist hilft die Bandsteuerung (siehe unten) oder getrennte Netznamen für 2,4 und 5 GHz.", new()));
        if (env is { BandSteering: false } && env.Bands.Any(b => b.Id == "24ghz") && env.Bands.Any(b => b.Id == "5ghz") && g24.Count > g5.Count)
            res.Add(new(1, "Bandsteuerung ist aus",
                $"Die FRITZ!Box leitet Geräte nicht selbst auf das schnellere 5-GHz-Band, und {g24.Count} von {wl.Count} Geräten nutzen 2,4 GHz. In der FRITZ!Box unter WLAN → Funkkanal bzw. Kanaleinstellungen die Bandsteuerung prüfen (nur sinnvoll bei gleichem Netznamen für beide Bänder).", new()));

        // Funkumgebung: 2,4 GHz stark belegt
        var b24 = env?.Bands.FirstOrDefault(b => b.Id == "24ghz");
        if (b24 != null && b24.OwnChannel > 0 && b24.Env.Count(e => Math.Abs(e.ch - b24.OwnChannel) <= 2) >= 5 && g24.Count > 0)
            res.Add(new(1, "2,4 GHz ist in Ihrer Umgebung stark belegt",
                $"Auf und neben Kanal {b24.OwnChannel} funken {b24.Env.Count(e => Math.Abs(e.ch - b24.OwnChannel) <= 2)} Nachbarnetze. Stellen Sie möglichst viele Geräte auf 5 GHz um; Kanalempfehlung siehe Karte „WLAN-Funkumgebung“.", new()));

        // Konkrete Kanalempfehlung aus der Funkumgebungsmessung der FRITZ!Box (Idee 5)
        if (env != null)
            foreach (var a in env.Advice.Where(a => a.sev >= 1 && a.text.Contains("deutlich freier")))
                res.Add(new(1, "Besserer WLAN-Kanal verfügbar", a.text, new()));

        // Schwache Geräte hinter einem gemeinsamen Repeater/Uplink sind ein Hinweis auf dessen Standort – hier nur direkte Geräte betrachtet
        if (res.Count == 0)
            res.Add(new(0, "WLAN-Versorgung unauffällig", $"Alle {wl.Count} WLAN-Geräte haben mindestens 40 % Signal; keine Auffälligkeiten bei Band und Funkumgebung.", new()));
        return res.OrderByDescending(t => t.Sev).ToList();
    }
}

public partial class MainWindow
{
    /// <summary>Betroffene Geräte als Zeilen: Name (bei Kameras mit Bezeichnung), Raum und Anschluss, Signalbalken mit Prozent, Band.</summary>
    UIElement WlanDeviceRows(List<NetDevice> items)
    {
        var box = new StackPanel { Margin = new Thickness(0, 6, 0, 2) };
        foreach (var d in items)
        {
            string mac = new string((d.Mac ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
            var cam = AppSettingsStore.Current.Cameras.FirstOrDefault(c => (d.Ip.Length > 0 && c.Ip == d.Ip) || (c.Mac.Length > 0 && c.Mac == mac));
            string name = d.DisplayName + (cam != null && cam.Name.Length > 0 && !d.DisplayName.Contains(cam.Name, StringComparison.OrdinalIgnoreCase) ? $" ({cam.Name})" : "");
            var sub = string.Join(" · ", new[] { d.Room, cam != null ? "Kamera" : "", d.Uplink.Length > 0 ? "über " + d.Uplink : "direkt an der Box", d.Ip }.Where(x => x.Length > 0));
            int sig = d.Signal ?? 0; var col = sig >= 55 ? Ui.Green : sig >= 40 ? Ui.Amber : Ui.Red;
            var row = new Grid { Margin = new Thickness(0, 3, 0, 3) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(190) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) });
            var left = new StackPanel();
            left.Children.Add(new TextBlock { Text = name, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
            left.Children.Add(new TextBlock { Text = sub, Foreground = (Brush)FindResource("Muted"), FontSize = 11.5, TextTrimming = TextTrimming.CharacterEllipsis });
            row.Children.Add(left);
            var bar = new Grid { Margin = new Thickness(8, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center, ToolTip = $"WLAN-Signal {sig} % ({d.SignalQuality}). Unter 40 % sind Abbrüche wahrscheinlich." };
            bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) }); bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
            var track = new Border { Height = 8, CornerRadius = new CornerRadius(4), Background = Ui.Tint(Ui.Gray, 0.2), VerticalAlignment = VerticalAlignment.Center };
            var fillHost = new Grid { VerticalAlignment = VerticalAlignment.Center }; fillHost.Children.Add(track);
            var fill = new Border { Height = 8, CornerRadius = new CornerRadius(4), Background = col, HorizontalAlignment = HorizontalAlignment.Left }; fillHost.SizeChanged += (_, e) => fill.Width = Math.Max(4, e.NewSize.Width * Math.Clamp(sig, 0, 100) / 100.0); fillHost.Children.Add(fill);
            bar.Children.Add(fillHost);
            var pct = new TextBlock { Text = sig + " %", FontWeight = FontWeights.SemiBold, Foreground = col, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(pct, 1); bar.Children.Add(pct);
            Grid.SetColumn(bar, 1); row.Children.Add(bar);
            var band = Ui.Pill(d.Band.Length > 0 ? d.Band : "WLAN", d.Band.StartsWith("2") ? Ui.Amber : Ui.Blue); band.HorizontalAlignment = HorizontalAlignment.Left; band.VerticalAlignment = VerticalAlignment.Center; band.ToolTip = d.Band.StartsWith("2") ? "2,4 GHz: größere Reichweite, aber langsamer und störanfälliger." : "5 GHz: schneller, aber kürzere Reichweite.";
            Grid.SetColumn(band, 2); row.Children.Add(band);
            box.Children.Add(row);
        }
        return box;
    }

    void AddWlanOptCard()
    {
        var tips = WlanOpt.Analyze(_wlanEnv, _netAll); if (tips.Count == 0) return;
        var p = new StackPanel();
        p.Children.Add(new TextBlock { Text = "WLAN-Optimierung", FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 2) });
        p.Children.Add(new TextBlock { Text = "Konkrete Vorschläge aus Signalstärke, Frequenzband und Funkumgebung Ihrer Geräte", Foreground = (Brush)FindResource("Muted"), FontSize = 12, Margin = new Thickness(0, 0, 0, 10) });
        string[] icon = { "✔", "ℹ", "⚠" }; string[] col = { "#15803D", "#2563EB", "#B45309" };
        foreach (var t in tips)
        {
            var g = new Grid { Margin = new Thickness(0, 0, 0, 8) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.Children.Add(new TextBlock { Text = icon[t.Sev], Foreground = Br(col[t.Sev]), FontWeight = FontWeights.Bold });
            var s = new StackPanel(); Grid.SetColumn(s, 1); g.Children.Add(s);
            s.Children.Add(new TextBlock { Text = t.Title, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            s.Children.Add(new TextBlock { Text = t.Text, TextWrapping = TextWrapping.Wrap });
            if (t.Items is { Count: > 0 }) s.Children.Add(WlanDeviceRows(t.Items));
            else if (t.Devices.Count > 0) s.Children.Add(new TextBlock { Text = string.Join(" · ", t.Devices), Foreground = (Brush)FindResource("Muted"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            p.Children.Add(g);
        }
        p.Children.Add(new TextBlock { Text = "Richtwerte, keine Garantie. Die App ändert nichts an Ihrer FRITZ!Box; Einstellungen nehmen Sie dort selbst vor.", FontSize = 11.5, Foreground = (Brush)FindResource("Muted"), TextWrapping = TextWrapping.Wrap });
        AnalysisPanel.Children.Add(PlainCard(p));
    }
}
