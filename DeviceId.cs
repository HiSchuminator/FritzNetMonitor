using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace FritzNetMonitor;

public class IdReport
{
    public DateTime At = DateTime.Now;
    public string Vendor = "", Guess = "", HostName = "", Web = "", Server = "";
    public bool RandomMac;
    public List<string> OpenPorts = new();
    public List<string> Hints = new();
}

/// <summary>
/// Hilft, unbekannte Geräte zu erkennen: Hersteller aus der MAC, zufällige (private) MAC-Adressen,
/// Namenshinweise, offene Dienste und die Titelzeile der Weboberfläche. Läuft nur auf Knopfdruck.
/// </summary>
public static class DeviceId
{
    public static readonly Dictionary<string, IdReport> Cache = new();

    static string VendorFile => Path.Combine(AppEnv.Dir, "vendors.json");
    static Dictionary<string, string>? _vendors;

    /// <summary>Zweites Hexzeichen 2/6/A/E = „lokal verwaltet“ → Handys wechseln damit pro WLAN die MAC (Privatsphäre-Funktion).</summary>
    public static bool IsRandomMac(string mac)
    {
        var h = new string((mac ?? "").Where(Uri.IsHexDigit).ToArray());
        return h.Length >= 2 && "26AE".Contains(char.ToUpperInvariant(h[1]));
    }

    static string Oui(string mac)
    {
        var h = new string((mac ?? "").Where(Uri.IsHexDigit).ToArray()).ToUpperInvariant();
        return h.Length >= 6 ? h[..6] : "";
    }

    /// <summary>Hersteller nur aus dem lokalen Zwischenspeicher (kein Netzzugriff).</summary>
    public static string VendorCached(string mac)
    {
        var oui = Oui(mac); if (oui.Length == 0 || IsRandomMac(mac)) return "";
        if (_vendors == null)
        {
            try { _vendors = File.Exists(VendorFile) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(VendorFile)) ?? new() : new(); }
            catch { _vendors = new(); }
        }
        return _vendors.TryGetValue(oui, out var v) ? v : "";
    }

    /// <summary>Herstellername zur MAC. Gesendet wird nur die Herstellerkennung (erste 3 Bytes), nie die ganze MAC. Ergebnis wird gemerkt.</summary>
    static DateTime _vendorRetry;
    public static async Task<string> VendorAsync(string mac)
    {
        var oui = Oui(mac);
        if (oui.Length == 0 || IsRandomMac(mac)) return "";
        if (_vendors == null)
        {
            try { _vendors = File.Exists(VendorFile) ? JsonSerializer.Deserialize<Dictionary<string, string>>(File.ReadAllText(VendorFile)) ?? new() : new(); }
            catch { _vendors = new(); }
        }
        if (_vendors.TryGetValue(oui, out var v)) return v;
        if (!AppEnv.InternetUp || DateTime.Now < _vendorRetry) return "";   // offline: gar nicht erst versuchen (sonst Wartezeit je Gerät)
        try
        {
            using var h = new HttpClient { Timeout = TimeSpan.FromSeconds(6) };
            var r = await h.GetAsync("https://api.macvendors.com/" + oui);
            if (r.StatusCode == HttpStatusCode.NotFound) v = "";
            else if (r.IsSuccessStatusCode) v = (await r.Content.ReadAsStringAsync()).Trim();
            else return "";
            _vendors[oui] = v;
            if (!AppEnv.Demo) File.WriteAllText(VendorFile, JsonSerializer.Serialize(_vendors));
            return v;
        }
        catch { _vendorRetry = DateTime.Now.AddMinutes(10); return ""; }   // offline: kein Herstellername, erst in 10 Minuten wieder versuchen
    }

    internal static readonly (string Rx, string Guess)[] NameHints =
    {
        (@"iphone|ipad|ipod", "Apple iPhone/iPad"), (@"macbook|imac|mac-?mini|\bmac\b", "Apple Mac"), (@"apple-?tv|homepod", "Apple TV / HomePod"),
        (@"galaxy|\bsm-[a-z]\d+|\bs\d{2}(-fe|-ultra)?\b", "Samsung-Smartphone/Tablet"), (@"android|pixel|oneplus|xiaomi|redmi|huawei|oppo|realme", "Android-Gerät"),
        (@"echo|alexa|amazon|kindle|\bfire\b", "Amazon-Gerät (Echo/Fire/Kindle)"), (@"google-?home|nest|chromecast|googlecast", "Google Home / Chromecast"),
        (@"esp[-_]?\d*|espressif|tasmota|shelly|tuya|sonoff", "Smart-Home-Baustein (ESP/Shelly/Tuya)"), (@"hue|philips", "Philips Hue / Philips-Gerät"),
        (@"sonos", "Sonos-Lautsprecher"), (@"roku|\btv\b|bravia|webos|tizen|vizio|hisense|\blg\b", "Fernseher / Streaming-Gerät"),
        (@"playstation|ps[345]\b", "PlayStation"), (@"xbox", "Xbox"), (@"nintendo|switch", "Nintendo"),
        (@"printer|drucker|brother|epson|canon|hp-?\w*|laserjet|officejet", "Drucker"), (@"cam|camera|ipcam|reolink|hikvision|dahua|wyze|ring", "Kamera"),
        (@"nas|synology|diskstation|qnap|storage|truenas", "NAS / Speicher"), (@"raspberry|raspi|pi-?hole|\brpi\b", "Raspberry Pi"),
        (@"desktop|laptop|notebook|\bpc\b|thinkpad|surface|win-?\w+", "Windows-/PC-Rechner"), (@"fritz|repeater|powerline|dlan", "FRITZ!/Netzwerkgerät"),
        (@"tesla|wallbox|go-?e|easee|ev\b", "E-Auto / Wallbox"), (@"fronius|sma|solar|inverter|kostal|wechselrichter|goodwe", "Solar-Wechselrichter"),
    };

    static readonly (int Port, string Name, string Guess)[] Ports =
    {
        (22, "SSH", "Linux/NAS/Raspberry Pi"), (23, "Telnet", "Älteres Netzwerkgerät"), (53, "DNS", "Router/DNS-Server"), (80, "HTTP", ""), (139, "NetBIOS", "Windows/NAS"), (443, "HTTPS", ""),
        (445, "SMB-Dateifreigabe", "Windows-PC oder NAS"), (515, "Drucker (LPD)", "Drucker"), (631, "IPP-Druckdienst", "Drucker"), (9100, "Drucker (RAW)", "Drucker"),
        (554, "RTSP-Video", "Kamera / Videorecorder"), (1883, "MQTT", "Smart-Home-Zentrale"), (3389, "Remotedesktop", "Windows-PC"),
        (5000, "Synology DSM / UPnP", "NAS"), (5001, "Synology DSM (HTTPS)", "NAS"), (7000, "AirPlay", "Apple TV / AirPlay-Lautsprecher"),
        (8008, "Google Cast", "Chromecast / Google-TV"), (8009, "Google Cast", "Chromecast / Google-TV"), (8080, "Alternativer Webserver", ""),
        (8123, "Home Assistant", "Smart-Home-Zentrale"), (32400, "Plex", "Medienserver"), (62078, "iPhone-Synchronisierung", "Apple iPhone/iPad"),
    };

    static async Task<bool> OpenAsync(string ip, int port)
    {
        try
        {
            using var c = new TcpClient();
            var t = c.ConnectAsync(ip, port);
            return await Task.WhenAny(t, Task.Delay(700)) == t && c.Connected;
        }
        catch { return false; }
    }

    public static async Task<IdReport> ProbeAsync(NetDevice d)
    {
        var rep = new IdReport { RandomMac = IsRandomMac(d.Mac) };
        var guesses = new List<string>();

        // 1) Namenshinweise
        var text = (d.Name + " " + d.FriendlyName + " " + d.Model).ToLowerInvariant();
        foreach (var (rx, g) in NameHints)
            if (Regex.IsMatch(text, rx)) { guesses.Add(g); rep.Hints.Add($"Name/Modell passt zu: {g}"); break; }

        // 2) Hersteller (nur Herstellerkennung geht ins Internet)
        rep.Vendor = await VendorAsync(d.Mac);
        if (rep.RandomMac) rep.Hints.Add("Zufällige (private) MAC-Adresse – typisch für Smartphones/Tablets/neuere Windows-PCs; der Hersteller ist daraus nicht ablesbar.");
        else if (rep.Vendor.Length == 0) rep.Hints.Add("Hersteller aus der MAC nicht ermittelbar (offline oder unbekannt).");
        if (rep.Vendor.Length > 0)
        {
            var vg = Regex.Match(rep.Vendor.ToLowerInvariant(), @"apple|samsung|amazon|google|sonos|espressif|tuya|raspberry|synology|qnap|hp\b|hewlett|brother|canon|epson|philips|lg elec|sony|nintendo|microsoft|intel|realtek|avm|xiaomi|huawei");
            if (vg.Success) rep.Hints.Add("Hersteller: " + rep.Vendor);
        }

        if (d.Ip.Length > 0 && d.IsOnline)
        {
            // 3) Rechnername per Rückwärtsauflösung
            try
            {
                var he = await Task.WhenAny(Dns.GetHostEntryAsync(d.Ip), Task.Delay(1500)) is Task<IPHostEntry> done && done.IsCompletedSuccessfully ? done.Result : null;
                if (he != null && he.HostName != d.Ip && !string.Equals(he.HostName, d.Name, StringComparison.OrdinalIgnoreCase)) rep.HostName = he.HostName;
            }
            catch { }

            // 4) Offene Dienste
            var res = await Task.WhenAll(Ports.Select(async p => (p, ok: await OpenAsync(d.Ip, p.Port))));
            foreach (var (p, ok) in res.Where(r => r.ok))
            {
                rep.OpenPorts.Add($"{p.Port} · {p.Name}");
                if (p.Guess.Length > 0) guesses.Add(p.Guess);
            }

            // 5) Titel/Server der Weboberfläche
            foreach (var (scheme, port) in new[] { ("http", 80), ("https", 443), ("http", 8080) })
            {
                if (!rep.OpenPorts.Any(x => x.StartsWith(port + " "))) continue;
                try
                {
                    using var h = new HttpClientHandler { ServerCertificateCustomValidationCallback = (_, _, _, _) => true };
                    using var c = new HttpClient(h) { Timeout = TimeSpan.FromSeconds(4) };
                    var r = await c.GetAsync($"{scheme}://{d.Ip}:{port}/");
                    rep.Server = r.Headers.Server.ToString();
                    var body = await r.Content.ReadAsStringAsync();
                    var m = Regex.Match(body, @"<title[^>]*>(.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
                    if (m.Success) rep.Web = Regex.Replace(m.Groups[1].Value, @"\s+", " ").Trim();
                    if (rep.Web.Length > 0 || rep.Server.Length > 0) break;
                }
                catch { }
            }
            if (rep.Web.Length > 0)
                foreach (var (rx, g) in NameHints)
                    if (Regex.IsMatch(rep.Web.ToLowerInvariant(), rx)) { guesses.Add(g); break; }
        }

        var top = guesses.GroupBy(x => x).OrderByDescending(g => g.Count()).Select(g => g.Key).Take(3).ToList();
        rep.Guess = top.Count > 0 ? string.Join(" · ", top) : "Nicht eindeutig erkennbar";
        rep.At = DateTime.Now;
        Cache[d.Key] = rep;
        return rep;
    }

    /// <summary>Magic Packet zum Aufwecken (Wake-on-LAN).</summary>
    public static async Task WakeAsync(string mac)
    {
        var hex = new string(mac.Where(Uri.IsHexDigit).ToArray());
        if (hex.Length != 12) throw new Exception("Ungültige MAC-Adresse.");
        var m = Convert.FromHexString(hex);
        var pkt = new byte[6 + 16 * 6];
        for (int i = 0; i < 6; i++) pkt[i] = 0xFF;
        for (int i = 0; i < 16; i++) Array.Copy(m, 0, pkt, 6 + i * 6, 6);
        // über jede aktive Netzwerkkarte senden (der PC kann mehrere haben, z. B. LAN + WLAN + VPN), jeweils an das Subnetz- und das globale Broadcast, Port 9 und 7
        int sent = 0; Exception? last = null;
        foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
        {
            if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up || ni.NetworkInterfaceType is System.Net.NetworkInformation.NetworkInterfaceType.Loopback or System.Net.NetworkInformation.NetworkInterfaceType.Tunnel) continue;
            foreach (var ua in ni.GetIPProperties().UnicastAddresses)
            {
                if (ua.Address.AddressFamily != System.Net.Sockets.AddressFamily.InterNetwork || ua.IPv4Mask == null) continue;
                var ip = ua.Address.GetAddressBytes(); var mk = ua.IPv4Mask.GetAddressBytes();
                var bc = new byte[4]; for (int k = 0; k < 4; k++) bc[k] = (byte)(ip[k] | ~mk[k]);
                try
                {
                    using var u = new UdpClient(new IPEndPoint(ua.Address, 0)) { EnableBroadcast = true };
                    foreach (var target in new[] { new IPAddress(bc), IPAddress.Broadcast })
                        foreach (var port in new[] { 9, 7 })
                        { await u.SendAsync(pkt, pkt.Length, new IPEndPoint(target, port)); sent++; }
                }
                catch (Exception ex) { last = ex; }
            }
        }
        if (sent == 0) throw last ?? new Exception("Keine aktive Netzwerkverbindung gefunden.");
    }
}
