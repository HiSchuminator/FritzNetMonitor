using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Text.Json;

namespace FritzNetMonitor;

// ============================================================ Lücken füllen: Ereignisprotokoll der FRITZ!Box
public static class BoxLog
{
    public record Line(DateTime T, string Text);

    static readonly Regex Rx = new(@"^(\d{2})\.(\d{2})\.(\d{2})\s+(\d{2}):(\d{2}):(\d{2})\s+(.*)$", RegexOptions.Compiled);

    public static List<Line> Parse(string log)
    {
        var res = new List<Line>();
        foreach (var raw in log.Split('\n'))
        {
            var m = Rx.Match(raw.Trim());
            if (!m.Success) continue;
            try { res.Add(new Line(new DateTime(2000 + int.Parse(m.Groups[3].Value), int.Parse(m.Groups[2].Value), int.Parse(m.Groups[1].Value), int.Parse(m.Groups[4].Value), int.Parse(m.Groups[5].Value), int.Parse(m.Groups[6].Value)), m.Groups[7].Value.Trim())); }
            catch { }
        }
        return res;
    }

    /// <summary>true = Internet wieder da, false = Verbindung getrennt, null = nicht relevant.</summary>
    public static bool? Classify(string text)
    {
        var t = text.ToLowerInvariant();
        if (!t.Contains("internet") || t.Contains("ipv6")) return null;
        if (t.Contains("nicht verfügbar")) return false;
        if (t.Contains("getrennt") || t.Contains("unterbrochen") || t.Contains("nicht mehr") || t.Contains("fehlgeschlagen") || t.Contains("disconnected")) return false;
        if (t.Contains("erfolgreich hergestellt") || t.Contains("verbunden") || t.Contains("connected") || t.Contains("hergestellt")) return true;
        return null;
    }

    /// <summary>Internet-Wechsel aus dem Box-Protokoll, älteste zuerst.</summary>
    public static List<(DateTime T, bool Up, string Text)> Changes(string log) =>
        Parse(log).Select(l => (l.T, Up: Classify(l.Text), l.Text)).Where(x => x.Up != null).Select(x => (x.T, x.Up!.Value, x.Text)).OrderBy(x => x.T).ToList();

    /// <summary>Wechsel, die im eigenen Protokoll fehlen (App war nicht aktiv), als Einträge für das Störungsprotokoll.</summary>
    public static List<LogEntry> Missing(List<(DateTime T, bool Up, string Text)> box, IEnumerable<LogEntry> own, DateTime now)
    {
        var res = new List<LogEntry>(); var ownNet = own.Where(e => e.Kind == "Internet").ToList();
        // nur dort ergänzen, wo die App nicht aktiv war: ohne Eintrag ±5 Minuten gleicher Richtung
        foreach (var c in box)
        {
            if (now - c.T > TimeSpan.FromDays(90)) continue;
            bool covered = ownNet.Any(e => Math.Abs((e.T - c.T).TotalMinutes) <= 5 && e.Bad == !c.Up);
            if (covered) continue;
            res.Add(new LogEntry
            {
                T = c.T, Kind = "Internet", Bad = !c.Up,
                Text = c.Up ? "Internet wieder verbunden (aus dem Protokoll der FRITZ!Box)" : "Internetverbindung getrennt (aus dem Protokoll der FRITZ!Box)",
                Detail = c.Up ? null : "Unklar|Aus dem Ereignisprotokoll der FRITZ!Box übernommen – die App lief zu diesem Zeitpunkt nicht.|"
            });
        }
        return res;
    }

    public static async Task<string> FetchAsync(FritzClient c) => await c.GetDeviceLogAsync();
}

// ============================================================ Abdeckung der Aufzeichnung
public static class Coverage
{
    /// <summary>Anteil des Zeitraums, in dem die App Daten aufgezeichnet hat (Lücken = größer als MaxGap zwischen Messpunkten).</summary>
    public static (double Pct, TimeSpan Missing, int Gaps) Of(int days)
    {
        var to = DateTime.Now; var from = to.AddDays(-days);
        var snaps = History.All.Where(s => s.T >= from).OrderBy(s => s.T).Select(s => s.T).ToList();
        if (snaps.Count == 0) return (0, TimeSpan.FromDays(days), 0);
        var start = snaps[0]; var observed = to - start; if (observed < TimeSpan.FromHours(1)) return (100, TimeSpan.Zero, 0);
        TimeSpan miss = TimeSpan.Zero; int gaps = 0;
        for (int i = 1; i < snaps.Count; i++)
        {
            var g = snaps[i] - snaps[i - 1];
            if (g > History.MaxGap) { miss += g; gaps++; }
        }
        if (to - snaps[^1] > History.MaxGap) { miss += to - snaps[^1]; gaps++; }
        return (Math.Max(0, 100 * (1 - miss.TotalSeconds / observed.TotalSeconds)), miss, gaps);
    }
}

// ============================================================ Wiedererkennung von Geräten mit wechselnder MAC
public static class Recognize
{
    static readonly string[] Generic = { "iphone", "ipad", "android", "galaxy", "pixel", "unknown", "unbekannt", "localhost", "espressif", "wlan0", "device" };

    static bool IsGeneric(string name)
    {
        var n = name.Trim().ToLowerInvariant();
        return n.Length < 4 || Generic.Contains(n) || Regex.IsMatch(n, @"^(android|iphone|ipad|galaxy|pixel)[-_ ]?[0-9a-f]{0,12}$") && !Regex.IsMatch(n, @"^[a-z]+[-_ ].*[a-z]{3,}");
    }

    /// <summary>
    /// Ein neues Gerät mit zufälliger MAC-Adresse und eindeutigem Namen, das genau einem bisher bekannten (ebenfalls zufällige MAC, jetzt offline)
    /// Gerät entspricht, gilt als dasselbe Gerät mit neuer Adresse. Rückgabe: Schlüssel des früheren Eintrags oder null.
    /// </summary>
    public static string? Match(NetDevice nd, IEnumerable<KeyValuePair<string, DeviceMeta>> known, ISet<string> onlineKeys)
    {
        if (nd.Mac.Length == 0 || !DeviceId.IsRandomMac(nd.Mac) || nd.Name.Trim().Length == 0 || IsGeneric(nd.Name)) return null;
        var c = known.Where(kv => kv.Value.Known && kv.Value.Replaced.Length == 0 && kv.Key != nd.Key && DeviceId.IsRandomMac(kv.Key) && !onlineKeys.Contains(kv.Key)
                               && kv.Value.Name.Equals(nd.Name.Trim(), StringComparison.OrdinalIgnoreCase)
                               && (kv.Value.Conn.Length == 0 || nd.Connection.Length == 0 || kv.Value.Conn.Equals(nd.Connection, StringComparison.OrdinalIgnoreCase))
                               && (DateTime.Now - kv.Value.LastSeen) < TimeSpan.FromDays(60)).ToList();
        return c.Count == 1 ? c[0].Key : null;
    }
}

// ============================================================ Diagnosepaket
public static class DiagPack
{
    static readonly Regex Mac = new(@"\b([0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}\b", RegexOptions.Compiled);
    static readonly Regex Secret = new("\"[^\"]*(token|password|kennwort|secret|key|cred|pass)[^\"]*\"\\s*:\\s*\"[^\"]*\"", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public static string Mask(string s) => Mac.Replace(s, m => m.Value.Substring(0, 0) + "**:**:**:**:" + m.Value.Substring(m.Value.Length - 5));

    public static string Redact(string json) => Secret.Replace(json, m => { var i = m.Value.IndexOf(':'); return m.Value.Substring(0, i + 1) + " \"***\""; });

    /// <summary>ZIP mit Version, System, Einstellungen (ohne Zugangsdaten), Selbsttest, Log und Kurzbilanz – ohne Verlauf und ohne Gerätelisten.</summary>
    public static string Create(string dir, string host)
    {
        var file = Path.Combine(dir, $"FritzNetMonitor-Diagnose-{DateTime.Now:yyyyMMdd-HHmm}.zip");
        using var fs = new FileStream(file, FileMode.Create);
        using var zip = new ZipArchive(fs, ZipArchiveMode.Create);
        void Add(string name, string text) { var e = zip.CreateEntry(name); using var w = new StreamWriter(e.Open(), new UTF8Encoding(true)); w.Write(text); }
        var sb = new StringBuilder();
        sb.AppendLine("FritzNetMonitor " + Updater.Current.ToString(3));
        sb.AppendLine("Erstellt: " + DateTime.Now.ToString("dd.MM.yyyy HH:mm"));
        sb.AppendLine("Windows: " + Environment.OSVersion + " (64 Bit: " + Environment.Is64BitOperatingSystem + ")");
        sb.AppendLine(".NET: " + Environment.Version);
        sb.AppendLine("Profil: " + (string.IsNullOrEmpty(AppEnv.Profile) ? "Standard" : AppEnv.Profile));
        sb.AppendLine("Box: " + (host.Length > 0 ? "verbunden" : "nicht verbunden"));
        try { sb.AppendLine(Hardware.Current.Text); } catch { }
        var cv = Coverage.Of(30);
        sb.AppendLine($"Abdeckung der Aufzeichnung (30 Tage): {cv.Pct:0} % ({cv.Gaps} Lücken)");
        sb.AppendLine($"Verlauf: {History.All.Count} Messpunkte, Ereignisse: {EventLog.All.Count}, Tageswerte: {Daily.All.Count}");
        Add("info.txt", sb.ToString());
        Add("README.txt", "Dieses Paket enthält keine Kennwörter und keine MAC-Adressen im Klartext (maskiert), keinen Verlauf und keine Gerätelisten.\r\nEs enthält Programmversion, Systemdaten, Einstellungen ohne Zugangsdaten, das letzte Selbsttest-Ergebnis und die Fehlerdatei der App.\r\nVor dem Weitergeben bitte kurz durchsehen.\r\n");
        try { Add("einstellungen.json", Redact(JsonSerializer.Serialize(AppSettingsStore.Current, new JsonSerializerOptions { WriteIndented = true }))); } catch { }
        var st = Path.Combine(AppEnv.Dir, "selftest.txt"); if (File.Exists(st)) Add("selftest.txt", Mask(File.ReadAllText(st)));
        var lg = Path.Combine(AppEnv.Dir, "debug.log");
        if (File.Exists(lg)) Add("debug.log", Mask(string.Join("\n", File.ReadLines(lg).TakeLast(400))));
        try { Add("stoerungen.txt", Mask(OutageLog.Text(90))); } catch { }
        return file;
    }
}

public partial class MainWindow
{
    DateTime _boxLogAt;
    async Task MergeBoxLogAsync()
    {
        if (_client == null || AppEnv.Demo || DateTime.Now - _boxLogAt < TimeSpan.FromHours(3)) return;
        try
        {
            var log = await _client.GetDeviceLogAsync();
            _boxLogAt = DateTime.Now;
            var add = BoxLog.Missing(BoxLog.Changes(log), EventLog.All, DateTime.Now);
            // nur Wechsel ergänzen, die in einer Lücke der Aufzeichnung liegen (die App lief nicht) – sonst Doppelungen bei leicht abweichenden Zeiten
            var snaps = History.All.Select(s => s.T).OrderBy(t => t).ToList();
            add = add.Where(e => !snaps.Any(t => Math.Abs((t - e.T).TotalMinutes) <= History.MaxGap.TotalMinutes)).ToList();
            if (add.Count > 0) { var n = EventLog.Merge(add); AppEnv.Log($"Box-Protokoll: {n} Internet-Wechsel ergänzt"); }
        }
        catch (Exception ex) { _boxLogAt = DateTime.Now; AppEnv.Log("Box-Protokoll: " + ex.Message); }
    }
}
