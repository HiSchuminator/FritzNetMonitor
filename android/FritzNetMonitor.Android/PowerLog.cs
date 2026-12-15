using Android.Content;

namespace FritzNetMonitor.Droid;

/// <summary>Stromverbrauch auf dem Handy: aus den Messwerten der Steckdosen wird je Tag die Energie (kWh) aufsummiert und bis zu 13 Monate gespeichert. Nur Zahlen, keine Zugangsdaten.</summary>
public static class PowerLog
{
    static readonly object Lock = new();
    static string FilePath(Context c) => System.IO.Path.Combine(c.FilesDir!.AbsolutePath, "power.txt");
    static readonly System.Globalization.CultureInfo Inv = System.Globalization.CultureInfo.InvariantCulture;

    /// <summary>Wird bei jeder Abfrage aufgerufen. Zwischen zwei Abfragen (höchstens 30 min) wird die mittlere Leistung angesetzt; längere Lücken zählen nicht (die App war nicht aktiv).</summary>
    public static void Record(Context c, List<SmartDevice> smart)
    {
        var w = smart.Where(d => d.HasSwitch && d.PowerW != null).Sum(d => d.PowerW!.Value);
        lock (Lock)
        {
            var path = FilePath(c); var days = new SortedDictionary<string, double>(); DateTime last = default; double lastW = 0;
            if (System.IO.File.Exists(path))
                foreach (var l in System.IO.File.ReadAllLines(path))
                {
                    var f = l.Split('|');
                    if (f[0] == "last" && f.Length == 3 && long.TryParse(f[1], out var tk)) { last = new DateTime(tk); lastW = double.Parse(f[2], Inv); }
                    else if (f.Length == 2 && double.TryParse(f[1], System.Globalization.NumberStyles.Float, Inv, out var k)) days[f[0]] = k;
                }
            var now = DateTime.Now;
            if (last != default && now > last && now - last <= TimeSpan.FromMinutes(30))
            {
                var key = now.ToString("yyyy-MM-dd"); days.TryGetValue(key, out var cur);
                days[key] = cur + (lastW + w) / 2 * (now - last).TotalHours / 1000.0;
            }
            var from = now.AddDays(-400).ToString("yyyy-MM-dd");
            var lines = days.Where(k => string.CompareOrdinal(k.Key, from) >= 0).Select(k => k.Key + "|" + k.Value.ToString("0.####", Inv)).ToList();
            lines.Add("last|" + now.Ticks + "|" + w.ToString("0.#", Inv));
            System.IO.File.WriteAllLines(path, lines);
        }
    }

    /// <summary>kWh je Monat der letzten 12 Monate (älteste zuerst).</summary>
    public static List<(DateTime Month, double Kwh)> Months(Context c)
    {
        var res = new List<(DateTime, double)>(); var days = new Dictionary<string, double>();
        lock (Lock)
        {
            var path = FilePath(c);
            if (System.IO.File.Exists(path))
                foreach (var l in System.IO.File.ReadAllLines(path)) { var f = l.Split('|'); if (f.Length == 2 && f[0] != "last" && double.TryParse(f[1], System.Globalization.NumberStyles.Float, Inv, out var k)) days[f[0]] = k; }
        }
        var m0 = new DateTime(DateTime.Now.Year, DateTime.Now.Month, 1);
        for (int i = 11; i >= 0; i--)
        {
            var m = m0.AddMonths(-i); var pre = m.ToString("yyyy-MM");
            res.Add((m, days.Where(k => k.Key.StartsWith(pre)).Sum(k => k.Value)));
        }
        return res;
    }
}
