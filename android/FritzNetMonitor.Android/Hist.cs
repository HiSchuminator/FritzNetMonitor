using Android.Content;

namespace FritzNetMonitor.Droid;

/// <summary>Verlauf der letzten Stunden auf dem Handy (Textdatei im App-Speicher, ohne Zugangsdaten). Eine Zeile je Messpunkt.</summary>
public class Pt
{
    public DateTime T;
    public bool? Inet;
    public long? Down, Up;                 // Byte/s
    public int Online, Total;
    public List<(string Name, double Ist, double Soll)> Th = new();   // Soll < 0 = aus
}

public static class Hist
{
    static readonly object Lock = new();
    static readonly TimeSpan Keep = TimeSpan.FromHours(48), MinGap = TimeSpan.FromMinutes(4);
    static string FilePath(Context c) => System.IO.Path.Combine(c.FilesDir!.AbsolutePath, "history.txt");
    static string Clean(string s) => s.Replace('|', ' ').Replace(';', ' ').Replace('=', ' ').Replace(',', ' ').Replace('\n', ' ');

    public static string Format(Pt p) =>
        string.Join("|", p.T.ToString("yyyy-MM-ddTHH:mm:ss"), p.Inet == null ? "-" : p.Inet.Value ? "1" : "0", p.Down?.ToString() ?? "-", p.Up?.ToString() ?? "-", p.Online, p.Total,
            string.Join(";", p.Th.Select(t => $"{Clean(t.Name)}={t.Ist.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)},{t.Soll.ToString("0.0", System.Globalization.CultureInfo.InvariantCulture)}")));

    public static Pt? Parse(string line)
    {
        try
        {
            var f = line.Split('|'); if (f.Length < 7) return null;
            var p = new Pt { T = DateTime.ParseExact(f[0], "yyyy-MM-ddTHH:mm:ss", System.Globalization.CultureInfo.InvariantCulture), Inet = f[1] == "-" ? null : f[1] == "1", Down = f[2] == "-" ? null : long.Parse(f[2]), Up = f[3] == "-" ? null : long.Parse(f[3]), Online = int.Parse(f[4]), Total = int.Parse(f[5]) };
            foreach (var part in f[6].Split(';', StringSplitOptions.RemoveEmptyEntries))
            {
                var kv = part.Split('='); if (kv.Length != 2) continue; var v = kv[1].Split(',');
                if (v.Length == 2) p.Th.Add((kv[0], double.Parse(v[0], System.Globalization.CultureInfo.InvariantCulture), double.Parse(v[1], System.Globalization.CultureInfo.InvariantCulture)));
            }
            return p;
        }
        catch { return null; }
    }

    public static List<Pt> Load(Context c, TimeSpan? range = null)
    {
        lock (Lock)
        {
            var path = FilePath(c); if (!System.IO.File.Exists(path)) return new();
            var from = DateTime.Now - (range ?? Keep);
            return System.IO.File.ReadLines(path).Select(Parse).Where(p => p != null && p.T >= from).Select(p => p!).OrderBy(p => p.T).ToList();
        }
    }

    public static void Record(Context c, List<NetDevice> net, List<SmartDevice> smart, WanInfo? wan)
    {
        lock (Lock)
        {
            var now = DateTime.Now; var path = FilePath(c);
            var all = System.IO.File.Exists(path) ? System.IO.File.ReadAllLines(path).ToList() : new List<string>();
            if (all.Count > 0 && Parse(all[^1]) is Pt last && now - last.T < MinGap) return;
            var p = new Pt { T = now, Inet = wan?.Connected, Down = wan?.RateDown, Up = wan?.RateUp, Online = net.Count(d => d.IsOnline), Total = net.Count };
            foreach (var d in smart.Where(d => d.HasThermostat && d.IsPresent && d.TIst != null)) p.Th.Add((d.DisplayName, d.TIst!.Value, d.TSoll ?? -1));
            all.Add(Format(p));
            if (all.Count > 600) { var from = now - Keep; all = all.Where(l => Parse(l) is Pt q && q.T >= from).ToList(); }
            System.IO.File.WriteAllLines(path, all);
        }
    }
}
