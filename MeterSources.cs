using System.Net.Http;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FritzNetMonitor;

/// <summary>
/// Stromzähler und Messgeräte im Heimnetz, die ihren aktuellen Verbrauch selbst im WLAN anbieten – ohne Konto, ohne Cloud:
/// Shelly (Gen1 und Gen2/3/4: Plug, 1PM, EM, 3EM, Pro), Tasmota-Geräte (auch Lesekopf „Hichi“ mit SML-Skript am Haushaltszähler).
/// Gefunden werden Geräte mit passendem Namen sowie von Hand eingetragene Adressen. Es wird nur gelesen, nie geschaltet.
/// Hinweis OBI Energy Tracker: spricht nur mit der eigenen Brücke und der OBI-Cloud (heyOBI-App), eine lokale Schnittstelle gibt es nicht.
/// </summary>
public static class MeterSources
{
    public static Func<string> IpsFn = () => "";
    static readonly Regex NameRx = new(@"shelly|tasmota|hichi|smartmeter|stromz[aä]hler|(?<![a-z0-9])(3em|em3|pm1)(?![a-z0-9])", RegexOptions.IgnoreCase);
    static readonly Dictionary<string, SmartDevice> _last = new();
    public static string LastError { get; private set; } = "";
    static readonly HttpClient Http = new(new SocketsHttpHandler { UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(2) }) { Timeout = TimeSpan.FromSeconds(4) };

    public static List<string> Candidates(IEnumerable<NetDevice> net)
    {
        var ips = new List<string>();
        foreach (var d in net) if (d.IsOnline && d.Ip.Length > 0 && NameRx.IsMatch(d.Name + " " + d.Model)) ips.Add(d.Ip);
        foreach (var x in IpsFn().Split(new[] { ',', ';', ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries)) ips.Add(x.Trim());
        return ips.Distinct().ToList();
    }

    static async Task<JsonElement?> GetAsync(string url)
    {
        try
        {
            using var r = await Http.GetAsync(url);
            if (!r.IsSuccessStatusCode) return null;
            using var d = JsonDocument.Parse(await r.Content.ReadAsStringAsync());
            return d.RootElement.Clone();
        }
        catch { return null; }
    }
    static double? Num(JsonElement e, params string[] path)
    {
        foreach (var p in path) { if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(p, out e)) return null; }
        return e.ValueKind == JsonValueKind.Number ? e.GetDouble() : null;
    }
    static JsonElement? Obj(JsonElement e, params string[] path)
    {
        foreach (var p in path) { if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(p, out e)) return null; }
        return e;
    }
    static string Str(JsonElement e, string n) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";

    /// <summary>Liest ein Gerät. Liefert null, wenn es kein bekanntes Messgerät ist.</summary>
    public static async Task<SmartDevice?> ReadAsync(string ip)
    {
        string name = "", model = "", id = ip.Replace('.', '-'), kind;
        double? w = null;
        // Shelly: /shelly antwortet ohne Anmeldung; „gen“ gibt es ab Gen2
        var sh = await GetAsync($"http://{ip}/shelly");
        if (sh is JsonElement s0 && s0.ValueKind == JsonValueKind.Object)
        {
            kind = "Shelly";
            bool gen2 = s0.TryGetProperty("gen", out _);
            model = Str(s0, gen2 ? "model" : "type"); if (model.Length == 0) model = Str(s0, "app");
            var mac = Str(s0, "mac"); if (mac.Length > 0) id = mac.ToLowerInvariant();
            if (gen2)
            {
                var st = await GetAsync($"http://{ip}/rpc/Shelly.GetStatus");
                if (st is JsonElement s2) { double sum = 0; bool any = false; foreach (var pr in s2.EnumerateObject()) if ((pr.Name.StartsWith("switch:") || pr.Name.StartsWith("pm1:")) && Num(pr.Value, "apower") is double a) { sum += a; any = true; } else if (pr.Name.StartsWith("em:") && Num(pr.Value, "total_act_power") is double t) { sum += t; any = true; } else if (pr.Name.StartsWith("em1:") && Num(pr.Value, "act_power") is double ea) { sum += ea; any = true; } if (any) w = sum; }
                if (await GetAsync($"http://{ip}/rpc/Shelly.GetDeviceInfo") is JsonElement di) name = Str(di, "name");
            }
            else
            {
                var st = await GetAsync($"http://{ip}/status");
                if (st is JsonElement s1)
                {
                    double sum = 0; bool any = false;
                    if (Obj(s1, "meters") is JsonElement ms && ms.ValueKind == JsonValueKind.Array) foreach (var m in ms.EnumerateArray()) if (Num(m, "power") is double p) { sum += p; any = true; }
                    if (!any && Obj(s1, "emeters") is JsonElement em && em.ValueKind == JsonValueKind.Array) foreach (var m in em.EnumerateArray()) if (Num(m, "power") is double p) { sum += p; any = true; }
                    if (any) w = sum;
                }
            }
        }
        else
        {
            // Tasmota: Status 10 enthält die Sensorwerte (ENERGY bei Steckdosen, SML/… beim Lesekopf am Haushaltszähler)
            var ts = await GetAsync($"http://{ip}/cm?cmnd=Status%2010");
            if (ts is not JsonElement t0 || Obj(t0, "StatusSNS") is not JsonElement sns) return null;
            kind = "Tasmota"; model = "Tasmota";
            if (Obj(sns, "ENERGY") is JsonElement en) w = Num(en, "Power");
            if (w == null) foreach (var pr in sns.EnumerateObject()) if (pr.Value.ValueKind == JsonValueKind.Object) { w = Num(pr.Value, "Power_curr") ?? Num(pr.Value, "Power") ?? Num(pr.Value, "Leistung") ?? Num(pr.Value, "Watt"); if (w != null) break; }
            if (await GetAsync($"http://{ip}/cm?cmnd=DeviceName") is JsonElement dn) name = Str(dn, "DeviceName");
            if (name.Length == 0 && await GetAsync($"http://{ip}/cm?cmnd=Status") is JsonElement st0 && Obj(st0, "Status") is JsonElement st1) { name = Str(st1, "DeviceName"); if (name.Length == 0 && st1.TryGetProperty("FriendlyName", out var fn) && fn.ValueKind == JsonValueKind.Array && fn.GetArrayLength() > 0) name = fn[0].GetString() ?? ""; }
        }
        if (w == null) return null;
        return new SmartDevice
        {
            Ain = "meter-" + id, Name = name.Length > 0 ? name : kind + " " + ip, Radio = "WLAN (Zähler)", Type = "Stromzähler", Product = (kind + " " + model).Trim(), Manufacturer = kind,
            IsPresent = true, HasSwitch = false, SwitchOn = null, PowerW = w, Caps = Cap.PowerMeter, Values = $"{w:0.#} W", Note = ""
        }.With(("IP-Adresse", ip), ("Weboberfläche", "http://" + ip), ("Typ", kind), ("Modell", model), ("Kennung", id), ("Auslesen", "nur lesend, alle paar Sekunden über das Heimnetz"));
    }

    public static async Task<List<SmartDevice>> PollAsync(IEnumerable<NetDevice> net)
    {
        var ips = Candidates(net); var res = new List<SmartDevice>();
        if (ips.Count == 0) { LastError = ""; return res; }
        var all = await Task.WhenAll(ips.Select(async ip => { try { return (ip, d: await ReadAsync(ip)); } catch { return (ip, d: (SmartDevice?)null); } }));
        var bad = new List<string>();
        foreach (var (ip, d) in all)
        {
            if (d != null) { _last[d.Ain] = d; res.Add(d); }
            else if (_last.Values.FirstOrDefault(x => x.Ain.EndsWith(ip.Replace('.', '-'))) is { } old) res.Add(new SmartDevice { Ain = old.Ain, Name = old.Name, Radio = old.Radio, Type = old.Type, Product = old.Product, Manufacturer = old.Manufacturer, IsPresent = false, HasSwitch = false, Caps = Cap.None });
            else bad.Add(ip);
        }
        LastError = bad.Count > 0 ? "Kein bekannter Zähler unter: " + string.Join(", ", bad) : "";
        return res;
    }
}
