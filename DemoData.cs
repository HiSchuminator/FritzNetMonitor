using System.Text.Json;

namespace FritzNetMonitor;

/// <summary>Beispieldaten für "FritzNetMonitor.exe --demo" (keine Verbindung zur FRITZ!Box nötig).</summary>
public static class DemoData
{
    public static (List<NetDevice> net, List<SmartDevice> smart, string mesh) Create()
    {
        var net = new List<NetDevice>();
        var nodes = new List<Dictionary<string, object>>();
        var links = new Dictionary<(string a, string type), List<string>>();
        int mac = 0x10;
        string Mac() => $"3C:A6:2F:00:00:{mac++:X2}";

        int lanN = 0;
        string Add(string uid, string name, string ip, string type, string parent, bool meshed = false, string role = "", string model = "", bool online = true)
        {
            var m = Mac();
            nodes.Add(new() { ["uid"] = uid, ["device_name"] = name, ["device_model"] = model, ["device_mac_address"] = m, ["is_meshed"] = meshed, ["meshd_role"] = role });
            net.Add(new NetDevice { Name = name, Ip = ip, Mac = m, Connection = type, Detail = type == "LAN" ? $"LAN Port {(model.Contains("Powerline") ? 1 : parent == "box" ? 2 + (lanN++ % 3) : 1)} (1000 Mbit/s)" : type == "Powerline" ? "Powerline (1200 Mbit/s)" : "WLAN (866 Mbit/s)", IsOnline = online });
            if (parent != "")
            {
                if (!links.TryGetValue((parent, type), out var l)) links[(parent, type)] = l = new();
                l.Add(uid);
            }
            return uid;
        }

        Add("box", "FRITZ!Box 6690 Pro", "192.168.178.1", "LAN", "", true, "master", "FRITZ!Box 6690 Pro");
        Add("rep", "FRITZ!Repeater 6000 Büro", "192.168.178.2", "WLAN", "box", true, "slave", "FRITZ!Repeater 6000");
        Add("nas", "Synology-NAS", "192.168.178.20", "LAN", "box");
        Add("pc1", "Desktop-Heiko", "192.168.178.21", "LAN", "box");
        Add("tv", "Wohnzimmer-TV", "192.168.178.22", "LAN", "box");
        Add("pr", "Brother-Drucker", "192.168.178.23", "WLAN", "box");
        Add("ip1", "iPhone-Heiko", "192.168.178.30", "WLAN", "box");
        Add("ip2", "iPad-Kinder", "192.168.178.31", "WLAN", "box");
        Add("go1", "Galaxy-S24", "192.168.178.32", "WLAN", "box");
        Add("lap", "ThinkPad-Büro", "192.168.178.40", "WLAN", "rep");
        Add("pc2", "Büro-PC", "192.168.178.41", "LAN", "rep");
        Add("ph", "Pixel-Büro", "192.168.178.42", "WLAN", "rep");
        Add("sp", "Sonos-Büro", "192.168.178.43", "WLAN", "rep");
        Add("pl1", "FRITZ!Powerline 1260E Flur", "192.168.178.3", "LAN", "box", true, "slave", "FRITZ!Powerline 1260E");
        Add("pl2", "FRITZ!Powerline 1240E Garage", "192.168.178.4", "Powerline", "pl1", true, "slave", "FRITZ!Powerline 1240E");
        Add("cam", "Garagen-Kamera", "192.168.178.50", "LAN", "pl2");
        Add("wb", "Wallbox", "192.168.178.51", "LAN", "pl2");
        Add("old", "Alter-Laptop", "192.168.178.99", "WLAN", "", online: false);

        foreach (var node in nodes)
        {
            var uid = (string)node["uid"];
            node["node_interfaces"] = links.Where(k => k.Key.a == uid).Select(k => new Dictionary<string, object>
            {
                ["type"] = k.Key.type,
                ["node_links"] = k.Value.Select(t => new Dictionary<string, object> { ["node_1_uid"] = uid, ["node_2_uid"] = t, ["cur_data_rate_rx"] = 20000 + (t.Sum(c => c) % 10) * 95000, ["cur_data_rate_tx"] = 18000 + (t.Sum(c => c) % 10) * 80000 }).ToList()
            }).ToList();
        }
        var mesh = JsonSerializer.Serialize(new Dictionary<string, object> { ["nodes"] = nodes.Where(n => (string)n["uid"] != "old").ToList() });

        var smart = new List<SmartDevice>
        {
            new() { Name = "Heizung Wohnzimmer", Radio = "Zigbee / HAN-FUN", Type = "Heizkörperthermostat", IsPresent = true, Battery = "82 %", Values = "21,5 °C", HasThermostat = true, TSoll = 22.0, TIst = 21.5, Komfort = 22, Absenk = 17, Room = "Wohnzimmer", NextChange = DateTime.Today.AddHours(22), NextTemp = 17 },
            new() { Name = "Heizung Bad", Radio = "Zigbee / HAN-FUN", Type = "Heizkörperthermostat", IsPresent = true, Battery = "12 %", BatteryLow = true, Values = "23,0 °C", HasThermostat = true, TSoll = 23.0, TIst = 23.0, Komfort = 23, Absenk = 19, Room = "Bad" },
            new() { Name = "HZG SchlaZi", Radio = "DECT", Type = "Heizkörperthermostat", IsPresent = true, Battery = "64 %", Values = "17,8 °C", HasThermostat = true, TSoll = 21.0, TIst = 17.8, Komfort = 21, Absenk = 17, Room = "Schlafzimmer" },
            new() { Name = "HZG Kind", Radio = "DECT", Type = "Heizkörperthermostat", IsPresent = true, Battery = "71 %", Values = "19,2 °C", HasThermostat = true, TSoll = 20.0, TIst = 19.2, Komfort = 21, Absenk = 17, WindowOpen = true, Room = "Kinderzimmer" },
            new() { Name = "Fenster Küche", Radio = "Zigbee / HAN-FUN", Type = "Alarm-/Kontaktsensor", IsPresent = true, Battery = "95 %" },
            new() { Name = "Lampe Flur", Radio = "Zigbee / HAN-FUN", Type = "Lampe", IsPresent = true, Values = "An" },
            new() { Name = "Bewegungsmelder Keller", Radio = "Zigbee / HAN-FUN", Type = "Alarm-/Kontaktsensor", IsPresent = false, Battery = "—" },
            new() { Name = "Steckdose Büro", Radio = "DECT", Type = "Steckdose", IsPresent = true, Values = "An · 42,0 W", PowerW = 42, EnergyWh = 83200 },
            new() { Name = "Steckdose Wohnzimmer", Radio = "DECT", Type = "Steckdose", IsPresent = true, Values = "An · 118,0 W", PowerW = 118, EnergyWh = 212500 },
        };
        int a = 1;
        foreach (var s in smart)
        {
            s.Ain = $"13077 000{a++:00}00";
            s.HasThermostat = s.Type.StartsWith("Heiz"); s.HasSwitch = s.Type == "Steckdose";
            if (s.HasThermostat && s.TSoll == null) s.TSoll = 21; if (s.HasSwitch) s.SwitchOn = true;
        }
        return (net, smart, mesh);
    }

    /// <summary>Zusatzdaten für die Vorschau: WLAN-Signale, Räume, ein neues Gerät, Internet/Kabel und 24 h Verlauf.</summary>
    public static void Enrich(List<NetDevice> net, List<SmartDevice> smart, out WanInfo wan)
    {
        var rnd = new Random(7);
        foreach (var d in net.Where(x => x.Connection == "WLAN" && x.IsOnline))
        { d.Signal = rnd.Next(22, 96); d.Band = d.Signal > 55 ? "5 GHz" : "2,4 GHz"; d.Ssid = "FRITZ!Box 6690 XL"; d.WlanSpeed = "433 Mbit/s"; }
        var rooms = new Dictionary<string, string> { ["Synology-NAS"] = "Keller", ["Wohnzimmer-TV"] = "Wohnzimmer", ["Brother-Drucker"] = "Büro", ["Büro-PC"] = "Büro", ["Garagen-Kamera"] = "Garage" };
        foreach (var d in net) if (rooms.TryGetValue(d.Name, out var r)) MetaStore.SetInfo(d.Key, "", r, "");
        MetaStore.SetInfo(net.First(x => x.Name == "Synology-NAS").Key, "Datensicherung", "Keller", "Nachtsicherung 02:00 Uhr");
        MetaStore.Sync(net, smart);                              // Ausgangsbasis: alle bekannt
        net.Add(new NetDevice { Name = "ESP_4F2A1C", Ip = "192.168.178.77", Mac = "A2:13:4F:2A:1C:99", Connection = "WLAN", Detail = "WLAN (72 Mbit/s)", IsOnline = true, Signal = 41, Band = "2,4 GHz", Ssid = "FRITZ!Box 6690 XL" });
        MetaStore.Sync(net, smart);                              // das neue Gerät erscheint als „Neu“

        wan = new WanInfo
        {
            Connected = true, Status = "Connected", UptimeSec = 3 * 86400 + 5 * 3600, ExternalIp = "88.64.12.200", AccessType = "Kabel (DOCSIS)", LinkStatus = "Up",
            MaxDown = 1_000_000_000, MaxUp = 50_000_000, RateDown = 2_400_000, RateUp = 180_000, TotalDown = 82L << 30, TotalUp = 9L << 30,
            Docsis = new DocsisInfo { Available = true }
        };
        for (int i = 0; i < 8; i++) wan.Docsis.Ds.Add(new DocsisChannel { Type = i < 6 ? "DOCSIS 3.0" : "DOCSIS 3.1", Frequency = (114 + i * 8) + " MHz", Modulation = "256QAM", Power = Math.Round(rnd.NextDouble() * 6 - 3, 1), Quality = Math.Round(36 + rnd.NextDouble() * 3, 1), CorrErr = rnd.Next(0, 4000), NonCorrErr = rnd.Next(0, 3) });
        for (int i = 0; i < 4; i++) wan.Docsis.Us.Add(new DocsisChannel { Type = "DOCSIS 3.0", Frequency = (37 + i * 6) + " MHz", Modulation = "64QAM", Power = Math.Round(40 + rnd.NextDouble() * 6, 1) });

        // 24 Stunden Verlauf (alle 15 Minuten), mit ein paar Ausfällen
        History.All.Clear();
        History.MaxGap = TimeSpan.FromMinutes(20);   // Demo-Messpunkte liegen 15 Minuten auseinander
        var start = DateTime.Now.AddHours(-24);
        for (int i = 0; i < 96; i++)
        {
            var t = start.AddMinutes(i * 15);
            var on = new List<string>();
            foreach (var d in net.Where(x => x.IsOnline || x.Name == "Alter-Laptop"))
            {
                bool up = d.Name switch
                {
                    "Alter-Laptop" => false,
                    "iPhone-Heiko" => !(i % 24 > 20),
                    "Galaxy-S24" => i % 7 != 0 && i > 30,
                    "ESP_4F2A1C" => i > 88,
                    "Garagen-Kamera" => !(i >= 40 && i < 46),
                    _ => true
                };
                if (up) on.Add(d.Key);
            }
            on.AddRange(smart.Where(s => s.IsPresent).Select(s => s.Key));
            History.All.Add(new Snap { T = t, On = on, Total = net.Count + smart.Count, Inet = !(i >= 60 && i < 63), Pw = smart.Where(s => s.PowerW != null).ToDictionary(s => s.Key, s => Math.Round(s.PowerW!.Value * (0.55 + 0.9 * Math.Abs(Math.Sin(i / 9.0 + s.PowerW.Value))), 1)) });
        }
    }
}
