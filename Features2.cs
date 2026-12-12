using System.Diagnostics;
using System.IO;
using System.Net.Sockets;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace FritzNetMonitor;

// ============================================================ Firmware & Sicherheit
public class SecurityInfo
{
    public string Model = "", Firmware = "", NewVersion = "", AutoUpdate = "", RemotePort = "";
    public bool? UpgradeAvailable, RemoteAccess, MyFritz, Upnp;
    public List<(string Text, int Port)> Mappings = new();
    public List<string> Wlans = new(), WeakWlan = new();
    public DateTime At = DateTime.Now;

    public static SecurityInfo Demo() => new()
    {
        Model = "FRITZ!Box 6690 Cable", Firmware = "8.20", NewVersion = "8.21", UpgradeAvailable = true, AutoUpdate = "check", RemoteAccess = true, RemotePort = "443", MyFritz = false, Upnp = true,
        Mappings = { ("Wallbox (TCP 8080 → 192.168.178.51:80)", 8080), ("Fernwartung (TCP 3389 → 192.168.178.21:3389)", 3389) },
        Wlans = { "Heimnetz (WPA2)", "Gast (WPA2)" }
    };
}

/// <summary>Regeln für Updates (Box und Geräte), Sicherheit und die Einschätzung neuer Geräte.</summary>
public static class Extras
{
    public static SecurityInfo? Security;

    public static List<Finding> DeviceUpdateFindings(IReadOnlyList<NetDevice> net)
    {
        var f = new List<Finding>();
        var upd = net.Where(d => d.UpdateAvailable == "1").Select(d => d.DisplayName).ToList();
        if (upd.Count > 0)
            f.Add(new(1, "Updates", $"Für {upd.Count} Gerät(e) ist ein Firmware-Update verfügbar: {string.Join(", ", upd.Take(5))}{(upd.Count > 5 ? " …" : "")}. Die Installation erfolgt in der Oberfläche des jeweiligen Geräts."));
        return f;
    }

    static readonly int[] RiskyPorts = { 21, 22, 23, 445, 139, 3389, 5900, 5901, 135 };

    public static List<Finding> SecurityFindings()
    {
        var f = new List<Finding>(); var s = Security;
        if (s == null) return f;
        if (s.UpgradeAvailable == true)
            f.Add(new(1, "Updates", $"Für die FRITZ!Box ist ein Update verfügbar (installiert {s.Firmware}{(s.NewVersion.Length > 0 ? ", neu " + s.NewVersion : "")}). Installation in der FRITZ!Box unter System → Update. Updates schließen Sicherheitslücken."));
        if (s.RemoteAccess == true)
            f.Add(new(1, "Sicherheit", $"Der Fernzugriff auf die FRITZ!Box aus dem Internet ist aktiv{(s.RemotePort.Length > 0 ? " (Port " + s.RemotePort + ")" : "")}. Nur aktiv lassen, wenn Sie ihn nutzen – sonst in der FRITZ!Box unter System → FRITZ!Box-Benutzer → Anmeldung im Heimnetz/Internetzugriff ausschalten."));
        if (s.Mappings.Count > 0)
        {
            bool risky = s.Mappings.Any(m => RiskyPorts.Contains(m.Port));
            f.Add(new(risky ? 2 : 1, "Sicherheit", $"{s.Mappings.Count} Portfreigabe(n) aus dem Internet ins Heimnetz: {string.Join("; ", s.Mappings.Take(4).Select(m => m.Text))}{(s.Mappings.Count > 4 ? " …" : "")}." +
                (risky ? " Mindestens eine Freigabe betrifft einen sensiblen Dienst (z. B. Remotedesktop, Dateifreigabe, SSH) – das ist ein Angriffsziel; bitte prüfen, ob sie wirklich nötig ist (Internet → Freigaben)." : " Bitte prüfen, ob alle gewollt sind (Internet → Freigaben).")));
        }
        foreach (var w in s.WeakWlan) f.Add(new(2, "Sicherheit", $"WLAN „{w}“ ist nicht zeitgemäß geschützt. In der FRITZ!Box unter WLAN → Sicherheit auf WPA2 oder WPA3 umstellen."));
        if (f.All(x => x.Area != "Sicherheit" && x.Area != "Updates") && s.Firmware.Length > 0)
            f.Add(new(0, "Sicherheit", $"Firmware {s.Firmware} aktuell, kein Fernzugriff aus dem Internet, keine Portfreigaben."));
        return f;
    }

    // ------------------------------------------------------------ Neues Gerät: Einschätzung
    public static string Assess(NetDevice d)
    {
        var pro = new List<string>(); var con = new List<string>();
        var guess = DeviceId.NameHints.Select(h => (h.Guess, ok: System.Text.RegularExpressions.Regex.IsMatch(d.Name + " " + d.FriendlyName, h.Rx, System.Text.RegularExpressions.RegexOptions.IgnoreCase))).FirstOrDefault(x => x.ok).Guess;
        var vendor = DeviceId.VendorCached(d.Mac);
        if (!string.IsNullOrEmpty(guess)) pro.Add("Name deutet auf: " + guess);
        if (vendor.Length > 0) pro.Add("Hersteller laut MAC: " + vendor);
        if (d.IsGuest) pro.Add("im Gastnetz (hat keinen Zugriff auf Ihr Heimnetz)");
        if (DeviceId.IsRandomMac(d.Mac)) pro.Add("zufällige MAC-Adresse – typisch für Smartphones/Tablets mit Privatsphäre-Funktion (Hersteller daher nicht erkennbar)");
        else if (vendor.Length == 0 && d.Mac.Length > 0) con.Add("Hersteller nicht ermittelbar");
        if (string.IsNullOrEmpty(guess) && d.Name.Length == 0) con.Add("kein Gerätename gemeldet");
        var t = d.FirstSeen == default ? DateTime.Now : d.FirstSeen;
        if (t.Hour < 5) con.Add($"erstmals nachts gesehen ({t:HH:mm} Uhr)");
        if (d.Connection.Contains("WLAN", StringComparison.OrdinalIgnoreCase) && !d.IsGuest) pro.Add("verbindet sich per WLAN (Besitzer kennt Ihr WLAN-Kennwort)");
        var sb = new StringBuilder();
        string verdict = con.Count == 0 && pro.Count >= 2 ? "Wahrscheinlich harmlos – bitte trotzdem kurz prüfen, ob Sie das Gerät kennen."
            : con.Count >= 2 || (con.Count == 1 && pro.Count == 0) ? "Bitte genau prüfen – nur wenige Hinweise auf ein bekanntes Gerät."
            : "Unklar – prüfen, ob Sie das Gerät kennen.";
        sb.AppendLine(verdict);
        if (pro.Count > 0) sb.AppendLine("Spricht für ein bekanntes Gerät: " + string.Join("; ", pro) + ".");
        if (con.Count > 0) sb.AppendLine("Auffällig: " + string.Join("; ", con) + ".");
        sb.Append("Hilft die Zuordnung nicht: „Identifizieren“ prüft offene Dienste; mit „Internet sperren“ lässt sich das Gerät sofort aussperren.");
        return sb.ToString();
    }
}

// ============================================================ Störung: Anbieter oder lokal?
public record OutageVerdict(string Who, string Headline, List<string> Evidence, string Report);

public static class Outage
{
    /// <summary>Prüft vom PC aus, ob das Internet durch die Box erreichbar ist (Namensauflösung und TCP-Verbindung).</summary>
    public static async Task<(bool dns, bool tcp)> ReachAsync()
    {
        bool dns = false, tcp = false;
        try { var a = await System.Net.Dns.GetHostAddressesAsync("speed.cloudflare.com").WaitAsync(TimeSpan.FromSeconds(4)); dns = a.Length > 0; } catch { }
        foreach (var ip in new[] { "1.1.1.1", "8.8.8.8" })
        {
            try { using var c = new TcpClient(); await c.ConnectAsync(ip, 443).WaitAsync(TimeSpan.FromSeconds(3)); if (c.Connected) { tcp = true; break; } } catch { }
        }
        return (dns, tcp);
    }

    public static OutageVerdict Analyze(WanInfo? wan, (bool dns, bool tcp)? reach)
    {
        var ev = new List<string>(); string who = "Unklar", head;
        var now = DateTime.Now;
        var outs = EventLog.All.Where(e => e.Kind == "Internet" && e.Bad && e.T >= now.AddDays(-7)).OrderBy(e => e.T).ToList();
        var dx = wan?.Docsis;
        double? merMin = null, dsMin = null, dsMax = null, usMax = null; long unc24 = 0;
        if (dx is { Available: true })
        {
            var mer = dx.Ds.Where(c => c.Quality != null).Select(c => c.Quality!.Value).ToList(); if (mer.Count > 0) merMin = mer.Min();
            var dp = dx.Ds.Where(c => c.Power != null).Select(c => c.Power!.Value).ToList(); if (dp.Count > 0) { dsMin = dp.Min(); dsMax = dp.Max(); }
            var up = dx.Us.Where(c => c.Power != null).Select(c => c.Power!.Value).ToList(); if (up.Count > 0) usMax = up.Max();
            long prev = -1;
            foreach (var s in History.All.Where(s => s.T >= now.AddHours(-24) && s.Uncorr != null).OrderBy(s => s.T)) { if (prev >= 0 && s.Uncorr!.Value > prev) unc24 += s.Uncorr.Value - prev; prev = s.Uncorr!.Value; }
        }
        bool cableBad = (merMin != null && merMin < 30) || unc24 >= 500 || (dsMin != null && (dsMin < -10 || dsMax > 10)) || (usMax != null && usMax > 52);
        bool noCarrier = wan != null && !wan.Connected && ((wan.LastError ?? "").Contains("CARRIER", StringComparison.OrdinalIgnoreCase) || (wan.LinkStatus.Length > 0 && !wan.LinkStatus.Equals("Up", StringComparison.OrdinalIgnoreCase)) || (dx != null && dx.Available == false && wan.AccessType.Contains("DOCSIS", StringComparison.OrdinalIgnoreCase)));

        if (wan == null) { head = "Keine Verbindung zur FRITZ!Box – Ursache unklar."; ev.Add("Die Box ist von diesem PC aus nicht abfragbar (Box, Netzwerkkabel/WLAN oder PC prüfen)."); }
        else if (!wan.Connected)
        {
            ev.Add($"Die Box meldet: getrennt ({wan.Status}{(wan.LastError is "" or "ERROR_NONE" ? "" : ", " + wan.LastError)}).");
            if (noCarrier) { who = "Anbieter"; head = "Vermutlich Störung beim Anbieter oder an der Leitung (Kabelsignal fehlt)."; ev.Add("Die Box findet kein Kabelsignal. Das liegt fast immer an Leitung, Hausanschluss oder Anbieter – nicht an Ihrem Heimnetz."); ev.Add("Selbst prüfen: Koax-Stecker an Box und Dose fest? Dann Störungsseite des Anbieters ansehen und Störung melden."); }
            else { who = "Unklar"; head = "Die Einwahl beim Anbieter schlägt fehl – Ursache noch unklar."; ev.Add("Kabelsignal ist vorhanden, aber die Anmeldung beim Anbieter klappt nicht. Häufig Anbieterstörung; sonst Box neu starten."); }
        }
        else if (reach is { } r && !r.dns && !r.tcp)
        { who = "Anbieter"; head = "Die Box meldet „verbunden“, aber es kommen keine Daten durch – vermutlich Störung beim Anbieter."; ev.Add("Weder Namensauflösung noch Verbindung zu Internetadressen gelingt, obwohl die Box online ist."); ev.Add("Selbst prüfen: Box einmal neu starten. Hilft das nicht, Störung beim Anbieter melden."); }
        else if (reach is { } r2 && r2.tcp && !r2.dns)
        { who = "Anbieter"; head = "Internet ist erreichbar, aber die Namensauflösung (DNS) fällt aus – meist DNS-Problem beim Anbieter."; ev.Add("Tipp: in der Box unter Internet → Zugangsdaten alternativ einen öffentlichen DNS-Server eintragen."); }
        else
        {
            head = outs.Count == 0 ? "Aktuell keine Störung erkennbar – das Internet funktioniert." : "Aktuell läuft das Internet; es gab in den letzten 7 Tagen Ausfälle.";
            if (reach == null) ev.Add("Erreichbarkeit nicht geprüft („Jetzt prüfen“ testet Namensauflösung und Verbindung).");
            else ev.Add("Erreichbarkeit geprüft: Namensauflösung und Verbindung funktionieren.");
            if (outs.Count > 0)
            {
                ev.Add($"{outs.Count} Ausfall/Ausfälle in 7 Tagen (zuletzt {outs[^1].T:dd.MM. HH:mm}).");
                if (cableBad) { who = "Anbieter"; head = "Die Ausfälle passen zu auffälligen Kabelwerten – vermutlich Leitungs-/Anbieterproblem."; }
                else { who = "Unklar"; ev.Add("Die Kabelwerte sind aktuell unauffällig – Ausfälle dann eher kurzzeitige Anbieter-Störungen, Box-Neustarts oder Stromausfälle."); }
            }
        }
        if (cableBad)
        {
            var bad = new List<string>();
            if (merMin != null && merMin < 30) bad.Add($"Signalqualität nur {merMin:0.#} dB");
            if (unc24 >= 500) bad.Add($"{unc24:N0} neue nicht korrigierbare Fehler in 24 h");
            if (dsMin != null && (dsMin < -10 || dsMax > 10)) bad.Add($"Downstream-Pegel {dsMin:0.#}…{dsMax:0.#} dBmV");
            if (usMax != null && usMax > 52) bad.Add($"Upstream-Pegel {usMax:0.#} dBmV");
            ev.Add("Auffällige Kabelwerte: " + string.Join(", ", bad) + " – das spricht für ein Leitungsproblem, das der Anbieter beheben muss.");
            if (who == "Unklar" && wan?.Connected == true && outs.Count == 0) { who = "Anbieter"; head = "Internet läuft, aber die Kabelwerte sind auffällig – Vorwarnung für eine Leitungsstörung."; }
        }
        else if (dx is { Available: true }) ev.Add("Kabelwerte unauffällig.");

        // Text für die Störungsmeldung (ohne Namen, IP- oder MAC-Adressen)
        var rp = new StringBuilder(); var s0 = AppSettingsStore.Current;
        rp.AppendLine($"Störungsmeldung – Zusammenfassung vom {now:dd.MM.yyyy HH:mm}");
        if (s0.Provider.Length > 0) rp.AppendLine($"Anbieter/Tarif: {s0.Provider}" + (s0.BookedDown > 0 ? $" ({s0.BookedDown:0} / {s0.BookedUp:0} Mbit/s gebucht)" : ""));
        rp.AppendLine("Anschluss: " + (wan?.AccessType is { Length: > 0 } at ? at : "Kabel") + (wan?.MaxDown is long md && md > 0 ? $", Synchronrate {md / 1e6:0} / {(wan.MaxUp ?? 0) / 1e6:0} Mbit/s" : ""));
        rp.AppendLine("Aktueller Zustand: " + (wan == null ? "unbekannt" : wan.Connected ? "Internet verbunden" : $"getrennt ({wan.LastError})"));
        rp.AppendLine($"Ausfälle der letzten 7 Tage: {outs.Count}" + (outs.Count > 0 ? " (" + string.Join(", ", outs.TakeLast(8).Select(o => o.T.ToString("dd.MM. HH:mm"))) + ")" : ""));
        if (dx is { Available: true })
            rp.AppendLine($"Kabelwerte: schlechteste Signalqualität {merMin:0.#} dB, Downstream-Pegel {dsMin:0.#} bis {dsMax:0.#} dBmV, Upstream-Pegel max. {usMax:0.#} dBmV, {unc24:N0} nicht korrigierbare Fehler in 24 h.");
        var sp = SpeedTest.All.OrderByDescending(x => x.T).Take(3).ToList();
        if (sp.Count > 0) rp.AppendLine("Geschwindigkeitstests: " + string.Join("; ", sp.Select(x => $"{x.T:dd.MM. HH:mm} {x.Down:0}/{x.Up:0} Mbit/s, Ping {x.PingMs:0} ms")));
        rp.AppendLine("Eigene Prüfung: " + head);
        rp.AppendLine("Bitte um Prüfung der Leitung und der Pegelwerte am Anschluss sowie um Rückmeldung zur Störung.");
        return new OutageVerdict(who, head, ev, rp.ToString());
    }
}

// ============================================================ PDF
public static class PdfExport
{
    public static string? Browser()
    {
        foreach (var p in new[]
        {
            @"C:\Program Files (x86)\Microsoft\Edge\Application\msedge.exe", @"C:\Program Files\Microsoft\Edge\Application\msedge.exe",
            @"C:\Program Files\Google\Chrome\Application\chrome.exe", @"C:\Program Files (x86)\Google\Chrome\Application\chrome.exe"
        }) if (File.Exists(p)) return p;
        return null;
    }

    /// <summary>Wandelt eine HTML-Datei mit dem vorhandenen Edge/Chrome (ohne Fenster) in ein PDF um. Rückgabe: Pfad oder null.</summary>
    public static async Task<string?> FromHtmlAsync(string htmlPath, string? pdfPath = null)
    {
        var exe = Browser(); if (exe == null) return null;
        pdfPath ??= Path.ChangeExtension(htmlPath, ".pdf");
        try
        {
            if (File.Exists(pdfPath)) File.Delete(pdfPath);
            var prof = Path.Combine(Path.GetTempPath(), "fnm-pdf-" + Guid.NewGuid().ToString("N")[..8]);
            var psi = new ProcessStartInfo(exe) { UseShellExecute = false, CreateNoWindow = true };
            foreach (var a in new[] { "--headless=new", "--disable-gpu", "--no-pdf-header-footer", "--user-data-dir=" + prof, "--print-to-pdf=" + pdfPath, new Uri(htmlPath).AbsoluteUri }) psi.ArgumentList.Add(a);
            using var pr = Process.Start(psi)!;
            await pr.WaitForExitAsync(new CancellationTokenSource(TimeSpan.FromSeconds(40)).Token);
            try { Directory.Delete(prof, true); } catch { }
            return File.Exists(pdfPath) ? pdfPath : null;
        }
        catch (Exception ex) { AppEnv.Log("PDF: " + ex.Message); return null; }
    }
}

// ============================================================ Gruppen-Dialog
public static class GroupDialog
{
    public static bool Show(Window owner, string device, string current, IEnumerable<string> groups, ref bool alarm, out string group)
    {
        var w = Dlg.Base(owner, "Gruppe", 460);
        var p = new StackPanel { Margin = new Thickness(18) };
        p.Children.Add(new TextBlock { Text = $"Gruppe für „{device}“", FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 8) });
        p.Children.Add(new TextBlock { Text = "Gruppen fassen Geräte zusammen (z. B. „Server“, „Kinder“, „Büro“). Leer lassen = keine Gruppe.", TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Gray, Margin = new Thickness(0, 0, 0, 8) });
        var cb = new ComboBox { IsEditable = true, Text = current, Margin = new Thickness(0, 0, 0, 10) };
        foreach (var g in groups) cb.Items.Add(g);
        p.Children.Add(cb);
        var al = new CheckBox { Content = "Ausfall von Geräten dieser Gruppe sofort melden (auch in den stillen Zeiten)", IsChecked = alarm, Margin = new Thickness(0, 0, 0, 12), };
        p.Children.Add(al);
        var row = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right };
        var ok = Dlg.Btn("OK", true); var no = Dlg.Btn("Abbrechen", false, true);
        ok.Click += (_, _) => w.DialogResult = true;
        row.Children.Add(ok); row.Children.Add(no); p.Children.Add(row);
        w.Content = p; w.SizeToContent = SizeToContent.Height;
        if (w.ShowDialog() != true) { group = current; return false; }
        group = cb.Text.Trim(); alarm = al.IsChecked == true; return true;
    }
}

// ============================================================ MainWindow-Teil
public partial class MainWindow
{
    // ---------- Internetzugang sperren / erlauben (Geräteliste, Karte, Detail) ----------
    void ToggleBlock(NetDevice d)
    {
        if (d.Ip.Length == 0 || d.IsGuest) { MessageBox.Show(this, "Für dieses Gerät ist keine Sperre möglich (keine IP-Adresse oder Gastnetz).", "Internet sperren"); return; }
        _ = Safe(async () =>
        {
            if (!NeedClient()) return;
            bool denied = d.WanAccess.Equals("denied", StringComparison.OrdinalIgnoreCase);
            if (!Confirm(denied ? $"Internetzugang für „{d.DisplayName}“ ({d.Ip}) wieder erlauben?"
                                : $"Internetzugang für „{d.DisplayName}“ ({d.Ip}) sperren?\n\nDas Gerät bleibt im Heimnetz, kommt aber nicht mehr ins Internet. Rückgängig über dieselbe Aktion (Rechtsklick → Internet erlauben).")) return;
            await _client!.SetWanAccessAsync(d.Ip, denied);
            d.WanAccess = denied ? "granted" : "denied";
            EventLog.Add("Gerät", $"Internetzugang für {d.DisplayName} {(denied ? "erlaubt" : "gesperrt")}", !denied);
            RefreshDetail(); ApplyNetFilter();
        });
    }
    void DeviceBlock_Click(object sender, RoutedEventArgs e) { if (NetGrid.SelectedItem is NetDevice d) ToggleBlock(d); }

    // ---------- Gruppen ----------
    void EditGroup(NetDevice d)
    {
        bool alarm = AppSettingsStore.Current.AlarmGroups.Contains(d.Group, StringComparer.OrdinalIgnoreCase) && d.Group.Length > 0;
        if (!GroupDialog.Show(this, d.DisplayName, d.Group, MetaStore.Groups(), ref alarm, out var g)) return;
        MetaStore.SetGroup(d.Key, g);
        var s = AppSettingsStore.Current;
        s.AlarmGroups.RemoveAll(x => x.Equals(d.Group, StringComparison.OrdinalIgnoreCase) && !x.Equals(g, StringComparison.OrdinalIgnoreCase) && !MetaStore.GroupHasOthers(x, d.Key));
        if (g.Length > 0) { s.AlarmGroups.RemoveAll(x => x.Equals(g, StringComparison.OrdinalIgnoreCase)); if (alarm) s.AlarmGroups.Add(g); }
        AppSettingsStore.Save();
        ReapplyMeta();
    }
    void DeviceGroup_Click(object sender, RoutedEventArgs e) { if (NetGrid.SelectedItem is NetDevice d) EditGroup(d); }

    bool _groupFill;
    void FillGroupFilter()
    {
        if (NetGroup == null) return;
        var groups = MetaStore.Groups().ToList();
        var cur = NetGroup.SelectedItem as string ?? "Alle Gruppen";
        _groupFill = true;
        NetGroup.Items.Clear(); NetGroup.Items.Add("Alle Gruppen"); foreach (var g in groups) NetGroup.Items.Add(g);
        NetGroup.SelectedItem = groups.Contains(cur) ? cur : "Alle Gruppen";
        NetGroup.Visibility = groups.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        _groupFill = false;
    }
    void GroupFilter_Changed(object sender, SelectionChangedEventArgs e) { if (IsLoaded && !_groupFill) ApplyNetFilter(); }

    // ---------- Firmware & Sicherheit ----------
    DateTime _secAt;
    async Task RefreshSecurityAsync()
    {
        if (_client == null || (Extras.Security != null && DateTime.Now - _secAt < TimeSpan.FromHours(2))) return;
        try { Extras.Security = await _client.GetSecurityAsync(); _secAt = DateTime.Now; }
        catch (Exception ex) { AppEnv.Log("Sicherheitsabfrage: " + ex.Message); }
    }

    void AddSecurityCard()
    {
        var s = Extras.Security; if (s == null) return;
        var muted = (Brush)FindResource("Muted");
        var p = new StackPanel();
        p.Children.Add(new TextBlock { Text = "Firmware & Sicherheit", FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 8) });
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(200) }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        int r = 0;
        void Row(string k, string v, string? color = null)
        {
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var a = new TextBlock { Text = k, Foreground = muted, Margin = new Thickness(0, 2, 0, 2) }; Grid.SetRow(a, r); g.Children.Add(a);
            var b = new TextBlock { Text = v, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 2) }; if (color != null) b.Foreground = Br(color); Grid.SetRow(b, r); Grid.SetColumn(b, 1); g.Children.Add(b); r++;
        }
        string YN(bool? b, string yes, string no) => b == null ? "unbekannt" : b == true ? yes : no;
        Row("Modell / Firmware", $"{s.Model} · {s.Firmware}");
        Row("Update", s.UpgradeAvailable == true ? "verfügbar" + (s.NewVersion.Length > 0 ? " (" + s.NewVersion + ")" : "") : s.UpgradeAvailable == false ? "Firmware ist aktuell" : "unbekannt", s.UpgradeAvailable == true ? "#B45309" : null);
        Row("Fernzugriff aus dem Internet", YN(s.RemoteAccess, "aktiv" + (s.RemotePort.Length > 0 ? " (Port " + s.RemotePort + ")" : ""), "aus"), s.RemoteAccess == true ? "#B45309" : null);
        Row("MyFRITZ!-Konto", YN(s.MyFritz, "aktiv", "aus"));
        Row("UPnP (Geräte dürfen Ports öffnen)", YN(s.Upnp, "aktiv", "aus"));
        Row("Portfreigaben", s.Mappings.Count == 0 ? "keine" : string.Join("\n", s.Mappings.Select(m => m.Text)), s.Mappings.Count > 0 ? "#B45309" : null);
        if (s.Wlans.Count > 0) Row("WLAN-Verschlüsselung", string.Join(", ", s.Wlans), s.WeakWlan.Count > 0 ? "#B91C1C" : null);
        p.Children.Add(g);
        p.Children.Add(new TextBlock { Text = $"Abfrage der FRITZ!Box vom {s.At:dd.MM.yyyy HH:mm}. Hinweise dazu stehen auch in der Problemanalyse oben.", Foreground = muted, FontSize = 11.5, Margin = new Thickness(0, 8, 0, 0) });
        AnalysisPanel.Children.Add(PlainCard(p));
    }

    // ---------- Störung: Anbieter oder lokal? ----------
    void AddOutageCard()
    {
        (bool dns, bool tcp)? reach = null;
        var muted = (Brush)FindResource("Muted");
        var p = new StackPanel();
        p.Children.Add(new TextBlock { Text = "Internet-Störung: Anbieter oder lokal?", FontWeight = FontWeights.SemiBold, FontSize = 15, Margin = new Thickness(0, 0, 0, 6) });
        var head = new TextBlock { FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 4) };
        var ev = new StackPanel { Margin = new Thickness(0, 0, 0, 8) };
        p.Children.Add(head); p.Children.Add(ev);
        OutageVerdict v = Outage.Analyze(_wan, null);
        void Show()
        {
            v = Outage.Analyze(_wan, reach);
            head.Text = v.Headline; head.Foreground = Br(v.Who == "Anbieter" ? "#B45309" : v.Who == "Lokal" ? "#B91C1C" : "#2563EB");
            ev.Children.Clear();
            foreach (var e in v.Evidence) ev.Children.Add(new TextBlock { Text = "• " + e, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 2) });
        }
        Show();
        var row = new StackPanel { Orientation = Orientation.Horizontal };
        var chk = new Button { Content = "Jetzt prüfen", Padding = new Thickness(12, 5, 12, 5), Margin = new Thickness(0, 0, 8, 0), Style = (Style)FindResource("Ghost"), ToolTip = "Testet von diesem PC aus Namensauflösung und Verbindung ins Internet" };
        chk.Click += async (_, _) => { chk.IsEnabled = false; chk.Content = "Prüfe …"; reach = await Outage.ReachAsync(); Show(); chk.Content = "Jetzt prüfen"; chk.IsEnabled = true; };
        var cp = new Button { Content = "Text für Störungsmeldung kopieren", Padding = new Thickness(12, 5, 12, 5), Style = (Style)FindResource("Ghost"), ToolTip = "Kopiert eine Zusammenfassung (Ausfälle, Kabelwerte, Tests – ohne Namen und Adressen) für den Anbieter-Support" };
        cp.Click += (_, _) => { try { Clipboard.SetText(v.Report); cp.Content = "✔ Kopiert"; } catch { cp.Content = "Kopieren nicht möglich"; } };
        row.Children.Add(chk); row.Children.Add(cp); p.Children.Add(row);
        p.Children.Add(new TextBlock { Text = "Einschätzung nach festen Regeln aus Kabelwerten, Ausfallprotokoll und Erreichbarkeit – keine Garantie.", Foreground = muted, FontSize = 11.5, Margin = new Thickness(0, 6, 0, 0) });
        AnalysisPanel.Children.Add(PlainCard(p));
    }

    // ---------- Geschwindigkeitstest nach Zeitplan ----------
    bool _schedSpeedBusy;
    void CheckScheduledSpeed()
    {
        var s = AppSettingsStore.Current;
        if (_demo || s.SpeedSchedule == 0 || _schedSpeedBusy || _busy || _wan?.Connected != true) return;
        if (!TimeSpan.TryParse(s.SpeedTime, out var at)) at = new TimeSpan(3, 30, 0);
        var now = DateTime.Now; var target = now.Date + at;
        if (now < target || s.LastScheduledSpeed >= target) return;
        if (s.SpeedSchedule == 2 && (now - s.LastScheduledSpeed).TotalDays < 6.5) return;
        _ = RunScheduledSpeedAsync();
    }

    async Task RunScheduledSpeedAsync()
    {
        _schedSpeedBusy = true;
        var s = AppSettingsStore.Current;
        try
        {
            var r = await SpeedTest.RunAsync(_ => { });
            s.LastScheduledSpeed = DateTime.Now; AppSettingsStore.Save();
            AppEnv.Log($"Geplanter Geschwindigkeitstest: {r.Down:0}/{r.Up:0} Mbit/s");
            if (s.BookedDown > 0 && r.Down < s.BookedDown * 0.5) Tray.Notify("Geschwindigkeit deutlich unter Vertrag", $"Geplanter Test: {r.Down:0} Mbit/s statt gebuchter {s.BookedDown:0} Mbit/s.", true);
            RenderInet();
        }
        catch (Exception ex) { s.LastScheduledSpeed = DateTime.Now; AppSettingsStore.Save(); AppEnv.Log("Geplanter Geschwindigkeitstest fehlgeschlagen: " + ex.Message); }
        finally { _schedSpeedBusy = false; }
    }

    // ---------- Selbsttest nach App-Update ----------
    void PostUpdateCheck()
    {
        var s = AppSettingsStore.Current; var cur = Updater.Current.ToString(3);
        if (_demo) return;
        var old = s.LastRunVersion; s.LastRunVersion = cur; AppSettingsStore.Save();
        if (old.Length == 0 || old == cur) return;      // Erstinstallation oder gleiche Version
        var ok = new List<string>(); var bad = new List<string>();
        void T(string name, bool cond) { (cond ? ok : bad).Add(name); }
        T("Verbindung zur FRITZ!Box und Geräteliste", _netAll.Count > 0);
        T("Internet-Status", _wan != null && _wan.Status.Length > 0);
        if (_wan?.AccessType.Contains("DOCSIS", StringComparison.OrdinalIgnoreCase) == true || History.All.Any(x => x.Mer != null)) T("Kabelwerte (DOCSIS)", _wan?.Docsis is { Available: true });
        T("Einstellungen gelesen", s.SetupDone);
        T("Verlauf gelesen", History.All.Count > 0);
        try { var f = Path.Combine(AppEnv.Dir, ".write-test"); File.WriteAllText(f, "x"); File.Delete(f); T("Datenordner beschreibbar", true); } catch { T("Datenordner beschreibbar", false); }
        T("Sicherheitsabfrage", Extras.Security != null);
        try { _ = Diagnose.Rules(_wan, _netAll, _zigAll); T("Problemanalyse", true); } catch { T("Problemanalyse", false); }
        var txt = bad.Count == 0 ? $"Selbsttest nach dem Update von {old} auf {cur}: alle {ok.Count} Prüfungen bestanden." : $"Selbsttest nach dem Update von {old} auf {cur}: Fehler bei: {string.Join(", ", bad)}.";
        EventLog.Add("App", txt, bad.Count > 0);
        AppEnv.Log(txt);
        Tray.Notify(bad.Count == 0 ? "Update geprüft" : "Update: Prüfung mit Fehlern", txt, bad.Count > 0);
    }

    // ---------- Berichte als PDF ----------
    async Task OfferPdfAsync(string htmlFile)
    {
        if (PdfExport.Browser() == null) return;
        if (MessageBox.Show(this, "Den Bericht zusätzlich als PDF speichern?\n\n(Zum Drucken oder Weitergeben; wird mit Edge/Chrome im Hintergrund erzeugt.)", "PDF", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        var pdf = await PdfExport.FromHtmlAsync(htmlFile);
        if (pdf == null) { MessageBox.Show(this, "Das PDF konnte nicht erzeugt werden. Der HTML-Bericht lässt sich im Browser über „Drucken → Als PDF speichern“ umwandeln.", "PDF"); return; }
        Process.Start(new ProcessStartInfo(pdf) { UseShellExecute = true });
    }
}
