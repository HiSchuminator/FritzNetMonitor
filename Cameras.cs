using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace FritzNetMonitor;

/// <summary>Eine eingerichtete Kamera (Kennwort liegt nicht hier, sondern in der Windows-Anmeldeinformationsverwaltung).</summary>
public class CamEntry
{
    public string Id { get; set; } = "";          // stabiler Schlüssel (IP-Adresse)
    public string Name { get; set; } = "";
    public string Ip { get; set; } = "";
    public string Service { get; set; } = "";     // ONVIF-Geräteadresse, z. B. http://192.168.178.50:2020/onvif/device_service
    public string User { get; set; } = "";
    public string Room { get; set; } = "";
    public string Mac { get; set; } = "";         // MAC-Adresse (ohne Trennzeichen), damit die App die Kamera nach einer neuen Adresse wiederfindet
    public string Hardware { get; set; } = "";
    public string DisplayName => Name.Length > 0 ? Name : Ip;
    public string PwTarget => AppEnv.ProfilePrefix + "cam:" + Id;
}

public record OnvifFound(string Ip, string Service, string Name, string Hardware);

/// <summary>ONVIF-Grundfunktionen: Suche im Heimnetz (WS-Discovery), Profile, Standbild- und Stream-Adresse. Funktioniert herstellerübergreifend (Tapo, Reolink, Hikvision, Dahua …).</summary>
public static class Onvif
{
    /// <summary>Kamera-Protokoll (debug.log). Nie Kennwörter oder Zugangsdaten in der Adresse eintragen.</summary>
    public static void L(string msg) => AppEnv.Log("Kamera: " + msg);
    static string Act(string body) { var m = System.Text.RegularExpressions.Regex.Match(body, @"<(?:\w+:)?(\w+)"); return m.Success ? m.Groups[1].Value : "?"; }

    const string NsDev = "http://www.onvif.org/ver10/device/wsdl", NsMedia = "http://www.onvif.org/ver10/media/wsdl", NsSch = "http://www.onvif.org/ver10/schema";

    // ---------- Suche ----------
    public static string ProbeMessage(string id) =>
        "<?xml version=\"1.0\" encoding=\"UTF-8\"?><e:Envelope xmlns:e=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:w=\"http://schemas.xmlsoap.org/ws/2004/08/addressing\" xmlns:d=\"http://schemas.xmlsoap.org/ws/2005/04/discovery\" xmlns:dn=\"http://www.onvif.org/ver10/network/wsdl\">" +
        $"<e:Header><w:MessageID>uuid:{id}</w:MessageID><w:To>urn:schemas-xmlsoap-org:ws:2005:04:discovery</w:To><w:Action>http://schemas.xmlsoap.org/ws/2005/04/discovery/Probe</w:Action></e:Header>" +
        "<e:Body><d:Probe><d:Types>dn:NetworkVideoTransmitter</d:Types></d:Probe></e:Body></e:Envelope>";

    /// <summary>Wertet eine Antwort auf die Suche aus (nur IPv4-Adressen). Null, wenn keine brauchbare Adresse enthalten ist.</summary>
    public static OnvifFound? ParseProbeMatch(string xml)
    {
        try
        {
            var doc = XDocument.Parse(xml);
            string V(string n) => doc.Descendants().FirstOrDefault(e => e.Name.LocalName == n)?.Value ?? "";
            var addrs = V("XAddrs").Split(new[] { ' ', '\n', '\t', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            var svc = addrs.FirstOrDefault(a => Uri.TryCreate(a, UriKind.Absolute, out var u) && IPAddress.TryParse(u.Host, out var ip) && ip.AddressFamily == AddressFamily.InterNetwork);
            if (svc == null) return null;
            var scopes = V("Scopes").Split(new[] { ' ', '\n', '\t', '\r' }, StringSplitOptions.RemoveEmptyEntries);
            string Scope(string key) => scopes.Select(s => Regex.Match(s, "/" + key + "/(.+)$")).Where(m => m.Success).Select(m => Uri.UnescapeDataString(m.Groups[1].Value)).FirstOrDefault() ?? "";
            return new OnvifFound(new Uri(svc).Host, svc, Scope("name"), Scope("hardware"));
        }
        catch { return null; }
    }

    public static async Task<List<OnvifFound>> DiscoverAsync(int ms = 3500)
    {
        var found = new Dictionary<string, OnvifFound>();
        var ifs = NetworkInterface.GetAllNetworkInterfaces().Where(n => n.OperationalStatus == OperationalStatus.Up && n.NetworkInterfaceType != NetworkInterfaceType.Loopback)
            .SelectMany(n => n.GetIPProperties().UnicastAddresses).Where(a => a.Address.AddressFamily == AddressFamily.InterNetwork).Select(a => a.Address).ToList();
        var tasks = ifs.Select(async local =>
        {
            try
            {
                using var udp = new UdpClient(new IPEndPoint(local, 0));
                var msg = Encoding.UTF8.GetBytes(ProbeMessage(Guid.NewGuid().ToString()));
                await udp.SendAsync(msg, msg.Length, new IPEndPoint(IPAddress.Parse("239.255.255.250"), 3702));
                using var cts = new CancellationTokenSource(ms);
                while (!cts.IsCancellationRequested)
                {
                    var r = await udp.ReceiveAsync(cts.Token);
                    var f = ParseProbeMatch(Encoding.UTF8.GetString(r.Buffer));
                    if (f != null) lock (found) found[f.Ip] = f;
                }
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { L($"Suche über {local}: {ex.Message}"); }
        });
        await Task.WhenAll(tasks);
        L($"Suche im Netz: {found.Count} Kamera(s) gefunden über {ifs.Count} Netzwerkadapter");
        return found.Values.OrderBy(f => f.Ip, StringComparer.Ordinal).ToList();
    }

    // ---------- SOAP ----------
    static string Envelope(string body, string? header = null) =>
        "<?xml version=\"1.0\" encoding=\"utf-8\"?><s:Envelope xmlns:s=\"http://www.w3.org/2003/05/soap-envelope\">" + (header != null ? "<s:Header>" + header + "</s:Header>" : "") + "<s:Body>" + body + "</s:Body></s:Envelope>";

    public static string Digest(byte[] nonce, string created, string pw) => Convert.ToBase64String(SHA1.HashData(nonce.Concat(Encoding.UTF8.GetBytes(created)).Concat(Encoding.UTF8.GetBytes(pw)).ToArray()));

    /// <summary>WS-Security-Kopf mit Kennwort-Digest (Base64(SHA1(Nonce + Zeit + Kennwort))); die Zeit richtet sich nach der Kamera.</summary>
    public static string SecurityHeader(string user, string pw, DateTime utcNow, byte[] nonce)
    {
        var created = utcNow.ToString("yyyy-MM-ddTHH:mm:ss.fffZ");
        var digest = Digest(nonce, created, pw);
        return "<Security s:mustUnderstand=\"1\" xmlns=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-secext-1.0.xsd\"><UsernameToken>" +
               $"<Username>{System.Security.SecurityElement.Escape(user)}</Username>" +
               $"<Password Type=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-username-token-profile-1.0#PasswordDigest\">{digest}</Password>" +
               $"<Nonce EncodingType=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-soap-message-security-1.0#Base64Binary\">{Convert.ToBase64String(nonce)}</Nonce>" +
               $"<Created xmlns=\"http://docs.oasis-open.org/wss/2004/01/oasis-200401-wss-wssecurity-utility-1.0.xsd\">{created}</Created></UsernameToken></Security>";
    }

    static readonly HttpClient Http = new(new SocketsHttpHandler { ConnectTimeout = TimeSpan.FromSeconds(5) }) { Timeout = TimeSpan.FromSeconds(12) };

    static async Task<XDocument> Soap(string url, string body, string? user = null, string? pw = null, TimeSpan? skew = null)
    {
        string? hdr = null;
        if (!string.IsNullOrEmpty(user)) hdr = SecurityHeader(user, pw ?? "", DateTime.UtcNow + (skew ?? TimeSpan.Zero), RandomNumberGenerator.GetBytes(16));
        using var req = new HttpRequestMessage(HttpMethod.Post, url) { Content = new StringContent(Envelope(body, hdr), Encoding.UTF8, "application/soap+xml") };
        HttpResponseMessage resp;
        try { resp = await Http.SendAsync(req); }
        catch (Exception ex) { L($"{Act(body)} an {StripCreds(url)}: keine Verbindung ({ex.GetType().Name}: {(ex.InnerException ?? ex).Message})"); throw; }
        using var _r = resp;
        var text = await resp.Content.ReadAsStringAsync();
        XDocument doc; try { doc = XDocument.Parse(text); } catch { L($"{Act(body)} an {StripCreds(url)}: keine gültige XML-Antwort (HTTP {(int)resp.StatusCode}, {text.Length} Zeichen)"); throw new Exception("Unerwartete Antwort der Kamera (HTTP " + (int)resp.StatusCode + ")"); }
        var fault = doc.Descendants().FirstOrDefault(e => e.Name.LocalName == "Fault");
        if (fault != null)
        {
            var reason = fault.Descendants().FirstOrDefault(e => e.Name.LocalName == "Text")?.Value ?? "Fehler";
            L($"{Act(body)} an {StripCreds(url)}: Fehlermeldung der Kamera „{reason}“");
            throw new Exception(reason.Contains("Authorized", StringComparison.OrdinalIgnoreCase) || reason.Contains("Sender not", StringComparison.OrdinalIgnoreCase) ? "Anmeldung abgelehnt – Benutzername/Kennwort des Kamerakontos prüfen" : reason);
        }
        return doc;
    }

    static string V(XDocument d, string name) => d.Descendants().FirstOrDefault(e => e.Name.LocalName == name)?.Value ?? "";

    /// <summary>Zeitunterschied zur Kamera (ohne Anmeldung abrufbar); wichtig, weil der Kennwort-Digest die Zeit enthält.</summary>
    public static async Task<TimeSpan> SkewAsync(string service)
    {
        try
        {
            var d = await Soap(service, $"<GetSystemDateAndTime xmlns=\"{NsDev}\"/>");
            var u = d.Descendants().FirstOrDefault(e => e.Name.LocalName == "UTCDateTime"); if (u == null) return TimeSpan.Zero;
            int G(string tag) => int.Parse(u.Descendants().First(e => e.Name.LocalName == tag).Value);
            var cam = new DateTime(G("Year"), G("Month"), G("Day"), G("Hour"), G("Minute"), G("Second"), DateTimeKind.Utc);
            return cam - DateTime.UtcNow;
        }
        catch (Exception ex) { L("Zeitabfrage fehlgeschlagen, rechne ohne Zeitunterschied: " + ex.Message); return TimeSpan.Zero; }
    }

    public record CamInfo(string Manufacturer, string Model, string Firmware, string SnapshotUrl, string StreamUrl, string Profile);

    /// <summary>Fragt Gerätedaten, Standbild- und Stream-Adresse ab (Profil mit der niedrigeren Auflösung zuerst, das genügt für Standbilder).</summary>
    public static async Task<CamInfo> InfoAsync(string service, string user, string pw)
    {
        var skew = await SkewAsync(service);
        string man = "", mod = "", fw = "";
        try { var di = await Soap(service, $"<GetDeviceInformation xmlns=\"{NsDev}\"/>", user, pw, skew); man = V(di, "Manufacturer"); mod = V(di, "Model"); fw = V(di, "FirmwareVersion"); }
        catch (Exception ex) when (ex.Message.StartsWith("Anmeldung")) { throw; }
        catch (Exception ex) { L("GetDeviceInformation fehlgeschlagen: " + ex.Message); }
        var cap = await Soap(service, $"<GetCapabilities xmlns=\"{NsDev}\"><Category>Media</Category></GetCapabilities>", user, pw, skew);
        var media = cap.Descendants().Where(e => e.Name.LocalName == "Media").Select(m => m.Elements().FirstOrDefault(x => x.Name.LocalName == "XAddr")?.Value).FirstOrDefault(x => !string.IsNullOrEmpty(x)) ?? "";
        if (media.Length == 0) { L("Kein Medien-Dienst (XAddr) in GetCapabilities"); throw new Exception("Die Kamera meldet keinen Medien-Dienst (ONVIF)."); }
        var prof = await Soap(media, $"<GetProfiles xmlns=\"{NsMedia}\"/>", user, pw, skew);
        var profiles = prof.Descendants().Where(e => e.Name.LocalName == "Profiles").Select(p => (Token: (string?)p.Attribute("token") ?? "", W: int.TryParse(p.Descendants().FirstOrDefault(x => x.Name.LocalName == "Width")?.Value, out var w) ? w : 0)).Where(p => p.Token.Length > 0).OrderBy(p => p.W == 0 ? 99999 : p.W).ToList();
        if (profiles.Count == 0) { L("Keine Videoprofile gemeldet"); throw new Exception("Die Kamera meldet kein Videoprofil."); }
        string snap = "", stream = "";
        foreach (var p in profiles)
        {
            if (snap.Length == 0)
                try { var s = await Soap(media, $"<GetSnapshotUri xmlns=\"{NsMedia}\"><ProfileToken>{p.Token}</ProfileToken></GetSnapshotUri>", user, pw, skew); snap = V(s, "Uri"); } catch (Exception ex) { L($"GetSnapshotUri (Profil {p.Token}) fehlgeschlagen: {ex.Message}"); }
            if (stream.Length == 0)
                try { var s = await Soap(media, $"<GetStreamUri xmlns=\"{NsMedia}\"><StreamSetup><Stream xmlns=\"{NsSch}\">RTP-Unicast</Stream><Transport xmlns=\"{NsSch}\"><Protocol>RTSP</Protocol></Transport></StreamSetup><ProfileToken>{p.Token}</ProfileToken></GetStreamUri>", user, pw, skew); stream = V(s, "Uri"); } catch { }
        }
        L($"Verbunden: {man} {mod}, Firmware {fw}, {profiles.Count} Profil(e), Standbild-Adresse {(snap.Length > 0 ? "ja" : "nein")}, Stream-Adresse {(stream.Length > 0 ? "ja" : "nein")}, Zeitunterschied {skew.TotalSeconds:0} s");
        return new CamInfo(man, mod, fw, snap, stream, profiles[0].Token);
    }

    // ---------- Schwenken / Neigen (PTZ) ----------
    const string NsPtz = "http://www.onvif.org/ver20/ptz/wsdl";
    static readonly Dictionary<string, string> PtzUrls = new();

    /// <summary>Nachricht „ContinuousMove“: Geschwindigkeit je Achse von -1 bis 1 (pan: + = rechts, tilt: + = oben).</summary>
    public static string PtzMoveBody(string profile, double pan, double tilt) =>
        string.Format(System.Globalization.CultureInfo.InvariantCulture,
            "<ContinuousMove xmlns=\"{0}\"><ProfileToken>{1}</ProfileToken><Velocity><PanTilt xmlns=\"{2}\" x=\"{3:0.##}\" y=\"{4:0.##}\"/></Velocity></ContinuousMove>",
            NsPtz, System.Security.SecurityElement.Escape(profile), NsSch, Math.Clamp(pan, -1, 1), Math.Clamp(tilt, -1, 1));

    static async Task<string> PtzUrlAsync(string service, string user, string pw, TimeSpan skew)
    {
        if (PtzUrls.TryGetValue(service, out var u)) return u;
        var cap = await Soap(service, $"<GetCapabilities xmlns=\"{NsDev}\"><Category>PTZ</Category></GetCapabilities>", user, pw, skew);
        u = cap.Descendants().Where(e => e.Name.LocalName == "PTZ").Select(m => m.Elements().FirstOrDefault(x => x.Name.LocalName == "XAddr")?.Value).FirstOrDefault(x => !string.IsNullOrEmpty(x)) ?? "";
        if (u.Length == 0) throw new Exception("Diese Kamera meldet keine Schwenk-/Neigefunktion (ONVIF-PTZ).");
        return PtzUrls[service] = u;
    }

    /// <summary>Bewegt die Kamera für kurze Zeit in die angegebene Richtung und hält sie dann an.</summary>
    public static async Task PtzMoveAsync(string service, string user, string pw, string profile, double pan, double tilt, int ms = 350)
    {
        var skew = await SkewAsync(service);
        var ptz = await PtzUrlAsync(service, user, pw, skew);
        await Soap(ptz, PtzMoveBody(profile, pan, tilt), user, pw, skew);
        await Task.Delay(ms);
        await Soap(ptz, $"<Stop xmlns=\"{NsPtz}\"><ProfileToken>{System.Security.SecurityElement.Escape(profile)}</ProfileToken><PanTilt>true</PanTilt><Zoom>true</Zoom></Stop>", user, pw, skew);
    }

    /// <summary>Fährt die Kamera in die Grundstellung (Home), falls sie eine hat.</summary>
    public static async Task PtzHomeAsync(string service, string user, string pw, string profile)
    {
        var skew = await SkewAsync(service);
        var ptz = await PtzUrlAsync(service, user, pw, skew);
        await Soap(ptz, $"<GotoHomePosition xmlns=\"{NsPtz}\"><ProfileToken>{System.Security.SecurityElement.Escape(profile)}</ProfileToken></GotoHomePosition>", user, pw, skew);
    }

    // ---------- Standbild ----------
    public static bool IsJpeg(byte[] b) => b.Length > 4 && b[0] == 0xFF && b[1] == 0xD8;

    /// <summary>Holt ein Standbild über die ONVIF-Adresse (HTTP, Digest- oder Basic-Anmeldung).</summary>
    public static async Task<byte[]> SnapshotHttpAsync(string url, string user, string pw)
    {
        using var h = new HttpClient(new SocketsHttpHandler { Credentials = new NetworkCredential(user, pw), ConnectTimeout = TimeSpan.FromSeconds(5) }) { Timeout = TimeSpan.FromSeconds(12) };
        byte[] b;
        try { b = await h.GetByteArrayAsync(url); }
        catch (Exception ex) { L($"Standbild von {StripCreds(url)} fehlgeschlagen: {ex.GetType().Name}: {(ex.InnerException ?? ex).Message}"); throw; }
        if (!IsJpeg(b)) { L($"Standbild von {StripCreds(url)}: {b.Length} Byte, aber kein JPEG"); throw new Exception("Die Kamera hat kein Bild geliefert."); }
        return b;
    }

    public static string? FindFfmpeg()
    {
        var local = Path.Combine(AppContext.BaseDirectory, "ffmpeg.exe"); if (File.Exists(local)) return local;
        foreach (var dir in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator))
            try { var p = Path.Combine(dir.Trim('"'), "ffmpeg.exe"); if (File.Exists(p)) return p; } catch { }
        return null;
    }

    /// <summary>Zieht ein einzelnes Bild aus dem RTSP-Stream (nur wenn ffmpeg auf dem Rechner vorhanden ist). Die Zugangsdaten stehen dabei in der Aufrufzeile des Programms.</summary>
    public static async Task<byte[]> SnapshotRtspAsync(string rtsp, string user, string pw)
    {
        var ff = FindFfmpeg(); if (ff == null) { L("ffmpeg nicht gefunden – kein Standbild aus dem Videostrom möglich"); throw new Exception("NOFFMPEG"); }
        var u = new UriBuilder(rtsp) { UserName = Uri.EscapeDataString(user), Password = Uri.EscapeDataString(pw) }.Uri.AbsoluteUri;
        var tmp = Path.Combine(Path.GetTempPath(), "fnm-cam-" + Guid.NewGuid().ToString("N") + ".jpg");
        try
        {
            var psi = new ProcessStartInfo(ff) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardError = true, RedirectStandardOutput = true };
            foreach (var a in new[] { "-y", "-loglevel", "error", "-rtsp_transport", "tcp", "-i", u, "-frames:v", "1", "-q:v", "3", tmp }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi)!; var errTask = p.StandardError.ReadToEndAsync();
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(20));
            try { await p.WaitForExitAsync(cts.Token); } catch (OperationCanceledException) { try { p.Kill(true); } catch { } L($"Videostrom {StripCreds(rtsp)}: Zeitüberschreitung nach 20 s"); throw new Exception("Zeitüberschreitung beim Lesen des Streams."); }
            if (!File.Exists(tmp)) { var err = (await errTask).Replace(pw, "***").Replace(Uri.EscapeDataString(pw), "***").Replace("\r", " ").Replace("\n", " "); L($"ffmpeg ohne Bild (Exitcode {p.ExitCode}) für {StripCreds(rtsp)}: {(err.Length > 300 ? err[..300] : err)}"); throw new Exception("ffmpeg konnte kein Bild lesen (Kennwort/Adresse prüfen)."); }
            return await File.ReadAllBytesAsync(tmp);
        }
        finally { try { File.Delete(tmp); } catch { } }
    }

    /// <summary>Versteht die Eingabe einer Kamera: "192.168.178.50", "192.168.178.50:2020" oder die volle ONVIF-Adresse "http://192.168.178.50:2020/onvif/device_service".
    /// Liefert IP und ONVIF-Dienstadresse oder null, wenn die Eingabe keine gültige IPv4-Adresse enthält.</summary>
    public static (string Ip, string Service)? ParseAddress(string input)
    {
        var s = (input ?? "").Trim(); if (s.Length == 0) return null;
        if (!s.Contains("://")) s = "http://" + s;
        if (!Uri.TryCreate(s, UriKind.Absolute, out var u) || (u.Scheme != "http" && u.Scheme != "https")) return null;
        if (!IPAddress.TryParse(u.Host, out var ip) || ip.AddressFamily != AddressFamily.InterNetwork) return null;
        bool hasPort = !u.IsDefaultPort || Regex.IsMatch(input, @":\d+");
        bool hasPath = u.AbsolutePath.Length > 1;
        var service = hasPath ? u.GetLeftPart(UriPartial.Path) : $"{u.Scheme}://{u.Host}:{(hasPort ? u.Port : 2020)}/onvif/device_service";
        return (u.Host, service);
    }

    /// <summary>Entfernt Benutzer und Kennwort aus einer Stream-Adresse (zum Anzeigen/Kopieren).</summary>
    public static string StripCreds(string url) { try { var b = new UriBuilder(url) { UserName = "", Password = "" }; return b.Uri.AbsoluteUri; } catch { return url; } }

    /// <summary>Erkennt anhand von Name/Hersteller Geräte der Geräteliste, die wahrscheinlich Kameras sind.</summary>
    public static bool LooksLikeCamera(NetDevice d) =>
        Regex.IsMatch(d.DisplayName + " " + d.Model + " " + d.Name, @"tapo|ipcam|ip-cam|\bcam(era)?\b|kamera|reolink|hikvision|dahua|amcrest|foscam|wyze|eufycam|ezviz|imou|\bipc[-_ ]?\d", RegexOptions.IgnoreCase);
}
