using System.Globalization;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Xml.Linq;

namespace FritzNetMonitor;

public class FritzClient : IDisposable
{
    readonly string _host, _user, _password;
    readonly HttpClient _http;      // SID / AHA
    readonly HttpClient _tr064;     // Digest-Auth
    string _sid = "";
    static readonly IFormatProvider De = MakeDe();
    // Auf Android läuft die App ohne Kulturdaten (InvariantGlobalization): GetCultureInfo würde dort beim Start abstürzen. Daher bei Bedarf ein deutsches Zahlenformat von Hand.
    static IFormatProvider MakeDe() { try { return CultureInfo.GetCultureInfo("de-DE"); } catch { return new NumberFormatInfo { NumberDecimalSeparator = ",", NumberGroupSeparator = "." }; } }

    /// <summary>Plattformen (Android) können hier einen eigenen Handler für die Digest-Anmeldung liefern.</summary>
    public static Func<NetworkCredential, HttpMessageHandler>? HandlerFactory { get; set; }

    public FritzClient(string host, string user, string password)
    {
        _host = host; _user = user; _password = password;
        _http = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        HttpMessageHandler h = HandlerFactory?.Invoke(new NetworkCredential(user, password)) ?? new HttpClientHandler { Credentials = new NetworkCredential(user, password) };
        _tr064 = new HttpClient(h) { Timeout = TimeSpan.FromSeconds(20) };
    }

    public void Dispose() { _http.Dispose(); _tr064.Dispose(); }

    public static async Task<string> GetFirstUserAsync(string host)
    {
        try
        {
            using var c = new HttpClient { Timeout = TimeSpan.FromSeconds(5) };
            var x = XDocument.Parse(await c.GetStringAsync($"http://{host}/login_sid.lua?version=2"));
            return x.Descendants("User").FirstOrDefault()?.Value ?? "";
        }
        catch { return ""; }
    }

    async Task<string> LoginAsync()
    {
        var url = $"http://{_host}/login_sid.lua?version=2";
        var info = XDocument.Parse(await _http.GetStringAsync(url));
        var challenge = info.Root!.Element("Challenge")!.Value;
        string response;
        if (challenge.StartsWith("2$"))
        {
            var p = challenge.Split('$');
            int i1 = int.Parse(p[1]); var s1 = Convert.FromHexString(p[2]);
            int i2 = int.Parse(p[3]); var s2 = Convert.FromHexString(p[4]);
            var h1 = Rfc2898DeriveBytes.Pbkdf2(Encoding.UTF8.GetBytes(_password), s1, i1, HashAlgorithmName.SHA256, 32);
            var h2 = Rfc2898DeriveBytes.Pbkdf2(h1, s2, i2, HashAlgorithmName.SHA256, 32);
            response = p[4] + "$" + Convert.ToHexString(h2).ToLowerInvariant();
        }
        else
        {
            var md5 = MD5.HashData(Encoding.Unicode.GetBytes(challenge + "-" + _password));
            response = challenge + "-" + Convert.ToHexString(md5).ToLowerInvariant();
        }
        var resp = await _http.PostAsync(url, new FormUrlEncodedContent(new Dictionary<string, string>
            { ["username"] = _user, ["response"] = response }));
        var res = XDocument.Parse(await resp.Content.ReadAsStringAsync());
        var sid = res.Root!.Element("SID")!.Value;
        if (sid.Trim('0').Length == 0) throw new Exception("Anmeldung fehlgeschlagen (Benutzer/Kennwort prüfen).");
        return sid;
    }

    // ---------- Netzwerkgeräte (TR-064 Hosts) ----------
    public async Task<List<NetDevice>> GetNetworkDevicesAsync()
    {
        const string ns = "urn:dslforum-org:service:Hosts:1";
        var body = "<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body><u:X_AVM-DE_GetHostListPath xmlns:u=\"" + ns + "\"/></s:Body></s:Envelope>";
        var req = new HttpRequestMessage(HttpMethod.Post, $"http://{_host}:49000/upnp/control/hosts")
        { Content = new StringContent(body, Encoding.UTF8, "text/xml") };
        req.Headers.Add("SOAPACTION", "\"" + ns + "#X_AVM-DE_GetHostListPath\"");
        var r = await _tr064.SendAsync(req);
        if (r.StatusCode == HttpStatusCode.Unauthorized)
            throw new Exception("TR-064 verweigert den Zugriff. Benutzer/Kennwort prüfen und in der FRITZ!Box unter Heimnetz > Netzwerk > Netzwerkeinstellungen „Zugriff für Anwendungen zulassen“ aktivieren.");
        r.EnsureSuccessStatusCode();
        var path = XDocument.Parse(await r.Content.ReadAsStringAsync())
            .Descendants().First(e => e.Name.LocalName == "NewX_AVM-DE_HostListPath").Value;

        var xml = XDocument.Parse(await _tr064.GetStringAsync($"http://{_host}:49000{path}"));
        var list = new List<NetDevice>();
        foreach (var it in xml.Descendants("Item"))
        {
            string G(string n) => it.Element(n)?.Value ?? "";
            var iface = G("InterfaceType");
            var port = G("X_AVM-DE_Port");
            var speed = G("X_AVM-DE_Speed");
            var sp = speed is "" or "0" ? "" : $" ({speed} Mbit/s)";
            var conn = ConnTypes.Normalize(iface);          // flexibel: auch unbekannte Typen der Box
            var detail = ((conn.Length > 0 ? conn : iface)
                          + (conn == "LAN" && port is not ("" or "0") ? " Port " + port : "") + sp).Trim();
            list.Add(new NetDevice
            {
                Name = G("HostName"),
                Ip = G("IPAddress"),
                Mac = G("MACAddress"),
                Connection = conn,
                Detail = detail,
                Model = G("X_AVM-DE_Model"),
                IsOnline = G("Active") == "1",
                IsGuest = G("X_AVM-DE_Guest") == "1",
                Url = G("X_AVM-DE_URL"),
                WanAccess = G("X_AVM-DE_WANAccess"),
                AddressSource = G("AddressSource"),
                Lease = G("LeaseTimeRemaining"),
                UpdateAvailable = G("X_AVM-DE_UpdateAvailable"),
                FriendlyName = G("X_AVM-DE_FriendlyName"),
            });
        }
        return list.OrderByDescending(d => d.IsOnline).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    // ---------- Mesh-Topologie ----------
    public async Task<string?> GetMeshJsonAsync()
    {
        try
        {
            const string ns = "urn:dslforum-org:service:Hosts:1";
            var body = "<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body><u:X_AVM-DE_GetMeshListPath xmlns:u=\"" + ns + "\"/></s:Body></s:Envelope>";
            var req = new HttpRequestMessage(HttpMethod.Post, $"http://{_host}:49000/upnp/control/hosts")
            { Content = new StringContent(body, Encoding.UTF8, "text/xml") };
            req.Headers.Add("SOAPACTION", "\"" + ns + "#X_AVM-DE_GetMeshListPath\"");
            var r = await _tr064.SendAsync(req);
            if (r.IsSuccessStatusCode)
            {
                var path = XDocument.Parse(await r.Content.ReadAsStringAsync())
                    .Descendants().First(e => e.Name.LocalName == "NewX_AVM-DE_MeshListPath").Value;
                var url = path.StartsWith("http") ? path : $"http://{_host}:49000{path}";
                var txt = await _tr064.GetStringAsync(url);
                if (txt.TrimStart().StartsWith("{")) return txt;
            }
        }
        catch { }
        try
        {
            if (_sid.Length == 0) _sid = await LoginAsync();
            var txt = await _http.GetStringAsync($"http://{_host}/meshlist.lua?sid={_sid}");
            if (txt.TrimStart().StartsWith("{")) return txt;
        }
        catch { }
        return null;
    }

    // ---------- Smart Home / Zigbee (AHA) ----------
    public async Task<List<SmartDevice>> GetSmartDevicesAsync()
    {
        if (_sid.Length == 0) _sid = await LoginAsync();
        string xmlText = await FetchAha();
        if (xmlText.Contains("<html", StringComparison.OrdinalIgnoreCase) || !xmlText.TrimStart().StartsWith("<"))
        {
            _sid = await LoginAsync();
            xmlText = await FetchAha();
        }
        if (xmlText.Contains("<html", StringComparison.OrdinalIgnoreCase))
            throw new Exception("Keine Berechtigung für Smart Home. Dem Benutzer das Recht „Smart Home“ geben.");
        var xml = XDocument.Parse(xmlText);
        var list = new List<SmartDevice>();
        foreach (var d in xml.Root!.Elements("device"))
        {
            string ain = (string?)d.Attribute("identifier") ?? "";
            long mask = long.TryParse((string?)d.Attribute("functionbitmask"), out var m) ? m : 0;
            string prod = (string?)d.Attribute("productname") ?? "";
            bool dect = ain.All(c => char.IsDigit(c) || c == ' ');
            var sb = new List<string>();
            if (int.TryParse(d.Element("temperature")?.Element("celsius")?.Value, out var t10))
                sb.Add((t10 / 10.0).ToString("0.0", De) + " °C");
            var hum = d.Element("humidity")?.Element("rel_humidity")?.Value;
            if (!string.IsNullOrEmpty(hum)) sb.Add(hum + " % rF");
            var sw = d.Element("simpleonoff")?.Element("state")?.Value ?? d.Element("switch")?.Element("state")?.Value;
            if (!string.IsNullOrEmpty(sw)) sb.Add(sw == "1" ? "An" : "Aus");
            if (int.TryParse(d.Element("powermeter")?.Element("power")?.Value, out var mw))
                sb.Add((mw / 1000.0).ToString("0.0", De) + " W");
            if (d.Element("alert")?.Element("state")?.Value == "1") sb.Add("ALARM");
            var bat = d.Element("battery")?.Value;
            var hkr = d.Element("hkr");
            var hd = hkr != null ? Hkr.Parse(hkr) : null;
            double? tsoll = hd?.Soll;
            var swState = d.Element("switch")?.Element("state")?.Value ?? d.Element("simpleonoff")?.Element("state")?.Value;
            var sdev = new SmartDevice
            {
                HasSwitch = d.Element("switch") != null || (mask & (1L << 9)) != 0,
                SwitchOn = swState == null || swState == "" ? null : swState == "1",
                Caps = Products_Caps(d), HasThermostat = hkr != null, TSoll = tsoll,
                TIst = hd?.Ist ?? (int.TryParse(d.Element("temperature")?.Element("celsius")?.Value, out var tc) && hkr != null ? tc / 10.0 : null),
                Komfort = hd?.Komfort, Absenk = hd?.Absenk, WindowOpen = hd?.WindowOpen ?? false, Boost = hd?.Boost ?? false, BoostEnd = hd?.BoostEnd, NextChange = hd?.NextAt, NextTemp = hd?.NextTemp,
                PowerW = int.TryParse(d.Element("powermeter")?.Element("power")?.Value, out var pmw) ? pmw / 1000.0 : null,
                EnergyWh = int.TryParse(d.Element("powermeter")?.Element("energy")?.Value, out var pwh) ? pwh : null,
                Name = d.Element("name")?.Value ?? prod,
                Ain = ain,
                Product = prod,
                Manufacturer = (string?)d.Attribute("manufacturer") ?? "",
                Firmware = (string?)d.Attribute("fwversion") ?? "",
                IsPresent = d.Element("present")?.Value == "1",
                Battery = string.IsNullOrEmpty(bat) ? "" : bat + " %",
                BatteryLow = d.Element("batterylow")?.Value == "1",
                Radio = dect ? "DECT" : "Zigbee / HAN-FUN",
                Type = TypeFromMask(mask),
                Values = string.Join(" · ", sb)
            };
            AddExtras(sdev, d); list.Add(sdev);
        }
        return list.OrderBy(d => d.Radio).ThenBy(d => d.Name, StringComparer.OrdinalIgnoreCase).ToList();
    }

    static string Ts(string? v) => long.TryParse(v, out var x) && x > 0 ? DateTimeOffset.FromUnixTimeSeconds(x).LocalDateTime.ToString("dd.MM.yyyy HH:mm") : "";
    static string Yn(string? v) => v == "1" ? "Ja" : v == "0" ? "Nein" : "";

    /// <summary>Alles, was die FRITZ!Box zu einem Smart-Home-Gerät meldet, für die Detailansicht.</summary>
    static void AddExtras(SmartDevice s, XElement d)
    {
        void A(string label, string? v) { if (!string.IsNullOrWhiteSpace(v)) s.Details.Add((label, v!)); }
        A("Geräte-Nr. in der Box", (string?)d.Attribute("id"));
        A("Funk gerade belegt", Yn(d.Element("txbusy")?.Value));
        var tmp = d.Element("temperature");
        if (int.TryParse(tmp?.Element("celsius")?.Value, out var c10)) A("Temperatur", (c10 / 10.0).ToString("0.0", De) + " °C");
        if (int.TryParse(tmp?.Element("offset")?.Value, out var o10) && o10 != 0) A("Temperatur-Korrektur", (o10 / 10.0).ToString("+0.0;-0.0", De) + " °C");
        A("Luftfeuchte", d.Element("humidity")?.Element("rel_humidity")?.Value is { Length: > 0 } rh ? rh + " %" : "");
        var pm = d.Element("powermeter");
        if (pm != null)
        {
            if (int.TryParse(pm.Element("voltage")?.Value, out var mv)) A("Spannung", (mv / 1000.0).ToString("0.0", De) + " V");
            if (int.TryParse(pm.Element("power")?.Value, out var mw)) A("Leistung", (mw / 1000.0).ToString("0.0", De) + " W");
            if (int.TryParse(pm.Element("energy")?.Value, out var wh)) A("Zählerstand (seit Inbetriebnahme)", (wh / 1000.0).ToString("0.00", De) + " kWh");
        }
        var al = d.Element("alert");
        if (al != null) { A("Alarm-Zustand", al.Element("state")?.Value == "1" ? "Alarm aktiv" : "ruhig"); A("Letzter Alarm", Ts(al.Element("lastalarmtimestamp")?.Value)); }
        foreach (var b in d.Elements("button")) A("Taster" + (b.Element("name")?.Value is { Length: > 0 } bn ? " „" + bn + "“" : "") + " zuletzt gedrückt", Ts(b.Element("lastpressedtimestamp")?.Value));
        var hk = d.Element("hkr");
        if (hk != null)
        {
            A("Tastensperre am Gerät", Yn(hk.Element("lock")?.Value)); A("Sperre über App/Box", Yn(hk.Element("devicelock")?.Value));
            A("Sommerpause aktiv", Yn(hk.Element("summeractive")?.Value)); A("Urlaubsmodus aktiv", Yn(hk.Element("holidayactive")?.Value));
            A("Fenster-offen bis", Ts(hk.Element("windowopenactiveendtime")?.Value)); A("Boost bis", Ts(hk.Element("boostactiveendtime")?.Value));
            if (int.TryParse(hk.Element("errorcode")?.Value, out var ec))
                A("Fehlercode", ec == 0 ? "kein Fehler" : ec switch { 1 => "1 – Montage prüfen (Adaption fehlgeschlagen)", 2 => "2 – Ventilhub zu kurz", 3 => "3 – Ventil klemmt", 4 => "4 – Ventilstellung nicht erreicht", 5 => "5 – Montage prüfen", 6 => "6 – Batterie leer, Gerät fährt Ventil auf", _ => ec.ToString() });
        }
        var lc = d.Element("levelcontrol");
        if (lc != null) A("Helligkeit / Stufe", lc.Element("levelpercentage")?.Value is { Length: > 0 } lp ? lp + " %" : lc.Element("level")?.Value);
        var cc = d.Element("colorcontrol");
        if (cc != null) { A("Farbton", cc.Attribute("hue")?.Value); A("Sättigung", cc.Attribute("saturation")?.Value); A("Farbtemperatur", cc.Attribute("temperature")?.Value is { Length: > 0 } ct ? ct + " K" : ""); }
        var bl = d.Element("blind");
        if (bl != null) { A("Rollladen-Modus", bl.Element("mode")?.Value); A("Endlagen eingelernt", Yn(bl.Element("endpositionsset")?.Value)); }
    }

    // ---------- Allgemeiner TR-064-Aufruf ----------
    Task<Dictionary<string, string>> SoapAsync(string control, string service, string action, params (string K, string V)[] args) =>
        SoapNsAsync(control, "urn:dslforum-org:service:" + service, action, args);

    async Task<Dictionary<string, string>> SoapNsAsync(string control, string ns, string action, params (string K, string V)[] args)
    {
        var sb = new StringBuilder("<?xml version=\"1.0\"?><s:Envelope xmlns:s=\"http://schemas.xmlsoap.org/soap/envelope/\" s:encodingStyle=\"http://schemas.xmlsoap.org/soap/encoding/\"><s:Body><u:" + action + " xmlns:u=\"" + ns + "\">");
        foreach (var (k, v) in args) sb.Append('<').Append(k).Append('>').Append(System.Security.SecurityElement.Escape(v)).Append("</").Append(k).Append('>');
        sb.Append("</u:" + action + "></s:Body></s:Envelope>");
        var req = new HttpRequestMessage(HttpMethod.Post, $"http://{_host}:49000{control}") { Content = new StringContent(sb.ToString(), Encoding.UTF8, "text/xml") };
        req.Headers.Add("SOAPACTION", "\"" + ns + "#" + action + "\"");
        var r = await _tr064.SendAsync(req);
        var txt = await r.Content.ReadAsStringAsync();
        if (!r.IsSuccessStatusCode) throw new Exception($"{action}: HTTP {(int)r.StatusCode}");
        var body = XDocument.Parse(txt).Descendants().First(e => e.Name.LocalName == action + "Response");
        return body.Elements().ToDictionary(e => e.Name.LocalName, e => e.Value);
    }

    static string D(Dictionary<string, string> d, string k) => d.TryGetValue(k, out var v) ? v : "";
    static long? L(string s) => long.TryParse(s, out var v) ? v : null;

    // ---------- Internet / Kabel ----------
    public async Task<WanInfo> GetWanAsync()
    {
        var w = new WanInfo();
        try
        {
            var st = await SoapAsync("/upnp/control/wanipconnection1", "WANIPConnection:1", "GetStatusInfo");
            w.Status = D(st, "NewConnectionStatus"); w.LastError = D(st, "NewLastConnectionError"); w.UptimeSec = L(D(st, "NewUptime"));
            try { w.ExternalIp = D(await SoapAsync("/upnp/control/wanipconnection1", "WANIPConnection:1", "GetExternalIPAddress"), "NewExternalIPAddress"); } catch { }
        }
        catch
        {
            try
            {
                var st = await SoapAsync("/upnp/control/wanpppconn1", "WANPPPConnection:1", "GetStatusInfo");
                w.Status = D(st, "NewConnectionStatus"); w.LastError = D(st, "NewLastConnectionError"); w.UptimeSec = L(D(st, "NewUptime"));
                try { w.ExternalIp = D(await SoapAsync("/upnp/control/wanpppconn1", "WANPPPConnection:1", "GetExternalIPAddress"), "NewExternalIPAddress"); } catch { }
            }
            catch (Exception ex) { w.Error = ex.Message; }
        }
        try
        {
            var p = await SoapAsync("/upnp/control/wancommonifconfig1", "WANCommonInterfaceConfig:1", "GetCommonLinkProperties");
            w.AccessType = D(p, "NewWANAccessType"); w.LinkStatus = D(p, "NewPhysicalLinkStatus");
            w.MaxDown = L(D(p, "NewLayer1DownstreamMaxBitRate")); w.MaxUp = L(D(p, "NewLayer1UpstreamMaxBitRate"));
        }
        catch { }
        try
        {
            // Aktuelle Datenraten: UPnP-IGD-Dienst (Port 49000, ohne Anmeldung)
            var a = await SoapNsAsync("/igdupnp/control/WANCommonIFC1", "urn:schemas-upnp-org:service:WANCommonInterfaceConfig:1", "GetAddonInfos");
            w.RateDown = L(D(a, "NewByteReceiveRate")); w.RateUp = L(D(a, "NewByteSendRate"));
            AppEnv.Log("GetAddonInfos Felder: " + string.Join(",", a.Keys));
        }
        catch (Exception ex) { AppEnv.Log("GetAddonInfos(IGD): " + ex.Message); }
        try
        {
            w.TotalDown = L(D(await SoapAsync("/upnp/control/wancommonifconfig1", "WANCommonInterfaceConfig:1", "GetTotalBytesReceived"), "NewTotalBytesReceived"));
            w.TotalUp = L(D(await SoapAsync("/upnp/control/wancommonifconfig1", "WANCommonInterfaceConfig:1", "GetTotalBytesSent"), "NewTotalBytesSent"));
        }
        catch (Exception ex) { AppEnv.Log("GetTotalBytes: " + ex.Message); }
        w.Connected = w.Status.Equals("Connected", StringComparison.OrdinalIgnoreCase);
        return w;
    }

    /// <summary>Rohe data.lua-Antwort einer Seite der Weboberfläche (JSON) oder null.</summary>
    public async Task<string?> GetDataLuaAsync(string page, string xhrId = "all")
    {
        try
        {
            if (_sid.Length == 0) _sid = await LoginAsync();
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var resp = await _http.PostAsync($"http://{_host}/data.lua", new FormUrlEncodedContent(new Dictionary<string, string>
                    { ["xhr"] = "1", ["sid"] = _sid, ["lang"] = "de", ["page"] = page, ["xhrId"] = xhrId, ["no_sidrenew"] = "" }));
                var txt = await resp.Content.ReadAsStringAsync();
                if (!txt.TrimStart().StartsWith("{")) { _sid = await LoginAsync(); continue; }
                return txt;
            }
        }
        catch { }
        return null;
    }

    /// <summary>DOCSIS-Kabelwerte (nur Kabel-Boxen) aus der Weboberfläche. Felder je nach Firmware – tolerant geparst.</summary>
    public async Task<DocsisInfo> GetDocsisAsync()
    {
        var info = new DocsisInfo();
        try
        {
            if (_sid.Length == 0) _sid = await LoginAsync();
            for (int attempt = 0; attempt < 2; attempt++)
            {
                var resp = await _http.PostAsync($"http://{_host}/data.lua", new FormUrlEncodedContent(new Dictionary<string, string>
                    { ["xhr"] = "1", ["sid"] = _sid, ["lang"] = "de", ["page"] = "docInfo", ["xhrId"] = "all", ["no_sidrenew"] = "" }));
                var txt = await resp.Content.ReadAsStringAsync();
                if (!txt.TrimStart().StartsWith("{")) { _sid = await LoginAsync(); continue; }
                using var doc = System.Text.Json.JsonDocument.Parse(txt);
                if (!doc.RootElement.TryGetProperty("data", out var data)) break;
                info.Ds = Channels(data, "channelDs"); info.Us = Channels(data, "channelUs");
                info.Available = info.Ds.Count + info.Us.Count > 0;
                break;
            }
        }
        catch (Exception ex) { info.Error = ex.Message; }
        return info;
    }

    static List<DocsisChannel> Channels(System.Text.Json.JsonElement data, string group)
    {
        var list = new List<DocsisChannel>();
        if (!data.TryGetProperty(group, out var g) || g.ValueKind != System.Text.Json.JsonValueKind.Object) return list;
        foreach (var kind in g.EnumerateObject())
        {
            if (kind.Value.ValueKind != System.Text.Json.JsonValueKind.Array) continue;
            foreach (var ch in kind.Value.EnumerateArray())
            {
                if (ch.ValueKind != System.Text.Json.JsonValueKind.Object) continue;
                string S(params string[] names)
                {
                    foreach (var n in names)
                        foreach (var p in ch.EnumerateObject())
                            if (p.Name.Equals(n, StringComparison.OrdinalIgnoreCase)) return p.Value.ToString();
                    return "";
                }
                list.Add(new DocsisChannel
                {
                    Type = kind.Name.Replace("docsis", "DOCSIS "),
                    Frequency = S("frequency", "frequenz"), Modulation = S("modulation", "type"),
                    Power = Num(S("powerLevel", "power", "pegel")),
                    Quality = Num(S("mer", "mse", "snr")) is double q ? Math.Abs(q) : null,     // DOCSIS 3.0 meldet MSE negativ, 3.1 MER positiv
                    CorrErr = (long?)Num(S("corrErrors")), NonCorrErr = (long?)Num(S("nonCorrErrors"))
                });
            }
        }
        return list;
    }

    static double? Num(string s)
    {
        var m = System.Text.RegularExpressions.Regex.Match(s ?? "", @"-?\d+([.,]\d+)?");
        return m.Success && double.TryParse(m.Value.Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : null;
    }

    // ---------- WLAN-Details (Signal, Band) der direkt an der FRITZ!Box angemeldeten Geräte ----------
    public async Task<List<WlanClient>> GetWlanClientsAsync()
    {
        var res = new List<WlanClient>();
        for (int i = 1; i <= 4; i++)
        {
            try
            {
                var ctl = $"/upnp/control/wlanconfig{i}"; var svc = $"WLANConfiguration:{i}";
                var inf = await SoapAsync(ctl, svc, "GetInfo");
                if (D(inf, "NewEnable") == "0") continue;
                var ssid = D(inf, "NewSSID"); int.TryParse(D(inf, "NewChannel"), out var ch);
                var band = ch > 14 ? "5 GHz" : ch > 0 ? "2,4 GHz" : "";
                bool guest = i >= 3;
                var path = D(await SoapAsync(ctl, svc, "X_AVM-DE_GetWLANDeviceListPath"), "NewX_AVM-DE_WLANDeviceListPath");
                if (path.Length == 0) continue;
                var xml = XDocument.Parse(await _tr064.GetStringAsync($"http://{_host}:49000{path}"));
                foreach (var it in xml.Descendants("Item"))
                {
                    string G(string n) => it.Element(n)?.Value ?? "";
                    res.Add(new WlanClient
                    {
                        Mac = G("AssociatedDeviceMACAddress").ToUpperInvariant(), Ssid = ssid + (guest ? " (Gast)" : ""), Band = band,
                        Signal = int.TryParse(G("X_AVM-DE_SignalStrength"), out var sg) ? sg : null,
                        Speed = G("X_AVM-DE_Speed") is { Length: > 0 } sp && sp != "0" ? sp + " Mbit/s" : "",
                        SpeedMax = G("X_AVM-DE_SpeedMax") is { Length: > 0 } sm && sm != "0" ? sm + " Mbit/s" : ""
                    });
                }
            }
            catch { }
        }
        return res;
    }

    // ---------- Gastzugang (WLANConfiguration:3 ist bei FRITZ!Boxen üblicherweise das Gastnetz) ----------
    public async Task<(bool on, string ssid)?> GetGuestAsync()
    {
        try
        {
            var i = await SoapAsync("/upnp/control/wlanconfig3", "WLANConfiguration:3", "GetInfo");
            return (D(i, "NewEnable") == "1", D(i, "NewSSID"));
        }
        catch { return null; }
    }

    public async Task SetGuestAsync(bool on) =>
        await SoapAsync("/upnp/control/wlanconfig3", "WLANConfiguration:3", "SetEnable", ("NewEnable", on ? "1" : "0"));

    // ---------- Steuern ----------
    /// <summary>Für Geräte, die nicht an der FRITZ!Box hängen (Tapo-Steckdosen): wird von der App gesetzt.</summary>
    public static Func<string, bool, Task>? ExternalSwitch;

    public async Task SetSwitchAsync(string ain, bool on)
    {
        if (ain.StartsWith("tapo-") && ExternalSwitch != null) { await ExternalSwitch(ain, on); return; }
        if (_sid.Length == 0) _sid = await LoginAsync();
        await _http.GetStringAsync($"http://{_host}/webservices/homeautoswitch.lua?ain={Uri.EscapeDataString(ain)}&switchcmd={(on ? "setswitchon" : "setswitchoff")}&sid={_sid}");
    }

    public async Task SetThermostatAsync(string ain, double? celsius)
    {
        if (_sid.Length == 0) _sid = await LoginAsync();
        int param = celsius == null ? 253 : (int)Math.Round(Math.Clamp(celsius.Value, 8, 28) * 2);
        await _http.GetStringAsync($"http://{_host}/webservices/homeautoswitch.lua?ain={Uri.EscapeDataString(ain)}&switchcmd=sethkrtsoll&param={param}&sid={_sid}");
    }

    static Cap Products_Caps(XElement d) => Caps.From(d);

    /// <summary>Beliebiger AHA-Befehl (für neue Produktarten); Parameter werden URL-kodiert angehängt.</summary>
    public async Task<string> AhaCommandAsync(string ain, string cmd, params (string Key, string Value)[] args)
    {
        if (_sid.Length == 0) _sid = await LoginAsync();
        var q = string.Concat(args.Select(a => $"&{a.Key}={Uri.EscapeDataString(a.Value)}"));
        return await _http.GetStringAsync($"http://{_host}/webservices/homeautoswitch.lua?{(ain.Length > 0 ? "ain=" + Uri.EscapeDataString(ain) + "&" : "")}switchcmd={cmd}{q}&sid={_sid}");
    }

    public Task SetSimpleOnOffAsync(string ain, bool on) => AhaCommandAsync(ain, "setsimpleonoff", ("onoff", on ? "1" : "0"));
    public Task SetLevelPercentAsync(string ain, int percent) => AhaCommandAsync(ain, "setlevelpercentage", ("level", Math.Clamp(percent, 0, 100).ToString()));
    /// <summary>Rollladen: target = open, close oder stop.</summary>
    public Task SetBlindAsync(string ain, string target) => AhaCommandAsync(ain, "setblind", ("target", target));

    /// <summary>Boost (volle Heizleistung) für die angegebenen Minuten; 0 beendet ihn. Die Box erlaubt höchstens 24 Stunden.</summary>
    public async Task SetBoostAsync(string ain, int minutes)
    {
        if (_sid.Length == 0) _sid = await LoginAsync();
        long end = minutes <= 0 ? 0 : DateTimeOffset.UtcNow.ToUnixTimeSeconds() + Math.Min(minutes, 1440) * 60L;
        await _http.GetStringAsync($"http://{_host}/webservices/homeautoswitch.lua?ain={Uri.EscapeDataString(ain)}&switchcmd=sethkrboost&endtimestamp={end}&sid={_sid}");
    }

    /// <summary>„Fenster offen“-Modus (Lüften) für die angegebenen Minuten; 0 beendet ihn.</summary>
    public async Task SetWindowOpenAsync(string ain, int minutes)
    {
        if (_sid.Length == 0) _sid = await LoginAsync();
        long end = minutes <= 0 ? 0 : DateTimeOffset.UtcNow.ToUnixTimeSeconds() + Math.Min(minutes, 1440) * 60L;
        await _http.GetStringAsync($"http://{_host}/webservices/homeautoswitch.lua?ain={Uri.EscapeDataString(ain)}&switchcmd=sethkrwindowopen&endtimestamp={end}&sid={_sid}");
    }

    /// <summary>Ereignisprotokoll der FRITZ!Box (Text mit Zeilen „TT.MM.JJ HH:MM:SS Meldung“).</summary>
    public async Task<string> GetDeviceLogAsync()
    {
        var d = await SoapAsync("/upnp/control/deviceinfo", "DeviceInfo:1", "GetDeviceLog");
        return d.TryGetValue("NewDeviceLog", out var v) ? v : "";
    }

    /// <summary>Firmware, Update-Status, Fernzugriff, UPnP, Portfreigaben und WLAN-Verschlüsselung (nur lesend).</summary>
    public async Task<SecurityInfo> GetSecurityAsync()
    {
        var s = new SecurityInfo();
        static string G(Dictionary<string, string> d, string k) => d.TryGetValue(k, out var v) ? v : "";
        static bool? B(Dictionary<string, string> d, string k) => d.TryGetValue(k, out var v) ? v == "1" || v.Equals("true", StringComparison.OrdinalIgnoreCase) : null;
        try { var d = await SoapAsync("/upnp/control/deviceinfo", "DeviceInfo:1", "GetInfo"); s.Model = G(d, "NewModelName"); s.Firmware = G(d, "NewSoftwareVersion"); } catch (Exception ex) { AppEnv.Log("Sicherheit/DeviceInfo: " + ex.Message); }
        try { var d = await SoapAsync("/upnp/control/userif", "UserInterface:1", "GetInfo"); s.UpgradeAvailable = B(d, "NewUpgradeAvailable"); s.NewVersion = G(d, "NewX_AVM-DE_Version"); s.AutoUpdate = G(d, "NewX_AVM-DE_AutoUpdateMode"); } catch (Exception ex) { AppEnv.Log("Sicherheit/UserInterface: " + ex.Message); }
        try { var d = await SoapAsync("/upnp/control/x_remote", "X_AVM-DE_RemoteAccess:1", "GetInfo"); s.RemoteAccess = B(d, "NewEnabled"); s.RemotePort = G(d, "NewPort"); } catch (Exception ex) { AppEnv.Log("Sicherheit/Fernzugriff: " + ex.Message); }
        try { var d = await SoapAsync("/upnp/control/x_myfritz", "X_AVM-DE_MyFritz:1", "GetInfo"); s.MyFritz = B(d, "NewEnabled"); } catch (Exception ex) { AppEnv.Log("Sicherheit/MyFritz: " + ex.Message); }
        try { var d = await SoapAsync("/upnp/control/x_upnp", "X_AVM-DE_UPnP:1", "GetInfo"); s.Upnp = B(d, "NewEnabled"); } catch (Exception ex) { AppEnv.Log("Sicherheit/UPnP: " + ex.Message); }
        try
        {
            var n = await SoapAsync("/upnp/control/wanipconnection1", "WANIPConnection:1", "GetPortMappingNumberOfEntries");
            int cnt = int.TryParse(G(n, "NewPortMappingNumberOfEntries"), out var c) ? c : 0;
            for (int i = 0; i < Math.Min(cnt, 25); i++)
            {
                var e = await SoapAsync("/upnp/control/wanipconnection1", "WANIPConnection:1", "GetGenericPortMappingEntry", ("NewPortMappingIndex", i.ToString()));
                if (G(e, "NewEnabled") == "0") continue;
                int.TryParse(G(e, "NewInternalPort"), out var ip);
                var desc = G(e, "NewPortMappingDescription"); if (desc.Length == 0) desc = "Freigabe";
                s.Mappings.Add(($"{desc} ({G(e, "NewProtocol")} {G(e, "NewExternalPort")} → {G(e, "NewInternalClient")}:{G(e, "NewInternalPort")})", ip));
                s.MapsEx.Add((desc, G(e, "NewProtocol"), G(e, "NewExternalPort"), G(e, "NewInternalClient"), ip));
            }
        }
        catch (Exception ex) { AppEnv.Log("Sicherheit/Portfreigaben: " + ex.Message); }
        for (int i = 1; i <= 4; i++)
        {
            try
            {
                var d = await SoapAsync($"/upnp/control/wlanconfig{i}", $"WLANConfiguration:{i}", "GetInfo");
                if (G(d, "NewEnable") != "1") continue;
                var ssid = G(d, "NewSSID"); var beacon = G(d, "NewBeaconType");
                string label = beacon switch { "None" => "offen", "Basic" => "WEP", "WPA" => "WPA", "11i" => "WPA2", "WPAand11i" => "WPA/WPA2", "11iandWPA3" => "WPA2/WPA3", "WPA3" => "WPA3", _ => beacon };
                s.Wlans.Add($"{ssid} ({label})");
                if (beacon is "None" or "Basic" or "WPA") s.WeakWlan.Add(ssid);
            }
            catch { }
        }
        return s;
    }

    /// <summary>Wake-on-LAN über die FRITZ!Box selbst: Die Box sendet das Wecksignal in ihr Heimnetz (zuverlässiger als vom Handy im WLAN).</summary>
    public async Task WakeByBoxAsync(string mac) =>
        await SoapAsync("/upnp/control/hosts", "Hosts:1", "X_AVM-DE_WakeOnLANByMACAddress", ("NewMACAddress", mac.Trim().ToUpperInvariant()));

    public async Task SetWanAccessAsync(string ip, bool allow) =>
        await SoapAsync("/upnp/control/x_hostfilter", "X_AVM-DE_HostFilter:1", "DisallowWANAccessByIP",
            ("NewIPv4Address", ip), ("NewDisallow", allow ? "0" : "1"));

    async Task<string> FetchAha()
    {
        try { return await _http.GetStringAsync($"http://{_host}/webservices/homeautoswitch.lua?switchcmd=getdevicelistinfos&sid={_sid}"); }
        catch (HttpRequestException ex) when (ex.StatusCode == HttpStatusCode.Forbidden) { return "<html>"; }
    }

    static string TypeFromMask(long m)
    {
        var t = new List<string>();
        if ((m & (1L << 6)) != 0) t.Add("Heizkörperthermostat");
        if ((m & (1L << 9)) != 0) t.Add("Steckdose");
        if ((m & (1L << 10)) != 0) t.Add("Repeater");
        if ((m & (1L << 2)) != 0) t.Add("Lampe");
        if ((m & (1L << 4)) != 0) t.Add("Alarm-/Kontaktsensor");
        if ((m & (1L << 5)) != 0) t.Add("Taster");
        if ((m & (1L << 8)) != 0 && t.Count == 0) t.Add("Temperatursensor");
        if ((m & (1L << 18)) != 0) t.Add("Rollladen");
        return t.Count > 0 ? string.Join(", ", t) : "Smart-Home-Gerät";
    }
}
