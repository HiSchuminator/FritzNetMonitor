using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace FritzNetMonitor;

public record Finding(int Sev, string Area, string Text);   // Sev: 0 ok, 1 Hinweis, 2 Warnung, 3 Problem

/// <summary>Regelbasierte Problemanalyse (ohne KI) und Faktenzusammenstellung für die Ollama-Auswertung.</summary>
public static class Diagnose
{
    static string Fmt(TimeSpan t) => t.TotalHours >= 1 ? $"{(int)t.TotalHours} h {t.Minutes} min" : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes} min" : $"{(int)t.TotalSeconds} s";

    public static List<Finding> Rules(WanInfo? wan, IReadOnlyList<NetDevice> net, IReadOnlyList<SmartDevice> smart)
    {
        var f = new List<Finding>();
        var now = DateTime.Now;

        // ---- Internet ----
        if (wan != null && wan.Status.Length > 0)
        {
            if (!wan.Connected) f.Add(new(3, "Internet", $"Die Internetverbindung ist getrennt ({wan.Status}{(wan.LastError is "" or "ERROR_NONE" ? "" : ", " + wan.LastError)})."));
            else if (wan.UptimeSec is long u && u < 3600) f.Add(new(1, "Internet", $"Die Verbindung besteht erst seit {Fmt(TimeSpan.FromSeconds(u))} – es gab kurz zuvor eine Neueinwahl."));
        }
        var inet = EventLog.All.Where(e => e.Kind == "Internet" && e.T >= now.AddDays(-7)).OrderBy(e => e.T).ToList();
        int outages = inet.Count(e => e.Bad);
        if (outages > 0)
        {
            TimeSpan tot = TimeSpan.Zero;
            for (int i = 0; i + 1 < inet.Count; i++) if (inet[i].Bad && !inet[i + 1].Bad) tot += inet[i + 1].T - inet[i].T;
            f.Add(new(outages >= 4 ? 3 : 2, "Internet", $"{outages} Internet-Ausfälle in den letzten 7 Tagen" + (tot > TimeSpan.Zero ? $" (zusammen {Fmt(tot)})" : "") + ". Die Uhrzeiten stehen unter „Ereignisse“ und taugen als Beleg für den Anbieter."));
        }

        // ---- Kabel (DOCSIS) ----
        var dx = wan?.Docsis;
        if (dx != null && dx.Available)
        {
            var dsP = dx.Ds.Select(c => c.Power).Where(x => x != null).Select(x => x!.Value).ToList();
            var usP = dx.Us.Select(c => c.Power).Where(x => x != null).Select(x => x!.Value).ToList();
            var mer = dx.Ds.Select(c => c.Quality).Where(x => x != null).Select(x => x!.Value).ToList();
            if (dsP.Count > 0 && (dsP.Min() < -10 || dsP.Max() > 10)) f.Add(new(2, "Kabel", $"Downstream-Pegel außerhalb von −10 … +10 dBmV ({dsP.Min():0.#} … {dsP.Max():0.#}). Hausanschluss/Verstärker durch den Kabelanbieter prüfen lassen."));
            if (usP.Count > 0 && usP.Max() > 52) f.Add(new(2, "Kabel", $"Upstream-Pegel hoch ({usP.Max():0.#} dBmV, Richtwert bis ca. 52). Das deutet auf Dämpfung auf der Leitung hin."));
            if (mer.Count > 0 && mer.Min() < 27) f.Add(new(3, "Kabel", $"Schlechteste Signalqualität nur {mer.Min():0.#} dB (unter ca. 27 dB drohen Aussetzer)."));
            else if (mer.Count > 0 && mer.Min() < 30) f.Add(new(2, "Kabel", $"Signalqualität grenzwertig (schlechtester Kanal {mer.Min():0.#} dB)."));
            // Fehlerzähler: Zuwachs in den letzten 24 Stunden
            long unc = 0, prev = -1;
            foreach (var s in History.All.Where(s => s.T >= now.AddHours(-24) && s.Uncorr != null).OrderBy(s => s.T))
            { if (prev >= 0 && s.Uncorr!.Value > prev) unc += s.Uncorr.Value - prev; prev = s.Uncorr!.Value; }
            if (unc >= 500) f.Add(new(3, "Kabel", $"{unc:N0} neue nicht korrigierbare Fehler in 24 Stunden – deutliche Störungen auf der Leitung."));
            else if (unc > 0) f.Add(new(1, "Kabel", $"{unc:N0} neue nicht korrigierbare Fehler in 24 Stunden (gering)."));
            if (f.All(x => x.Area != "Kabel")) f.Add(new(0, "Kabel", "Pegel und Signalqualität liegen im üblichen Bereich."));
            f.AddRange(CableTrend.Findings());
        }

        // ---- Geschwindigkeit ----
        var sp = SpeedTest.All.OrderByDescending(s => s.T).FirstOrDefault();
        if (sp != null && wan?.MaxDown is long md && md > 0)
        {
            double box = md / 1e6;
            if (sp.Down < box * 0.5) f.Add(new(2, "Tempo", $"Letzter Test: {sp.Down:0} Mbit/s bei {box:0} Mbit/s Anschlussrate ({sp.T:dd.MM. HH:mm}). Per WLAN ist das oft normal – zum Gegenprüfen per LAN-Kabel messen."));
            if (sp.PingMs > 60) f.Add(new(1, "Tempo", $"Hohe Latenz im letzten Test ({sp.PingMs:0} ms) – Videocalls und Spiele können ruckeln."));
        }

        // ---- WLAN ----
        var wl = net.Where(d => d.IsOnline && d.Signal != null).ToList();
        foreach (var d in wl.Where(d => d.Signal < 40).OrderBy(d => d.Signal))
        {
            double? avg = RecentSignal(d.Key);
            f.Add(new(avg is double a && a < 40 ? 2 : 1, "WLAN", $"{d.DisplayName}{(d.Room.Length > 0 ? " (" + d.Room + ")" : "")}: Signal {d.Signal} % auf {d.Band}" + (avg is double a2 && a2 < 40 ? " – dauerhaft schwach, Standort ändern oder Repeater/Mesh ergänzen." : " – aktuell schwach.")));
        }
        int slow24 = wl.Count(d => d.Band.StartsWith("2") && d.Signal >= 60);
        if (slow24 > 0) f.Add(new(1, "WLAN", $"{slow24} Gerät(e) nutzen 2,4 GHz trotz gutem Signal – wenn möglich auf 5 GHz wechseln lassen (schneller, weniger Störungen)."));
        if (wl.Count(d => d.Band.StartsWith("2")) >= 12) f.Add(new(1, "WLAN", "Viele Geräte auf 2,4 GHz – das Band ist leicht überlastet, abends kann es spürbar langsamer werden."));

        // ---- Geräte ----
        var flaky = EventLog.All.Where(e => e.Kind == "Gerät" && e.Bad && e.T >= now.AddDays(-7))
            .GroupBy(e => e.Text.Replace(" offline", "")).Where(g => g.Count() >= 4).OrderByDescending(g => g.Count()).Take(5);
        foreach (var g in flaky) f.Add(new(2, "Geräte", $"{g.Key} war in 7 Tagen {g.Count()}× offline – instabile Verbindung (Strom sparen, WLAN-Reichweite, Kabel?)."));
        foreach (var d in net.Where(d => d.IsImportant && !d.IsOnline)) f.Add(new(2, "Geräte", $"Wichtiges Gerät offline: {d.DisplayName}."));
        foreach (var s in smart.Where(s => !s.IsPresent)) f.Add(new(2, "Smart Home", $"{s.Name} ist nicht erreichbar."));
        foreach (var s in smart.Where(s => s.IsPresent && s.BatteryLow)) f.Add(new(1, "Smart Home", $"{s.Name}: Batterie schwach."));

        if (f.Count == 0) f.Add(new(0, "Gesamt", "Keine Auffälligkeiten gefunden."));
        f.AddRange(HeatRules.Findings(smart));
        f.AddRange(Cause.Findings(net));
        f.AddRange(Extras.DeviceUpdateFindings(net));
        f.AddRange(Extras.SecurityFindings());
        if (wan != null && !wan.Connected) f.Add(new(3, "Störung", Outage.Analyze(wan, null).Headline));
        return f.OrderByDescending(x => x.Sev).ToList();
    }

    static double? RecentSignal(string key)
    {
        var v = History.All.OrderByDescending(s => s.T).Take(12).Select(s => s.Sig != null && s.Sig.TryGetValue(key, out var x) ? (double?)x : null)
            .Where(x => x != null).Select(x => x!.Value).ToList();
        return v.Count >= 6 ? v.Average() : null;
    }

    /// <summary>Kompakte Faktenliste für die KI. Enthält keine MAC-Adressen und keine öffentliche IP.</summary>
    public static string Facts(WanInfo? wan, IReadOnlyList<NetDevice> net, IReadOnlyList<SmartDevice> smart, List<Finding> rules)
    {
        var sb = new StringBuilder();
        var now = DateTime.Now;
        sb.AppendLine($"Stand: {now:dd.MM.yyyy HH:mm}");
        if (wan != null && wan.Status.Length > 0)
        {
            sb.AppendLine($"Internet: {(wan.Connected ? "verbunden" : "GETRENNT")}, Zugang {wan.AccessType}, Leitung {wan.LinkStatus}" + (wan.UptimeSec is long u ? $", online seit {Fmt(TimeSpan.FromSeconds(u))}" : ""));
            if (wan.MaxDown != null) sb.AppendLine($"Anschlussrate: {wan.MaxDown / 1e6:0} Mbit/s Down, {(wan.MaxUp ?? 0) / 1e6:0} Mbit/s Up");
        }
        var dx = wan?.Docsis;
        if (dx != null && dx.Available)
        {
            string R(IEnumerable<double?> v) { var l = v.Where(x => x != null).Select(x => x!.Value).ToList(); return l.Count == 0 ? "?" : $"{l.Min():0.#}…{l.Max():0.#}"; }
            sb.AppendLine($"Kabel: {dx.Ds.Count} Downstream-Kanäle, Pegel {R(dx.Ds.Select(c => c.Power))} dBmV, Signalqualität {R(dx.Ds.Select(c => c.Quality))} dB; {dx.Us.Count} Upstream-Kanäle, Pegel {R(dx.Us.Select(c => c.Power))} dBmV; nicht korrigierbare Fehler gesamt {dx.Ds.Sum(c => c.NonCorrErr ?? 0):N0}");
        }
        var on = net.Where(d => d.IsOnline).ToList();
        sb.AppendLine($"Geräte: {on.Count} online, {net.Count - on.Count} offline");
        var wl = on.Where(d => d.Signal != null).OrderBy(d => d.Signal).ToList();
        if (wl.Count > 0)
        {
            sb.AppendLine($"WLAN direkt an der Box: {wl.Count} Geräte ({wl.Count(d => d.Band.StartsWith("2"))}× 2,4 GHz, {wl.Count(d => d.Band.StartsWith("5"))}× 5 GHz). Schwächste:");
            foreach (var d in wl.Take(6)) sb.AppendLine($"- {d.DisplayName} ({(d.Room.Length > 0 ? d.Room : "ohne Raum")}): {d.Signal} % auf {d.Band}, Rate {d.WlanSpeed}");
        }
        var sp = SpeedTest.All.OrderByDescending(s => s.T).Take(3).ToList();
        foreach (var s in sp) sb.AppendLine($"Speedtest {s.T:dd.MM. HH:mm}: Down {s.Down:0} Mbit/s, Up {s.Up:0} Mbit/s, Ping {s.PingMs:0} ms");
        var ev = EventLog.All.Where(e => e.T >= now.AddDays(-7) && e.Bad).OrderByDescending(e => e.T).Take(15).ToList();
        if (ev.Count > 0) { sb.AppendLine("Ereignisse der letzten 7 Tage (neueste zuerst):"); foreach (var e in ev) sb.AppendLine($"- {e.T:dd.MM. HH:mm} [{e.Kind}] {e.Text}"); }
        var offl = smart.Count(s => !s.IsPresent);
        if (smart.Count > 0) sb.AppendLine($"Smart Home: {smart.Count} Geräte, {offl} nicht erreichbar, {smart.Count(s => s.BatteryLow)} mit schwacher Batterie");
        sb.AppendLine("Automatische Vorab-Auswertung der App:");
        foreach (var r in rules) sb.AppendLine($"- [{new[] { "ok", "Hinweis", "Warnung", "Problem" }[r.Sev]}] {r.Area}: {r.Text}");
        return sb.ToString();
    }
}

/// <summary>Minimaler Ollama-Client (Standard: lokal, http://localhost:11434). Es werden nur die Fakten aus Diagnose.Facts gesendet.</summary>
public static class Ollama
{
    static readonly HttpClient Http = new() { Timeout = Timeout.InfiniteTimeSpan };
    public static string BaseUrl => (AppSettingsStore.Current.OllamaUrl.Trim().Length > 0 ? AppSettingsStore.Current.OllamaUrl.Trim() : "http://localhost:11434").TrimEnd('/');
    public static bool IsLocal => Uri.TryCreate(BaseUrl, UriKind.Absolute, out var u) && (u.IsLoopback || u.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase));

    const string System_ = "Du bist ein erfahrener Netzwerk-Techniker für Heimnetze mit FRITZ!Box und erklärst für Laien. Antworte auf Deutsch, knapp und konkret, und sprich den Nutzer mit „Sie“ an. " +
        "Nutze ausschließlich die gelieferten Messdaten, erfinde keine Werte und Geräte; fehlen Daten, sage das offen. " +
        "Die automatische Vorab-Auswertung der App ist verlässlich – widersprich ihr nicht ohne Grund. Nenne nur Ursachen, für die es Hinweise in den Daten gibt; gute Werte (z. B. ein schneller Speedtest) sind kein Problem. Gibt es keine Auffälligkeiten, sage das klar. " +
        "Gliedere die Antwort in: 1. Kurzfazit (1–2 Sätze), 2. Wahrscheinliche Ursachen (wahrscheinlichste zuerst, mit Bezug auf die Messwerte), 3. Konkrete nächste Schritte (nummeriert, einfachste zuerst), 4. Was zusätzlich zu messen oder zu beobachten wäre. " +
        "Gib keine Schritte an, die Daten löschen oder Sicherheitseinstellungen abschwächen. " +
        "Bei vielen nicht korrigierbaren Fehlern oder schlechten Kabelwerten an einem Kabelanschluss: Stecker, Antennendose und Splitter prüfen, dann den Kabelanbieter mit den Messwerten kontaktieren (die App kann dafür einen Provider-Bericht erstellen). " +
        "Empfiehl nur Messungen, die mit der FRITZ!Box oder der App möglich sind (z. B. Kabelsignal im Verlauf beobachten, Geschwindigkeitstest wiederholen); verlange keine Temperatur- oder Spannungsmessung.";

    public record OModel(string Name, long Size);

    public static async Task<List<OModel>> ModelsAsync()
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(4));
        var json = await Http.GetStringAsync(BaseUrl + "/api/tags", cts.Token);
        using var d = JsonDocument.Parse(json);
        return d.RootElement.GetProperty("models").EnumerateArray().Select(m => new OModel(m.GetProperty("name").GetString() ?? "", m.TryGetProperty("size", out var sz) ? sz.GetInt64() : 0)).Where(n => n.Name.Length > 0).ToList();
    }

    /// <summary>Lädt ein Modell herunter (wie "ollama pull"). Fortschritt: Text und Anteil 0..1 (falls bekannt).</summary>
    public static async Task PullAsync(string model, Action<string, double?> progress, CancellationToken ct)
    {
        var body = JsonSerializer.Serialize(new { name = model, stream = true });
        using var req = new HttpRequestMessage(HttpMethod.Post, BaseUrl + "/api/pull") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!resp.IsSuccessStatusCode) throw new Exception($"Ollama antwortete mit {(int)resp.StatusCode}: {(await resp.Content.ReadAsStringAsync(ct)).Trim()}");
        using var rd = new StreamReader(await resp.Content.ReadAsStreamAsync(ct));
        string? line;
        while ((line = await rd.ReadLineAsync(ct)) != null)
        {
            if (line.Length == 0) continue;
            using var j = JsonDocument.Parse(line);
            var r = j.RootElement;
            if (r.TryGetProperty("error", out var er)) throw new Exception(er.GetString());
            string status = r.TryGetProperty("status", out var st) ? st.GetString() ?? "" : "";
            double? frac = r.TryGetProperty("total", out var tt) && tt.ValueKind == JsonValueKind.Number && tt.GetInt64() > 0 && r.TryGetProperty("completed", out var cc) ? (double)cc.GetInt64() / tt.GetInt64() : null;
            progress(status, frac);
        }
    }

    public static async Task ChatAsync(string model, string facts, string question, Action<string> onText, CancellationToken ct, bool brief = false)
    {
        var user = "Messdaten meines Netzwerks:\n" + facts + "\n" + (question.Trim().Length > 0 ? "Mein Problem / meine Frage: " + question.Trim() : "Bitte werte die Daten aus und nenne die wichtigsten Auffälligkeiten.");
        var body = JsonSerializer.Serialize(new
        {
            model, stream = true,
            options = new { temperature = 0.2, num_ctx = brief ? 4096 : 8192 },
            messages = new[] { new { role = "system", content = System_ + (brief ? " Der PC ist leistungsschwach: Antworte besonders kurz (höchstens 150 Wörter) und nenne maximal 4 Schritte." : "") }, new { role = "user", content = user } }
        });
        using var req = new HttpRequestMessage(HttpMethod.Post, BaseUrl + "/api/chat") { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        using var resp = await Http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct);
        if (!resp.IsSuccessStatusCode) throw new Exception($"Ollama antwortete mit {(int)resp.StatusCode}: {(await resp.Content.ReadAsStringAsync(ct)).Trim()}");
        using var rd = new StreamReader(await resp.Content.ReadAsStreamAsync(ct));
        string? line;
        while ((line = await rd.ReadLineAsync(ct)) != null)
        {
            if (line.Length == 0) continue;
            using var d = JsonDocument.Parse(line);
            if (d.RootElement.TryGetProperty("error", out var er)) throw new Exception(er.GetString());
            if (d.RootElement.TryGetProperty("message", out var m) && m.TryGetProperty("content", out var c)) onText(c.GetString() ?? "");
        }
    }
}
