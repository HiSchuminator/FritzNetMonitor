using System.IO;
using System.Text.Json;

namespace FritzNetMonitor;

public static class AppEnv
{
    /// <summary>Demo-Modus: nichts auf die Festplatte schreiben.</summary>
    public static bool Demo;

    /// <summary>Hat die FRITZ!Box Internet? (Auskunft der Box, ohne eigene Internetzugriffe.) Alle Internet-Funktionen der App fragen das ab und pausieren, statt zu warten.</summary>
    public static volatile bool InternetUp = true;
    public static DateTime InternetDownSince;
    public static event Action<bool>? InternetChanged;
    public static void SetInternet(bool up)
    {
        if (up == InternetUp) return;
        InternetUp = up; if (!up) InternetDownSince = DateTime.Now;
        Log(up ? "Internet wieder verfügbar – Internetfunktionen laufen wieder" : "Kein Internet laut FRITZ!Box – Internetfunktionen (Updates, Handy-Warnungen, Geschwindigkeitstest, Sicherung) pausieren");
        try { InternetChanged?.Invoke(up); } catch { }
    }

    /// <summary>Kleine Diagnosedatei (nur Fehlertexte, keine Kennwörter).</summary>
    static readonly object LogLock = new();
    public static void Log(string msg)
    {
        if (Demo) return;
        try
        {
            var f = System.IO.Path.Combine(Dir, "debug.log");
            lock (LogLock)
            {
                var line = $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} {msg.Replace('\n', ' ')}";
                var old = System.IO.File.Exists(f) ? System.IO.File.ReadAllLines(f).Where(l => l.Length > 0).ToList() : new List<string>();
                // Älteres Protokoll (neueste Zeile unten) einmalig umdrehen: neueste Einträge stehen oben
                if (old.Count > 1 && string.CompareOrdinal(old[0].Length >= 19 ? old[0][..19] : "", old[^1].Length >= 19 ? old[^1][..19] : "") < 0) old.Reverse();
                if (old.Count > 5000) old = old.Take(2500).ToList();
                old.Insert(0, line);
                var tmp = f + ".tmp"; System.IO.File.WriteAllLines(tmp, old); System.IO.File.Move(tmp, f, true);
            }
        }
        catch { }
    }

    /// <summary>Profilname (--profile NAME) für eine weitere FRITZ!Box; leer = Standardprofil.</summary>
    public static readonly string Profile = ParseProfile();

    static string ParseProfile()
    {
        var a = Environment.GetCommandLineArgs();
        int i = Array.IndexOf(a, "--profile");
        if (i < 0 || i + 1 >= a.Length) return "";
        return new string(a[i + 1].Where(c => char.IsLetterOrDigit(c) || c is ' ' or '-' or '_').ToArray()).Trim();
    }

    /// <summary>Portabler Modus: Datei portable.txt neben der EXE (oder --portable). Daten liegen dann im Ordner „Daten“ neben der EXE.</summary>
    public static readonly bool Portable =
        Array.IndexOf(Environment.GetCommandLineArgs(), "--portable") >= 0 ||
        File.Exists(Path.Combine(Path.GetDirectoryName(Environment.ProcessPath) ?? ".", "portable.txt"));

    public static string BaseDir
    {
        get
        {
            var d = Portable ? Path.Combine(Path.GetDirectoryName(Environment.ProcessPath) ?? ".", "Daten")
                             : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "FritzNetMonitor");
            Directory.CreateDirectory(d);
            return d;
        }
    }

    /// <summary>Datenordner: Standardprofil direkt, weitere Boxen in profiles\NAME.</summary>
    public static string Dir
    {
        get
        {
            var d = Profile.Length == 0 ? BaseDir : Path.Combine(BaseDir, "profiles", Profile);
            Directory.CreateDirectory(d);
            return d;
        }
    }

    public static string ProfilePrefix => Profile.Length == 0 ? "FritzNetMonitor:" : "FritzNetMonitor[" + Profile + "]:";
}

// ---------- Liste der FRITZ!Box-Profile ----------
public static class Profiles
{
    static string FilePath => Path.Combine(AppEnv.BaseDir, "profiles.json");

    public static List<string> Load()
    {
        try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize<List<string>>(File.ReadAllText(FilePath)) ?? new(); }
        catch { }
        return new List<string>();
    }

    public static void Add(string name)
    {
        var l = Load();
        if (!l.Contains(name, StringComparer.OrdinalIgnoreCase)) l.Add(name);
        File.WriteAllText(FilePath, JsonSerializer.Serialize(l));
    }

    public static void Remove(string name)
    {
        var l = Load(); l.RemoveAll(x => x.Equals(name, StringComparison.OrdinalIgnoreCase));
        File.WriteAllText(FilePath, JsonSerializer.Serialize(l));
    }

    public static void Open(string name)
    {
        var exe = Environment.ProcessPath;
        if (exe == null) return;
        System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(exe, name.Length == 0 ? "" : "--profile \"" + name + "\"") { UseShellExecute = true });
    }
}

// ---------- Einstellungen der App ----------
public class AppSettings
{
    public bool CloseToTray { get; set; } = true;
    public bool Autostart { get; set; }
    public bool NotifyOffline { get; set; } = true;
    public bool NotifyNew { get; set; } = true;
    public bool NotifyBattery { get; set; } = true;
    public bool NotifyInternet { get; set; } = true;
    public bool OfflineConfirm { get; set; } = true;       // Offline-Meldung erst nach 2 Aktualisierungen in Folge
    public bool QuietEnabled { get; set; }
    public string QuietFrom { get; set; } = "22:00";
    public string QuietTo { get; set; } = "07:00";
    public bool AutoReport { get; set; } = true;            // wöchentlicher HTML-Bericht
    public string ReportDir { get; set; } = "";
    public DateTime LastReport { get; set; }
    public bool WidgetOpen { get; set; }
    public double WidgetX { get; set; } = -1;
    public double WidgetY { get; set; } = -1;
    public bool GroupByRoom { get; set; }
    public List<string> HiddenCols { get; set; } = new();
    public string Theme { get; set; } = "auto";           // auto | light | dark
    public double PricePerKwh { get; set; } = 0.35;
    public double BasePricePerMonth { get; set; }          // Grundpreis des Stromanbieters in € pro Monat (optional; nur zur Anzeige, nicht in den Gerätekosten)
    public bool UpdateCheck { get; set; } = true;
    public string UpdateSource { get; set; } = "github:HiSchuminator/FritzNetMonitor";        // Ordner/Freigabe mit version.json + FritzNetMonitor-Setup.exe, oder https-Adresse einer version.json
    public DateTime LastUpdateCheck { get; set; }
    public string OllamaUrl { get; set; } = "http://localhost:11434";   // KI-Auswertung der Analyse (lokal)
    public string OllamaModel { get; set; } = "";
    public string StartPage { get; set; } = "HomeTab";     // Seite nach dem Start: Tab-Name oder "last" (zuletzt geöffnete Seite)
    public string LastPage { get; set; } = "MapTab";
    public int SpeedSchedule { get; set; }                 // 0 aus, 1 täglich, 2 wöchentlich
    public string SpeedTime { get; set; } = "03:30";
    public DateTime LastScheduledSpeed { get; set; }
    public bool ImportantAlarm { get; set; } = true;       // Ausfall wichtiger Geräte / Gruppen auch in den stillen Zeiten melden
    public List<string> AlarmGroups { get; set; } = new();
    public string LastRunVersion { get; set; } = "";
    public Dictionary<string, double> HeatProfiles { get; set; } = new() { ["Abwesend"] = 17, ["Urlaub"] = 12, ["Komfort"] = 21 };
    public Dictionary<string, double?> HeatPrevious { get; set; } = new();   // Stand vor dem letzten Heizprofil (AIN → Soll, null = aus)
    public DateTime HeatPreviousAt { get; set; }
    public List<string> PresenceKeys { get; set; } = new();     // Geräte, die „zu Hause“ anzeigen
    public int PresenceAwayMinutes { get; set; } = 60;
    public bool PresenceSuggest { get; set; }
    public string PresenceState { get; set; } = "";             // "", "home", "away"
    public DateTime PresenceSince { get; set; }
    public DateTime? PresenceOfflineSince { get; set; }
    public string PlanCloudRepo { get; set; } = "";        // privates GitHub-Repository für die verschlüsselte Raumplan-Sicherung (Besitzer/Name)
    public string PlanCloudMode { get; set; } = "ask";     // "ask" = nach Änderungen nachfragen, "never" = nicht mehr fragen
    public string PlanCloudLastHash { get; set; } = "";    // Stand des zuletzt hochgeladenen Plans
    public DateTime PlanCloudLastUpload { get; set; }
    public DateTime PlanCloudAskedAt { get; set; }
    public int CamIntervalSec { get; set; } = 30;          // Standbilder der Kameras: Abstand in Sekunden (0 = nur auf Klick)
    public bool CamGrid { get; set; }                      // Kameraseite als Raster statt als Kacheln
    public Dictionary<string, string> CheckAcks { get; set; } = new();   // „Einstellungen prüfen“: als gewollt markiert (Prüfpunkt → Stand); ändert sich der Stand, kommt die Warnung wieder
    public List<string> CheckSeen { get; set; } = new();                 // bereits gemeldete Warnungen (Prüfpunkt|Stand), damit nur Neues gemeldet wird
    public List<string> PlanHide { get; set; } = new();     // Raumplan: ausgeblendete Gerätetypen
    public bool TileView { get; set; } = true;             // Geräte und Smart Home als Kacheln (false = Tabelle)
    public bool AutoBackup { get; set; }
    public string AutoBackupDir { get; set; } = "";      // leer = Dokumente\FritzNetMonitor-Sicherung
    public int AutoBackupKeep { get; set; } = 7;
    public DateTime LastAutoBackup { get; set; }
    public bool ExperimentalControl { get; set; }      // Dimmer, Rollläden, Lampen: ungetestet, deshalb nur auf Wunsch
    public List<CamEntry> Cameras { get; set; } = new();     // eingerichtete Kameras (Kennwörter in der Anmeldeinformationsverwaltung)
    public double HeatCostPerMonth { get; set; }        // € pro Monat laut Abrechnung (0 = keine Kostenverteilung)
    public string TapoUser { get; set; } = "";           // E-Mail des TP-Link-Kontos für Tapo-Geräte (Kennwort im Windows-Tresor)
    public string MqttServer { get; set; } = "";           // MQTT-Server im Heimnetz (z. B. 192.168.178.40:1883 oder mqtts://…:8883); leer = aus
    public string MqttUser { get; set; } = "";
    public string MqttTopics { get; set; } = "obi/#, tele/+/SENSOR";
    public bool MqttInsecure { get; set; }                  // Zertifikat des Servers nicht prüfen (eigene Zertifizierungsstelle im Heimnetz)
    public double MqttEnergyToWh { get; set; } = 1;         // Faktor, um einen reinen Zählerstand in Wattstunden umzurechnen
    public string HiddenRadios { get; set; } = "";          // ausgeblendete Funkarten auf der Smart-Home-Seite
    public string HiddenConnTypes { get; set; } = "";       // ausgeblendete Verbindungsarten (LAN, WLAN, …) in der Geräteliste
    public string HiddenEventTypes { get; set; } = "";      // ausgeblendete Ereignisarten im Protokoll (Komma-getrennt)
    public string ObiUser { get; set; } = "";               // E-Mail des OBI-Kontos (heyOBI); Kennwort im Tresor
    public string MeterIps { get; set; } = "";            // Adressen von Stromzählern (Shelly, Tasmota/Hichi), die sich nicht am Namen erkennen lassen
    public string TapoIps { get; set; } = "";            // zusätzliche Adressen von Tapo-Geräten, die sich nicht am Namen erkennen lassen
    public bool PhoneAlerts { get; set; }                // Warnungen zusätzlich per ntfy aufs Handy
    public string NtfyServer { get; set; } = "https://ntfy.sh";
    public string NtfyTopic { get; set; } = "";
    public bool NotifyUpdates { get; set; } = true;        // Hinweis auf Updates für Box und Geräte
    public bool NotifyProblems { get; set; } = true;       // Hinweis, wenn die Problemanalyse etwas Neues findet (Kabelsignal, Ausfälle …)
    public Dictionary<string, DateTime> ProblemSeen { get; set; } = new();
    public string Provider { get; set; } = "";
    public double BookedDown { get; set; }                 // gebuchte Geschwindigkeit in Mbit/s (für den Provider-Bericht)
    public double BookedUp { get; set; }
    public bool AutoProviderReport { get; set; } = true;   // Monatsbericht zum Monatswechsel automatisch speichern
    public string LastProviderReport { get; set; } = "";   // "yyyy-MM" des zuletzt erstellten Berichts
    public bool SetupDone { get; set; }                    // Einrichtungsassistent abgeschlossen (oder nicht nötig)
    public string BoxName { get; set; } = "";
    public List<string> MapCollapsed { get; set; } = new();   // Knoten (Powerline/Repeater), deren Geräte auf der Karte eingeklappt sind
    public List<string> MapExpanded { get; set; } = new();    // Knoten, die der Nutzer bewusst aufgeklappt hat             // eigener Anzeigename der FRITZ!Box (Seitenleiste)
}

public static class AppSettingsStore
{
    static string FilePath => Path.Combine(AppEnv.Dir, "appsettings.json");
    static AppSettings? _cache;

    public static AppSettings Current => _cache ??= Load();

    static AppSettings Load()
    {
        try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(FilePath)) ?? new(); }
        catch { }
        return new AppSettings();
    }

    public static void Save()
    {
        if (AppEnv.Demo) return;
        File.WriteAllText(FilePath, JsonSerializer.Serialize(Current, new JsonSerializerOptions { WriteIndented = true }));
    }
}

// ---------- Eigene Namen, Räume, Notizen, "bekannt"-Status ----------
public class DeviceMeta
{
    public string Alias { get; set; } = "";
    public string Room { get; set; } = "";
    public string Note { get; set; } = "";
    public bool Known { get; set; }
    public bool Important { get; set; }
    public string Group { get; set; } = "";
    public string Via { get; set; } = "";
    public DateTime FirstSeen { get; set; } = DateTime.Now;
    public string Name { get; set; } = "";          // zuletzt gemeldeter Gerätename (für die Wiedererkennung bei neuer MAC)
    public string Conn { get; set; } = "";
    public DateTime LastSeen { get; set; } = DateTime.Now;
    public string Replaced { get; set; } = "";      // Schlüssel des Eintrags, der dieses Gerät mit neuer MAC fortsetzt
}

public class MetaFile
{
    public bool Initialized { get; set; }
    public Dictionary<string, DeviceMeta> Devices { get; set; } = new();
}

public static class MetaStore
{
    static string FilePath => Path.Combine(AppEnv.Dir, "meta.json");
    static MetaFile? _f;
    static MetaFile F => _f ??= Load();

    static MetaFile Load()
    {
        if (AppEnv.Demo) return new MetaFile();
        try { if (File.Exists(FilePath)) return JsonSerializer.Deserialize<MetaFile>(File.ReadAllText(FilePath)) ?? new(); }
        catch { }
        return new MetaFile();
    }

    static void Save()
    {
        if (AppEnv.Demo) return;
        File.WriteAllText(FilePath, JsonSerializer.Serialize(F, new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>
    /// Überträgt Alias/Raum/Notiz/"Neu" auf die Geräte. Beim allerersten Lauf gelten alle vorhandenen Geräte
    /// als bekannt (Ausgangsbasis). Gibt die Namen der neu aufgetauchten Geräte zurück.
    /// </summary>
    public static List<string> Sync(List<NetDevice> net, List<SmartDevice> smart)
    {
        bool baseline = !F.Initialized;
        var fresh = new List<string>();
        var onlineKeys = new HashSet<string>(net.Where(x => x.IsOnline && x.Key.Length > 0).Select(x => x.Key));
        foreach (var d in net)
        {
            if (d.Key.Length == 0) continue;
            if (!F.Devices.TryGetValue(d.Key, out var m))
            {
                m = new DeviceMeta { Known = baseline, FirstSeen = DateTime.Now };
                var oldKey = baseline ? null : Recognize.Match(d, F.Devices.Where(kv => kv.Value.Replaced.Length == 0), onlineKeys);
                if (oldKey != null)
                {
                    var o = F.Devices[oldKey];
                    m.Alias = o.Alias; m.Room = o.Room; m.Group = o.Group; m.Note = o.Note; m.Important = o.Important; m.Known = true; m.FirstSeen = o.FirstSeen; m.Via = o.Via;
                    o.Replaced = d.Key;
                    EventLog.Add("Gerät", $"{(o.Alias.Length > 0 ? o.Alias : d.Name)} wiedererkannt (neue MAC-Adresse, kein neues Gerät)", false);
                }
                F.Devices[d.Key] = m;
                if (!baseline && oldKey == null) fresh.Add(d.DisplayName);
            }
            if (d.Name.Length > 0) m.Name = d.Name;
            if (d.Connection.Length > 0) m.Conn = d.Connection;
            if (d.IsOnline && DateTime.Now - m.LastSeen > TimeSpan.FromMinutes(30)) m.LastSeen = DateTime.Now;
            d.Alias = m.Alias; d.Room = m.Room; d.Group = m.Group; d.Note = m.Note; d.IsNew = !m.Known; d.FirstSeen = m.FirstSeen; d.IsImportant = m.Important; d.ViaKey = m.Via;
        }
        foreach (var s in smart)
        {
            if (!F.Devices.TryGetValue(s.Key, out var m))
            {
                m = new DeviceMeta { Known = baseline, FirstSeen = DateTime.Now };
                F.Devices[s.Key] = m;
                if (!baseline) fresh.Add(s.DisplayName);
            }
            s.Alias = m.Alias; s.Room = m.Room; s.Group = m.Group; s.Note = m.Note; s.IsNew = !m.Known; s.FirstSeen = m.FirstSeen; s.IsImportant = m.Important;
        }
        F.Initialized = true;
        Save();
        return fresh;
    }

    public static DeviceMeta Get(string key) => F.Devices.TryGetValue(key, out var m) ? m : new DeviceMeta { Known = true };

    public static void SetInfo(string key, string alias, string room, string note, bool? important = null)
    {
        if (!F.Devices.TryGetValue(key, out var m)) F.Devices[key] = m = new DeviceMeta { Known = true };   // vom Nutzer bearbeitet = bekannt
        m.Alias = alias.Trim(); m.Room = room.Trim(); m.Note = note.Trim();
        if (important != null) m.Important = important.Value;
        Save();
    }

    public static void SetGroup(string key, string group)
    {
        if (!F.Devices.TryGetValue(key, out var m)) F.Devices[key] = m = new DeviceMeta { Known = true };
        m.Group = group.Trim(); Save();
    }

    public static IEnumerable<string> Groups() =>
        F.Devices.Values.Select(m => m.Group).Where(g => g.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(g => g);

    public static bool GroupHasOthers(string group, string exceptKey) =>
        F.Devices.Any(kv => kv.Key != exceptKey && kv.Value.Group.Equals(group, StringComparison.OrdinalIgnoreCase));

    public static void SetVia(string key, string via)
    {
        if (!F.Devices.TryGetValue(key, out var m)) F.Devices[key] = m = new DeviceMeta { Known = true };
        m.Via = via; Save();
    }

    public static void MarkKnown(string key)
    {
        if (F.Devices.TryGetValue(key, out var m)) { m.Known = true; Save(); }
    }

    public static void MarkAllKnown()
    {
        foreach (var m in F.Devices.Values) m.Known = true;
        Save();
    }

    public static IEnumerable<string> Rooms() =>
        F.Devices.Values.Select(m => m.Room).Where(r => r.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(r => r);
}
