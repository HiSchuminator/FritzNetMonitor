using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FritzNetMonitor;

/// <summary>WLAN-Optimierung: konkrete Vorschläge aus Signalstärke, Frequenzband und Funkumgebung der verbundenen Geräte.
/// Reine Regelauswertung (Richtwerte); ändert nichts an der FRITZ!Box.</summary>
public static class WlanOpt
{
    public record Tip(int Sev, string Title, string Text, List<string> Devices);   // Sev 0 = ok, 1 = Hinweis, 2 = Handlungsbedarf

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
                weak.Take(8).Select(N).ToList()));
        var mid = wl.Where(d => d.Signal is >= 40 and < 55).ToList();
        if (mid.Count >= 3)
            res.Add(new(1, $"{mid.Count} Geräte mit mittlerem Signal (40–54 %)",
                "Das funktioniert meist, hat aber wenig Reserve. Prüfen Sie, ob ein Repeater in der Mitte zwischen FRITZ!Box und diesen Geräten sinnvoll wäre.",
                mid.Take(8).Select(N).ToList()));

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

        // Schwache Geräte hinter einem gemeinsamen Repeater/Uplink sind ein Hinweis auf dessen Standort – hier nur direkte Geräte betrachtet
        if (res.Count == 0)
            res.Add(new(0, "WLAN-Versorgung unauffällig", $"Alle {wl.Count} WLAN-Geräte haben mindestens 40 % Signal; keine Auffälligkeiten bei Band und Funkumgebung.", new()));
        return res.OrderByDescending(t => t.Sev).ToList();
    }
}

public partial class MainWindow
{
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
            if (t.Devices.Count > 0) s.Children.Add(new TextBlock { Text = string.Join(" · ", t.Devices), Foreground = (Brush)FindResource("Muted"), FontSize = 12, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
            p.Children.Add(g);
        }
        p.Children.Add(new TextBlock { Text = "Richtwerte, keine Garantie. Die App ändert nichts an Ihrer FRITZ!Box; Einstellungen nehmen Sie dort selbst vor.", FontSize = 11.5, Foreground = (Brush)FindResource("Muted"), TextWrapping = TextWrapping.Wrap });
        AnalysisPanel.Children.Add(PlainCard(p));
    }
}
