namespace FritzNetMonitor;

public class SecurityInfo
{
    public string Model = "", Firmware = "", NewVersion = "", AutoUpdate = "", RemotePort = "";
    public bool? UpgradeAvailable, RemoteAccess, MyFritz, Upnp;
    public List<(string Text, int Port)> Mappings = new();
    public List<(string Desc, string Proto, string ExtPort, string TargetIp, int IntPort)> MapsEx = new();   // Portfreigaben mit Ziel (für „Einstellungen prüfen“)
    public List<string> Wlans = new(), WeakWlan = new();
    public DateTime At = DateTime.Now;

    public static SecurityInfo Demo() => new()
    {
        Model = "FRITZ!Box 6690 Cable", Firmware = "8.20", NewVersion = "8.21", UpgradeAvailable = true, AutoUpdate = "check", RemoteAccess = true, RemotePort = "443", MyFritz = false, Upnp = true,
        Mappings = { ("Wallbox (TCP 8080 → 192.168.178.51:80)", 8080), ("Fernwartung (TCP 3389 → 192.168.178.21:3389)", 3389) },
        MapsEx = { ("Wallbox", "TCP", "8080", "192.168.178.51", 80), ("Fernwartung", "TCP", "3389", "192.168.178.21", 3389) },
        Wlans = { "Heimnetz (WPA2)", "Gast (WPA2)" }
    };
}
