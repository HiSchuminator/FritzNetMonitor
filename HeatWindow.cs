using System.Windows;

namespace FritzNetMonitor;

/// <summary>Fenster-offen-Erkennung: fällt die Raumtemperatur eines Reglers schnell, obwohl geheizt werden soll, ist vermutlich ein Fenster offen.
/// Es wird nur ein Vorschlag gemacht (Lüften-Modus starten) – nie automatisch geschaltet.</summary>
public static class WindowDetect
{
    public const double MinDrop = 1.5;            // °C
    public static readonly TimeSpan Span = TimeSpan.FromMinutes(20);
    public static readonly TimeSpan MinSpan = TimeSpan.FromMinutes(4);
    public static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(60);

    public record Hit(double From, double To, int Minutes);

    /// <summary>Prüft die letzten Messpunkte eines Reglers. soll = Solltemperatur (null/≤0 = aus).</summary>
    public static Hit? Check(IEnumerable<Snap> hist, string key, DateTime now, double? soll, bool windowOpen, bool boost)
    {
        if (windowOpen || boost || soll is not double sl || sl < 15) return null;     // Regler weiß es schon / heizt gar nicht
        var pts = hist.Where(h => h.T >= now - Span && h.T <= now && h.Th != null && h.Th.ContainsKey(key))
                      .OrderBy(h => h.T).Select(h => (h.T, ist: h.Th![key][0], soll: h.Th[key][1])).ToList();
        if (pts.Count < 3) return null;
        if (now - pts[^1].T > History.MaxGap) return null;                              // App war nicht aktiv
        // zusammenhängende Messreihe ab dem letzten großen Loch
        int start = 0;
        for (int i = 1; i < pts.Count; i++) if (pts[i].T - pts[i - 1].T > History.MaxGap) start = i;
        pts = pts.Skip(start).ToList(); if (pts.Count < 3) return null;
        // Sollwert wurde in der Zeit abgesenkt → Abkühlung ist gewollt
        if (pts.Any(p => p.soll < 15 || p.soll < sl - 0.1)) return null;
        var last = pts[^1]; double bestDrop = 0; (DateTime T, double ist, double soll) from = pts[0];
        foreach (var p in pts.Take(pts.Count - 1))
        {
            double d = p.ist - last.ist;
            if (d > bestDrop && last.T - p.T >= MinSpan) { bestDrop = d; from = p; }
        }
        if (bestDrop < MinDrop) return null;
        // Verlauf muss insgesamt fallen (kein kurzer Messausreißer)
        if (pts[^2].ist < last.ist - 0.3) return null;
        return new Hit(from.ist, last.ist, (int)Math.Round((last.T - from.T).TotalMinutes));
    }
}

public partial class MainWindow
{
    readonly Dictionary<string, (string Text, DateTime At)> _windowHints = new();
    readonly Dictionary<string, DateTime> _windowHintDone = new();

    void CheckWindowHints()
    {
        var now = DateTime.Now;
        foreach (var d in _zigAll.Where(x => x.HasThermostat && x.IsPresent))
        {
            if (_windowHints.ContainsKey(d.Ain) || (_windowHintDone.TryGetValue(d.Ain, out var dn) && now - dn < WindowDetect.Cooldown)) continue;
            var hit = WindowDetect.Check(History.All, d.Key, now, d.TSoll, d.WindowOpen, d.Boost);
            if (hit == null) continue;
            var text = $"„{d.DisplayName}“: Die Raumtemperatur ist in {hit.Minutes} Minuten von {hit.From:0.#} auf {hit.To:0.#} °C gefallen, obwohl {d.TSoll:0.#} °C eingestellt sind. Vermutlich ist ein Fenster offen. Den Lüften-Modus (15 Minuten) starten, damit der Regler nicht gegenheizt?";
            _windowHints[d.Ain] = (text, now);
            Tray.Notify("Heizung: Fenster offen?", $"{d.DisplayName}: Temperatur fällt schnell ({hit.From:0.#} → {hit.To:0.#} °C).", true);
            EventLog.Add("Smart Home", $"{d.DisplayName}: Fenster-offen-Verdacht (−{hit.From - hit.To:0.#} °C in {hit.Minutes} min)", false);
        }
        // Hinweis entfällt, sobald der Regler selbst Fenster offen meldet oder der Regler weg ist
        foreach (var k in _windowHints.Keys.ToList())
            if (!_zigAll.Any(x => x.Ain == k && x.IsPresent && !x.WindowOpen)) { _windowHints.Remove(k); _windowHintDone[k] = now; }
    }

    void WindowHintApply(string ain)
    {
        var d = _zigAll.FirstOrDefault(x => x.Ain == ain); _windowHints.Remove(ain); _windowHintDone[ain] = DateTime.Now;
        if (d != null) HeatAction(d, "lueften");
        UpdateHeat();
    }

    void WindowHintDismiss(string ain) { _windowHints.Remove(ain); _windowHintDone[ain] = DateTime.Now; UpdateHeat(); }
}
