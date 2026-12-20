namespace FritzNetMonitor;

public class NetDevice
{
    public string Name { get; set; } = "";
    public string Ip { get; set; } = "";
    public string Mac { get; set; } = "";
    public string Connection { get; set; } = "";
    public string Detail { get; set; } = "";
    public string Model { get; set; } = "";
    public bool IsOnline { get; set; }
    public bool IsGuest { get; set; }
    public string StatusText => IsOnline ? "Online" : "Offline";
    public string Level => IsOnline ? "ok" : "off";
    public string Url { get; set; } = "";
    public string WanAccess { get; set; } = "";
    public string AddressSource { get; set; } = "";
    public string Lease { get; set; } = "";
    public string UpdateAvailable { get; set; } = "";
    public string FriendlyName { get; set; } = "";
    public bool HasLogin { get; set; }
    public bool? Smb { get; set; }
    public string SmbText => Smb == true ? "Freigaben erreichbar" : Smb == false ? "–" : "";
    public string LoginText => HasLogin ? "✓ gespeichert" : "";

    // Eigene Angaben
    public string Alias { get; set; } = "";
    public string Room { get; set; } = "";
    public string RoomGroup => Room.Length > 0 ? Room : "Ohne Raum";
    public string Note { get; set; } = "";
    public string Group { get; set; } = "";
    public bool IsNew { get; set; }
    public bool IsImportant { get; set; }
    public DateTime FirstSeen { get; set; }
    public string Key => Mac.Length > 0 ? Mac.ToUpperInvariant() : Ip;
    public string DisplayName => Alias.Length > 0 ? Alias : (Name.Length > 0 ? Name : Ip);
    public string Uplink { get; set; } = "";   // woran angeschlossen (Repeater/Powerline-Adapter), leer = direkt an der Box
    public string ViaKey { get; set; } = "";   // manuell gewählt: Schlüssel des Adapters ("-" = direkt an der Box)
    public string Info => IsNew ? "● Neu" : IsGuest ? "Gastnetz" : IsImportant ? "★ Wichtig" : "";

    // WLAN-Details (falls das Gerät direkt an der FRITZ!Box funkt)
    public string Ssid { get; set; } = "";
    public string Band { get; set; } = "";
    public int? Signal { get; set; }
    public string WlanSpeed { get; set; } = "";
    public string SignalText => Signal is int s ? SignalBars(s) + " " + s + " %" : "";
    public string SignalQuality => Signal is int s ? (s >= 70 ? "gut" : s >= 40 ? "mittel" : "schwach") : "";

    public static string SignalBars(int s) => s >= 75 ? "▂▄▆█" : s >= 50 ? "▂▄▆" : s >= 25 ? "▂▄" : "▂";
}

public class SmartDevice
{
    public string Name { get; set; } = "";
    public string Radio { get; set; } = "";      // Zigbee/HAN-FUN oder DECT
    public string Type { get; set; } = "";
    public string Product { get; set; } = "";
    public string Manufacturer { get; set; } = "";
    public string Ain { get; set; } = "";
    public string Firmware { get; set; } = "";
    public bool IsPresent { get; set; }
    public string Battery { get; set; } = "";
    public bool BatteryLow { get; set; }
    public string Values { get; set; } = "";
    public string StatusText => !IsPresent ? "Nicht erreichbar" : BatteryLow ? "Batterie schwach" : "Verbunden";
    public string Level => !IsPresent ? "bad" : BatteryLow ? "warn" : "ok";

    // Steuerbare Funktionen
    public Cap Caps { get; set; }
    public bool HasSwitch { get; set; }
    public bool HasSimpleOnOff { get; set; }
    public bool? SwitchOn { get; set; }
    public double? TSoll { get; set; }      // Soll-Temperatur in °C (Heizkörperregler)
    public List<(string Label, string Value)> Details { get; } = new();   // zusätzliche Angaben für die Detailansicht (z. B. aus dem OBI-Konto)
    public double? KwhToday { get; set; }   // Tageszähler des Geräts selbst (z. B. Tapo P110), falls vorhanden
    public double? KwhMonth { get; set; }   // Monatszähler des Geräts selbst
    public double? PowerW { get; set; }     // aktuelle Leistung (Steckdosen mit Messfunktion)
    public double? EnergyWh { get; set; }   // Zählerstand in Wh
    public bool HasThermostat { get; set; }
    public double? TIst { get; set; }       // gemessene Temperatur am Regler
    public double? Komfort { get; set; }
    public double? Absenk { get; set; }
    public bool WindowOpen { get; set; }
    public bool Boost { get; set; }
    public DateTime? BoostEnd { get; set; }
    public DateTime? NextChange { get; set; }
    public double? NextTemp { get; set; }

    // Eigene Angaben
    public string Alias { get; set; } = "";
    public string Group { get; set; } = "";
    public string Room { get; set; } = "";
    public string RoomGroup => Room.Length > 0 ? Room : "Ohne Raum";
    public string Note { get; set; } = "";
    public bool IsNew { get; set; }
    public bool IsImportant { get; set; }
    public DateTime FirstSeen { get; set; }
    public string Key => "zb:" + Ain;
    public string DisplayName => Alias.Length > 0 ? Alias : Name;
    public string Info => IsNew ? "● Neu" : "";
    public SmartDevice With(params (string, string)[] rows) { foreach (var (l, v) in rows) if (!string.IsNullOrWhiteSpace(v)) Details.Add((l, v)); return this; }
}
