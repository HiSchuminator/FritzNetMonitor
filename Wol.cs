using System.Net;
using System.Net.Sockets;

namespace FritzNetMonitor;

/// <summary>Wake-on-LAN (Magic Packet) – ohne Windows- oder Android-Abhängigkeit, damit beide Apps denselben Code nutzen und er getestet werden kann.</summary>
public static class Wol
{
    /// <summary>Magic Packet: 6 × FF, danach 16 × die MAC-Adresse (102 Byte).</summary>
    public static byte[] Packet(string mac)
    {
        var hex = new string(mac.Where(Uri.IsHexDigit).ToArray());
        if (hex.Length != 12) throw new Exception("Ungültige MAC-Adresse.");
        var m = Convert.FromHexString(hex); var pkt = new byte[102];
        for (int i = 0; i < 6; i++) pkt[i] = 0xFF;
        for (int i = 0; i < 16; i++) Array.Copy(m, 0, pkt, 6 + i * 6, 6);
        return pkt;
    }

    /// <summary>Broadcast-Adresse des (üblichen) /24-Heimnetzes zu einer Geräteadresse, z. B. 192.168.178.20 → 192.168.178.255. Leer, wenn die Adresse nicht passt.</summary>
    public static string Broadcast24(string ip)
    {
        var p = (ip ?? "").Split('.');
        return p.Length == 4 && p.All(x => byte.TryParse(x, out _)) ? $"{p[0]}.{p[1]}.{p[2]}.255" : "";
    }

    /// <summary>Sendet das Paket per UDP-Broadcast (Port 9 und 7) an das globale und – falls bekannt – das Heimnetz-Broadcast. Liefert die Zahl der gesendeten Pakete.</summary>
    public static async Task<int> SendAsync(string mac, string? knownIp = null, IEnumerable<IPEndPoint>? extra = null)
    {
        var pkt = Packet(mac); int sent = 0; Exception? last = null;
        var targets = new List<IPAddress> { IPAddress.Broadcast };
        var bc = Broadcast24(knownIp ?? ""); if (bc.Length > 0) targets.Add(IPAddress.Parse(bc));
        using var u = new UdpClient { EnableBroadcast = true };
        foreach (var t in targets) foreach (var port in new[] { 9, 7 })
            try { await u.SendAsync(pkt, pkt.Length, new IPEndPoint(t, port)); sent++; } catch (Exception ex) { last = ex; }
        if (extra != null) foreach (var ep in extra) try { await u.SendAsync(pkt, pkt.Length, ep); sent++; } catch (Exception ex) { last = ex; }
        if (sent == 0) throw last ?? new Exception("Es konnte kein Signal gesendet werden.");
        return sent;
    }
}
