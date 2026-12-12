using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace FritzNetMonitor;

public class Snap
{
    public DateTime T { get; set; }
    public List<string> On { get; set; } = new();     // Schlüssel der online befindlichen Geräte
    public int Total { get; set; }
    public bool? Inet { get; set; }
    public long? Down { get; set; }                    // aktuelle Rate Byte/s
    public long? Up { get; set; }
    // Kabelsignal (DOCSIS), falls vorhanden
    public double? DsMin { get; set; }
    public double? DsMax { get; set; }
    public double? UsMax { get; set; }
    public double? Mer { get; set; }                   // schlechteste Signalqualität (dB)
    public long? Uncorr { get; set; }                  // Summe nicht korrigierbarer Fehler (Zähler)
    public long? Corr { get; set; }
    // WLAN-Signal je Gerät (nur Geräte direkt an der FRITZ!Box)
    public Dictionary<string, int>? Sig { get; set; }
    // Leistung (Watt) je Smart-Home-Steckdose mit Messfunktion
    public Dictionary<string, double>? Pw { get; set; }
    // Heizkörperregler: Schlüssel → [Ist, Soll] (Soll −1 = aus)
    public Dictionary<string, double[]>? Th { get; set; }
}

/// <summary>Verlauf: pro Aktualisierung eine Zeile in history.jsonl (30 Tage).</summary>
public static class History
{
    static string FilePath => System.IO.Path.Combine(AppEnv.Dir, "history.jsonl");
    static List<Snap>? _all;
    public static TimeSpan Keep = TimeSpan.FromDays(30);
    public static TimeSpan MaxGap = TimeSpan.FromMinutes(12);   // größere Lücken = App war nicht aktiv

    public static List<Snap> All => _all ??= Load();

    static List<Snap> Load()
    {
        var l = new List<Snap>();
        if (AppEnv.Demo) return l;
        try
        {
            if (File.Exists(FilePath))
                foreach (var line in File.ReadLines(FilePath))
                {
                    try { var s = JsonSerializer.Deserialize<Snap>(line); if (s != null && DateTime.Now - s.T < Keep) l.Add(s); } catch { }
                }
        }
        catch { }
        return l;
    }

    /// <summary>Nur Demo-Modus: erzeugt 30 Tage Beispielverlauf (Geräte-Anwesenheit, Stromwerte, Kabelwerte mit steigender Fehlerrate in den letzten Tagen).</summary>
    public static void SeedDemo(IReadOnlyList<NetDevice> net, IReadOnlyList<SmartDevice> smart)
    {
        if (!AppEnv.Demo || All.Count > 200) return;
        var seeded = new List<Snap>();
        var rnd = new Random(7); long unc = 100000; var start = DateTime.Now.AddDays(-30); var end = All.Count > 0 ? All.Min(x => x.T) : DateTime.Now;
        for (var t = start; t < end; t = t.AddMinutes(10))
        {
            var on = new List<string>(); int hour = t.Hour; int day = (int)(DateTime.Now.Date - t.Date).TotalDays;
            for (int i = 0; i < net.Count; i++)
            {
                var k = net[i].Key; if (k.Length == 0) continue;
                bool up = i % 3 == 0 ? true : i % 3 == 1 ? (hour >= 7 && hour < 23 && rnd.NextDouble() > 0.04) : (i % 2 == 0 ? rnd.NextDouble() > 0.5 : hour >= 17 && hour < 22);
                if (up) on.Add(k);
            }
            foreach (var s in smart) if (s.Key.Length > 0) on.Add(s.Key);
            bool late = day <= 3;
            unc += (long)(rnd.NextDouble() * (late ? 70 : 6));
            var snap = new Snap
            {
                T = t, On = on, Total = net.Count + smart.Count, Inet = true,
                DsMin = -2 + rnd.NextDouble(), DsMax = 5 + rnd.NextDouble(), UsMax = 44 + (late ? 2.5 : 0) + rnd.NextDouble(),
                Mer = (late ? 34.2 : 36.5) + rnd.NextDouble() * 0.6, Uncorr = unc, Corr = unc * 20
            };
            var pw = new Dictionary<string, double>();
            foreach (var s in smart.Where(x => x.PowerW != null)) pw[s.Key] = Math.Max(0.5, s.PowerW!.Value * (0.6 + rnd.NextDouble() * 0.8) * (hour >= 7 && hour < 23 ? 1 : 0.3));
            if (pw.Count > 0) snap.Pw = pw;
            seeded.Add(snap);
        }
        All.InsertRange(0, seeded);
        // Heizkörperregler: Ist/Soll-Verlauf für alle Demo-Messpunkte
        var thermo = smart.Where(x => x.HasThermostat).ToList();
        foreach (var sn in All.Where(x => x.Th == null))
        {
            var th = new Dictionary<string, double[]>(); double hr = sn.T.Hour + sn.T.Minute / 60.0;
            for (int i = 0; i < thermo.Count; i++)
            {
                bool day = hr >= 6 && hr < 22; double soll, ist;
                if (thermo[i].Name == "HZG SchlaZi") { soll = 21; ist = 17.8 + 0.3 * Math.Sin(hr); }
                else if (thermo[i].Name == "Heizung Bad") { soll = day ? 23 : 20; ist = soll - 0.4 + 0.4 * Math.Sin(hr / 2); }
                else { soll = day ? (thermo[i].TSoll ?? 21) : 17; ist = soll - 0.5 + 0.6 * Math.Sin(hr / 3 + i); }
                th[thermo[i].Key] = new[] { Math.Round(ist, 1), soll };
            }
            if (th.Count > 0) sn.Th = th;
        }
    }

    public static void Record(List<NetDevice> net, List<SmartDevice> smart, WanInfo? wan)
    {
        var s = new Snap
        {
            T = DateTime.Now, Total = net.Count + smart.Count,
            On = net.Where(d => d.IsOnline && d.Key.Length > 0).Select(d => d.Key)
                    .Concat(smart.Where(d => d.IsPresent).Select(d => d.Key)).ToList(),
            Inet = wan == null ? null : wan.Connected, Down = wan?.RateDown, Up = wan?.RateUp
        };
        var sig = net.Where(d => d.Signal != null && d.Key.Length > 0).GroupBy(d => d.Key).ToDictionary(g => g.Key, g => g.First().Signal!.Value);
        if (sig.Count > 0) s.Sig = sig;
        var pw = smart.Where(d => d.PowerW != null).ToDictionary(d => d.Key, d => d.PowerW!.Value);
        if (pw.Count > 0) s.Pw = pw;
        var th = smart.Where(d => d.HasThermostat && d.TIst != null).ToDictionary(d => d.Key, d => new[] { Math.Round(d.TIst!.Value, 1), d.TSoll ?? -1 });
        if (th.Count > 0) s.Th = th;
        if (wan?.Docsis is { Available: true } dx)
        {
            var dp = dx.Ds.Where(c => c.Power != null).Select(c => c.Power!.Value).ToList();
            var up = dx.Us.Where(c => c.Power != null).Select(c => c.Power!.Value).ToList();
            var mq = dx.Ds.Where(c => c.Quality != null).Select(c => c.Quality!.Value).ToList();
            if (dp.Count > 0) { s.DsMin = dp.Min(); s.DsMax = dp.Max(); }
            if (up.Count > 0) s.UsMax = up.Max();
            if (mq.Count > 0) s.Mer = mq.Min();
            if (dx.Ds.Any(c => c.NonCorrErr != null)) s.Uncorr = dx.Ds.Sum(c => c.NonCorrErr ?? 0);
            if (dx.Ds.Any(c => c.CorrErr != null)) s.Corr = dx.Ds.Sum(c => c.CorrErr ?? 0);
        }
        All.Add(s);
        Daily.Update();
        if (AppEnv.Demo) return;
        try
        {
            File.AppendAllText(FilePath, JsonSerializer.Serialize(s) + "\n");
            if (All.Count > 0 && DateTime.Now - All[0].T > Keep)
            {
                _all = All.Where(x => DateTime.Now - x.T < Keep).ToList();
                File.WriteAllLines(FilePath, _all.Select(x => JsonSerializer.Serialize(x)));
            }
        }
        catch { }
    }

    public static void Clear()
    {
        _all = new List<Snap>();
        try { if (File.Exists(FilePath)) File.Delete(FilePath); } catch { }
    }

    // ---------- Auswertung ----------
    public class Avail { public string Key = "", Name = ""; public double Pct; public DateTime? LastOn; public int Changes; public List<(DateTime a, DateTime b, bool on)> Segs = new(); }

    public static List<Avail> Compute(TimeSpan range, Dictionary<string, string> names)
    {
        var from = DateTime.Now - range;
        var snaps = All.Where(s => s.T >= from).OrderBy(s => s.T).ToList();
        var keys = snaps.SelectMany(s => s.On).Concat(names.Keys).Distinct().ToList();
        var res = new List<Avail>();
        foreach (var k in keys)
        {
            var a = new Avail { Key = k, Name = names.TryGetValue(k, out var n) ? n : k };
            double onSec = 0, totSec = 0; bool? prev = null;
            for (int i = 0; i < snaps.Count; i++)
            {
                var s = snaps[i];
                var end = i + 1 < snaps.Count ? snaps[i + 1].T : s.T + TimeSpan.FromMinutes(5);
                if (end - s.T > MaxGap) end = s.T + TimeSpan.FromMinutes(5);
                bool on = s.On.Contains(k);
                var len = (end - s.T).TotalSeconds;
                totSec += len; if (on) { onSec += len; a.LastOn = s.T; }
                if (prev != null && prev != on) a.Changes++;
                prev = on;
                if (a.Segs.Count > 0 && a.Segs[^1].on == on && (s.T - a.Segs[^1].b) < TimeSpan.FromSeconds(1)) a.Segs[^1] = (a.Segs[^1].a, end, on);
                else a.Segs.Add((s.T, end, on));
            }
            a.Pct = totSec > 0 ? onSec / totSec * 100 : 0;
            res.Add(a);
        }
        return res.OrderBy(a => a.Pct).ThenBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ---------- Darstellung ----------
    static Brush B(string hex) => (Brush)new BrushConverter().ConvertFromString(hex)!;

    /// <summary>Liniendiagramm: Anzahl online befindlicher Geräte; rote Balken = Internet getrennt.</summary>
    public static void DrawChart(Canvas c, TimeSpan range)
    {
        c.Children.Clear();
        double w = c.ActualWidth, h = c.ActualHeight;
        if (w < 80 || h < 60) return;
        var from = DateTime.Now - range; var to = DateTime.Now;
        var pts = All.Where(s => s.T >= from).OrderBy(s => s.T).ToList();
        const double L = 36, Bm = 20, T = 8, R = 8;
        double pw = w - L - R, ph = h - Bm - T;
        int max = Math.Max(4, pts.Count == 0 ? 4 : pts.Max(p => p.On.Count));
        max = (max + 1) / 2 * 2;
        double X(DateTime t) => L + (t - from).TotalSeconds / range.TotalSeconds * pw;
        double Y(int v) => T + ph - (double)v / max * ph;

        for (int g = 0; g <= 4; g++)
        {
            int v = (int)Math.Round(max * g / 4.0); double y = Y(v);
            c.Children.Add(new Line { X1 = L, X2 = w - R, Y1 = y, Y2 = y, Stroke = B("#E5E7EB"), StrokeThickness = 1 });
            var tb = new TextBlock { Text = v.ToString(), FontSize = 10, Foreground = B("#6B7280") };
            Canvas.SetLeft(tb, 8); Canvas.SetTop(tb, y - 7); c.Children.Add(tb);
        }
        // Zeitachse
        int ticks = range.TotalHours <= 24 ? 6 : 7;
        for (int i = 0; i <= ticks; i++)
        {
            var t = from + TimeSpan.FromSeconds(range.TotalSeconds * i / ticks);
            var tb = new TextBlock { Text = t.ToString(range.TotalHours <= 24 ? "HH:mm" : "dd.MM."), FontSize = 10, Foreground = B("#6B7280") };
            Canvas.SetLeft(tb, X(t) - 14); Canvas.SetTop(tb, h - 16); c.Children.Add(tb);
        }
        if (pts.Count == 0)
        {
            var tb = new TextBlock { Text = "Noch keine Verlaufsdaten – sie entstehen mit jeder Aktualisierung.", Foreground = B("#6B7280") };
            Canvas.SetLeft(tb, L + 12); Canvas.SetTop(tb, T + ph / 2 - 8); c.Children.Add(tb); return;
        }
        // Internet-Ausfälle
        for (int i = 0; i < pts.Count; i++)
        {
            if (pts[i].Inet != false) continue;
            var end = i + 1 < pts.Count ? pts[i + 1].T : pts[i].T + TimeSpan.FromMinutes(5);
            var r = new Rectangle { Width = Math.Max(3, X(end) - X(pts[i].T)), Height = ph, Fill = new SolidColorBrush(Color.FromArgb(70, 220, 38, 38)) };
            Canvas.SetLeft(r, X(pts[i].T)); Canvas.SetTop(r, T); c.Children.Add(r);
        }
        // Linie (bei Lücken getrennt)
        var seg = new List<Point>(); var segs = new List<List<Point>> { seg };
        for (int i = 0; i < pts.Count; i++)
        {
            if (i > 0 && pts[i].T - pts[i - 1].T > History.MaxGap) { seg = new List<Point>(); segs.Add(seg); }
            seg.Add(new Point(X(pts[i].T), Y(pts[i].On.Count)));
        }
        foreach (var sg in segs)
        {
            if (sg.Count == 1) { c.Children.Add(Dot(sg[0])); continue; }
            var pl = new Polyline { Stroke = B("#2563EB"), StrokeThickness = 2, StrokeLineJoin = PenLineJoin.Round, Points = new PointCollection(sg) };
            c.Children.Add(pl);
        }
    }

    /// <summary>Mehrlinien-Diagramm für beliebige Messwerte. delta = Zuwachs je Messung (für Fehlerzähler).</summary>
    public static void DrawSeries(Canvas c, TimeSpan range, string unit, bool delta, params (Func<Snap, double?> F, string Color, string Label)[] series)
    {
        c.Children.Clear();
        double w = c.ActualWidth, h = c.ActualHeight;
        if (w < 120 || h < 60) return;
        var from = DateTime.Now - range;
        var pts = All.Where(s => s.T >= from).OrderBy(s => s.T).ToList();
        const double L = 46, Bm = 20, T = 8, R = 90;
        double pw = w - L - R, ph = h - Bm - T;
        double X(DateTime t) => L + (t - from).TotalSeconds / range.TotalSeconds * pw;

        var lines = new List<List<(DateTime t, double v)>>();
        foreach (var (f, _, _) in series)
        {
            var l = new List<(DateTime, double)>(); double? prev = null;
            foreach (var p in pts)
            {
                var v = f(p);
                if (v == null) { prev = null; continue; }
                if (delta) { var d = prev == null ? 0 : Math.Max(0, v.Value - prev.Value); prev = v; l.Add((p.T, d)); }
                else l.Add((p.T, v.Value));
            }
            lines.Add(l);
        }
        var all = lines.SelectMany(l => l.Select(x => x.v)).ToList();
        if (all.Count == 0)
        {
            var tb = new TextBlock { Text = "Noch keine Messwerte – sie entstehen mit jeder Aktualisierung.", Foreground = B("#6B7280") };
            Canvas.SetLeft(tb, L + 8); Canvas.SetTop(tb, T + ph / 2 - 8); c.Children.Add(tb); return;
        }
        double lo = delta ? 0 : all.Min() - 1, hi = all.Max() + 1;
        if (delta && hi < 4) hi = 4;
        double Y(double v) => T + ph - (v - lo) / (hi - lo) * ph;
        for (int g = 0; g <= 3; g++)
        {
            double v = lo + (hi - lo) * g / 3, y = Y(v);
            c.Children.Add(new Line { X1 = L, X2 = L + pw, Y1 = y, Y2 = y, Stroke = B("#E5E7EB"), StrokeThickness = 1 });
            var tb = new TextBlock { Text = v.ToString(hi - lo > 20 ? "0" : "0.#") + " " + unit, FontSize = 10, Foreground = B("#6B7280") };
            Canvas.SetLeft(tb, 2); Canvas.SetTop(tb, y - 7); c.Children.Add(tb);
        }
        for (int i = 0; i <= 5; i++)
        {
            var t = from + TimeSpan.FromSeconds(range.TotalSeconds * i / 5);
            var tb = new TextBlock { Text = t.ToString(range.TotalHours <= 24 ? "HH:mm" : "dd.MM."), FontSize = 10, Foreground = B("#6B7280") };
            Canvas.SetLeft(tb, X(t) - 14); Canvas.SetTop(tb, h - 16); c.Children.Add(tb);
        }
        for (int k = 0; k < series.Length; k++)
        {
            var pl = new Polyline { Stroke = B(series[k].Color), StrokeThickness = delta ? 1.5 : 2, StrokeLineJoin = PenLineJoin.Round };
            foreach (var (t, v) in lines[k]) pl.Points.Add(new Point(X(t), Y(v)));
            if (pl.Points.Count == 1) c.Children.Add(Dot(pl.Points[0])); else c.Children.Add(pl);
            var lb = new TextBlock { Text = "━ " + series[k].Label, FontSize = 11, Foreground = B(series[k].Color) };
            Canvas.SetLeft(lb, w - R + 8); Canvas.SetTop(lb, T + k * 16); c.Children.Add(lb);
        }
    }

    static Ellipse Dot(Point p)
    {
        var e = new Ellipse { Width = 5, Height = 5, Fill = B("#2563EB") };
        Canvas.SetLeft(e, p.X - 2.5); Canvas.SetTop(e, p.Y - 2.5); return e;
    }

    /// <summary>Zeitstreifen je Gerät (grün = online, grau = offline, leer = keine Daten).</summary>
    public static FrameworkElement Strip(Avail a, TimeSpan range, double width)
    {
        var from = DateTime.Now - range;
        var cv = new Canvas { Width = width, Height = 14, Background = B("#F3F4F6"), ClipToBounds = true };
        foreach (var (s, e, on) in a.Segs)
        {
            double x1 = Math.Max(0, (s - from).TotalSeconds / range.TotalSeconds * width);
            double x2 = Math.Min(width, (e - from).TotalSeconds / range.TotalSeconds * width);
            if (x2 <= x1) continue;
            var r = new Rectangle { Width = Math.Max(1, x2 - x1), Height = 14, Fill = on ? B("#22C55E") : B("#D1D5DB") };
            Canvas.SetLeft(r, x1); cv.Children.Add(r);
        }
        return new Border { CornerRadius = new CornerRadius(3), ClipToBounds = true, Child = cv, Width = width };
    }
}
