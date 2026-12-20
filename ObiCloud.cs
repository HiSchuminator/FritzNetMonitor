using System.Net.Http;
using System.Text;
using System.Text.Json;

namespace FritzNetMonitor;

/// <summary>
/// Inoffizieller, nur lesender Zugriff auf das OBI-Konto (heyOBI) des Energy Trackers: Anmeldung mit E-Mail und Kennwort des OBI-Kontos, danach Abfrage der Geräte und der Zählerverläufe.
/// OBI veröffentlicht diese Schnittstelle nicht; sie wurde von Dritten erforscht (github.com/atc1441/OBI_Energy_Tracker_Local_Cloud) und kann sich jederzeit ändern.
/// Die Zugangsdaten gehen ausschließlich an obi.de und die OBI-Server, nie an Dritte.
/// </summary>
public static class ObiCloud
{
    const string Login = "https://www.obi.de/regi/auth/api/public/login";
    const string Backend = "https://energy-tracking-backend.prod-eks.dbs.obi.solutions";
    static string Media(string res) => $"application/vnd.obi.companion.energy-tracking.{res}.v1+json";

    static HttpClient NewHttp() { var h = new HttpClient { Timeout = TimeSpan.FromSeconds(20) }; h.DefaultRequestHeaders.UserAgent.ParseAdd("heyOBI/1.0 (FritzNetMonitor)"); return h; }

    public static async Task<string> LoginAsync(HttpClient h, string email, string password)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, Login) { Content = new StringContent(JsonSerializer.Serialize(new { email, password, country = "DE" }), Encoding.UTF8, "application/json") };
        req.Headers.TryAddWithoutValidation("x-app-type", "b2c"); req.Headers.TryAddWithoutValidation("x-obi-locale", "de-DE");
        using var r = await h.SendAsync(req);
        var body = await r.Content.ReadAsStringAsync();
        if ((int)r.StatusCode is 400 or 401 or 403) throw new UnauthorizedAccessException("Anmeldung beim OBI-Konto abgelehnt – E-Mail oder Kennwort stimmen nicht.");
        if (!r.IsSuccessStatusCode) throw new HttpRequestException($"OBI-Anmeldung: HTTP {(int)r.StatusCode}");
        using var d = JsonDocument.Parse(body);
        return d.RootElement.TryGetProperty("token", out var t) && t.GetString() is { Length: > 0 } tk ? tk : throw new InvalidOperationException("OBI hat kein Anmelde-Token geliefert.");
    }

    public static async Task<string> GetAsync(HttpClient h, string token, string path, string resource)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, Backend + path);
        req.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token); req.Headers.TryAddWithoutValidation("Accept", Media(resource));
        using var r = await h.SendAsync(req);
        var body = await r.Content.ReadAsStringAsync();
        return r.IsSuccessStatusCode ? body : $"(HTTP {(int)r.StatusCode}) {Trim(body, 200)}";
    }
    static string Trim(string s, int n) => s.Length <= n ? s : s[..n] + " …";

    // ---------- laufende Abfrage ----------
    public static string LastError { get; private set; } = "";
    static string? _token; static string _tokenFor = ""; static DateTime _lastPoll; static List<SmartDevice> _last = new();
    static double? _kwhMonth; static DateTime _monthAt;
    public sealed record Pt(DateTime T, double V);

    /// <summary>Zählerverlauf (Rohwerte der Anzeige 1.8.0, hier als Wattstunden gelesen) eines Sensors im Zeitraum.</summary>
    public static async Task<List<Pt>> HistoryAsync(HttpClient h, string token, string bridge, string sensor, DateTime fromUtc, DateTime toUtc, string measure = "energy")
    {
        var hours = Math.Max(1, (int)Math.Ceiling((toUtc - fromUtc).TotalHours));
        var path = $"/historical-data/{Uri.EscapeDataString(bridge)}/{Uri.EscapeDataString(sensor)}/meter?duration={Uri.EscapeDataString(fromUtc.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'") + "/PT" + hours + "H")}&measures=energy,negative_energy";
        var body = await GetAsync(h, token, path, "historical-record");
        if (body.StartsWith("(HTTP")) throw new HttpRequestException("OBI: " + body);
        var l = new List<Pt>();
        using var d = JsonDocument.Parse(body);
        if (d.RootElement.ValueKind == JsonValueKind.Array)
            foreach (var e in d.RootElement.EnumerateArray())
                if ((!e.TryGetProperty("measure", out var ms0) || ms0.GetString() == measure) && e.TryGetProperty("time", out var t) && e.TryGetProperty("value", out var v) && v.ValueKind == JsonValueKind.Number && DateTime.TryParse(t.GetString(), null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var tm))
                    l.Add(new Pt(tm, v.GetDouble()));
        return l.OrderBy(x => x.T).ToList();
    }

    /// <summary>Aus dem Verlauf: aktuelle Leistung (Unterschied der letzten beiden Werte) und Verbrauch seit einem Zeitpunkt, in Wh.</summary>
    public static (double? watt, double? whSince, DateTime? last) Analyse(List<Pt> pts, DateTime sinceUtc)
    {
        if (pts.Count < 2) return (null, null, pts.Count == 1 ? pts[0].T : null);
        var a = pts[^2]; var b = pts[^1]; double? w = null;
        var hrs = (b.T - a.T).TotalHours;
        if (hrs > 0.02 && b.V >= a.V) w = (b.V - a.V) / hrs;
        var first = pts.FirstOrDefault(p => p.T >= sinceUtc) ?? pts[0];
        return (w, Math.Max(0, b.V - first.V), b.T);
    }

    /// <summary>Alle 5 Minuten höchstens eine Abfrage (der Lesekopf meldet ohnehin nur alle 5 Minuten). Liefert den Zähler als Smart-Home-Gerät.</summary>
    public static async Task<List<SmartDevice>> PollAsync(string email, string password)
    {
        if (email.Trim().Length == 0 || password.Length == 0) { LastError = ""; return new(); }
        if ((DateTime.Now - _lastPoll).TotalMinutes < 5 && _last.Count > 0) return _last;
        _lastPoll = DateTime.Now;
        try
        {
            using var h = NewHttp();
            for (int attempt = 0; ; attempt++)
            {
                if (_token == null || _tokenFor != email) { _token = await LoginAsync(h, email.Trim(), password); _tokenFor = email; }
                var bridges = await GetAsync(h, _token, "/bridges", "bridge");
                if (bridges.StartsWith("(HTTP 401") && attempt == 0) { _token = null; continue; }
                if (bridges.StartsWith("(HTTP")) throw new HttpRequestException("OBI: " + bridges);
                var res = new List<SmartDevice>(); var now = DateTime.UtcNow; var midnight = DateTime.Today.ToUniversalTime();
                using var d = JsonDocument.Parse(bridges);
                foreach (var b in d.RootElement.EnumerateArray())
                {
                    string bid = b.GetProperty("id").GetString() ?? ""; string blabel = b.TryGetProperty("label", out var bl) ? bl.GetString() ?? "" : "";
                    if (!b.TryGetProperty("sensors", out var sens)) continue;
                    foreach (var s in sens.EnumerateArray())
                    {
                        string sid = s.GetProperty("id").GetString() ?? ""; bool online = s.TryGetProperty("isOnline", out var on) && on.ValueKind == JsonValueKind.True;
                        var pts = await HistoryAsync(h, _token, bid, sid, midnight.AddHours(-1), now.AddHours(1));
                        var (w, whToday, last) = Analyse(pts, midnight);
                        if ((DateTime.Now - _monthAt).TotalMinutes > 60 || _kwhMonth == null)
                        {
                            try
                            {
                                var ms = new DateTime(DateTime.Today.Year, DateTime.Today.Month, 1).ToUniversalTime();
                                var mp = await HistoryAsync(h, _token, bid, sid, ms.AddHours(-1), now.AddHours(1));
                                var (_, whM, _) = Analyse(mp, ms); _kwhMonth = whM / 1000; _monthAt = DateTime.Now;
                            }
                            catch (Exception ex) { AppEnv.Log("OBI Monat: " + ex.Message); _monthAt = DateTime.Now; }
                        }
                        // Einspeisung (falls der Zähler sie meldet) und alle Angaben, die OBI zu Brücke und Sensor liefert
                        double? feedIn = null; try { var np = await HistoryAsync(h, _token, bid, sid, now.AddHours(-3), now.AddHours(1), "negative_energy"); if (np.Count > 0 && np[^1].V > 0) feedIn = np[^1].V; } catch { }
                        var det = new List<(string, string)>(); Flatten(b, "Brücke", det, new[] { "sensors", "outlets", "gasSensors" }); Flatten(s, "Sensor", det, Array.Empty<string>());
                        bool fresh = last != null && now - last.Value < TimeSpan.FromMinutes(25);
                        res.Add(new SmartDevice
                        {
                            Ain = "meter-obi-" + sid[..Math.Min(8, sid.Length)], Name = "OBI Energy Tracker" + (blabel.Length > 0 ? " " + blabel : ""), Radio = "OBI-Cloud", Type = "Stromzähler",
                            Product = "OBI Energy Tracker", Manufacturer = "OBI", IsPresent = online && fresh, HasSwitch = false, PowerW = fresh ? w : null, Caps = Cap.PowerMeter,
                            KwhToday = whToday / 1000, KwhMonth = _kwhMonth,
                            Values = (w != null ? $"{w:0} W" : "–") + (pts.Count > 0 ? $" · Zählerstand {pts[^1].V / 1000:0.0} kWh" : ""),
                            Note = last != null ? "Letzte Meldung: " + last.Value.ToLocalTime().ToString("HH:mm") + " Uhr (Zählerstand in Wh angenommen; Leistung aus dem Unterschied der letzten beiden Meldungen, alle 5 Minuten)" : ""
                        });
                        var dv = res[^1];
                        if (pts.Count > 0) dv.Details.Insert(0, ("Zählerstand Bezug (1.8.0)", $"{pts[^1].V / 1000:0.000} kWh  (Rohwert {pts[^1].V:0}, als Wh gelesen)"));
                        if (feedIn != null) dv.Details.Insert(1, ("Zählerstand Einspeisung (2.8.0)", $"{feedIn.Value / 1000:0.000} kWh"));
                        if (pts.Count > 1) dv.Details.Insert(0, ("Messwerte heute", $"{pts.Count} Meldungen seit Mitternacht"));
                        dv.Details.AddRange(det);
                    }
                }
                _last = res; LastError = ""; return res;
            }
        }
        catch (Exception ex) { LastError = ex.Message; _token = null; return _last; }
    }

    static readonly Dictionary<string, string> Labels = new(StringComparer.OrdinalIgnoreCase)
    {
        ["label"] = "Bezeichnung", ["wifiSSID"] = "WLAN", ["claimedAt"] = "Mit dem Konto verbunden seit", ["hardwareVersion"] = "Hardware-Version", ["firmwareVersion"] = "Firmware-Version",
        ["otaStatus"] = "Firmware-Update", ["otaProgress"] = "Update-Fortschritt", ["displayName"] = "Anzeigename", ["btChallengeId"] = "Bluetooth-Kennung", ["isOnline"] = "Online",
        ["batteryLevel"] = "Batterie (%)", ["uploadInterval"] = "Meldeintervall (Sekunden)", ["connectionStrength"] = "Verbindungsqualität", ["lastRecordReceivedAt"] = "Letzte Meldung",
        ["dataVisibleSince"] = "Daten sichtbar seit", ["createdAt"] = "Gerät registriert am", ["updatedAt"] = "Zuletzt geändert", ["description"] = "Beschreibung", ["model"] = "Modell", ["type"] = "Typ",
        ["thingName"] = "Gerätename (Cloud)", ["id"] = "Kennung"
    };
    static string Pretty(JsonElement v, string key)
    {
        if (v.ValueKind == JsonValueKind.True) return "Ja"; if (v.ValueKind == JsonValueKind.False) return "Nein";
        var s = v.ToString();
        if (key.EndsWith("At", StringComparison.Ordinal) && DateTime.TryParse(s, null, System.Globalization.DateTimeStyles.AdjustToUniversal | System.Globalization.DateTimeStyles.AssumeUniversal, out var dt)) return dt.ToLocalTime().ToString("dd.MM.yyyy HH:mm");
        return key switch { "otaStatus" when s == "NOT_UPDATING" => "kein Update aktiv", "connectionStrength" when s == "GOOD_CONNECTION" => "gut", "connectionStrength" when s == "MEDIUM_CONNECTION" => "mittel", "connectionStrength" when s == "BAD_CONNECTION" => "schwach", _ => s };
    }
    static void Flatten(JsonElement el, string prefix, List<(string, string)> into, string[] skip)
    {
        if (el.ValueKind != JsonValueKind.Object) return;
        foreach (var p in el.EnumerateObject())
        {
            if (skip.Contains(p.Name) || p.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined) continue;
            if (p.Value.ValueKind is JsonValueKind.Object) { Flatten(p.Value, prefix, into, skip); continue; }
            if (p.Value.ValueKind is JsonValueKind.Array) { if (p.Value.GetArrayLength() == 0) continue; into.Add((prefix + ": " + (Labels.TryGetValue(p.Name, out var la) ? la : p.Name), p.Value.GetArrayLength() + " Einträge")); continue; }
            into.Add((prefix + ": " + (Labels.TryGetValue(p.Name, out var l) ? l : p.Name), Pretty(p.Value, p.Name)));
        }
    }

    /// <summary>Für „Verbindung testen“: meldet an und zeigt gekürzt, was OBI zu Brücken und Sensoren liefert (für die Weiterentwicklung der Auswertung). Das Anmelde-Token wird nie angezeigt.</summary>
    public static async Task<string> TestAsync(string email, string password)
    {
        if (email.Trim().Length == 0 || password.Length == 0) return "Bitte zuerst E-Mail und Kennwort des OBI-Kontos eintragen.";
        try
        {
            using var h = NewHttp();
            var token = await LoginAsync(h, email.Trim(), password);
            var sb = new StringBuilder("✔ Anmeldung beim OBI-Konto hat geklappt.\n\n");
            var bridges = await GetAsync(h, token, "/bridges", "bridge");
            sb.AppendLine("Brücken: gefunden (Einzelheiten stehen schon fest).");
            try
            {
                using var d = JsonDocument.Parse(bridges);
                var arr = d.RootElement.ValueKind == JsonValueKind.Array ? d.RootElement : d.RootElement.TryGetProperty("items", out var it) ? it : d.RootElement.TryGetProperty("data", out var da) ? da : default;
                if (arr.ValueKind == JsonValueKind.Array && arr.GetArrayLength() > 0)
                {
                    var b0 = arr[0]; string id = b0.TryGetProperty("id", out var i) ? i.ToString() : b0.TryGetProperty("uuid", out var u) ? u.ToString() : "";
                    if (id.Length > 0 && b0.TryGetProperty("sensors", out var sens) && sens.ValueKind == JsonValueKind.Array && sens.GetArrayLength() > 0 && sens[0].TryGetProperty("id", out var sid))
                    {
                        string s0 = sid.GetString() ?? "", from = DateTime.UtcNow.AddHours(-6).ToString("yyyy-MM-dd'T'HH:00:00'Z'");
                        var one = await GetAsync(h, token, "/sensors/" + Uri.EscapeDataString(s0), "sensor");
                        sb.AppendLine("\nSensor (gekürzt):\n" + Trim(one, 500));
                        foreach (var seg in new[] { "meter" })
                        {
                            var hist = await GetAsync(h, token, $"/historical-data/{Uri.EscapeDataString(id)}/{Uri.EscapeDataString(s0)}/{seg}?duration={Uri.EscapeDataString(from + "/PT6H")}&measures=energy,negative_energy", "historical-record");
                            sb.AppendLine($"\nVerlauf „{seg}“ (letzte 6 Stunden, gekürzt):\n" + Trim(hist, 700));
                        }
                    }
                }
            }
            catch { }
            return sb.ToString();
        }
        catch (UnauthorizedAccessException ex) { return ex.Message; }
        catch (Exception ex) { return "OBI-Konto nicht erreichbar: " + ex.Message; }
    }
}
