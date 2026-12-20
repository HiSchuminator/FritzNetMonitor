using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FritzNetMonitor;

/// <summary>
/// Lokaler Zugriff auf TP-Link-Tapo-Geräte (Steckdosen P100/P105/P110/P115, Steckdosenleiste P300, Lampen L…) über deren eigene
/// Schnittstelle im Heimnetz (Protokoll „KLAP“, ohne Cloud). Die Anmeldung erfolgt mit E-Mail und Kennwort des TP-Link-Kontos, wie in der Tapo-App.
/// Neue Tapo-Geräte werden automatisch gefunden, sobald sie im Heimnetz auftauchen und „Tapo“ oder eine Modellnummer im Namen tragen.
/// </summary>
public sealed class TapoKlap : ITapoClient
{
    readonly string _ip, _user, _pass;
    readonly HttpClient _http = new(new SocketsHttpHandler { UseCookies = false }) { Timeout = TimeSpan.FromSeconds(6) };
    string _cookie = ""; byte[]? _key, _sig, _iv; int _seq; DateTime _expires;
    readonly SemaphoreSlim _gate = new(1, 1);

    public TapoKlap(string ip, string user, string pass) { _ip = ip; _user = user; _pass = pass; }
    public void Dispose() { _http.Dispose(); _gate.Dispose(); }

    /// <summary>Erkennt ohne Anmeldung, ob unter der Adresse ein Tapo-/Kasa-Gerät mit KLAP lauscht: es antwortet auf den ersten Handshake immer mit 48 Byte.</summary>
    public static async Task<bool> ProbeAsync(string ip)
    {
        try
        {
            using var h = new HttpClient(new SocketsHttpHandler { UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(1.5) }) { Timeout = TimeSpan.FromSeconds(2.5) };
            using var r = await h.PostAsync($"http://{ip}/app/handshake1", new ByteArrayContent(RandomNumberGenerator.GetBytes(16)));
            return r.IsSuccessStatusCode && (await r.Content.ReadAsByteArrayAsync()).Length == 48;
        }
        catch { return false; }
    }

    static byte[] Cat(params byte[][] p) => p.SelectMany(x => x).ToArray();
    static byte[] Sha256(params byte[][] p) => SHA256.HashData(Cat(p));
    static byte[] Sha1(byte[] b) => SHA1.HashData(b);
    static byte[] Md5(byte[] b) => MD5.HashData(b);
    static byte[] U(string s) => Encoding.UTF8.GetBytes(s);
    static byte[] Be(int v) => new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };

    async Task<(byte[] body, string? cookie)> PostAsync(string path, byte[] data, bool withCookie)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"http://{_ip}{path}") { Content = new ByteArrayContent(data) };
        if (withCookie && _cookie.Length > 0) req.Headers.TryAddWithoutValidation("Cookie", _cookie);
        using var resp = await _http.SendAsync(req);
        if (!resp.IsSuccessStatusCode) throw new HttpRequestException($"HTTP {(int)resp.StatusCode}");
        string? ck = null;
        if (resp.Headers.TryGetValues("Set-Cookie", out var cs))
        {
            var raw = cs.FirstOrDefault(c => c.StartsWith("TP_SESSIONID", StringComparison.OrdinalIgnoreCase));
            if (raw != null) ck = raw.Split(';')[0];
            var to = cs.Select(c => Regex.Match(c, @"TIMEOUT=(\d+)")).FirstOrDefault(m => m.Success);
            _expires = DateTime.UtcNow.AddSeconds(Math.Max(60, (to != null ? int.Parse(to.Groups[1].Value) : 86400) - 60));
        }
        return (await resp.Content.ReadAsByteArrayAsync(), ck);
    }

    async Task HandshakeAsync()
    {
        _key = null; _cookie = "";
        var local = RandomNumberGenerator.GetBytes(16);
        var (r1, ck) = await PostAsync("/app/handshake1", local, false);
        if (r1.Length < 48) throw new InvalidOperationException("Unerwartete Antwort des Geräts (Firmware zu alt? Bitte in der Tapo-App aktualisieren).");
        if (ck != null) _cookie = ck;
        var remote = r1[..16]; var serverHash = r1[16..48];
        var u = U(_user); var p = U(_pass);
        // Neuere Firmware (v2): sha256(sha1(Name)+sha1(Kennwort)); ältere (v1): md5(md5(Name)+md5(Kennwort))
        var v2 = Sha256(Sha1(u), Sha1(p)); var v1 = Md5(Cat(Md5(u), Md5(p)));
        byte[] auth; bool isV2;
        if (serverHash.AsSpan().SequenceEqual(Sha256(local, remote, v2))) { auth = v2; isV2 = true; }
        else if (serverHash.AsSpan().SequenceEqual(Sha256(local, v1))) { auth = v1; isV2 = false; }
        else throw new UnauthorizedAccessException("Anmeldung abgelehnt – E-Mail oder Kennwort des TP-Link-Kontos stimmen nicht (Groß-/Kleinschreibung beachten).");
        await PostAsync("/app/handshake2", isV2 ? Sha256(remote, local, auth) : Sha256(remote, auth), true);
        var s = U("lsk"); _key = Sha256(s, local, remote, auth)[..16];
        var iv = Sha256(U("iv"), local, remote, auth); _iv = iv[..12]; _seq = (iv[28] << 24) | (iv[29] << 16) | (iv[30] << 8) | iv[31];
        _sig = Sha256(U("ldk"), local, remote, auth)[..28];
    }

    /// <summary>Ruft eine Methode des Geräts auf und liefert das „result“ (oder null, wenn das Gerät den Aufruf nicht kennt).</summary>
    public async Task<JsonElement?> CallAsync(string method, object? prms = null)
    {
        await _gate.WaitAsync();
        try
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (_key == null || DateTime.UtcNow > _expires) await HandshakeAsync();
                    unchecked { _seq++; }
                    int seq = _seq;
                    using var aes = Aes.Create(); aes.Key = _key!;
                    var plain = JsonSerializer.SerializeToUtf8Bytes(new { method, @params = prms, requestTimeMils = 0 });
                    var cipher = aes.EncryptCbc(plain, Cat(_iv!, Be(seq)), PaddingMode.PKCS7);
                    var sig = Sha256(_sig!, Be(seq), cipher);
                    var (resp, _) = await PostAsync("/app/request?seq=" + seq, Cat(sig, cipher), true);
                    if (resp.Length <= 32) throw new InvalidOperationException("Leere Antwort");
                    var json = aes.DecryptCbc(resp[32..], Cat(_iv!, Be(seq)), PaddingMode.PKCS7);
                    using var doc = JsonDocument.Parse(json);
                    int code = doc.RootElement.TryGetProperty("error_code", out var ec) ? ec.GetInt32() : 0;
                    if (code != 0) return null;
                    return doc.RootElement.TryGetProperty("result", out var r) ? r.Clone() : JsonDocument.Parse("{}").RootElement.Clone();
                }
                catch (UnauthorizedAccessException) { throw; }
                catch when (attempt == 0) { _key = null; }      // Sitzung abgelaufen o. Ä.: einmal neu anmelden
            }
        }
        finally { _gate.Release(); }
    }
}

/// <summary>Das Gerät lässt lokale Steuerung nicht zu (neuere Firmware: in der Tapo-App „Drittanbieter-Kompatibilität“ einschalten).</summary>
public sealed class TapoLocalDisabledException : Exception
{
    public TapoLocalDisabledException() : base("Das Gerät erlaubt keine lokale Steuerung. Bitte in der Tapo-App einschalten: Gerät öffnen → Zahnrad (Einstellungen) → „Drittanbieter-Kompatibilität“ → Ein. Danach hier erneut „Verbindung testen“.") { }
}

public interface ITapoClient : IDisposable
{
    Task<JsonElement?> CallAsync(string method, object? prms = null);
}

/// <summary>Älteres Tapo-Verfahren („securePassthrough“: RSA-Handshake, AES-verschlüsselte Aufrufe, Anmeldung mit Token) für Geräte mit älterer Firmware.</summary>
public sealed class TapoLegacy : ITapoClient
{
    readonly string _ip, _user, _pass;
    readonly HttpClient _http = new(new SocketsHttpHandler { UseCookies = false }) { Timeout = TimeSpan.FromSeconds(6) };
    string _cookie = "", _token = ""; byte[]? _key, _iv;
    readonly SemaphoreSlim _gate = new(1, 1);

    public TapoLegacy(string ip, string user, string pass) { _ip = ip; _user = user; _pass = pass; }
    public void Dispose() { _http.Dispose(); _gate.Dispose(); }

    /// <summary>Erkennt ohne Anmeldung ein Gerät mit dem älteren Verfahren: Webserver „SHIP“ antwortet auf einen ungültigen Handshake mit einem JSON-Fehlercode.</summary>
    public static async Task<bool> ProbeAsync(string ip)
    {
        try
        {
            using var h = new HttpClient(new SocketsHttpHandler { UseCookies = false, ConnectTimeout = TimeSpan.FromSeconds(1.5) }) { Timeout = TimeSpan.FromSeconds(2.5) };
            using var r = await h.PostAsync($"http://{ip}/app", new StringContent("{\"method\":\"handshake\",\"params\":{\"key\":\"x\"}}", Encoding.UTF8, "application/json"));
            var body = await r.Content.ReadAsStringAsync();
            return r.IsSuccessStatusCode && body.Contains("\"error_code\"") && r.Headers.Server.ToString().StartsWith("SHIP", StringComparison.OrdinalIgnoreCase);
        }
        catch { return false; }
    }

    async Task<JsonElement> PostAsync(string path, string json, bool withCookie)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"http://{_ip}{path}") { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        if (withCookie && _cookie.Length > 0) req.Headers.TryAddWithoutValidation("Cookie", _cookie);
        using var resp = await _http.SendAsync(req);
        if (!resp.IsSuccessStatusCode) throw new HttpRequestException($"HTTP {(int)resp.StatusCode}");
        if (resp.Headers.TryGetValues("Set-Cookie", out var cs) && cs.FirstOrDefault(c => c.StartsWith("TP_SESSIONID", StringComparison.OrdinalIgnoreCase)) is { } raw) _cookie = raw.Split(';')[0];
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return doc.RootElement.Clone();
    }

    async Task<JsonElement> SecureAsync(string innerJson, bool withToken)
    {
        using var aes = Aes.Create(); aes.Key = _key!;
        var enc = Convert.ToBase64String(aes.EncryptCbc(Encoding.UTF8.GetBytes(innerJson), _iv!, PaddingMode.PKCS7));
        var outer = JsonSerializer.Serialize(new { method = "securePassthrough", @params = new { request = enc } });
        var root = await PostAsync("/app" + (withToken ? "?token=" + _token : ""), outer, true);
        int code = root.TryGetProperty("error_code", out var ec) ? ec.GetInt32() : 0;
        if (code != 0) return JsonDocument.Parse($"{{\"error_code\":{code}}}").RootElement.Clone();
        var dec = aes.DecryptCbc(Convert.FromBase64String(root.GetProperty("result").GetProperty("response").GetString()!), _iv!, PaddingMode.PKCS7);
        using var d = JsonDocument.Parse(dec); return d.RootElement.Clone();
    }

    async Task HandshakeAsync()
    {
        _key = null; _cookie = ""; _token = "";
        using var rsa = RSA.Create(1024);
        var hs = await PostAsync("/app", JsonSerializer.Serialize(new { method = "handshake", @params = new { key = rsa.ExportSubjectPublicKeyInfoPem() }, requestTimeMils = 0 }), false);
        if (hs.TryGetProperty("error_code", out var hec) && hec.ValueKind == JsonValueKind.Number && hec.GetInt32() == 1003) throw new TapoLocalDisabledException();
        if (!hs.TryGetProperty("result", out var res) || !res.TryGetProperty("key", out var k)) throw new InvalidOperationException("Unerwartete Antwort beim Handshake.");
        var dec = rsa.Decrypt(Convert.FromBase64String(k.GetString()!), RSAEncryptionPadding.Pkcs1);
        _key = dec[..16]; _iv = dec[16..32];
        string un = Convert.ToBase64String(Encoding.UTF8.GetBytes(Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(_user.ToLowerInvariant()))).ToLowerInvariant()));
        string pw = Convert.ToBase64String(Encoding.UTF8.GetBytes(_pass));
        var login = await SecureAsync(JsonSerializer.Serialize(new { method = "login_device", @params = new { username = un, password = pw }, requestTimeMils = 0 }), false);
        int code = login.TryGetProperty("error_code", out var ec) ? ec.GetInt32() : 0;
        if (code != 0 || !login.TryGetProperty("result", out var lr) || !lr.TryGetProperty("token", out var tk))
            throw new UnauthorizedAccessException(code == -1501 || code == -1005 || code == 0 ? "Anmeldung abgelehnt – E-Mail oder Kennwort des TP-Link-Kontos stimmen nicht (Groß-/Kleinschreibung beachten)." : $"Anmeldung abgelehnt (Fehler {code}).");
        _token = tk.GetString() ?? "";
    }

    public async Task<JsonElement?> CallAsync(string method, object? prms = null)
    {
        await _gate.WaitAsync();
        try
        {
            for (int attempt = 0; ; attempt++)
            {
                try
                {
                    if (_key == null) await HandshakeAsync();
                    var r = await SecureAsync(JsonSerializer.Serialize(new { method, @params = prms, requestTimeMils = 0 }), true);
                    int code = r.TryGetProperty("error_code", out var ec) ? ec.GetInt32() : 0;
                    if (code == 9999 && attempt == 0) { _key = null; continue; }      // Sitzung abgelaufen
                    if (code != 0) return null;
                    return r.TryGetProperty("result", out var rs) ? rs.Clone() : JsonDocument.Parse("{}").RootElement.Clone();
                }
                catch (Exception e) when (e is UnauthorizedAccessException or TapoLocalDisabledException) { throw; }
                catch when (attempt == 0) { _key = null; }
            }
        }
        finally { _gate.Release(); }
    }
}

public static class TapoPlugs
{
#if ANDROID
    // Android: Zugangsdaten liefert die App (Android-Keystore)
    public static Func<string> UserFn = () => ""; public static Func<string?> PasswordFn = () => null; public static Func<string> IpsFn = () => "";
#else
    public static string Target => AppEnv.ProfilePrefix + "tapo";
    public static Func<string> UserFn = () => AppSettingsStore.Current.TapoUser;
    public static Func<string?> PasswordFn = () => { try { return SecretStore.IsLocked ? null : SecretStore.Read(Target); } catch { return null; } };
    public static Func<string> IpsFn = () => AppSettingsStore.Current.TapoIps;
#endif
    public static string LastError { get; private set; } = "";
    static readonly Dictionary<string, ITapoClient> _cl = new();
    static readonly HashSet<string> _legacy = new();   // Geräte mit älterer Firmware (kein KLAP)
    static readonly HashSet<string> _tpap = new();     // Geräte mit neuester Firmware (TPAP)
    static readonly Dictionary<string, (string ip, string? child)> _map = new();
    static readonly Dictionary<string, SmartDevice> _last = new();
    static readonly HashSet<string> _noEnergy = new();
    static string _cred = "";

    static string? Password() => PasswordFn();
    public static bool Configured => UserFn().Trim().Length > 0 && !string.IsNullOrEmpty(Password());

    static readonly Regex NameRx = new(@"tapo|(?<![a-z0-9])[plh]\d{3}[a-z]?(?![a-z0-9])", RegexOptions.IgnoreCase);
    static readonly Regex CamRx = new(@"(?<![a-z0-9])c\d{3}[a-z]?(?![a-z0-9])|cam|kamera", RegexOptions.IgnoreCase);

    /// <summary>Adressen, die infrage kommen: Geräte im Heimnetz mit „Tapo“ oder Modellnummer (P110, L530, …) im Namen – ohne Kameras – plus die von Hand eingetragenen.</summary>
    public static List<string> Candidates(IEnumerable<NetDevice> net)
    {
        var ips = new List<string>();
        foreach (var d in net)
        {
            if (!d.IsOnline || d.Ip.Length == 0) continue;
            var n = d.Name + " " + d.Model;
            if (NameRx.IsMatch(n) && !CamRx.IsMatch(n)) ips.Add(d.Ip);
        }
        foreach (var x in IpsFn().Split(new[] { ',', ';', ' ', '\n' }, StringSplitOptions.RemoveEmptyEntries)) ips.Add(x.Trim());
        return ips.Distinct().ToList();
    }

    static readonly Dictionary<string, (bool tapo, DateTime at)> _probed = new();

    /// <summary>Alle Adressen: nach Namen erkannte, von Hand eingetragene und per Probe gefundene (WLAN-Geräte, die sich als Tapo melden – auch wenn ihr Name nichts verrät).</summary>
    public static async Task<List<string>> AllAddressesAsync(IEnumerable<NetDevice> net)
    {
        var ips = Candidates(net); var now = DateTime.Now;
        var todo = net.Where(d => d.IsOnline && !d.IsGuest && d.Ip.Length > 0 && !ips.Contains(d.Ip) && d.Connection.Contains("WLAN", StringComparison.OrdinalIgnoreCase) && !CamRx.IsMatch(d.Name + " " + d.Model))
            .Select(d => d.Ip).Distinct().Where(ip => !_probed.TryGetValue(ip, out var p) || (!p.tapo && now - p.at > TimeSpan.FromHours(1))).ToList();
        var res = await Task.WhenAll(todo.Select(async ip => (ip, ok: await TapoKlap.ProbeAsync(ip), old: await TapoLegacy.ProbeAsync(ip), neu: await TapoTpap.ProbeAsync(ip))));
        foreach (var (ip, ok, old, neu) in res) { _probed[ip] = (ok || old || neu, now); if (neu) _tpap.Add(ip); else if (old && !ok) _legacy.Add(ip); }
        ips.AddRange(net.Where(d => d.IsOnline && _probed.TryGetValue(d.Ip, out var p) && p.tapo && !ips.Contains(d.Ip)).Select(d => d.Ip).Distinct());
        return ips;
    }

    static ITapoClient Client(string ip)
    {
        var key = UserFn().Trim() + "\n" + Password();
        if (key != _cred) { foreach (var c in _cl.Values) c.Dispose(); _cl.Clear(); _cred = key; }
        if (!_cl.TryGetValue(ip, out var cl)) _cl[ip] = cl = _tpap.Contains(ip) ? new TapoTpap(ip, Password() ?? "") : _legacy.Contains(ip) ? new TapoLegacy(ip, UserFn().Trim(), Password() ?? "") : new TapoKlap(ip, UserFn().Trim(), Password() ?? "");
        return cl;
    }

    static string B64(string? s) { try { return s == null ? "" : Encoding.UTF8.GetString(Convert.FromBase64String(s)); } catch { return s ?? ""; } }
    static string Str(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() ?? "" : "";
    static bool? Bool(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;
    static double? Num(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetDouble() : null;

    static string Mins(double m) => m >= 60 ? $"{(int)(m / 60)} h {(int)(m % 60)} min" : $"{(int)m} min";

    /// <summary>Alles, was das Tapo-Gerät über sich verrät, für die Detailansicht.</summary>
    static void AddDetails(SmartDevice d, JsonElement info, string ip, double? rtToday, double? rtMonth)
    {
        void A(string l, string? v) { if (!string.IsNullOrWhiteSpace(v)) d.Details.Add((l, v!)); }
        A("IP-Adresse", ip); A("MAC-Adresse", Str(info, "mac")); A("Hardware-Version", Str(info, "hw_ver"));
        A("Verbindungsverfahren", _tpap.Contains(ip) ? "TPAP (neue Firmware)" : _legacy.Contains(ip) ? "älteres Verfahren (Passthrough)" : "KLAP");
        A("WLAN-Netz (SSID)", B64(Str(info, "ssid")));
        if (Num(info, "rssi") is double rs) A("WLAN-Signal", $"{rs:0} dBm" + (Num(info, "signal_level") is double sl ? $" (Stufe {sl:0} von 3)" : ""));
        if (Bool(info, "overheated") is bool oh) A("Überhitzt", oh ? "Ja" : "Nein");
        if (Bool(info, "device_on") == true && Num(info, "on_time") is double ot) A("Eingeschaltet seit", Mins(ot / 60));
        A("Überlastschutz", Str(info, "power_protection_status")); A("Region", Str(info, "region"));
        if (rtToday != null) A("Laufzeit heute", Mins(rtToday.Value)); if (rtMonth != null) A("Laufzeit diesen Monat", Mins(rtMonth.Value));
    }

    static SmartDevice Make(string ain, string name, string model, string type, string fw, bool? on, double? watt, string ip)
    {
        bool lamp = type.Contains("BULB", StringComparison.OrdinalIgnoreCase) || model.StartsWith("L", StringComparison.OrdinalIgnoreCase);
        return new SmartDevice
        {
            Ain = ain, Name = name.Length > 0 ? name : "Tapo " + model, Radio = "WLAN (Tapo)", Type = lamp ? "Lampe" : "Steckdose", Product = "Tapo " + model,
            Manufacturer = "TP-Link", Firmware = fw, IsPresent = true, HasSwitch = on != null, SwitchOn = on, PowerW = watt,
            Caps = (on != null ? Cap.Switch : Cap.None) | (watt != null ? Cap.PowerMeter : Cap.None),
            Values = (watt != null ? $"{watt:0.#} W" : "") + (on == false ? (watt != null ? " · " : "") + "aus" : ""), Note = ""
        };
    }

    /// <summary>Fragt alle Tapo-Geräte ab. Nicht erreichbare, früher gesehene Geräte erscheinen als „nicht erreichbar“.</summary>
    public static async Task<List<SmartDevice>> PollAsync(IEnumerable<NetDevice> net)
    {
        var res = new List<SmartDevice>();
        if (!Configured) return res;
        var ips = await AllAddressesAsync(net);
        var tasks = ips.Select(ip => Task.Run(async () =>
        {
            try { return (ip, list: await ReadAsync(ip), err: (string?)null); }
            catch (Exception ex) { return (ip, list: (List<SmartDevice>?)null, err: ex is UnauthorizedAccessException or TapoLocalDisabledException or NotSupportedException ? ex.Message : ex is TaskCanceledException or HttpRequestException ? "nicht erreichbar" : ex.Message); }
        })).ToList();
        await Task.WhenAll(tasks);
        var errors = new List<string>();
        foreach (var t in tasks.Select(x => x.Result))
        {
            if (t.list != null) { foreach (var d in t.list) { _last[d.Ain] = d; res.Add(d); } continue; }
            if (t.err != null && t.err != "nicht erreichbar") errors.Add($"{t.ip}: {t.err}");
            // frühere Geräte dieser Adresse als „nicht erreichbar“ weiterführen (nur wenn es kein Anmeldeproblem ist)
            foreach (var kv in _map.Where(m => m.Value.ip == t.ip)) if (_last.TryGetValue(kv.Key, out var old) && !res.Any(r => r.Ain == kv.Key))
                res.Add(new SmartDevice { Ain = old.Ain, Name = old.Name, Radio = old.Radio, Type = old.Type, Product = old.Product, Manufacturer = old.Manufacturer, Firmware = old.Firmware, IsPresent = false, HasSwitch = false, Caps = Cap.None });
        }
        LastError = string.Join("\n", errors);
        return res;
    }

    static async Task<List<SmartDevice>> ReadAsync(string ip)
    {
        var cl = Client(ip); var list = new List<SmartDevice>();
        JsonElement? info0;
        if (!_tpap.Contains(ip) && cl is not TapoTpap && await TapoTpap.ProbeAsync(ip)) { _tpap.Add(ip); if (_cl.Remove(ip, out var o0)) o0.Dispose(); cl = Client(ip); }
        try { info0 = await cl.CallAsync("get_device_info"); }
        catch (HttpRequestException ex) when (ex.Message.Contains("403") && !_legacy.Contains(ip) && !_tpap.Contains(ip))
        {
            // KLAP wird abgelehnt: Gerät mit älterer Firmware → älteres Verfahren verwenden
            _legacy.Add(ip); if (_cl.Remove(ip, out var old)) old.Dispose();
            cl = Client(ip);
            try { info0 = await cl.CallAsync("get_device_info"); }
            catch (TapoLocalDisabledException) { _legacy.Remove(ip); if (_cl.Remove(ip, out var o2)) o2.Dispose(); throw; }   // beim nächsten Mal wieder KLAP versuchen
        }
        var info = info0 ?? throw new InvalidOperationException("Das Gerät beantwortet get_device_info nicht.");
        string model = Str(info, "model"), type = Str(info, "type"), fw = Str(info, "fw_ver"), name = B64(Str(info, "nickname"));
        string id = (Str(info, "device_id") is { Length: > 0 } di ? di : Str(info, "mac").Replace("-", "").Replace(":", "")).ToLowerInvariant();
        bool? on = Bool(info, "device_on");
        if (on != null)
        {
            double? w = null, kToday = null, kMonth = null, rtToday = null, rtMonth = null;
            if (!_noEnergy.Contains(ip) && type.Contains("PLUG", StringComparison.OrdinalIgnoreCase))
            {
                var en = await cl.CallAsync("get_energy_usage");
                if (en is JsonElement e && Num(e, "current_power") is double mw) { w = mw / 1000.0; kToday = Num(e, "today_energy") / 1000.0; kMonth = Num(e, "month_energy") / 1000.0; rtToday = Num(e, "today_runtime"); rtMonth = Num(e, "month_runtime"); } else _noEnergy.Add(ip);   // z. B. P100/P105 ohne Messung
            }
            var ain = "tapo-" + id; _map[ain] = (ip, null);
            var dev0 = Make(ain, name, model, type, fw, on, w, ip); dev0.KwhToday = kToday; dev0.KwhMonth = kMonth; AddDetails(dev0, info, ip, rtToday, rtMonth);
            list.Add(dev0);
        }
        // Steckdosenleisten (P300 …) und Hubs: Unter-Geräte mit Schalter einzeln aufführen
        if (model.StartsWith("P3", StringComparison.OrdinalIgnoreCase) || type.Contains("HUB", StringComparison.OrdinalIgnoreCase) || on == null)
        {
            var ch = await cl.CallAsync("get_child_device_list");
            if (ch is JsonElement c && c.TryGetProperty("child_device_list", out var arr) && arr.ValueKind == JsonValueKind.Array)
                foreach (var k in arr.EnumerateArray())
                {
                    if (Bool(k, "device_on") is not bool kon) continue;
                    string cid = Str(k, "device_id"); var ain = "tapo-" + cid.ToLowerInvariant(); _map[ain] = (ip, cid);
                    list.Add(Make(ain, B64(Str(k, "nickname")), Str(k, "model") is { Length: > 0 } m ? m : model, Str(k, "type") is { Length: > 0 } t ? t : type, Str(k, "fw_ver"), kon, null, ip));
                }
        }
        return list;
    }

    public static async Task SetAsync(string ain, bool on)
    {
        if (!_map.TryGetValue(ain, out var m)) throw new InvalidOperationException("Dieses Tapo-Gerät ist noch nicht abgefragt worden – bitte zuerst aktualisieren.");
        var cl = Client(m.ip);
        object p = new { device_on = on };
        var r = m.child == null ? await cl.CallAsync("set_device_info", p)
            : await cl.CallAsync("control_child", new { device_id = m.child, requestData = new { method = "set_device_info", @params = p } });
        if (r == null) throw new InvalidOperationException("Das Gerät hat den Schaltbefehl abgelehnt.");
    }

    /// <summary>Prüft Anmeldung und Geräte (für den Knopf „Verbindung testen“). Liefert eine lesbare Zusammenfassung.</summary>
    public static async Task<string> TestAsync(IEnumerable<NetDevice> net)
    {
        if (UserFn().Trim().Length == 0 || string.IsNullOrEmpty(Password())) return "Bitte zuerst E-Mail und Kennwort des TP-Link-Kontos eintragen.";
        var ips = await AllAddressesAsync(net);
        if (ips.Count == 0) return "Es wurde noch kein Tapo-Gerät im WLAN gefunden (geprüft werden alle WLAN-Geräte der FRITZ!Box-Liste).\n\nIst die Steckdose in der Tapo-App eingerichtet und online? Sonst tragen Sie die Adresse (IP) des Geräts unten von Hand ein (in der Tapo-App unter Geräteinfo, oder in der FRITZ!Box unter Heimnetz → Netzwerk).";
        var devs = await PollAsync(net);
        var sb = new StringBuilder();
        foreach (var d in devs) sb.AppendLine($"✔ {d.DisplayName} ({d.Product}): {(d.SwitchOn == true ? "an" : "aus")}{(d.PowerW != null ? $", {d.PowerW:0.#} W" : "")}");
        if (devs.Count == 0) sb.AppendLine("Keines der Geräte hat geantwortet.");
        if (LastError.Length > 0) sb.AppendLine("\n" + LastError);
        return $"Gefundene Adressen: {string.Join(", ", ips)}\n\n" + sb;
    }
}
