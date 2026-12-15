namespace FritzNetMonitor;

/// <summary>Ein Prüfpunkt: Sev 0 = in Ordnung, 1 = prüfen, 2 = Warnung. Sig beschreibt den Stand; wer „gewollt“ markiert, markiert genau diesen Stand.</summary>
public record SettingCheck(string Id, string Title, int Sev, string Text, string Hint, string Sig);

/// <summary>Prüft die (lesend abgefragten) Einstellungen der FRITZ!Box auf typische Fehlkonfigurationen und gibt zu jedem Punkt eine Begründung und einen Weg zur Korrektur.</summary>
public static partial class SettingsCheck
{
    static readonly Dictionary<int, string> PortNames = new() { [21] = "FTP", [22] = "SSH", [23] = "Telnet", [135] = "RPC", [139] = "Windows-Freigabe", [445] = "Windows-Freigabe (SMB)", [3389] = "Remotedesktop", [5900] = "VNC", [5901] = "VNC", [554] = "Kamera-Videostrom (RTSP)", [8554] = "Kamera-Videostrom (RTSP)" };

    public static List<SettingCheck> Run(SecurityInfo s, IReadOnlyList<NetDevice> net, IEnumerable<(string Ip, string Mac, string Name)> cams)
    {
        var r = new List<SettingCheck>();
        void Add(string id, string title, int sev, string text, string hint, string sig = "") => r.Add(new(id, title, sev, text, hint, sig.Length > 0 ? sig : sev.ToString()));

        // Firmware
        if (s.UpgradeAvailable == true) Add("fw", "Firmware der FRITZ!Box", 2, $"Es gibt ein Update{(s.NewVersion.Length > 0 ? " (" + s.NewVersion + ")" : "")}; installiert ist {s.Firmware}. Updates schließen bekannte Sicherheitslücken.", "FRITZ!Box: System → Update.", "upd:" + s.NewVersion);
        else if (s.UpgradeAvailable == false) Add("fw", "Firmware der FRITZ!Box", 0, $"Aktuell ({s.Firmware}).", "");
        else Add("fw", "Firmware der FRITZ!Box", 1, "Der Update-Stand konnte nicht abgefragt werden.", "FRITZ!Box: System → Update.", "unk");

        var au = s.AutoUpdate.Trim().ToLowerInvariant();
        if (au == "off") Add("autoupd", "Automatische Updates", 1, "Die Box sucht nicht selbst nach Updates. Sicherheitslücken bleiben dann länger offen.", "FRITZ!Box: System → Update → Auto-Update.", "off");
        else if (au.Length > 0) Add("autoupd", "Automatische Updates", 0, au == "check" ? "Die Box sucht selbst nach Updates und meldet sie (installiert sie aber nicht von allein)." : "Eingeschaltet.", "");

        // Fernzugriff
        if (s.RemoteAccess == true) Add("remote", "Fernzugriff aus dem Internet", 1, $"Der Internetzugriff auf die FRITZ!Box ist eingeschaltet{(s.RemotePort.Length > 0 ? " (Port " + s.RemotePort + ")" : "")}: Die Anmeldeseite der Box ist aus dem Internet erreichbar. Anmelden kann sich von außen aber nur ein Benutzer, der dafür freigegeben ist – das kann die App nicht sehen. Nur sinnvoll, wenn Sie ihn nutzen; dann mit starkem Kennwort und Bestätigung per App (Zwei-Faktor).", "Dienst aus/an: FRITZ!Box → Internet → Freigaben → FRITZ!Box-Dienste. Pro Benutzer: System → FRITZ!Box-Benutzer → Benutzer → „Zugang auch aus dem Internet erlaubt“ (bitte dort prüfen, wer es darf).", "on:" + s.RemotePort);
        else if (s.RemoteAccess == false) Add("remote", "Fernzugriff aus dem Internet", 0, "Aus.", "");

        // Portfreigaben
        var live = s.MapsEx.Count > 0 ? s.MapsEx : s.Mappings.Select(m => (m.Text, "", "", "", m.Port)).ToList();
        if (live.Count == 0) Add("ports", "Portfreigaben", 0, "Keine – von außen ist kein Gerät im Heimnetz direkt erreichbar.", "");
        else
        {
            var lines = new List<string>(); int sev = 1; var sigParts = new List<string>();
            foreach (var m in live)
            {
                var dev = m.Item4.Length > 0 ? net.FirstOrDefault(d => d.Ip == m.Item4) : null;
                string tgt = m.Item4.Length > 0 ? (dev != null ? dev.DisplayName : "unbekanntes Gerät " + m.Item4) : "";
                var notes = new List<string>();
                if (PortNames.TryGetValue(m.Item5, out var pn) && m.Item5 != 554 && m.Item5 != 8554) { sev = 2; notes.Add($"sensibler Dienst: {pn}"); }
                if ((m.Item5 is 554 or 8554) || (cams.Any(c => c.Ip == m.Item4 && m.Item4.Length > 0))) { sev = 2; notes.Add("Kamera erreichbar aus dem Internet"); }
                if (m.Item4.Length > 0 && dev == null) { notes.Add("Ziel ist im Heimnetz unbekannt"); }
                else if (dev != null && !dev.IsOnline) notes.Add("Zielgerät ist offline – Freigabe vermutlich übrig geblieben");
                lines.Add($"• {m.Item1}{(m.Item3.Length > 0 ? $" ({m.Item2} {m.Item3} → {tgt.Trim()}:{m.Item5})" : "")}{(notes.Count > 0 ? " – " + string.Join(", ", notes) : "")}");
                sigParts.Add($"{m.Item1}|{m.Item2}|{m.Item3}|{m.Item4}|{m.Item5}");
            }
            Add("ports", "Portfreigaben", sev, $"{live.Count} Freigabe(n) aus dem Internet ins Heimnetz:\n" + string.Join("\n", lines) + "\nJede Freigabe ist ein offener Eingang. Behalten Sie nur, was Sie bewusst nutzen.", "FRITZ!Box: Internet → Freigaben.", string.Join(";", sigParts.OrderBy(x => x)));
        }

        // UPnP
        if (s.Upnp == true) Add("upnp", "UPnP (Geräte öffnen selbst Ports)", 1, "Eingeschaltet: Programme und Geräte im Heimnetz können ohne Rückfrage Ports zum Internet öffnen, auch Schadsoftware. Viele Spiele und Konsolen brauchen es; sonst lieber aus.", "FRITZ!Box: Heimnetz → Netzwerk → Netzwerkeinstellungen → Heimnetzfreigaben (UPnP).", "on");
        else if (s.Upnp == false) Add("upnp", "UPnP (Geräte öffnen selbst Ports)", 0, "Aus.", "");

        // WLAN
        if (s.Wlans.Count == 0) Add("wlan", "WLAN-Verschlüsselung", 1, "Es konnten keine aktiven WLAN-Netze abgefragt werden.", "FRITZ!Box: WLAN → Sicherheit.", "none");
        else if (s.WeakWlan.Count > 0) Add("wlan", "WLAN-Verschlüsselung", 2, $"Nicht zeitgemäß geschützt: {string.Join(", ", s.WeakWlan)}. Offene oder alte (WEP/WPA) Netze lassen sich mitlesen oder knacken.", "FRITZ!Box: WLAN → Sicherheit → WPA2 oder WPA3 wählen.", "weak:" + string.Join(",", s.WeakWlan.OrderBy(x => x)));
        else Add("wlan", "WLAN-Verschlüsselung", 0, "Aktiv und zeitgemäß: " + string.Join(", ", s.Wlans) + ".", "");

        // Geräte-Updates
        var upd = net.Where(d => d.UpdateAvailable == "1").Select(d => d.DisplayName).OrderBy(x => x).ToList();
        if (upd.Count > 0) Add("devupd", "Updates für Geräte im Heimnetz", 1, $"Für {upd.Count} Gerät(e) ist ein Firmware-Update verfügbar: {string.Join(", ", upd.Take(6))}{(upd.Count > 6 ? " …" : "")}.", "Im jeweiligen Gerät bzw. FRITZ!Box: Heimnetz → Netzwerk → Gerät → Update.", string.Join(",", upd));
        else Add("devupd", "Updates für Geräte im Heimnetz", 0, "Keine offenen Updates gemeldet.", "");

        // Kameras ohne feste Adresse (wenn die App die Adresse selbst nachführen musste, ist sie nicht fest)
        var moved = cams.Where(c => c.Mac.Length > 0 && !net.Any(d => d.Ip == c.Ip && !d.IsOnline)).Count(c => net.Any(d => new string((d.Mac ?? "").Where(char.IsLetterOrDigit).ToArray()).ToUpperInvariant() == c.Mac && d.Ip.Length > 0 && d.Ip != c.Ip));
        if (moved > 0) Add("camip", "Kameras ohne feste Adresse", 1, $"{moved} Kamera(s) haben eine andere Adresse als eingerichtet. Wechselnde Adressen führen zu Verwechslungen und Ausfällen.", "FRITZ!Box: Heimnetz → Netzwerk → Gerät bearbeiten → „Diesem Netzwerkgerät immer die gleiche IPv4-Adresse zuweisen“.", "moved:" + moved);
        return r;
    }
}
