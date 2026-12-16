using System.Net;
using System.Text;
using System.Text.Json;
using FritzNetMonitor;

namespace FritzNetMonitor.Service;

/// <summary>Einstellungen des Dienstes (config.json). Kennwort und ntfy-Thema trägt der Besitzer selbst ein.</summary>
public class Config
{
    public string Host { get; set; } = "fritz.box";
    public string User { get; set; } = "";
    public string Password { get; set; } = "";
    public string NtfyServer { get; set; } = "";       // z. B. http://192.168.178.50:8080 (eigener Server) oder https://ntfy.sh
    public string NtfyTopic { get; set; } = "";
    public int StatusPort { get; set; } = 8484;        // 0 = keine Statusseite
    public int PollSeconds { get; set; } = 120;
    public string DataDir { get; set; } = "data";
}

public static class Program
{
    internal static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(10) };

    public static async Task<int> Main(string[] args)
    {
        if (args.Contains("--selftest")) return SelfTest();
        var cfgPath = args.SkipWhile(a => a != "--config").Skip(1).FirstOrDefault() ?? Environment.GetEnvironmentVariable("FNM_CONFIG") ?? "config.json";
        if (!File.Exists(cfgPath))
        {
            Console.Error.WriteLine($"Keine Konfiguration gefunden: {cfgPath}\nKopieren Sie config.example.json nach config.json und tragen Sie FRITZ!Box-Benutzer und Kennwort ein.");
            return 2;
        }
        Config cfg;
        try { cfg = JsonSerializer.Deserialize<Config>(File.ReadAllText(cfgPath)) ?? new(); } catch (Exception ex) { Console.Error.WriteLine("config.json nicht lesbar: " + ex.Message); return 2; }
        if (cfg.User.Length == 0 || cfg.Password.Length == 0) { Console.Error.WriteLine("In config.json fehlen User und Password der FRITZ!Box."); return 2; }
        Directory.CreateDirectory(cfg.DataDir); AppEnv.LogPath = Path.Combine(cfg.DataDir, "service.log");
        using var cts = new CancellationTokenSource(); Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };
        AppDomain.CurrentDomain.ProcessExit += (_, _) => cts.Cancel();
        await new Runner(cfg).RunAsync(cts.Token);
        return 0;
    }

    /// <summary>Prüft Kernlogik und Meldeweg ohne FRITZ!Box und ohne Netzwerk (für die erste Installation auf dem NAS).</summary>
    static int SelfTest()
    {
        var dir = Path.Combine(Path.GetTempPath(), "fnm-svc-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(dir); int bad = 0;
        void Ck(string n, bool ok) { Console.WriteLine((ok ? "OK    " : "FEHLER ") + n); if (!ok) bad++; }
        try
        {
            var dw = new DeviceWatch(dir); var t0 = new DateTime(2026, 1, 1, 8, 0, 0);
            for (int i = 0; i < 400; i++) dw.Update(new[] { new NetDevice { Mac = "AA:BB:CC:00:00:01", Name = "NAS", IsOnline = true } }, t0.AddMinutes(i * 15));
            var now = t0.AddMinutes(400 * 15); dw.Update(new[] { new NetDevice { Mac = "AA:BB:CC:00:00:01", Name = "NAS", IsOnline = false } }, now);
            var ev = dw.Update(new[] { new NetDevice { Mac = "AA:BB:CC:00:00:01", Name = "NAS", IsOnline = false } }, now.AddHours(2.1));
            Ck("Gerätewächter meldet fehlendes Dauergerät", ev.Count == 1 && ev[0].Warn);
            var q = new NetQuality(dir, "fritz.box"); var qt = DateTime.Now.AddHours(-3); NetQuality.Sample S(int i, double? a) => new(qt.AddMinutes(i), 1, a, a);
            for (int i = 0; i < 100; i++) q.Add(S(i, 12)); q.Add(S(100, null)); q.Add(S(101, null)); var down = q.Add(S(102, null));
            Ck("Verbindungsqualität erkennt Aussetzer (Anbieter)", down.Count == 1 && down[0].Text.Contains("Anbieter"));
            var log = new WatchLog(dir); log.Add(down);
            Ck("Wochenbericht lässt sich erstellen", WeeklyReport.Build(DateTime.Now, log, q, dw).Contains("Wochenbericht"));
            Ck("Ereignisprotokoll speichert", new WatchLog(dir).All.Count == 1);
        }
        catch (Exception ex) { Console.WriteLine("FEHLER " + ex.Message); bad++; }
        finally { try { Directory.Delete(dir, true); } catch { } }
        Console.WriteLine(bad == 0 ? "Selbsttest bestanden." : $"{bad} Fehler.");
        return bad == 0 ? 0 : 1;
    }
}

/// <summary>Die Dauerschleife: jede Minute Verbindungsqualität, alle PollSeconds Geräteliste und Internetstatus, montags der Wochenbericht.</summary>
public class Runner
{
    readonly Config _c; readonly WatchLog _log; readonly DeviceWatch _dw; readonly NetQuality _nq; FritzClient _client;
    DateTime _lastPoll = DateTime.MinValue, _lastOk, _started = DateTime.Now; string _lastErr = ""; int _devs, _online; bool? _inet;
    readonly List<(DateTime T, string Title, string Text, bool Warn)> _pending = new(); readonly List<DateTime> _sent = new();
    string WeeklyFile => Path.Combine(_c.DataDir, "weekly.txt");

    public Runner(Config c)
    {
        _c = c; _log = new WatchLog(c.DataDir); _dw = new DeviceWatch(c.DataDir); _nq = new NetQuality(c.DataDir, c.Host);
        _client = new FritzClient(c.Host, c.User, c.Password);
    }

    public async Task RunAsync(CancellationToken ct)
    {
        AppEnv.Log($"Dienst gestartet. FRITZ!Box {_c.Host}, Abfrage alle {_c.PollSeconds} s, Meldungen an {(_c.NtfyServer.Length > 0 ? _c.NtfyServer : "(nicht eingerichtet)")}.");
        _ = Task.Run(() => StatusServerAsync(ct));
        await Notify(new WatchEvent(DateTime.Now, "Dienst", "Überwachung gestartet", $"Der Dienst läuft jetzt auf diesem Gerät und prüft {_c.Host}.", false));
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(60));
        try
        {
            do
            {
                try { await TickAsync(); } catch (Exception ex) { AppEnv.Log("Fehler im Durchlauf: " + ex.Message); }
            } while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException) { }
        AppEnv.Log("Dienst beendet.");
    }

    async Task TickAsync()
    {
        var now = DateTime.Now;
        await Publish(await _nq.ProbeAsync(now));
        if ((now - _lastPoll).TotalSeconds >= _c.PollSeconds - 5)
        {
            _lastPoll = now;
            try
            {
                var devs = await _client.GetNetworkDevicesAsync(); _devs = devs.Count; _online = devs.Count(d => d.IsOnline);
                await Publish(_dw.Update(devs, now)); _lastOk = now; _lastErr = "";
                try { var wan = await _client.GetWanAsync(); _inet = wan.Connected; } catch (Exception ex) { AppEnv.Log("Internetstatus: " + ex.Message); }
            }
            catch (Exception ex) { _lastErr = ex.Message; AppEnv.Log("FRITZ!Box-Abfrage fehlgeschlagen: " + ex.Message); }
        }
        DateTime last = DateTime.MinValue; try { if (File.Exists(WeeklyFile)) DateTime.TryParse(File.ReadAllText(WeeklyFile).Trim(), null, System.Globalization.DateTimeStyles.RoundtripKind, out last); } catch { }
        if (WeeklyReport.Due(now, last) && _nq.Samples.Count > 60)
        {
            var txt = WeeklyReport.Build(now, _log, _nq, _dw); File.WriteAllText(WeeklyFile, now.ToString("o"));
            AppEnv.Log("Wochenbericht erstellt"); await Notify(new WatchEvent(now, "Bericht", "FritzNetMonitor Wochenbericht", txt.Length > 900 ? txt[..900] + " …" : txt, false), true);
        }
        await FlushPending();
    }

    async Task Publish(IEnumerable<WatchEvent> evs) { var l = evs.ToList(); _log.Add(l); foreach (var e in l) await Notify(e); }

    async Task Notify(WatchEvent e, bool force = false)
    {
        AppEnv.Log($"[{e.Kind}] {e.Title}: {e.Text}");
        if (_c.NtfyServer.Length == 0 || _c.NtfyTopic.Length < 8) return;
        if (!force && !e.Warn && e.Kind != "Dienst" && !e.Title.Contains("wieder")) return;
        _sent.RemoveAll(t => now() - t > TimeSpan.FromHours(1)); if (_sent.Count >= 20 && !force) return; _sent.Add(now());
        if (!await Send(e.Title, e.Text, e.Warn)) { lock (_pending) if (_pending.Count < 15) _pending.Add((e.T, e.Title, e.Text, e.Warn)); }
    }
    static DateTime now() => DateTime.Now;

    async Task<bool> Send(string title, string text, bool warn)
    {
        try
        {
            var body = JsonSerializer.Serialize(new { topic = _c.NtfyTopic, title, message = text, priority = warn ? 4 : 3, tags = new[] { warn ? "warning" : "information_source" } });
            using var r = await Program.Http.PostAsync(_c.NtfyServer.TrimEnd('/'), new StringContent(body, Encoding.UTF8, "application/json"));
            return r.IsSuccessStatusCode;
        }
        catch (Exception ex) { AppEnv.Log("Meldung nicht gesendet: " + ex.Message); return false; }
    }

    /// <summary>Meldungen, die wegen fehlendem Internet nicht rausgingen (Internet-Ntfy-Server), werden nachgeschickt, sobald es wieder klappt.</summary>
    async Task FlushPending()
    {
        List<(DateTime T, string Title, string Text, bool Warn)> l; lock (_pending) { if (_pending.Count == 0) return; l = _pending.ToList(); }
        var txt = string.Join("\n", l.Select(x => $"{x.T:HH:mm} {x.Title}: {x.Text}")); if (txt.Length > 900) txt = txt[..900] + " …";
        if (await Send(l.Count == 1 ? l[0].Title : $"{l.Count} nachgesendete Meldungen", l.Count == 1 ? l[0].Text : txt, l.Any(x => x.Warn))) lock (_pending) _pending.Clear();
    }

    // ---------- Statusseite (nur lesend, nur im Heimnetz erreichbar machen!) ----------
    async Task StatusServerAsync(CancellationToken ct)
    {
        if (_c.StatusPort <= 0) return;
        try
        {
            var l = new HttpListener(); l.Prefixes.Add($"http://*:{_c.StatusPort}/");
            try { l.Start(); AppEnv.Log($"Statusseite: http://<Adresse dieses Geräts>:{_c.StatusPort}/"); }
            catch (HttpListenerException) { l.Close(); l = new HttpListener(); l.Prefixes.Add($"http://localhost:{_c.StatusPort}/"); l.Start(); AppEnv.Log($"Statusseite nur lokal: http://localhost:{_c.StatusPort}/ (für das ganze Heimnetz Adresse freigeben bzw. als root/Linux starten)"); }
            using var _ = ct.Register(() => { try { l.Stop(); } catch { } });
            while (!ct.IsCancellationRequested)
            {
                var ctx = await l.GetContextAsync();
                try
                {
                    bool api = ctx.Request.Url?.AbsolutePath == "/api";
                    var b = Encoding.UTF8.GetBytes(api ? Api() : Page()); ctx.Response.ContentType = api ? "application/json; charset=utf-8" : "text/html; charset=utf-8"; ctx.Response.OutputStream.Write(b);
                }
                catch { }
                finally { ctx.Response.Close(); }
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested) { AppEnv.Log("Statusseite nicht verfügbar: " + ex.Message); }
    }

    /// <summary>Maschinenlesbarer Status für die Android-App (nur Kennzahlen und Ereignistexte, keine Zugangsdaten).</summary>
    string Api()
    {
        var now = DateTime.Now; var s = _nq.Summarize(now.AddHours(-24), now);
        return JsonSerializer.Serialize(new
        {
            started = _started, lastOk = _lastOk == default ? (DateTime?)null : _lastOk, error = _lastErr, devices = _devs, online = _online, internet = _inet, version = "0.1.0",
            quality = new { samples = s.N, outages = s.Outages, outageMinutes = Math.Round(s.OutageTime.TotalMinutes), avgMs = s.AvgMs, p95Ms = s.P95Ms, lossNetPct = Math.Round(s.LossNetPct, 1), lossBoxPct = Math.Round(s.LossGwPct, 1) },
            events = _log.All.OrderByDescending(x => x.T).Take(20).Select(e => new { t = e.T, kind = e.Kind, title = e.Title, text = e.Text, warn = e.Warn }),
            weekly = WeeklyReport.Build(now, _log, _nq, _dw)
        });
    }

    static string H(string s) => WebUtility.HtmlEncode(s);
    string Page()
    {
        var now = DateTime.Now; var s = _nq.Summarize(now.AddHours(-24), now); var sb = new StringBuilder();
        sb.Append("<!doctype html><meta charset=utf-8><meta name=viewport content='width=device-width,initial-scale=1'><meta http-equiv=refresh content=60><title>FritzNetMonitor Dienst</title><style>body{font:15px system-ui;margin:24px;max-width:860px;color:#1b2430}h1{font-size:22px}h2{font-size:16px;margin-top:22px}.ok{color:#1f9d63}.bad{color:#e5484d}pre{background:#f4f6f9;padding:12px;border-radius:8px;white-space:pre-wrap}td{padding:2px 12px 2px 0}</style>");
        sb.Append("<h1>FritzNetMonitor – Dienst</h1>");
        sb.Append($"<p>Läuft seit {_started:dd.MM.yyyy HH:mm}. FRITZ!Box {H(_c.Host)}: " + (_lastErr.Length > 0 ? $"<span class=bad>Abfrage fehlgeschlagen ({H(_lastErr)})</span>" : _lastOk == default ? "noch nicht abgefragt" : $"<span class=ok>letzte Abfrage {_lastOk:HH:mm:ss}</span>") + $" · {_online} von {_devs} Geräten online · Internet: " + (_inet == null ? "unbekannt" : _inet == true ? "<span class=ok>verbunden</span>" : "<span class=bad>getrennt</span>") + "</p>");
        sb.Append("<h2>Verbindung, letzte 24 Stunden</h2>");
        sb.Append(s.N < 5 ? "<p>Noch zu wenige Messwerte.</p>" : $"<p>{(s.Outages == 0 ? "<span class=ok>Keine Aussetzer</span>" : $"<span class=bad>{s.Outages} Aussetzer, zusammen {H(DeviceWatch.Fmt(s.OutageTime))}</span>")} · Antwortzeit Ø {s.AvgMs:0} ms (95 % unter {s.P95Ms:0} ms) · Verlust {s.LossNetPct:0.0} %</p>");
        sb.Append("<h2>Letzte Ereignisse</h2><table>");
        foreach (var e in _log.All.OrderByDescending(x => x.T).Take(25)) sb.Append($"<tr><td>{e.T:dd.MM. HH:mm}</td><td class={(e.Warn ? "bad" : "ok")}>{H(e.Title)}</td><td>{H(e.Text)}</td></tr>");
        sb.Append("</table><h2>Wochenbericht (Vorschau)</h2><pre>" + H(WeeklyReport.Build(now, _log, _nq, _dw)) + "</pre>");
        return sb.ToString();
    }
}
