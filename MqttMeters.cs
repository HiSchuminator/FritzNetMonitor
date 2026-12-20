using System.IO;
using System.Net.Security;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;

namespace FritzNetMonitor;

/// <summary>
/// Empfang von Zähler- und Messwerten über MQTT (Standard für Smart-Home-Geräte): liest von einem MQTT-Server im Heimnetz (z. B. Mosquitto, Home Assistant),
/// zu dem Geräte ihre Werte senden – etwa Tasmota/Hichi, Shelly mit MQTT oder ein auf einen eigenen Server umgestellter OBI Energy Tracker.
/// Es wird nur gelesen (abonniert), nie gesendet. Jedes Thema mit Messwerten wird zu einem Zähler in der Smart-Home-Liste.
/// </summary>
public static class MqttMeters
{
    public sealed record Msg(DateTime At, string Payload);
    public static string Status { get; private set; } = "";
    static readonly Dictionary<string, Msg> _msgs = new();
    static readonly Dictionary<string, (DateTime at, double wh)> _prevEnergy = new();
    static readonly Dictionary<string, double> _derivedW = new();
    static CancellationTokenSource? _cts; static string _cfgKey = "";

    public sealed record Config(string Server, string User, string Password, string Topics, bool Insecure, double EnergyToWh);

    // ---------- minimaler MQTT-3.1.1-Client ----------
    static byte[] Str(string s) { var b = Encoding.UTF8.GetBytes(s); return new[] { (byte)(b.Length >> 8), (byte)b.Length }.Concat(b).ToArray(); }
    static byte[] Packet(byte head, byte[] body)
    {
        var l = new List<byte> { head }; int n = body.Length;
        do { int d = n % 128; n /= 128; if (n > 0) d |= 128; l.Add((byte)d); } while (n > 0);
        l.AddRange(body); return l.ToArray();
    }
    static async Task<byte[]> ReadExact(Stream s, int n, CancellationToken ct)
    {
        var b = new byte[n]; int o = 0;
        while (o < n) { int r = await s.ReadAsync(b.AsMemory(o, n - o), ct); if (r == 0) throw new IOException("Verbindung beendet."); o += r; }
        return b;
    }
    static async Task<(byte head, byte[] body)> ReadPacket(Stream s, CancellationToken ct)
    {
        var h = (await ReadExact(s, 1, ct))[0]; int mul = 1, len = 0; byte d;
        do { d = (await ReadExact(s, 1, ct))[0]; len += (d & 127) * mul; mul *= 128; } while ((d & 128) != 0 && mul <= 128 * 128 * 128 * 128);
        return (h, len > 0 ? await ReadExact(s, len, ct) : Array.Empty<byte>());
    }

    static (string host, int port, bool tls) ParseServer(string server)
    {
        var s = server.Trim(); bool tls = false;
        if (s.StartsWith("mqtts://", StringComparison.OrdinalIgnoreCase)) { tls = true; s = s[8..]; } else if (s.StartsWith("mqtt://", StringComparison.OrdinalIgnoreCase)) s = s[7..];
        s = s.TrimEnd('/'); int port = tls ? 8883 : 1883;
        var i = s.LastIndexOf(':'); if (i > 0 && int.TryParse(s[(i + 1)..], out var p)) { port = p; s = s[..i]; }
        if (port == 8883 || port == 8884) tls = true;
        return (s, port, tls);
    }

    static async Task<Stream> ConnectAsync(Config c, CancellationToken ct)
    {
        var (host, port, tls) = ParseServer(c.Server);
        var tcp = new TcpClient { NoDelay = true }; await tcp.ConnectAsync(host, port, ct);
        Stream st = tcp.GetStream();
        if (tls)
        {
            var ssl = new SslStream(st, false, (_, _, _, errs) => c.Insecure || errs == SslPolicyErrors.None);
            await ssl.AuthenticateAsClientAsync(host); st = ssl;
        }
        bool hasUser = c.User.Length > 0;
        var flags = (byte)(0x02 | (hasUser ? 0x80 : 0) | (hasUser && c.Password.Length > 0 ? 0x40 : 0));
        var body = Str("MQTT").Concat(new byte[] { 4, flags, 0, 60 }).Concat(Str("FritzNetMonitor-" + Guid.NewGuid().ToString("N")[..8])).ToList();
        if (hasUser) body.AddRange(Str(c.User)); if (hasUser && c.Password.Length > 0) body.AddRange(Str(c.Password));
        await st.WriteAsync(Packet(0x10, body.ToArray()), ct);
        var (h, b) = await ReadPacket(st, ct);
        if ((h >> 4) != 2 || b.Length < 2) throw new IOException("Der Server hat nicht wie ein MQTT-Server geantwortet.");
        if (b[1] != 0) throw new UnauthorizedAccessException(b[1] switch { 4 or 5 => "Benutzer oder Kennwort wurden vom MQTT-Server abgelehnt.", 2 => "Der MQTT-Server hat die Kennung abgelehnt.", _ => $"Der MQTT-Server hat die Verbindung abgelehnt (Code {b[1]})." });
        var topics = c.Topics.Split(new[] { ',', ';', ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries);
        var sub = new List<byte> { 0, 1 }; foreach (var t in topics) { sub.AddRange(Str(t)); sub.Add(0); }
        await st.WriteAsync(Packet(0x82, sub.ToArray()), ct);
        return st;
    }

    static async Task LoopAsync(Config c, CancellationToken ct)
    {
        int wait = 3;
        while (!ct.IsCancellationRequested)
        {
            try
            {
                Status = "verbinde …";
                using var st = await ConnectAsync(c, ct); Status = "verbunden"; wait = 3;
                using var ping = CancellationTokenSource.CreateLinkedTokenSource(ct);
                _ = Task.Run(async () => { try { while (!ping.IsCancellationRequested) { await Task.Delay(30000, ping.Token); await st.WriteAsync(Packet(0xC0, Array.Empty<byte>()), ping.Token); } } catch { } });
                try
                {
                    while (!ct.IsCancellationRequested)
                    {
                        var (h, b) = await ReadPacket(st, ct);
                        if ((h >> 4) != 3) continue;                                   // nur PUBLISH
                        int qos = (h >> 1) & 3, tl = (b[0] << 8) | b[1]; var topic = Encoding.UTF8.GetString(b, 2, tl); int o = 2 + tl;
                        if (qos > 0) { var id = b[o..(o + 2)]; o += 2; if (qos == 1) await st.WriteAsync(Packet(0x40, id), ct); }
                        Accept(topic, Encoding.UTF8.GetString(b, o, b.Length - o), c);
                    }
                }
                finally { ping.Cancel(); }
            }
            catch (OperationCanceledException) { break; }
            catch (Exception ex) { Status = "Fehler: " + (ex is UnauthorizedAccessException or IOException ? ex.Message : ex.Message); }
            try { await Task.Delay(TimeSpan.FromSeconds(wait), ct); } catch { break; }
            wait = Math.Min(wait * 2, 120);
        }
    }

    static void Accept(string topic, string payload, Config c)
    {
        if (topic.Contains("/config", StringComparison.OrdinalIgnoreCase) && topic.StartsWith("homeassistant/", StringComparison.OrdinalIgnoreCase)) return;
        var now = DateTime.Now;
        lock (_msgs)
        {
            _msgs[topic] = new Msg(now, payload.Length > 20000 ? payload[..20000] : payload);
            var (p, e) = Extract(payload, topic);
            if (p == null && e is double ev)
            {
                // Nur Zählerstand (wie beim OBI-Lesekopf): Leistung aus dem Unterschied zweier Meldungen berechnen
                double wh = ev * c.EnergyToWh;
                if (_prevEnergy.TryGetValue(topic, out var pr) && (now - pr.at).TotalSeconds > 5 && wh >= pr.wh) _derivedW[topic] = (wh - pr.wh) / (now - pr.at).TotalHours;
                _prevEnergy[topic] = (now, wh);
            }
        }
    }

    static readonly string[] PowerKeys = { "power", "power_curr", "apower", "act_power", "total_act_power", "active_power", "leistung", "watt", "w", "p" };
    static readonly string[] EnergyKeys = { "energy", "total", "total_in", "total_act", "energy_total", "zaehlerstand", "counter" };

    /// <summary>Sucht in einer MQTT-Nachricht (JSON oder nackte Zahl) nach der aktuellen Leistung in Watt und einem Zählerstand.</summary>
    public static (double? watt, double? energy) Extract(string payload, string topic = "")
    {
        payload = payload.Trim(); double? w = null, e = null;
        if (payload.StartsWith("{"))
        {
            try { using var d = JsonDocument.Parse(payload); Walk(d.RootElement, 0, ref w, ref e); } catch { }
        }
        else if (double.TryParse(payload.Replace(',', '.'), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var v))
        {
            var last = topic.Split('/').Last().ToLowerInvariant();
            if (PowerKeys.Contains(last)) w = v; else if (EnergyKeys.Contains(last)) e = v;
        }
        return (w, e);
    }
    static void Walk(JsonElement el, int depth, ref double? w, ref double? e)
    {
        if (depth > 4 || el.ValueKind != JsonValueKind.Object) return;
        foreach (var p in el.EnumerateObject())
        {
            var k = p.Name.ToLowerInvariant();
            if (p.Value.ValueKind == JsonValueKind.Number) { if (w == null && PowerKeys.Contains(k)) w = p.Value.GetDouble(); else if (e == null && EnergyKeys.Contains(k)) e = p.Value.GetDouble(); }
            else if (p.Value.ValueKind == JsonValueKind.Object) Walk(p.Value, depth + 1, ref w, ref e);
        }
    }

    // ---------- Steuerung ----------
    public static void Configure(Config? c)
    {
        var key = c == null ? "" : string.Join("\n", c.Server, c.User, c.Password, c.Topics, c.Insecure, c.EnergyToWh);
        if (key == _cfgKey) return;
        _cfgKey = key; _cts?.Cancel(); _cts = null;
        lock (_msgs) { _msgs.Clear(); _prevEnergy.Clear(); _derivedW.Clear(); }
        if (c == null || c.Server.Trim().Length == 0) { Status = ""; return; }
        _cts = new CancellationTokenSource(); var cts = _cts; _ = Task.Run(() => LoopAsync(c, cts.Token));
    }

    /// <summary>Zähler aus den zuletzt empfangenen Nachrichten. Themen ohne Leistungs- oder Zählerwert werden übergangen.</summary>
    public static List<SmartDevice> Devices(Func<string, string>? nameFor = null)
    {
        var list = new List<SmartDevice>(); var now = DateTime.Now;
        lock (_msgs)
            foreach (var (topic, m) in _msgs)
            {
                var (p, e) = Extract(m.Payload, topic);
                double? w = p ?? (_derivedW.TryGetValue(topic, out var dw) ? dw : null);
                if (w == null && e == null) continue;
                bool fresh = now - m.At < TimeSpan.FromMinutes(20);
                list.Add(new SmartDevice
                {
                    Ain = "mqtt-" + new string(topic.Select(ch => char.IsLetterOrDigit(ch) ? ch : '-').ToArray()).ToLowerInvariant(),
                    Name = nameFor?.Invoke(topic) ?? topic, Radio = "MQTT", Type = "Stromzähler", Product = "MQTT · " + topic, Manufacturer = "MQTT",
                    IsPresent = fresh, HasSwitch = false, PowerW = fresh ? w : null, Caps = w != null ? Cap.PowerMeter : Cap.None,
                    Values = w != null ? $"{w:0.#} W" + (p == null ? " (berechnet)" : "") : $"Zählerstand {e:0.###}", Note = e != null ? $"Zählerstand laut Gerät: {e:0.###}" : ""
                }.With(("Thema", topic), ("Letzte Meldung", m.At.ToString("dd.MM.yyyy HH:mm:ss")), ("Nachricht", m.Payload.Length > 400 ? m.Payload[..400] + " …" : m.Payload), ("Zählerstand laut Gerät", e != null ? $"{e:0.###}" : null), ("Leistung", p == null && w != null ? $"{w:0.#} W (aus dem Zählerstand berechnet)" : null)));
            }
        return list;
    }

    /// <summary>Für „Verbindung testen“: verbindet kurz und listet, welche Themen in den nächsten Sekunden eintreffen.</summary>
    public static async Task<string> TestAsync(Config c, int seconds = 12)
    {
        if (c.Server.Trim().Length == 0) return "Bitte zuerst die Adresse des MQTT-Servers eintragen.";
        var seen = new Dictionary<string, string>();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(seconds));
        try
        {
            using var st = await ConnectAsync(c, cts.Token);
            try
            {
                while (true)
                {
                    var (h, b) = await ReadPacket(st, cts.Token);
                    if ((h >> 4) != 3) continue;
                    int qos = (h >> 1) & 3, tl = (b[0] << 8) | b[1]; var topic = Encoding.UTF8.GetString(b, 2, tl); int o = 2 + tl;
                    if (qos > 0) { var id = b[o..(o + 2)]; o += 2; if (qos == 1) await st.WriteAsync(Packet(0x40, id), cts.Token); }
                    seen[topic] = Encoding.UTF8.GetString(b, o, b.Length - o);
                }
            }
            catch (OperationCanceledException) { }
            catch (IOException) when (seen.Count > 0) { }        // Server hat die Verbindung nach den Nachrichten beendet
        }
        catch (OperationCanceledException) { return "Keine Verbindung zum MQTT-Server (Zeitüberschreitung)."; }
        catch (Exception ex) { return "Verbindung fehlgeschlagen: " + ex.Message; }
        if (seen.Count == 0) return $"Verbunden. In {seconds} Sekunden ist keine Nachricht zu den Themen „{c.Topics}“ eingetroffen. Manche Geräte melden nur alle paar Minuten – dann später nochmal prüfen oder das Thema anpassen.";
        var sb = new StringBuilder($"Verbunden. Empfangen in {seconds} Sekunden:\n");
        foreach (var (t, pl) in seen.Take(12))
        {
            var (w, e) = Extract(pl, t);
            sb.AppendLine($"• {t}: " + (w != null ? $"{w:0.#} W" : e != null ? $"Zählerstand {e:0.###}" : "(keine Leistung/Zählerwerte erkannt)"));
        }
        if (seen.Count > 12) sb.AppendLine($"… und {seen.Count - 12} weitere Themen");
        return sb.ToString();
    }
}
