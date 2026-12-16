using System.IO;
using System.Net.NetworkInformation;
using System.Text;
using System.Text.Json;

namespace FritzNetMonitor;

/// <summary>Ein Ereignis der Netzüberwachung (ohne Oberfläche, wird von Windows-App und NAS-Dienst gleich genutzt).</summary>
public record WatchEvent(DateTime T, string Kind, string Title, string Text, bool Warn);

/// <summary>Ereignisprotokoll der Überwachung: eine Textdatei, 60 Tage. Grundlage des Wochenberichts.</summary>
public class WatchLog
{
    readonly string _path; readonly object _lock = new(); readonly List<WatchEvent> _all = new();
    public WatchLog(string dir) { _path = Path.Combine(dir, "watch-events.jsonl"); Load(); }
    void Load()
    {
        try
        {
            if (!File.Exists(_path)) return;
            var from = DateTime.Now.AddDays(-60);
            foreach (var l in File.ReadLines(_path)) { try { var e = JsonSerializer.Deserialize<WatchEvent>(l); if (e != null && e.T >= from) _all.Add(e); } catch { } }
        }
        catch (Exception ex) { AppEnv.Log("Überwachungsprotokoll: " + ex.Message); }
    }
    public IReadOnlyList<WatchEvent> All { get { lock (_lock) return _all.ToList(); } }
    public void Add(IEnumerable<WatchEvent> evs)
    {
        lock (_lock)
        {
            var list = evs.ToList(); if (list.Count == 0) return;
            _all.AddRange(list);
            try { File.AppendAllLines(_path, list.Select(e => JsonSerializer.Serialize(e))); } catch (Exception ex) { AppEnv.Log("Überwachungsprotokoll: " + ex.Message); }
            if (_all.Count > 4000) { _all.RemoveRange(0, _all.Count - 3000); try { File.WriteAllLines(_path, _all.Select(e => JsonSerializer.Serialize(e))); } catch { } }
        }
    }
}

/// <summary>Idee 2: Gerätewächter. Lernt, welche Geräte (fast) immer online sind, und meldet, wenn ein solches Gerät ungewöhnlich lange fehlt. Handys und andere Gelegenheitsgeräte lösen nichts aus.</summary>
public class DeviceWatch
{
    public class Rec { public string Name { get; set; } = ""; public DateTime First { get; set; } public DateTime Last { get; set; } public int Seen { get; set; } public int On { get; set; } public DateTime? OfflineSince { get; set; } public bool Alerted { get; set; } }

    public static TimeSpan MissingAfter = TimeSpan.FromHours(2);
    public static TimeSpan LearnAge = TimeSpan.FromDays(3);
    public const double RegularShare = 0.9;
    readonly string _path; public Dictionary<string, Rec> Devices { get; private set; } = new();

    public DeviceWatch(string dir)
    {
        _path = Path.Combine(dir, "watch-devices.json");
        try { if (File.Exists(_path)) Devices = JsonSerializer.Deserialize<Dictionary<string, Rec>>(File.ReadAllText(_path)) ?? new(); } catch (Exception ex) { AppEnv.Log("Gerätewächter: " + ex.Message); }
    }
    void Save() { try { File.WriteAllText(_path, JsonSerializer.Serialize(Devices)); } catch (Exception ex) { AppEnv.Log("Gerätewächter: " + ex.Message); } }

    public static string KeyOf(NetDevice d) => new string((d.Mac ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant();
    public bool IsRegular(Rec r, DateTime now) => now - r.First >= LearnAge && r.Seen >= 100 && (double)r.On / r.Seen >= RegularShare;

    /// <summary>Mit jeder Abfrage der Geräteliste aufrufen. Liefert Meldungen (fehlt seit …, wieder da).</summary>
    public List<WatchEvent> Update(IEnumerable<NetDevice> devs, DateTime now)
    {
        var ev = new List<WatchEvent>(); var missing = new List<(string Key, Rec R, string Name)>(); var fresh = new List<NetDevice>();
        bool seeding = Devices.Count == 0;        // erster Lauf: alles Vorhandene gilt als bekannt, sonst gäbe es eine Meldeflut
        foreach (var d in devs)
        {
            if (d.IsGuest) continue; var k = KeyOf(d); if (k.Length == 0) continue;
            if (!Devices.TryGetValue(k, out var r)) { Devices[k] = r = new Rec { First = now }; if (!seeding && d.IsOnline) fresh.Add(d); }
            r.Name = d.DisplayName; r.Last = now; r.Seen++;
            if (d.IsOnline)
            {
                r.On++;
                if (r.Alerted && r.OfflineSince is DateTime since)
                    ev.Add(new(now, "Gerät", $"{r.Name} ist wieder da", $"{r.Name} war {Fmt(now - since)} nicht erreichbar.", false));
                r.OfflineSince = null; r.Alerted = false;
            }
            else
            {
                r.OfflineSince ??= now;
                if (!r.Alerted && now - r.OfflineSince.Value >= MissingAfter && IsRegular(r, now)) { r.Alerted = true; missing.Add((k, r, r.Name)); }
            }
        }
        foreach (var k in Devices.Where(x => now - x.Value.Last > TimeSpan.FromDays(60)).Select(x => x.Key).ToList()) Devices.Remove(k);
        // Neue, bisher unbekannte Geräte (Idee 1)
        if (fresh.Count >= 6) ev.Add(new(now, "Gerät", $"Neues Gerät: {fresh.Count} unbekannte Geräte auf einmal", "Das passiert meist nach einem Zurücksetzen der FRITZ!Box oder bei einem Netzwechsel. Liste in der App unter „Geräte“ (Filter „Neu“) prüfen.", true));
        else foreach (var d in fresh)
            ev.Add(new(now, "Gerät", $"Neues Gerät im Netz: {d.DisplayName}", $"{d.DisplayName} ({(d.Ip.Length > 0 ? d.Ip : "ohne Adresse")}{(d.Connection.Length > 0 ? ", " + ConnTypes.Normalize(d.Connection) : "")}) hat sich zum ersten Mal verbunden. Kennst du das Gerät? Wenn nicht: in der FRITZ!Box unter Heimnetz → Netzwerk prüfen oder den Zugang sperren und das WLAN-Kennwort ändern.", true));
        // Mehrere gleichzeitig: wahrscheinlich Stromausfall oder Repeater/Box – dann eine Sammelmeldung statt vieler
        if (missing.Count >= 4)
            ev.Add(new(now, "Gerät", $"{missing.Count} Geräte fehlen gleichzeitig", string.Join(", ", missing.Take(8).Select(m => m.Name)) + (missing.Count > 8 ? " …" : "") + ". Das deutet auf Stromausfall, einen Repeater oder ein Netzproblem hin.", true));
        else foreach (var m in missing)
            ev.Add(new(now, "Gerät", $"{m.Name} fehlt", $"{m.Name} ist sonst fast immer online, aber seit {Fmt(now - m.R.OfflineSince!.Value)} nicht erreichbar. Prüfen: Strom, Kabel/WLAN, Gerät ausgeschaltet?", true));
        Save(); return ev;
    }

    public static string Fmt(TimeSpan t) => t.TotalHours >= 48 ? $"{(int)t.TotalDays} Tagen" : t.TotalHours >= 1 ? $"{t.TotalHours:0.#} Std." : $"{Math.Max(1, (int)t.TotalMinutes)} Min.";
    public List<Rec> NewSince(DateTime from) => Devices.Values.Where(r => r.First >= from).ToList();
}

/// <summary>Idee 7: Verbindungsqualität. Misst jede Minute die Antwortzeit zur FRITZ!Box und zu zwei Internet-Zielen, erkennt Aussetzer und sagt, ob die Ursache lokal oder beim Anbieter liegt.</summary>
public class NetQuality
{
    public record Sample(DateTime T, double? Gw, double? A, double? B);
    public static readonly string[] Targets = { "1.1.1.1", "8.8.8.8" };
    readonly string _path; public string Gateway; readonly object _lock = new(); readonly List<Sample> _s = new();
    DateTime? _downSince; bool _downLocal; bool _slowAlerted; public static TimeSpan Keep = TimeSpan.FromDays(8);

    public NetQuality(string dir, string gateway)
    {
        _path = Path.Combine(dir, "watch-quality.txt"); Gateway = string.IsNullOrWhiteSpace(gateway) ? "fritz.box" : gateway;
        try
        {
            if (File.Exists(_path))
            {
                var from = DateTime.Now - Keep;
                foreach (var l in File.ReadLines(_path)) { var s = Parse(l); if (s != null && s.T >= from) _s.Add(s); }
            }
        }
        catch (Exception ex) { AppEnv.Log("Verbindungsqualität: " + ex.Message); }
    }

    static string F(double? v) => v == null ? "-" : v.Value.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture);
    static double? P(string s) => s == "-" ? null : double.Parse(s, System.Globalization.CultureInfo.InvariantCulture);
    static Sample? Parse(string l) { try { var f = l.Split('|'); return f.Length < 4 ? null : new Sample(new DateTime(long.Parse(f[0])), P(f[1]), P(f[2]), P(f[3])); } catch { return null; } }
    public IReadOnlyList<Sample> Samples { get { lock (_lock) return _s.ToList(); } }

    static bool _icmpBroken;   // z. B. im Docker-Container ohne ICMP-Recht: dann misst der Dienst per TCP-Verbindung statt per Ping

    static async Task<double?> PingAsync(string host)
    {
        if (!_icmpBroken)
        {
            try { using var p = new Ping(); var r = await p.SendPingAsync(host, 1500); return r.Status == IPStatus.Success ? Math.Max(0.1, r.RoundtripTime) : null; }
            catch (Exception ex) when (ex is PingException or System.ComponentModel.Win32Exception or InvalidOperationException or PlatformNotSupportedException or UnauthorizedAccessException)
            { _icmpBroken = true; AppEnv.Log("Ping ist hier nicht möglich (" + ex.GetType().Name + ") – die Messung läuft ab jetzt per TCP-Verbindung."); }
            catch { return null; }
        }
        return await TcpAsync(host);
    }

    static async Task<double?> TcpAsync(string host)
    {
        // Die FRITZ!Box antwortet auf Port 80, die Internet-Ziele (1.1.1.1, 8.8.8.8) auf Port 443.
        int port = host.Any(char.IsLetter) || host.StartsWith("192.168.") || host.StartsWith("10.") || host.StartsWith("172.") ? 80 : 443;
        var sw = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            using var c = new System.Net.Sockets.TcpClient(); using var cts = new CancellationTokenSource(1500);
            await c.ConnectAsync(host, port, cts.Token); return Math.Max(0.1, sw.Elapsed.TotalMilliseconds);
        }
        catch (System.Net.Sockets.SocketException e) when (e.SocketErrorCode == System.Net.Sockets.SocketError.ConnectionRefused) { return Math.Max(0.1, sw.Elapsed.TotalMilliseconds); }   // abgelehnt = Gegenstelle ist erreichbar
        catch { return null; }
    }

    /// <summary>Eine Messung (alle drei Ziele gleichzeitig), speichert sie und liefert Meldungen bei Statuswechsel.</summary>
    public async Task<List<WatchEvent>> ProbeAsync(DateTime now)
    {
        var t1 = PingAsync(Gateway); var t2 = PingAsync(Targets[0]); var t3 = PingAsync(Targets[1]);
        await Task.WhenAll(t1, t2, t3);
        return Add(new Sample(now, t1.Result, t2.Result, t3.Result));
    }

    public List<WatchEvent> Add(Sample s)
    {
        var ev = new List<WatchEvent>();
        lock (_lock)
        {
            _s.Add(s);
            try { File.AppendAllText(_path, $"{s.T.Ticks}|{F(s.Gw)}|{F(s.A)}|{F(s.B)}\n"); } catch { }
            var cut = s.T - Keep; if (_s.Count > 0 && _s[0].T < cut) { _s.RemoveAll(x => x.T < cut); try { File.WriteAllLines(_path, _s.Select(x => $"{x.T.Ticks}|{F(x.Gw)}|{F(x.A)}|{F(x.B)}")); } catch { } }
            var last = _s.Skip(Math.Max(0, _s.Count - 3)).ToList();
            bool netDown3 = last.Count == 3 && last.All(x => x.A == null && x.B == null);
            if (_downSince == null && netDown3)
            {
                _downSince = last[0].T; _downLocal = last.All(x => x.Gw == null);
                ev.Add(new(s.T, "Verbindung", _downLocal ? "Keine Verbindung zur FRITZ!Box" : "Internet-Aussetzer", _downLocal
                    ? "Die FRITZ!Box antwortet nicht – das Problem liegt im Heimnetz (Box aus, Kabel/WLAN, dieses Gerät)."
                    : "Die FRITZ!Box ist erreichbar, aber das Internet nicht – das Problem liegt beim Anbieter oder am Kabelanschluss.", true));
            }
            else if (_downSince != null && (s.A != null || s.B != null))
            {
                ev.Add(new(s.T, "Verbindung", _downLocal ? "FRITZ!Box wieder erreichbar" : "Internet wieder da", $"Ausfall von {_downSince:HH:mm} bis {s.T:HH:mm} ({DeviceWatch.Fmt(s.T - _downSince.Value)}).", false));
                _downSince = null;
            }
            // Ungewöhnlich langsam: Mittel der letzten 10 Messungen deutlich über dem üblichen Wert der letzten Tage
            if (_downSince == null && _s.Count > 200)
            {
                var rec = _s.Skip(_s.Count - 10).Select(x => x.A).Where(v => v != null).Select(v => v!.Value).ToList();
                var all = _s.Take(_s.Count - 10).Select(x => x.A).Where(v => v != null).Select(v => v!.Value).OrderBy(v => v).ToList();
                if (rec.Count >= 8 && all.Count > 100)
                {
                    double med = all[all.Count / 2], avg = rec.Average();
                    if (!_slowAlerted && avg > Math.Max(80, med * 3)) { _slowAlerted = true; ev.Add(new(s.T, "Verbindung", "Internet ungewöhnlich langsam", $"Antwortzeit {avg:0} ms statt üblich {med:0} ms. Mögliche Ursachen: Überlastung, WLAN-Störung, Anbieter.", true)); }
                    else if (_slowAlerted && avg < Math.Max(60, med * 2)) _slowAlerted = false;
                }
            }
        }
        return ev;
    }

    public record Summary(int N, double LossGwPct, double LossNetPct, double? AvgMs, double? P95Ms, double? MaxMs, int Outages, TimeSpan OutageTime);

    /// <summary>Kennzahlen über einen Zeitraum. Ein Aussetzer = mindestens 3 Messungen in Folge ohne Internet.</summary>
    public Summary Summarize(DateTime from, DateTime to)
    {
        List<Sample> l; lock (_lock) l = _s.Where(x => x.T >= from && x.T <= to).ToList();
        if (l.Count == 0) return new(0, 0, 0, null, null, null, 0, TimeSpan.Zero);
        double lossGw = 100.0 * l.Count(x => x.Gw == null) / l.Count;
        var net = l.SelectMany(x => new[] { x.A, x.B }).ToList(); double lossNet = 100.0 * net.Count(v => v == null) / net.Count;
        var rtt = l.Select(x => x.A).Where(v => v != null).Select(v => v!.Value).OrderBy(v => v).ToList();
        int outs = 0; TimeSpan tot = TimeSpan.Zero; int run = 0; DateTime? st = null;
        foreach (var x in l)
        {
            if (x.A == null && x.B == null) { run++; st ??= x.T; }
            else { if (run >= 3 && st != null) { outs++; tot += x.T - st.Value; } run = 0; st = null; }
        }
        if (run >= 3 && st != null) { outs++; tot += l[^1].T - st.Value; }
        return new(l.Count, lossGw, lossNet, rtt.Count > 0 ? rtt.Average() : null, rtt.Count > 0 ? rtt[(int)(rtt.Count * 0.95)] : null, rtt.Count > 0 ? rtt[^1] : null, outs, tot);
    }

    /// <summary>Mittlere Antwortzeit und Verlust je Zeitabschnitt (für ein Diagramm).</summary>
    public List<(DateTime T, double? Ms, double LossPct)> Series(DateTime from, DateTime to, int buckets)
    {
        List<Sample> l; lock (_lock) l = _s.Where(x => x.T >= from && x.T <= to).ToList();
        var res = new List<(DateTime, double?, double)>(); var span = (to - from).Ticks / Math.Max(1, buckets);
        for (int i = 0; i < buckets; i++)
        {
            var a = from.AddTicks(span * i); var b = a.AddTicks(span); var g = l.Where(x => x.T >= a && x.T < b).ToList();
            var r = g.Select(x => x.A).Where(v => v != null).Select(v => v!.Value).ToList();
            res.Add((a, r.Count > 0 ? r.Average() : null, g.Count == 0 ? 0 : 100.0 * g.Count(x => x.A == null && x.B == null) / g.Count));
        }
        return res;
    }
}

/// <summary>Idee 9: Wochenbericht. Fasst Ausfälle, Verbindungsqualität, Gerätemeldungen und neue Geräte der letzten 7 Tage zusammen.</summary>
public static class WeeklyReport
{
    public static string Build(DateTime now, WatchLog log, NetQuality? q, DeviceWatch? dw, IEnumerable<string>? extra = null)
    {
        var from = now.AddDays(-7); var sb = new StringBuilder();
        sb.AppendLine($"Wochenbericht {from:dd.MM.} – {now:dd.MM.yyyy}");
        var ev = log.All.Where(e => e.T >= from).ToList();
        if (q != null)
        {
            var s = q.Summarize(from, now);
            if (s.N < 60) sb.AppendLine("Verbindung: noch zu wenige Messwerte für eine Aussage (die Messung läuft nur, solange die App oder der Dienst aktiv ist).");
            else
            {
                sb.AppendLine(s.Outages == 0 ? "Internet: keine Aussetzer." : $"Internet: {s.Outages} Aussetzer, zusammen {DeviceWatch.Fmt(s.OutageTime)}.");
                sb.AppendLine($"Antwortzeit: Ø {s.AvgMs:0} ms, 95 % unter {s.P95Ms:0} ms, Verlust {s.LossNetPct:0.0} %." + (s.LossGwPct > 1 ? $" Zur FRITZ!Box gingen {s.LossGwPct:0.0} % der Messungen verloren (lokales Problem?)." : ""));
            }
        }
        var down = ev.Where(e => e.Kind == "Verbindung" && e.Warn).ToList();
        foreach (var e in down.Take(5)) sb.AppendLine($"  • {e.T:ddd HH:mm}: {e.Title}");
        var miss = ev.Where(e => e.Kind == "Gerät" && e.Warn && !e.Title.StartsWith("Neues Gerät")).ToList();
        sb.AppendLine(miss.Count == 0 ? "Geräte: keine ungewöhnlichen Ausfälle." : $"Geräte: {miss.Count} Meldung(en):");
        foreach (var e in miss.Take(6)) sb.AppendLine($"  • {e.T:ddd HH:mm}: {e.Title}");
        if (dw != null)
        {
            var nw = dw.NewSince(from);
            if (nw.Count > 0) sb.AppendLine($"Neue Geräte im Netz: {string.Join(", ", nw.Take(8).Select(r => r.Name))}{(nw.Count > 8 ? " …" : "")}. Unbekannte Geräte bitte prüfen.");
        }
        var other = ev.Where(e => e.Kind is not ("Verbindung" or "Gerät") && e.Warn).ToList();
        if (other.Count > 0) sb.AppendLine($"Weitere Warnungen: {other.Count}.");
        foreach (var x in extra ?? Array.Empty<string>()) sb.AppendLine(x);
        return sb.ToString().TrimEnd();
    }

    /// <summary>Fällig, wenn es Montag ab 08:00 ist (oder später in der Woche, falls verpasst) und diese Woche noch nichts gesendet wurde.</summary>
    public static bool Due(DateTime now, DateTime lastSent)
    {
        int back = ((int)now.DayOfWeek + 6) % 7;                       // Tage seit Montag
        var monday8 = now.Date.AddDays(-back).AddHours(8);
        return now >= monday8 && lastSent < monday8;
    }
}

/// <summary>Idee 10: Anwesenheit. Wenn alle Anwesenheits-Geräte (Handys) weg sind, weist die App auf offene Fenster und hoch eingestellte Heizung hin.</summary>
public static class PresenceHints
{
    public static WatchEvent? Away(IEnumerable<SmartDevice> smart, DateTime now, int minutes)
    {
        var list = smart.ToList();
        var win = list.Where(d => d.HasThermostat && d.IsPresent && d.WindowOpen).Select(d => d.DisplayName).ToList();
        var heat = list.Where(d => d.HasThermostat && d.IsPresent && d.TSoll is >= 21).Select(d => $"{d.DisplayName} {d.TSoll:0.#} °C").ToList();
        if (win.Count == 0 && heat.Count == 0) return null;
        return new WatchEvent(now, "Anwesenheit", win.Count > 0 ? "Alle sind weg, aber Fenster sind offen" : "Alle sind weg, die Heizung läuft normal",
            $"Alle Anwesenheits-Handys sind seit {minutes} Minuten nicht im WLAN. " + (win.Count > 0 ? "Offene Fenster: " + string.Join(", ", win.Take(5)) + ". " : "") +
            (heat.Count > 0 ? "Heizung steht hoch: " + string.Join(", ", heat.Take(5)) + " (Spartipp: absenken, solange niemand da ist)." : ""), win.Count > 0);
    }
}
