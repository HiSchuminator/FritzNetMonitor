using System.IO;
using System.Text;

namespace FritzNetMonitor;

/// <summary>Regeltests mit erfundenen Daten (--demo --rule-test): Störungsanalyse, Ursachen, Trend, Protokoll, Wiedererkennung. Ergebnis in %TEMP%\rule-test.txt.</summary>
public static class RuleTests
{
    static readonly StringBuilder Sb = new(); static int _ok, _bad;

    static void T(string name, bool cond, string detail = "")
    {
        if (cond) _ok++; else _bad++;
        Sb.AppendLine((cond ? "PASS  " : "FAIL  ") + name + (!cond && detail.Length > 0 ? "  -> " + detail : ""));
    }

    static NetDevice Dev(string name, string mac, bool on = true, string uplink = "", bool guest = false, string conn = "WLAN") =>
        new() { Name = name, Mac = mac, Ip = "192.168.178." + (Math.Abs(mac.GetHashCode()) % 200 + 20), IsOnline = on, Uplink = uplink, IsGuest = guest, Connection = conn };

    public static void Run()
    {
        var s = AppSettingsStore.Current;
        bool oc = s.OfflineConfirm, no = s.NotifyOffline, np = s.NotifyProblems, qe = s.QuietEnabled, ia = s.ImportantAlarm; var ag = s.AlarmGroups.ToList();
        try
        {
            if (!AppEnv.Demo) { File.WriteAllText(Path.Combine(Path.GetTempPath(), "rule-test.txt"), "Nur mit --demo ausführen (damit keine echten Daten geändert werden)."); return; }
            s.OfflineConfirm = false; s.NotifyOffline = true; s.NotifyProblems = false; s.QuietEnabled = false; s.ImportantAlarm = true; s.AlarmGroups = new();
            Cases();
        }
        catch (Exception ex) { T("Testlauf ohne Ausnahme", false, ex.ToString()); }
        finally { s.OfflineConfirm = oc; s.NotifyOffline = no; s.NotifyProblems = np; s.QuietEnabled = qe; s.ImportantAlarm = ia; s.AlarmGroups = ag; }
        Sb.Insert(0, $"Ergebnis: {_ok} bestanden, {_bad} fehlgeschlagen\r\n");
        File.WriteAllText(Path.Combine(Path.GetTempPath(), "rule-test.txt"), Sb.ToString(), new UTF8Encoding(true));
    }

    static void Reset() { History.All.Clear(); EventLog.All.Clear(); Daily.All.Clear(); Extras.Security = null; }

    static void Cases()
    {
        // ---------- Ursachen-Gruppierung
        Reset();
        var a = Dev("Laptop", "AA:00:00:00:00:01", false, "PL-Garage"); var b = Dev("Kamera", "AA:00:00:00:00:02", false, "PL-Garage"); var c = Dev("Wallbox", "AA:00:00:00:00:03", false, "PL-Garage");
        var d = Dev("Drucker", "AA:00:00:00:00:04", false, "PL-Flur"); var g = Dev("Gast", "AA:00:00:00:00:05", false, "PL-Garage", true);
        var all = new List<NetDevice> { a, b, c, d, g };
        var grp = Cause.Find(new[] { a, b, c, d, g }, all);
        T("Gruppe: 3 Geräte hinter demselben Adapter", grp.Count == 1 && grp[0].Devices.Count == 3 && grp[0].Node == "PL-Garage");
        T("Gruppe: einzelnes Gerät und Gastgerät zählen nicht", !grp.SelectMany(x => x.Devices).Contains(d) && !grp.SelectMany(x => x.Devices).Contains(g));
        T("Gruppe: Adapter online → NodeOffline false", !grp[0].NodeOffline);
        var plOff = Dev("PL-Garage", "BB:00:00:00:00:01", false);
        var grp2 = Cause.Find(new[] { a, b, c }, all.Append(plOff).ToList());
        T("Gruppe: Adapter selbst offline erkannt", grp2.Count == 1 && grp2[0].NodeOffline && Cause.Text(grp2[0]).Contains("selbst ist offline"));

        // Findings aus Verlauf
        var ons = all.Select(x => x.Key).ToList();
        History.All.Add(new Snap { T = DateTime.Now.AddHours(-1), On = ons, Total = 5, Inet = true });
        var fl = Cause.Findings(new List<NetDevice> { a, b, c, d, Dev("Tablet", "AA:00:00:00:00:06", true) });
        T("Findings: Gruppe aus kürzlich noch online gewesenen Geräten", fl.Any(f => f.Area == "Ursache" && f.Text.Contains("PL-Garage")), string.Join(" | ", fl.Select(f => f.Text)));
        var fl2 = Cause.Findings(new List<NetDevice> { a, b, c, d });
        T("Findings: fast alle Geräte gleichzeitig offline → gemeinsames Problem", fl2.Any(f => f.Text.Contains("gleichzeitig ausgefallen") && f.Sev == 2), string.Join(" | ", fl2.Select(f => f.Text)));
        History.All.Clear();
        T("Findings: ohne kürzliche Online-Zeit keine Meldung", Cause.Findings(new List<NetDevice> { a, b, c }).Count == 0);

        // ChangeWatcher: eine Meldung statt vieler
        Reset();
        var w = new ChangeWatcher();
        var on = new List<NetDevice> { Dev("Laptop", "AA:00:00:00:00:01", true, "PL-Garage"), Dev("Kamera", "AA:00:00:00:00:02", true, "PL-Garage"), Dev("Wallbox", "AA:00:00:00:00:03", true, "PL-Garage"), Dev("Drucker", "AA:00:00:00:00:04", true), Dev("TV", "AA:00:00:00:00:07", true), Dev("NAS", "AA:00:00:00:00:08", true), Dev("PC", "AA:00:00:00:00:09", true) };
        w.Check(on, new(), null, new());
        foreach (var x in on.Take(3)) x.IsOnline = false;
        w.Check(on, new(), null, new());
        var ev = EventLog.All.Where(e => e.Kind == "Gerät").Select(e => e.Text).ToList();
        T("Watcher: genau eine Ursachenmeldung für 3 Geräte hinter PL-Garage", ev.Count == 1 && ev[0].Contains("hinter „PL-Garage“"), string.Join(" | ", ev));
        // alle (7 von 7) offline
        Reset(); w = new ChangeWatcher();
        var on2 = on.Select(x => Dev(x.Name, x.Mac, true, x.Uplink)).ToList();
        w.Check(on2, new(), null, new());
        foreach (var x in on2) x.IsOnline = false;
        w.Check(on2, new(), null, new());
        ev = EventLog.All.Where(e => e.Kind == "Gerät").Select(e => e.Text).ToList();
        T("Watcher: Massenausfall wird als gemeinsames Problem gemeldet", ev.Any(e => e.Contains("gleichzeitig ausgefallen")), string.Join(" | ", ev));
        // Einzelausfall bleibt Einzelmeldung
        Reset(); w = new ChangeWatcher();
        var on3 = on.Select(x => Dev(x.Name, x.Mac, true, x.Uplink)).ToList();
        w.Check(on3, new(), null, new()); on3[3].IsOnline = false; w.Check(on3, new(), null, new());
        ev = EventLog.All.Where(e => e.Kind == "Gerät").Select(e => e.Text).ToList();
        T("Watcher: einzelnes Gerät offline → normale Einzelmeldung", ev.Count == 1 && ev[0].Contains("Drucker"), string.Join(" | ", ev));

        // ---------- Störungsanalyse
        Reset();
        var cableOk = new DocsisInfo { Available = true, Ds = { new DocsisChannel { Power = 1, Quality = 38 } }, Us = { new DocsisChannel { Power = 44 } } };
        var v1 = Outage.Analyze(new WanInfo { Connected = false, Status = "Disconnected", LastError = "ERROR_NO_CARRIER" }, null);
        T("Analyse: kein Kabelsignal → Anbieter", v1.Who == "Anbieter", v1.Headline);
        var v2 = Outage.Analyze(new WanInfo { Connected = true, Docsis = cableOk }, (false, false));
        T("Analyse: Box online, aber keine Daten → Anbieter", v2.Who == "Anbieter", v2.Headline);
        var v3 = Outage.Analyze(new WanInfo { Connected = true, Docsis = cableOk }, (false, true));
        T("Analyse: nur DNS fällt aus → Anbieter (DNS)", v3.Who == "Anbieter" && v3.Headline.Contains("DNS"), v3.Headline);
        var v4 = Outage.Analyze(new WanInfo { Connected = true, Docsis = cableOk }, (true, true));
        T("Analyse: alles gut → keine Störung", v4.Headline.Contains("keine Störung"), v4.Headline);
        var v5 = Outage.Analyze(null, null);
        T("Analyse: Box nicht erreichbar → Ursache unklar", v5.Who == "Unklar" && v5.Headline.Contains("Keine Verbindung"), v5.Headline);
        var cableBad = new DocsisInfo { Available = true, Ds = { new DocsisChannel { Power = 1, Quality = 27 } }, Us = { new DocsisChannel { Power = 44 } } };
        var v6 = Outage.Analyze(new WanInfo { Connected = true, Docsis = cableBad }, (true, true));
        T("Analyse: schlechte Signalqualität → Vorwarnung/Anbieter", v6.Who == "Anbieter" && v6.Evidence.Any(e => e.Contains("Signalqualität")), v6.Headline);
        T("Analyse: Störungstext enthält keine IP/MAC", !System.Text.RegularExpressions.Regex.IsMatch(v6.Report, @"\d+\.\d+\.\d+\.\d+|([0-9A-F]{2}:){5}"));

        // ---------- Störungsprotokoll
        Reset();
        void Ev(double hoursAgo, bool bad, string? detail = null) => EventLog.All.Add(new LogEntry { T = DateTime.Now.AddHours(-hoursAgo), Kind = "Internet", Bad = bad, Text = "x", Detail = detail });
        Ev(48, true, "Anbieter|Kein Kabelsignal|Qualität min. 29 dB"); Ev(47.5, false); Ev(1, true, "Unklar|?|");
        var eps = OutageLog.Episodes(90);
        T("Protokoll: zwei Ausfälle, einer andauernd", eps.Count == 2 && eps[0].To != null && eps[1].To == null);
        T("Protokoll: Dauer 30 Minuten", Math.Abs(eps[0].Length.TotalMinutes - 30) < 1);
        T("Protokoll: Einschätzung und Kabelwerte aus Detail", eps[0].Who == "Anbieter" && eps[0].Cable.Contains("29"));
        var st = OutageLog.Summary(90);
        T("Protokoll: Zusammenfassung zählt Anbieter/unklar", st.Count == 2 && st.Provider == 1 && st.Unclear == 1);
        T("Protokoll: Belegtext enthält Ausfälle", OutageLog.Text(90).Contains("Ausfälle: 2"));

        // ---------- Abdeckung
        Reset();
        var t0 = DateTime.Now.AddHours(-6);
        for (int i = 0; i < 24; i++) History.All.Add(new Snap { T = t0.AddMinutes(i * 5), On = new() });                 // 2 Stunden lückenlos
        for (int i = 0; i < 12; i++) History.All.Add(new Snap { T = t0.AddHours(3).AddMinutes(i * 5), On = new() });      // nach 3 Stunden Lücke
        var cv = Coverage.Of(30);
        T("Abdeckung: Lücke erkannt", cv.Gaps >= 1 && cv.Pct < 100 && cv.Pct > 30, $"{cv.Pct:0}% {cv.Gaps}");
        Reset(); T("Abdeckung: ohne Daten 0 %", Coverage.Of(30).Pct == 0);

        // ---------- Box-Protokoll
        var sample = "12.12.26 03:10:00 Internetverbindung wurde getrennt.\n12.12.26 03:10:30 Internetverbindung IPv6 wurde getrennt.\n12.12.26 03:42:05 Internetverbindung wurde erfolgreich hergestellt. IP-Adresse: 1.2.3.4\n12.12.26 03:42:04 Kabel-Internet ist verfügbar (Synchronisierung besteht mit 1/1 kbit/s).\nMüll";
        T("Box-Protokoll: Zeilen gelesen", BoxLog.Parse(sample).Count == 4);
        var chg = BoxLog.Changes(sample);
        T("Box-Protokoll: nur echte Wechsel (kein IPv6, kein Rauschen)", chg.Count == 2 && !chg[0].Up && chg[1].Up, chg.Count.ToString());
        Reset();
        var miss = BoxLog.Missing(chg, EventLog.All, new DateTime(2026, 12, 12, 12, 0, 0));
        T("Box-Protokoll: fehlende Wechsel werden ergänzt", miss.Count == 2 && miss[0].Bad && miss[0].Detail!.StartsWith("Unklar"));
        EventLog.All.Add(new LogEntry { T = chg[0].T.AddMinutes(2), Kind = "Internet", Bad = true, Text = "x" });
        T("Box-Protokoll: bereits erfasster Wechsel wird nicht doppelt ergänzt", BoxLog.Missing(chg, EventLog.All, new DateTime(2026, 12, 12, 12, 0, 0)).Count == 1);

        // ---------- Langzeit-Trend
        Reset();
        for (int i = 1; i <= 100; i++) Daily.All[DateTime.Today.AddDays(-i)] = new DayAgg { D = DateTime.Today.AddDays(-i), Unc = 200, Mer = 37, Us = 44, N = 140 };
        var lt = CableTrend.LongTermFinding();
        T("Trend: stabile Leitung → keine Warnung", lt != null && lt.Sev == 0, lt?.Text ?? "null");
        Reset();
        for (int i = 1; i <= 100; i++) Daily.All[DateTime.Today.AddDays(-i)] = new DayAgg { D = DateTime.Today.AddDays(-i), Unc = i <= 14 ? 900 : 150, Mer = i <= 14 ? 33 : 37, Us = 44, N = 140 };
        lt = CableTrend.LongTermFinding();
        T("Trend: deutliche Verschlechterung → Warnung", lt != null && lt.Sev >= 1 && lt.Text.Contains("verschlechtert"), lt?.Text ?? "null");
        Reset();
        for (int i = 1; i <= 10; i++) Daily.All[DateTime.Today.AddDays(-i)] = new DayAgg { D = DateTime.Today.AddDays(-i), Unc = 900, Mer = 33, N = 140 };
        T("Trend: zu wenig Daten → kein Urteil", CableTrend.LongTermFinding() == null);

        // ---------- Sicherheit & Updates
        Reset();
        Extras.Security = new SecurityInfo { Firmware = "8.0", UpgradeAvailable = false, RemoteAccess = false };
        T("Sicherheit: alles sauber → nur Hinweis ok", Extras.SecurityFindings().All(f => f.Sev == 0));
        Extras.Security = new SecurityInfo { Firmware = "8.0", Mappings = { ("RDP", 3389) } };
        T("Sicherheit: Portfreigabe 3389 → Warnung", Extras.SecurityFindings().Any(f => f.Sev == 2 && f.Area == "Sicherheit"));
        Extras.Security = new SecurityInfo { Firmware = "8.0", Mappings = { ("Web", 8080) }, RemoteAccess = true, UpgradeAvailable = true, NewVersion = "8.1" };
        var sf = Extras.SecurityFindings();
        T("Sicherheit: harmlose Freigabe Hinweis, Fernzugriff und Update gemeldet", sf.Any(f => f.Sev == 1 && f.Text.Contains("Portfreigabe")) && sf.Any(f => f.Text.Contains("Fernzugriff")) && sf.Any(f => f.Area == "Updates"));
        Extras.Security = new SecurityInfo { Firmware = "8.0", WeakWlan = { "Alt" } };
        T("Sicherheit: schwache WLAN-Verschlüsselung → Warnung", Extras.SecurityFindings().Any(f => f.Sev == 2 && f.Text.Contains("Alt")));
        {
            var ck = new SecurityInfo { Firmware = "8.0", UpgradeAvailable = false, RemoteAccess = false, Upnp = false, AutoUpdate = "update", Wlans = { "Heim (WPA2)" } };
            var none = new List<NetDevice>(); var nocam = new List<CamEntry>();
            T("Einstellungen prüfen: sauberer Zustand → alles grün", SettingsCheck.Run(ck, none, nocam).All(c => c.Sev == 0));
            var bad = new SecurityInfo { Firmware = "8.0", UpgradeAvailable = true, NewVersion = "8.1", RemoteAccess = true, Upnp = true, AutoUpdate = "off", WeakWlan = { "Alt" }, Wlans = { "Alt (offen)" }, MapsEx = { ("RDP", "TCP", "3389", "192.168.178.21", 3389) }, Mappings = { ("RDP", 3389) } };
            var br = SettingsCheck.Run(bad, none, nocam);
            T("Einstellungen prüfen: Update, Fernzugriff, UPnP, Auto-Update aus, schwaches WLAN erkannt", new[] { "fw", "remote", "upnp", "autoupd", "wlan" }.All(id => br.Any(c => c.Id == id && c.Sev >= 1)));
            T("Einstellungen prüfen: Freigabe auf Remotedesktop → Warnung, Ziel unbekannt genannt", br.Any(c => c.Id == "ports" && c.Sev == 2 && c.Text.Contains("Remotedesktop") && c.Text.Contains("unbekannt")));
            var cam = new List<CamEntry> { new() { Id = "x", Ip = "192.168.178.35", Name = "Flur" } };
            var kb = new SecurityInfo { Firmware = "8.0", MapsEx = { ("Cam", "TCP", "8080", "192.168.178.35", 8080) }, Mappings = { ("Cam", 8080) } };
            T("Einstellungen prüfen: Freigabe auf eine Kamera → Warnung", SettingsCheck.Run(kb, new List<NetDevice> { new() { Name = "C200C", Ip = "192.168.178.35", IsOnline = true } }, cam).Any(c => c.Id == "ports" && c.Sev == 2 && c.Text.Contains("Kamera")));
            var pc = br.First(c => c.Id == "ports");
            AppSettingsStore.Current.CheckAcks["ports"] = pc.Sig;
            T("Einstellungen prüfen: als gewollt markiert gilt für genau diesen Stand", SettingsCheck.IsAcked(pc) && !SettingsCheck.IsAcked(pc with { Sig = pc.Sig + "x" }));
            AppSettingsStore.Current.CheckAcks.Clear();
            AppSettingsStore.Current.CheckSeen.Clear();
            var w1 = SettingsCheck.NewWarnings(br); var w2 = SettingsCheck.NewWarnings(br);
            bad.MapsEx.Add(("Neu", "TCP", "22", "192.168.178.9", 22)); var w3 = SettingsCheck.NewWarnings(SettingsCheck.Run(bad, none, nocam));
            T("Einstellungen prüfen: erster Lauf meldet nichts, später nur Neues", w1.Count == 0 && w2.Count == 0 && w3.Any(c => c.Id == "ports"));
            AppSettingsStore.Current.CheckSeen.Clear();
        }
        T("Offline: Server im Heimnetz erkannt, ntfy.sh nicht", PhoneAlert.IsLanServer("http://192.168.178.20:8080") && PhoneAlert.IsLanServer("http://nas") && PhoneAlert.IsLanServer("http://nas.local") && !PhoneAlert.IsLanServer("https://ntfy.sh") && !PhoneAlert.IsLanServer("http://8.8.8.8"));
        { var up0 = AppEnv.InternetUp; int ch = 0; Action<bool> h = _ => ch++; AppEnv.InternetChanged += h; AppEnv.SetInternet(false); AppEnv.SetInternet(false); AppEnv.SetInternet(true); AppEnv.InternetChanged -= h; AppEnv.InternetUp = up0;
          T("Offline: Wechsel Internet aus/an wird genau einmal je Wechsel gemeldet", ch == 2); }
        Extras.Security = null;
        var du = Extras.DeviceUpdateFindings(new List<NetDevice> { new() { Name = "Repeater", Mac = "AA:00:00:00:00:10", UpdateAvailable = "1" }, new() { Name = "NAS", Mac = "AA:00:00:00:00:11", UpdateAvailable = "0" } });
        T("Updates: nur Geräte mit Update-Flag", du.Count == 1 && du[0].Text.Contains("Repeater") && !du[0].Text.Contains("NAS"));

        // ---------- Neues Gerät: Einschätzung
        var rnd = Dev("", "DA:A1:19:00:00:01", true); rnd.FirstSeen = DateTime.Today.AddHours(3);
        var asm = Extras.Assess(rnd);
        T("Einschätzung: zufällige MAC und Nachtzeit erkannt", asm.Contains("zufällige MAC") && asm.Contains("nachts"), asm);

        // ---------- Wiedererkennung (zufällige MAC)
        var known = new Dictionary<string, DeviceMeta>
        {
            ["DA:11:22:33:44:55"] = new() { Known = true, Name = "Heikos-Handy", Conn = "WLAN", LastSeen = DateTime.Now.AddDays(-2) },
        };
        var nd = Dev("Heikos-Handy", "DA:66:77:88:99:AA", true);
        T("Wiedererkennung: gleicher Name, alte MAC offline → erkannt", Recognize.Match(nd, known, new HashSet<string>()) == "DA:11:22:33:44:55");
        T("Wiedererkennung: alte MAC noch online → nicht dasselbe Gerät", Recognize.Match(nd, known, new HashSet<string> { "DA:11:22:33:44:55" }) == null);
        T("Wiedererkennung: feste (nicht zufällige) MAC → nie zusammenführen", Recognize.Match(Dev("Heikos-Handy", "00:11:22:33:44:55", true), known, new HashSet<string>()) == null);
        T("Wiedererkennung: allgemeiner Name wie iPhone → nicht zusammenführen", Recognize.Match(Dev("iPhone", "DA:66:77:88:99:AB", true), new Dictionary<string, DeviceMeta> { ["DA:11:22:33:44:56"] = new() { Known = true, Name = "iPhone", LastSeen = DateTime.Now } }, new HashSet<string>()) == null);
        known["DA:11:22:33:44:77"] = new() { Known = true, Name = "Heikos-Handy", Conn = "WLAN", LastSeen = DateTime.Now.AddDays(-1) };
        T("Wiedererkennung: zwei mögliche Vorgänger → mehrdeutig, kein Treffer", Recognize.Match(nd, known, new HashSet<string>()) == null);
        known.Remove("DA:11:22:33:44:77"); known["DA:11:22:33:44:55"].Replaced = "DA:00:00:00:00:00";
        T("Wiedererkennung: bereits ersetzter Eintrag wird nicht erneut verwendet", Recognize.Match(nd, known, new HashSet<string>()) == null);
        known["DA:11:22:33:44:55"].Replaced = ""; known["DA:11:22:33:44:55"].LastSeen = DateTime.Now.AddDays(-90);
        T("Wiedererkennung: zu lange nicht gesehen (90 Tage) → kein Treffer", Recognize.Match(nd, known, new HashSet<string>()) == null);
        known["DA:11:22:33:44:55"].LastSeen = DateTime.Now; known["DA:11:22:33:44:55"].Conn = "LAN";
        T("Wiedererkennung: andere Verbindungsart → kein Treffer", Recognize.Match(nd, known, new HashSet<string>()) == null);

        // ---------- Wiedererkennung im Zusammenspiel mit dem Geräte-Speicher
        var oldD = Dev("Testhandy-Mama", "DA:AA:BB:CC:DD:01", true);
        MetaStore.Sync(new List<NetDevice> { oldD }, new());            // Ausgangsbasis (falls noch nicht initialisiert) bzw. neues Gerät
        MetaStore.MarkKnown(oldD.Key); MetaStore.SetInfo(oldD.Key, "Mamas Handy", "Küche", "", null);
        oldD.IsOnline = false;
        var newD = Dev("Testhandy-Mama", "DA:AA:BB:CC:DD:02", true);
        var fresh = MetaStore.Sync(new List<NetDevice> { oldD, newD }, new());
        T("Speicher: Gerät mit neuer MAC wird nicht als neu gemeldet", fresh.Count == 0, string.Join(",", fresh));
        T("Speicher: Name und Raum werden übernommen, Gerät gilt als bekannt", newD.Alias == "Mamas Handy" && newD.Room == "Küche" && !newD.IsNew, $"{newD.Alias}/{newD.Room}/{newD.IsNew}");
        T("Speicher: Wiedererkennung steht im Protokoll", EventLog.All.Any(e => e.Text.Contains("wiedererkannt")));
        var other = Dev("Fremdes-Handy", "DA:AA:BB:CC:DD:03", true);
        var fresh2 = MetaStore.Sync(new List<NetDevice> { oldD, newD, other }, new());
        T("Speicher: wirklich neues Gerät wird weiterhin gemeldet", fresh2.Count == 1);

        // ---------- Heizung
        var hk = Hkr.Parse(System.Xml.Linq.XElement.Parse("<hkr><tist>43</tist><tsoll>44</tsoll><komfort>44</komfort><absenk>36</absenk><windowopenactiv>1</windowopenactiv><nextchange><endperiod>1797000000</endperiod><tchange>34</tchange></nextchange></hkr>"));
        T("Regler-XML: Ist/Soll/Komfort/Absenk in 0,5-°C-Schritten", hk.Ist == 21.5 && hk.Soll == 22 && hk.Komfort == 22 && hk.Absenk == 18, $"{hk.Ist}/{hk.Soll}/{hk.Komfort}/{hk.Absenk}");
        T("Regler-XML: Fenster offen und nächster Wechsel", hk.WindowOpen && hk.NextTemp == 17 && hk.NextAt != null);
        T("Regler-XML: 253 = aus → kein Soll", Hkr.Parse(System.Xml.Linq.XElement.Parse("<hkr><tist>40</tist><tsoll>253</tsoll></hkr>")).Soll == null);
        Reset();
        SmartDevice Th(double? soll, double? ist, bool window = false) => new() { Name = "HZG Test", Ain = "11111", IsPresent = true, HasThermostat = true, TSoll = soll, TIst = ist, WindowOpen = window };
        void Hist(Func<DateTime, double[]> f, TimeSpan span, int stepMin = 5) { History.All.Clear(); for (var x = DateTime.Now - span; x < DateTime.Now; x += TimeSpan.FromMinutes(stepMin)) History.All.Add(new Snap { T = x, On = new(), Th = new() { ["zb:11111"] = f(x) } }); }
        var dev = Th(21, 17.8);
        Hist(_ => new[] { 17.8, 21 }, TimeSpan.FromHours(4));
        T("Heizung: seit Stunden 2 °C unter Soll → Hinweis", HeatRules.Findings(new[] { dev }).Any(f => f.Text.Contains("unter dem Soll")));
        Hist(x => new[] { 21 - Math.Max(0, 2.8 - (DateTime.Now - x).TotalMinutes / 10), 21 }, TimeSpan.FromMinutes(40));
        T("Heizung: schneller Temperaturabfall → Fenster vermutlich offen", HeatRules.Findings(new[] { Th(21, 18.2) }).Any(f => f.Text.Contains("fällt schnell")), string.Join("|", HeatRules.Findings(new[] { Th(21, 18.2) }).Select(f => f.Text)));
        Hist(_ => new[] { 21.0, 21 }, TimeSpan.FromHours(4));
        T("Heizung: Fenster offen gemeldet", HeatRules.Findings(new[] { Th(21, 21, true) }).Any(f => f.Text.Contains("Fenster offen")));
        T("Heizung: alles normal → keine Meldung", HeatRules.Findings(new[] { Th(21, 21) }).Count == 0);
        T("Heizung: Soll ab 23 °C → Spartipp", HeatRules.Findings(new[] { Th(23, 23) }).Any(f => f.Text.Contains("Spartipp")));
        Hist(x => new[] { 20.5, x.Hour < 5 ? 21 : 18 }, TimeSpan.FromDays(3));
        T("Heizung: nachts durchgehend ≥ 20 °C → Tipp Nachtabsenkung", HeatRules.Findings(new[] { Th(18, 18) }).Any(f => f.Text.Contains("Nachtabsenkung")), string.Join("|", HeatRules.Findings(new[] { Th(18, 18) }).Select(f => f.Text)));
        Hist(x => new[] { 18.5, x.Hour < 5 ? 17 : 20 }, TimeSpan.FromDays(3));
        T("Heizung: nachts abgesenkt → kein Tipp", !HeatRules.Findings(new[] { Th(20, 20) }).Any(f => f.Text.Contains("Nachtabsenkung")));
        Reset();
        var hdevs = new List<SmartDevice> { new() { Name = "A", Ain = "1", HasThermostat = true, IsPresent = true, Room = "Bad", TSoll = 21 }, new() { Name = "B", Ain = "2", HasThermostat = true, IsPresent = true, Room = "Küche", TSoll = null }, new() { Name = "C", Ain = "3", HasThermostat = true, IsPresent = false, Room = "Bad" }, new() { Name = "Lampe", Ain = "4", IsPresent = true } };
        T("Profil: nur erreichbare Regler (alle Räume)", HeatProfile.Targets(hdevs, "").Count == 2);
        T("Profil: nur Regler des gewählten Raums", HeatProfile.Targets(hdevs, "bad").Select(d => d.Name).SequenceEqual(new[] { "A" }));
        HeatProfile.Remember(HeatProfile.Targets(hdevs, ""));
        T("Profil: alter Stand wird gemerkt (inkl. aus = null)", AppSettingsStore.Current.HeatPrevious.Count == 2 && AppSettingsStore.Current.HeatPrevious["1"] == 21 && AppSettingsStore.Current.HeatPrevious["2"] == null);
        AppSettingsStore.Current.HeatPrevious = new();
        var keepProfiles = AppSettingsStore.Current.HeatProfiles;   // echte Einstellungen des Anwenders nicht verfälschen
        AppSettingsStore.Current.HeatProfiles = new AppSettings().HeatProfiles;
        T("Profil: Standardtemperaturen", HeatProfile.Temp("Abwesend") == 17 && HeatProfile.Temp("Urlaub") == 12 && HeatProfile.Temp("Komfort") == 21);
        AppSettingsStore.Current.HeatProfiles = keepProfiles;

        // ---------- Anwesenheit / Boost
        var bx = Hkr.Parse(System.Xml.Linq.XElement.Parse("<hkr><tist>40</tist><tsoll>40</tsoll><boostactive>1</boostactive><boostactiveendtime>1797000000</boostactiveendtime></hkr>"));
        T("Regler-XML: Boost aktiv mit Ende", bx.Boost && bx.BoostEnd != null);
        T("Regler-XML: ohne Boost", !hk.Boost && hk.BoostEnd == null);
        var ps = new AppSettings { PresenceKeys = new() { "AA", "BB" }, PresenceAwayMinutes = 60 };
        NetDevice Nd(string mac, bool on) => new() { Mac = mac, IsOnline = on };
        var tp0 = new DateTime(2026, 12, 12, 8, 0, 0);
        T("Anwesenheit: erster Zustand wird nur gemerkt", Presence.Eval(ps, new[] { Nd("AA", true) }, tp0) == "" && ps.PresenceState == "home");
        T("Anwesenheit: kurz offline → noch zu Hause", Presence.Eval(ps, new[] { Nd("AA", false), Nd("BB", false) }, tp0.AddMinutes(10)) == "" && ps.PresenceState == "home");
        T("Anwesenheit: ein Gerät online hält zu Hause", Presence.Eval(ps, new[] { Nd("AA", false), Nd("BB", true) }, tp0.AddMinutes(20)) == "" && ps.PresenceOfflineSince == null);
        Presence.Eval(ps, new[] { Nd("AA", false), Nd("BB", false) }, tp0.AddMinutes(30));
        T("Anwesenheit: 59 Minuten offline → noch nicht abwesend", Presence.Eval(ps, new[] { Nd("AA", false), Nd("BB", false) }, tp0.AddMinutes(89)) == "");
        T("Anwesenheit: 60 Minuten offline → abwesend (Wechsel)", Presence.Eval(ps, new[] { Nd("AA", false), Nd("BB", false) }, tp0.AddMinutes(90)) == "away" && ps.PresenceState == "away");
        T("Anwesenheit: Wechsel wird nur einmal gemeldet", Presence.Eval(ps, new[] { Nd("AA", false), Nd("BB", false) }, tp0.AddMinutes(95)) == "");
        T("Anwesenheit: Rückkehr → home (Wechsel)", Presence.Eval(ps, new[] { Nd("AA", true), Nd("BB", false) }, tp0.AddMinutes(200)) == "home" && ps.PresenceState == "home");
        T("Anwesenheit: ohne Geräte nichts", Presence.Eval(new AppSettings(), new[] { Nd("AA", true) }, tp0) == "");
        var ps2 = new AppSettings { PresenceKeys = new() { "AA" } };
        Presence.Eval(ps2, new[] { Nd("AA", false) }, tp0);
        T("Anwesenheit: Start offline, 60 min → away ohne Vorschlag", Presence.Eval(ps2, new[] { Nd("AA", false) }, tp0.AddMinutes(61)) == "" && ps2.PresenceState == "away");

        // ---------- Automatische Sicherung
        var abDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fnm-autobackup-test"); if (System.IO.Directory.Exists(abDir)) System.IO.Directory.Delete(abDir, true); System.IO.Directory.CreateDirectory(abDir);
        for (int k = 1; k <= 5; k++) System.IO.File.WriteAllText(System.IO.Path.Combine(abDir, $"FritzNetMonitor-Auto-2026010{k}-0300.zip"), "x");
        System.IO.File.WriteAllText(System.IO.Path.Combine(abDir, "meine-datei.zip"), "x");
        T("Auto-Sicherung: behält die neuesten 3, fremde Dateien bleiben", AutoBackup.Prune(abDir, 3) == 2 && System.IO.File.Exists(System.IO.Path.Combine(abDir, "meine-datei.zip")) && !System.IO.File.Exists(System.IO.Path.Combine(abDir, "FritzNetMonitor-Auto-20260101-0300.zip")) && System.IO.File.Exists(System.IO.Path.Combine(abDir, "FritzNetMonitor-Auto-20260105-0300.zip")));
        T("Auto-Sicherung: neueste Datei wird gefunden", AutoBackup.Newest(abDir)!.EndsWith("20260105-0300.zip"));
        var abs = new AppSettings { AutoBackup = true, AutoBackupDir = abDir, AutoBackupKeep = 3, LastAutoBackup = DateTime.Now.AddHours(-25) };
        T("Auto-Sicherung: nach 25 h fällig", AutoBackup.Due(abs, DateTime.Now));
        var abf = AutoBackup.Run(abs, DateTime.Now);
        T("Auto-Sicherung: ZIP angelegt, keine .tmp-Reste, Aufbewahrung greift", System.IO.File.Exists(abf) && System.IO.Directory.GetFiles(abDir, "*.tmp").Length == 0 && System.IO.Directory.GetFiles(abDir, "FritzNetMonitor-Auto-*.zip").Length == 3);
        using (var zz = System.IO.Compression.ZipFile.OpenRead(abf)) T("Auto-Sicherung: enthält backup.json", zz.GetEntry("backup.json") != null);
        abs.LastAutoBackup = DateTime.Now.AddHours(-2);
        T("Auto-Sicherung: nach 2 h nicht fällig, ausgeschaltet nie", !AutoBackup.Due(abs, DateTime.Now) && !AutoBackup.Due(new AppSettings { LastAutoBackup = default }, DateTime.Now));
        System.IO.Directory.Delete(abDir, true);

        // ---------- Produkt-Treiber
        var cx = Caps.From(System.Xml.Linq.XElement.Parse("<device><switch><state>1</state></switch><powermeter/><temperature/></device>"));
        T("Fähigkeiten: Steckdose mit Messung", cx.HasFlag(Cap.Switch) && cx.HasFlag(Cap.PowerMeter) && !cx.HasFlag(Cap.Thermostat));
        var cy = Caps.From(System.Xml.Linq.XElement.Parse("<device><levelcontrol><level>128</level></levelcontrol><colorcontrol/><simpleonoff/></device>"));
        T("Fähigkeiten: Dimmer mit Farbe und An/Aus", cy.HasFlag(Cap.Dimmer) && cy.HasFlag(Cap.Color) && cy.HasFlag(Cap.OnOff));
        T("Fähigkeiten: Rollladen", Caps.From(System.Xml.Linq.XElement.Parse("<device><blind><mode>manuell</mode></blind></device>")).HasFlag(Cap.Blind));
        T("Fähigkeiten: Text", Caps.Text(Cap.Switch | Cap.PowerMeter) == "Schalten, Strommessung");
        SmartDevice Sd(Cap c, bool sw = false, bool th = false, bool present = true) => new() { Name = "X", Ain = "9", Caps = c, HasSwitch = sw, HasThermostat = th, IsPresent = present };
        T("Treiber: Steckdose → Schalten, auch ohne erweiterte Steuerung", Products.ActionsFor(Sd(Cap.Switch, sw: true), false).Count == 1);
        T("Treiber: Regler → Temperatur setzen und Aus", Products.ActionsFor(Sd(Cap.Thermostat, th: true), false).Count == 2);
        T("Treiber: Dimmer erst mit erweiterter Steuerung", Products.ActionsFor(Sd(Cap.Dimmer), false).Count == 0 && Products.ActionsFor(Sd(Cap.Dimmer), true).Count == 3);
        T("Treiber: Rollladen erst mit erweiterter Steuerung", Products.ActionsFor(Sd(Cap.Blind), false).Count == 0 && Products.ActionsFor(Sd(Cap.Blind), true).Count == 3);
        T("Treiber: Lampe (nur An/Aus) experimentell", Products.ActionsFor(Sd(Cap.OnOff), false).Count == 0 && Products.ActionsFor(Sd(Cap.OnOff), true).Count == 1);
        T("Treiber: nicht erreichbares Gerät → keine Aktionen", Products.ActionsFor(Sd(Cap.Switch, sw: true, present: false), true).Count == 0);
        T("Treiber: Sensor hat keinen Treiber", !Products.HasDriver(Sd(Cap.TempSensor)) && Products.HasDriver(Sd(Cap.Switch, sw: true)));
        T("Treiber: Standard ist ausgeschaltet (Sicherheit)", !new AppSettings().ExperimentalControl);

        // ---------- Heizkosten / Handy-Alarm
        T("Regler-XML: 254 = dauerhaft an (28 °C), 253 = aus", Hkr.Parse(System.Xml.Linq.XElement.Parse("<hkr><tsoll>254</tsoll></hkr>")).Soll == 28 && Hkr.Parse(System.Xml.Linq.XElement.Parse("<hkr><tsoll>253</tsoll></hkr>")).Soll == null);
        var hcMap = new Dictionary<string, string> { ["a"] = "Bad", ["b"] = "Büro" };
        var hcFrom = new DateTime(2026, 12, 1, 0, 0, 0);
        var hcSnaps = new List<Snap>();
        for (int k = 0; k <= 288; k++) hcSnaps.Add(new Snap { T = hcFrom.AddMinutes(5 * k), On = new(), Th = new() { ["a"] = new[] { 21.0, 23.0 }, ["b"] = new[] { 18.0, 17.0 } } });
        var hcr = HeatCost.Shares(hcSnaps, hcMap, hcFrom, hcFrom.AddDays(2));
        T("Heizkosten: Gradstunden (Soll 23 → 8 K, Soll 17 → 2 K) × 24 h", hcr.Count == 2 && Math.Abs(hcr[0].DegreeHours - 8 * 24) < 0.01 && Math.Abs(hcr[1].DegreeHours - 2 * 24) < 0.01);
        T("Heizkosten: Anteile 80 % / 20 %, größter zuerst", hcr[0].Name == "Bad" && Math.Abs(hcr[0].Share - 0.8) < 0.001 && Math.Abs(hcr[1].Share - 0.2) < 0.001);
        T("Heizkosten: Heizung aus (Soll −1) zählt nicht", HeatCost.Shares(new[] { new Snap { T = hcFrom, On = new(), Th = new() { ["a"] = new[] { 20.0, -1.0 } } }, new Snap { T = hcFrom.AddHours(1), On = new(), Th = new() { ["a"] = new[] { 20.0, -1.0 } } } }, hcMap, hcFrom, hcFrom.AddDays(1)).All(r => r.Share == 0));
        T("Heizkosten: Lücken über MaxGap werden nicht mitgezählt", HeatCost.Shares(new[] { new Snap { T = hcFrom, On = new(), Th = new() { ["a"] = new[] { 20.0, 22.0 } } }, new Snap { T = hcFrom.AddHours(5), On = new(), Th = new() { ["a"] = new[] { 20.0, 22.0 } } } }, hcMap, hcFrom, hcFrom.AddDays(1)).Count == 0);
        T("Handy-Alarm: Thema und Server werden geprüft", PhoneAlert.Valid("https://ntfy.sh", "fnm-abcdefgh") && !PhoneAlert.Valid("https://ntfy.sh", "kurz") && !PhoneAlert.Valid("ftp://x", "fnm-abcdefgh") && !PhoneAlert.Valid("ntfy.sh", "fnm-abcdefgh") && !PhoneAlert.Valid("https://ntfy.sh", "fnm abcdefgh"));
        var rt = PhoneAlert.RandomTopic();
        T("Handy-Alarm: zufälliges Thema ist gültig und verschieden", PhoneAlert.Valid("https://ntfy.sh", rt) && rt != PhoneAlert.RandomTopic() && rt.Length >= 20);
        var pj = System.Text.Json.JsonDocument.Parse(PhoneAlert.Payload("fnm-abcdefgh", "Internet weg", "Größe: ü", true)).RootElement;
        T("Handy-Alarm: JSON mit Umlauten und Priorität", pj.GetProperty("topic").GetString() == "fnm-abcdefgh" && pj.GetProperty("message").GetString() == "Größe: ü" && pj.GetProperty("priority").GetInt32() == 4);
        var rn = new DateTime(2026, 12, 12, 10, 0, 0);
        T("Handy-Alarm: gleiche Meldung nicht doppelt innerhalb 30 s", PhoneAlert.RateOk("x1", rn) && !PhoneAlert.RateOk("x1", rn.AddSeconds(10)) && PhoneAlert.RateOk("x1", rn.AddSeconds(40)));
        T("Handy-Alarm: standardmäßig aus", !new AppSettings().PhoneAlerts);

        // ---------- Fenster-offen-Erkennung
        var wn = new DateTime(2026, 12, 12, 9, 0, 0);
        List<Snap> Ws(params double[] ist) => ist.Select((v, i) => new Snap { T = wn.AddMinutes(-5 * (ist.Length - 1 - i)), On = new(), Th = new() { ["k"] = new[] { v, 21.0 } } }).ToList();
        var wh = WindowDetect.Check(Ws(21.0, 20.8, 19.9, 19.1), "k", wn, 21, false, false);
        T("Fenster: Abfall 21 → 19,1 °C in 15 min wird erkannt", wh != null && wh.From == 21.0 && wh.To == 19.1 && wh.Minutes == 15);
        T("Fenster: langsamer Abfall (0,5 °C) wird nicht erkannt", WindowDetect.Check(Ws(21.0, 20.9, 20.7, 20.5), "k", wn, 21, false, false) == null);
        T("Fenster: Regler meldet Fenster/Boost schon selbst → kein Hinweis", WindowDetect.Check(Ws(21.0, 20.2, 19.5, 19.0), "k", wn, 21, true, false) == null && WindowDetect.Check(Ws(21.0, 20.2, 19.5, 19.0), "k", wn, 21, false, true) == null);
        T("Fenster: Heizung aus (Soll < 15) → kein Hinweis", WindowDetect.Check(Ws(21.0, 20.2, 19.5, 19.0), "k", wn, null, false, false) == null && WindowDetect.Check(Ws(21.0, 20.2, 19.5, 19.0), "k", wn, 8, false, false) == null);
        var wlow = Ws(21.0, 20.2, 19.5, 19.0); wlow[2].Th!["k"][1] = 17;
        T("Fenster: Soll wurde abgesenkt → gewollte Abkühlung, kein Hinweis", WindowDetect.Check(wlow, "k", wn, 21, false, false) == null);
        T("Fenster: Messung wieder steigend → kein Hinweis", WindowDetect.Check(Ws(21.0, 19.5, 19.2, 20.0), "k", wn, 21, false, false) == null);
        T("Fenster: zu wenige Messpunkte → kein Hinweis", WindowDetect.Check(Ws(21.0, 19.0), "k", wn, 21, false, false) == null);
        T("Fenster: veraltete Messung (App war nicht aktiv) → kein Hinweis", WindowDetect.Check(Ws(21.0, 20.0, 19.0, 18.5), "k", wn.AddMinutes(30), 21, false, false) == null);

        // ---------- Kameras (ONVIF)
        T("ONVIF: Kennwort-Digest nach Beispiel der Spezifikation", Onvif.Digest(Convert.FromBase64String("LKqI6G/AikKCQrN0zqZFlg=="), "2010-09-16T07:50:45Z", "userpassword") == "tuOSpGlFlIXsozq4HFNeeGeFLEI=");
        var pm = Onvif.ParseProbeMatch("<e:Envelope xmlns:e=\"http://www.w3.org/2003/05/soap-envelope\" xmlns:d=\"http://schemas.xmlsoap.org/ws/2005/04/discovery\"><e:Body><d:ProbeMatches><d:ProbeMatch><d:Scopes>onvif://www.onvif.org/name/Tapo_C200 onvif://www.onvif.org/hardware/C200</d:Scopes><d:XAddrs>http://192.168.178.50:2020/onvif/device_service</d:XAddrs></d:ProbeMatch></d:ProbeMatches></e:Body></e:Envelope>");
        T("ONVIF: Suchantwort liefert IP, Name, Hardware, Dienst", pm != null && pm.Ip == "192.168.178.50" && pm.Name == "Tapo_C200" && pm.Hardware == "C200" && pm.Service.EndsWith("/onvif/device_service"));
        T("ONVIF: IPv6-only und Unsinn werden ignoriert", Onvif.ParseProbeMatch("<a><XAddrs>http://[fe80::1]:80/onvif</XAddrs></a>") == null && Onvif.ParseProbeMatch("kein xml") == null);
        T("ONVIF: Suchnachricht ist gültiges XML mit Probe", System.Xml.Linq.XDocument.Parse(Onvif.ProbeMessage("abc")).Descendants().Any(x => x.Name.LocalName == "Probe"));
        T("ONVIF: Zugangsdaten werden aus Stream-Adresse entfernt", Onvif.StripCreds("rtsp://user:geheim@192.168.178.50:554/stream1") == "rtsp://192.168.178.50:554/stream1");
        T("ONVIF: Sicherheitskopf maskiert Sonderzeichen im Benutzer", Onvif.SecurityHeader("a<b", "x", DateTime.UtcNow, new byte[16]).Contains("a&lt;b"));
        var pa1 = Onvif.ParseAddress("http://192.168.178.121:2020/onvif/device_service"); var pa2 = Onvif.ParseAddress(" 192.168.178.121 "); var pa3 = Onvif.ParseAddress("192.168.178.121:8899"); var pa4 = Onvif.ParseAddress("192.168.178.121:2020/onvif/device_service");
        T("Kamera-Adresse: volle ONVIF-Adresse wird übernommen", pa1 != null && pa1.Value.Ip == "192.168.178.121" && pa1.Value.Service == "http://192.168.178.121:2020/onvif/device_service");
        T("Kamera-Adresse: nur IP → Port 2020 und Standardpfad", pa2 != null && pa2.Value.Ip == "192.168.178.121" && pa2.Value.Service == "http://192.168.178.121:2020/onvif/device_service");
        T("Kamera-Adresse: IP mit Port", pa3 != null && pa3.Value.Service == "http://192.168.178.121:8899/onvif/device_service");
        T("Kamera-Adresse: IP:Port mit Pfad ohne http://", pa4 != null && pa4.Value.Service == "http://192.168.178.121:2020/onvif/device_service");
        T("Kamera-Adresse: Unsinn und Hostnamen werden abgelehnt", Onvif.ParseAddress("") == null && Onvif.ParseAddress("kamera.local") == null && Onvif.ParseAddress("ftp://192.168.178.1") == null && Onvif.ParseAddress("999.1.1.1") == null);
        var ptzMsg = Onvif.PtzMoveBody("profile_1", 0.5, -2);
        T("PTZ-Nachricht: Geschwindigkeit je Achse, Wertebereich begrenzt", ptzMsg.Contains("x=\"0.5\"") && ptzMsg.Contains("y=\"-1\"") && ptzMsg.Contains("<ProfileToken>profile_1</ProfileToken>") && ptzMsg.Contains("ContinuousMove"));
        var pack = Transfer.Encrypt(System.Text.Encoding.UTF8.GetBytes("geheim-123"), "Kennwort-A1", "{\"Machine\":\"TEST-PC\",\"User\":\"u\",\"Created\":\"2026-12-13T10:00:00\",\"Version\":\"1.0.0\",\"Profile\":\"\",\"History\":false,\"Secrets\":2}");
        bool wrongRejected = false; try { Transfer.Decrypt(pack, "falsch"); } catch (System.Security.Cryptography.CryptographicException) { wrongRejected = true; }
        var tampered = (byte[])pack.Clone(); tampered[^1] ^= 1; bool tamperRejected = false; try { Transfer.Decrypt(tampered, "Kennwort-A1"); } catch (System.Security.Cryptography.CryptographicException) { tamperRejected = true; }
        T("Umzugspaket: richtiges Kennwort entschlüsselt, Inhalt nicht im Klartext", System.Text.Encoding.UTF8.GetString(Transfer.Decrypt(pack, "Kennwort-A1")) == "geheim-123" && !System.Text.Encoding.UTF8.GetString(pack).Contains("geheim-123"));
        T("Umzugspaket: falsches Kennwort und veränderte Datei werden abgelehnt", wrongRejected && tamperRejected);
        T("Umzugspaket: Rechnername ist vor dem Entschlüsseln lesbar", Transfer.ReadMeta(pack)?.Machine == "TEST-PC" && Transfer.ReadMeta(new byte[] { 1, 2, 3 }) == null);
        T("Umzugspaket: Dateiname enthält den Rechnernamen", Transfer.FileName().Contains(Environment.MachineName.Replace(" ", "")) && Transfer.FileName().EndsWith(".fnmx"));
        var (tk, tiv) = TapoApi.DeriveKeys("ABCD1234", TapoApi.Sha256Up("pw"), "NONCE");
        var tenc = TapoApi.AesEnc(System.Text.Encoding.UTF8.GetBytes("{\"a\":1}"), tk, tiv);
        T("Tapo: Sitzungsschlüssel 16 Byte, AES-Hin-und-zurück ergibt den Originaltext", tk.Length == 16 && tiv.Length == 16 && System.Text.Encoding.UTF8.GetString(TapoApi.AesDec(tenc, tk, tiv)) == "{\"a\":1}" && !tk.SequenceEqual(tiv));
        T("Tapo: Hashes sind 64 bzw. 32 Zeichen groß geschrieben; Nonce hat 8 Zeichen", TapoApi.Sha256Up("x").Length == 64 && TapoApi.Md5Up("x").Length == 32 && TapoApi.Md5Up("x") == TapoApi.Md5Up("x").ToUpperInvariant() && TapoApi.NewNonce().Length == 8);
        T("Tapo: Privacy-Mode-Nachricht", TapoApi.PrivacyBody(false).Contains("\"enabled\":\"off\"") && TapoApi.PrivacyBody(true).Contains("setLensMaskConfig") && TapoApi.PrivacyBody(true).Contains("\"enabled\":\"on\""));
        T("GitHub-Repository-Name wird geprüft", PlanCloud.ValidRepo("HiSchuminator/FritzNetMonitor-Daten") && !PlanCloud.ValidRepo("nur-name") && !PlanCloud.ValidRepo("a/b/c") && !PlanCloud.ValidRepo("a/b c") && !PlanCloud.ValidRepo("../x"));
        static bool Throws(Action a) { try { a(); return false; } catch { return true; } }
        var wp = Wol.Packet("aa:bb:cc:dd:ee:ff");
        T("WoL: Magic Packet hat 102 Byte, 6×FF und 16× die MAC", wp.Length == 102 && wp.Take(6).All(x => x == 0xFF) && Enumerable.Range(0, 16).All(k => wp.Skip(6 + k * 6).Take(6).SequenceEqual(new byte[] { 0xAA, 0xBB, 0xCC, 0xDD, 0xEE, 0xFF })));
        T("WoL: MAC mit Bindestrichen/ohne Trenner gleich; ungültige MAC wird abgelehnt", Wol.Packet("AA-BB-CC-DD-EE-FF").SequenceEqual(wp) && Wol.Packet("aabbccddeeff").SequenceEqual(wp) && Throws(() => Wol.Packet("12:34")));
        T("WoL: Broadcast des /24-Netzes", Wol.Broadcast24("192.168.178.20") == "192.168.178.255" && Wol.Broadcast24("") == "" && Wol.Broadcast24("fritz.box") == "");
        T("Kamera-Erkennung nach Namen", Onvif.LooksLikeCamera(new NetDevice { Name = "Tapo_C200_1A2B" }) && Onvif.LooksLikeCamera(new NetDevice { Alias = "Kamera Garten" }) && !Onvif.LooksLikeCamera(new NetDevice { Name = "Wohnzimmer-TV" }) && !Onvif.LooksLikeCamera(new NetDevice { Name = "Camping-Laptop" }));

        T("Mesh: Datenrate aus Verbindungsdetails (schwächere Richtung)", MapRenderer.LinkRate("866 / 433 Mbit/s (Empfang / Senden) · Zustand: ok") == 433 && MapRenderer.LinkRate("Zustand: ok") == null);
        // ---------- Überwachung (Gerätewächter, Verbindungsqualität, Wochenbericht)
        {
            var wdir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "fnm-watch-" + Guid.NewGuid().ToString("N")); System.IO.Directory.CreateDirectory(wdir);
            try
            {
                var dw = new DeviceWatch(wdir); var wt0 = new DateTime(2026, 1, 1, 8, 0, 0);
                NetDevice D(string mac, string name, bool on) => new() { Mac = mac, Name = name, IsOnline = on };
                var evAll = new List<WatchEvent>();
                for (int i = 0; i < 4 * 24 * 4; i++) evAll.AddRange(dw.Update(new[] { D("AA:00:00:00:00:01", "NAS", true), D("AA:00:00:00:00:02", "Handy", i % 2 == 0) }, wt0.AddMinutes(i * 15)));
                var wnow = wt0.AddDays(4);
                T("Wächter: Dauerläufer ist erkannt, Handy nicht", dw.IsRegular(dw.Devices["AA0000000001"], wnow) && !dw.IsRegular(dw.Devices["AA0000000002"], wnow));
                T("Wächter: Handy im Wechsel löst keine Meldung aus", !evAll.Any(e => e.Title.Contains("Handy")));
                var e1 = dw.Update(new[] { D("AA:00:00:00:00:01", "NAS", false) }, wnow); var e2 = dw.Update(new[] { D("AA:00:00:00:00:01", "NAS", false) }, wnow.AddHours(1));
                var e3 = dw.Update(new[] { D("AA:00:00:00:00:01", "NAS", false) }, wnow.AddHours(2.5)); var e4 = dw.Update(new[] { D("AA:00:00:00:00:01", "NAS", false) }, wnow.AddHours(3));
                T("Wächter: NAS fehlt erst nach 2 Stunden, nur einmal", e1.Count == 0 && e2.Count == 0 && e3.Count == 1 && e3[0].Warn && e3[0].Title.Contains("NAS") && e4.Count == 0);
                var e5 = dw.Update(new[] { D("AA:00:00:00:00:01", "NAS", true) }, wnow.AddHours(4));
                T("Wächter: Rückkehr wird gemeldet (ohne Warnung)", e5.Count == 1 && !e5[0].Warn && e5[0].Title.Contains("wieder da"));
                var nd1 = dw.Update(new[] { D("AA:00:00:00:00:01", "NAS", true), D("BB:00:00:00:00:09", "Unbekannt-9", true) }, wnow.AddHours(5)); var nd2 = dw.Update(new[] { D("BB:00:00:00:00:09", "Unbekannt-9", true) }, wnow.AddHours(5.1));
                T("Neue Geräte: unbekanntes Gerät wird einmal gemeldet", nd1.Count(e => e.Title.StartsWith("Neues Gerät")) == 1 && nd1.First(e => e.Title.StartsWith("Neues Gerät")).Warn && !nd2.Any(e => e.Title.StartsWith("Neues Gerät")));
                T("Neue Geräte: erster Lauf meldet nichts (alles gilt als bekannt)", !evAll.Any(e => e.Title.StartsWith("Neues Gerät")));
                var dw2 = new DeviceWatch(wdir); T("Wächter: Zustand bleibt nach Neustart erhalten", dw2.Devices.Count == 3 && dw2.Devices["AA0000000001"].Seen > 300);

                var q = new NetQuality(wdir, "fritz.box"); var wqt = new DateTime(2026, 2, 1, 12, 0, 0); var qe = new List<WatchEvent>();
                for (int i = 0; i < 300; i++) qe.AddRange(q.Add(new NetQuality.Sample(wqt.AddMinutes(i), 1, 12, 14)));
                T("Qualität: ruhiger Betrieb ohne Meldung", qe.Count == 0);
                var d1 = q.Add(new NetQuality.Sample(wqt.AddMinutes(300), 1, null, null)); var d2 = q.Add(new NetQuality.Sample(wqt.AddMinutes(301), 1, null, null)); var d3 = q.Add(new NetQuality.Sample(wqt.AddMinutes(302), 1, null, null));
                T("Qualität: Aussetzer nach 3 Messungen, Ursache Anbieter", d1.Count == 0 && d2.Count == 0 && d3.Count == 1 && d3[0].Text.Contains("Anbieter"));
                var d4 = q.Add(new NetQuality.Sample(wqt.AddMinutes(303), 1, 13, 15));
                T("Qualität: Ende des Aussetzers mit Dauer gemeldet", d4.Count == 1 && !d4[0].Warn && d4[0].Text.Contains("Min"));
                var s = q.Summarize(wqt, wqt.AddMinutes(400));
                T("Qualität: Kennzahlen (1 Aussetzer, Antwortzeit ~12 ms)", s.Outages == 1 && s.AvgMs is > 11 and < 14 && s.LossGwPct == 0);
                var q2 = new NetQuality(wdir, "fritz.box"); q2.Add(new NetQuality.Sample(wqt.AddMinutes(310), null, null, null)); 
                T("Qualität: lokale Ursache (Box antwortet nicht) wird erkannt", q2.Add(new NetQuality.Sample(wqt.AddMinutes(311), null, null, null)).Count == 0 && q2.Add(new NetQuality.Sample(wqt.AddMinutes(312), null, null, null)).FirstOrDefault()?.Text.Contains("Heimnetz") == true);
                var q3 = new NetQuality(System.IO.Path.Combine(wdir, "x"), "fritz.box");
                T("Qualität: Verlauf wird geladen", q.Samples.Count > 300);

                var log = new WatchLog(wdir); log.Add(new[] { new WatchEvent(wqt, "Verbindung", "Internet-Aussetzer", "x", true), new WatchEvent(wqt, "Gerät", "NAS fehlt", "y", true) });
                var rep = WeeklyReport.Build(wqt.AddDays(3), log, q, dw, new[] { "Strom: 12 kWh" });
                T("Wochenbericht: enthält Aussetzer, Geräte und Zusatzzeile", rep.Contains("Aussetzer") && rep.Contains("NAS fehlt") && rep.Contains("Strom: 12 kWh"));
                T("Wochenbericht: Montag 8 Uhr fällig, vorher nicht, nur einmal", WeeklyReport.Due(new DateTime(2026, 2, 9, 8, 1, 0), new DateTime(2026, 2, 2, 8, 0, 0)) && !WeeklyReport.Due(new DateTime(2026, 2, 9, 7, 59, 0), new DateTime(2026, 2, 2, 8, 0, 0)) && !WeeklyReport.Due(new DateTime(2026, 2, 9, 12, 0, 0), new DateTime(2026, 2, 9, 8, 1, 0)) && WeeklyReport.Due(new DateTime(2026, 2, 11, 10, 0, 0), new DateTime(2026, 2, 2, 8, 0, 0)));
            }
            finally { try { System.IO.Directory.Delete(wdir, true); } catch { } }
        }

        {
            var hs = new[] { new SmartDevice { Name = "Heizung Bad", HasThermostat = true, IsPresent = true, WindowOpen = true, TSoll = 23 }, new SmartDevice { Name = "HZG Kind", HasThermostat = true, IsPresent = true, TSoll = 17 } };
            var pe = PresenceHints.Away(hs, DateTime.Now, 60);
            T("Anwesenheit: alle weg + offenes Fenster ergibt Warnung mit Heizungshinweis", pe != null && pe.Warn && pe.Text.Contains("Heizung Bad") && pe.Text.Contains("23"));
            T("Anwesenheit: alle weg, nichts auffällig ergibt keine Meldung", PresenceHints.Away(new[] { hs[1] }, DateTime.Now, 60) == null);
        }
        // ---------- WLAN-Optimierung
        NetDevice W(string n, int sig, string band, bool guest = false) => new() { Name = n, IsOnline = true, Signal = sig, Band = band, Ssid = "Box", IsGuest = guest, Mac = "AA:00:00:00:00:" + (n.GetHashCode() & 0xFF).ToString("X2") };
        var wo1 = WlanOpt.Analyze(null, new[] { W("a", 80, "5 GHz"), W("b", 70, "2,4 GHz") });
        T("WLAN-Opt: alles gut → eine Entwarnung", wo1.Count == 1 && wo1[0].Sev == 0);
        var wo2 = WlanOpt.Analyze(null, new[] { W("a", 20, "2,4 GHz"), W("b", 35, "5 GHz"), W("c", 90, "5 GHz") });
        T("WLAN-Opt: schwache Geräte genannt, schwächstes zuerst", wo2[0].Sev == 2 && wo2[0].Devices.Count == 2 && wo2[0].Devices[0].StartsWith("a"));
        T("WLAN-Opt: Gastgeräte und Offline-Geräte zählen nicht", WlanOpt.Analyze(null, new[] { W("g", 10, "2,4 GHz", true), new NetDevice { Name = "o", IsOnline = false, Signal = 10, Ssid = "Box" } }).Count == 0);
        var many = Enumerable.Range(0, 9).Select(i => W("m" + i, 80, "2,4 GHz")).Append(W("f", 80, "5 GHz"));
        T("WLAN-Opt: viele Geräte auf 2,4 GHz → Hinweis", WlanOpt.Analyze(null, many).Any(x => x.Title.Contains("teilen sich 2,4 GHz")));
        var envBs = new WlanEnv { BandSteering = false, Bands = { new WlanBand { Id = "24ghz", Label = "2,4 GHz", OwnChannel = 6 }, new WlanBand { Id = "5ghz", Label = "5 GHz", OwnChannel = 36 } } };
        T("WLAN-Opt: Bandsteuerung aus → Hinweis", WlanOpt.Analyze(envBs, new[] { W("a", 80, "2,4 GHz"), W("b", 80, "2,4 GHz"), W("c", 80, "5 GHz") }).Any(x => x.Title.Contains("Bandsteuerung")));
        T("WLAN-Opt: Handlungsbedarf steht vor Hinweisen", wo2.Select(x => x.Sev).SequenceEqual(wo2.Select(x => x.Sev).OrderByDescending(x => x)));

        // ---------- Diagnosepaket
        T("Diagnose: MAC-Adressen maskiert", !DiagPack.Mask("Gerät AA:BB:CC:DD:EE:FF online").Contains("AA:BB:CC") && DiagPack.Mask("AA:BB:CC:DD:EE:FF").EndsWith("EE:FF"));
        var red = DiagPack.Redact("{\"UpdateToken\": \"geheim123\", \"Provider\": \"X\", \"MasterPassword\":\"abc\"}");
        T("Diagnose: Zugangsdaten entfernt, Rest bleibt", !red.Contains("geheim123") && !red.Contains("abc") && red.Contains("Provider"), red);

        // ---------- Dienstprogramme
        T("Zufällige MAC: lokal administriert erkannt", DeviceId.IsRandomMac("DA:A1:19:00:00:01") && !DeviceId.IsRandomMac("00:11:22:33:44:55"));
        T("Dauer-Formatierung", OutageLog.Dur(TimeSpan.FromMinutes(125)) == "2 h 05 min" && OutageLog.Dur(TimeSpan.FromSeconds(45)) == "45 s");
        // ---------- Tapo (lokales KLAP-Protokoll, gegen einen Prüfserver im eigenen Prozess)
        NetDevice TN(string name, string ip, bool on = true) => new() { Name = name, Ip = ip, IsOnline = on };
        var tcand = TapoPlugs.Candidates(new[] { TN("Tapo_P110", "192.168.1.5"), TN("P100", "192.168.1.6"), TN("L530E", "192.168.1.7"), TN("Tapo_C200", "192.168.1.8"), TN("Kamera Garten", "192.168.1.9"), TN("Tapo_P110", "192.168.1.10", false), TN("iPhone", "192.168.1.11") });
        T("Tapo: Geräte am Namen erkannt, Kameras und Offline-Geräte nicht", tcand.SequenceEqual(new[] { "192.168.1.5", "192.168.1.6", "192.168.1.7" }), string.Join(",", tcand));
        {
            var (xw, xe) = MqttMeters.Extract("{\"time\":\"x\",\"ENERGY\":{\"Total\":12.5,\"Power\":230}}");
            T("MQTT: Tasmota-Nachricht – Leistung und Zählerstand erkannt", xw == 230 && xe == 12.5);
            var (ow, oe) = MqttMeters.Extract("{\"uuid\":\"S\",\"energy\":12345678,\"negative_energy\":null,\"power\":null}");
            T("MQTT: OBI-Nachricht – nur Zählerstand, Leistung leer", ow == null && oe == 12345678);
            var op = new List<ObiCloud.Pt> { new(DateTime.Parse("2026-12-20T14:47:04Z").ToUniversalTime(), 4241694), new(DateTime.Parse("2026-12-20T14:52:07Z").ToUniversalTime(), 4241717), new(DateTime.Parse("2026-12-20T14:57:10Z").ToUniversalTime(), 4241744) };
            var oa = ObiCloud.Analyse(op, op[0].T);
            T("OBI: Leistung aus Zählerverlauf (27 Wh in 5 min ≈ 320 W) und Tagesverbrauch", oa.watt is double ow2 && Math.Abs(ow2 - 321) < 5 && oa.whSince == 50, $"{oa.watt} / {oa.whSince}");
            T("MQTT: nackte Zahl auf Thema …/power", MqttMeters.Extract("412.5", "haus/zaehler/power").watt == 412.5 && MqttMeters.Extract("412.5", "haus/zaehler/temp").watt == null);
            // Prüfserver: nimmt CONNECT und SUBSCRIBE an und sendet eine Nachricht
            var ml = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); ml.Start(); int mqPort = ((System.Net.IPEndPoint)ml.LocalEndpoint).Port;
            var mqTask = Task.Run(async () =>
            {
                using var cl = await ml.AcceptTcpClientAsync(); var ns = cl.GetStream(); var buf = new byte[512];
                await ns.ReadAsync(buf);                                              // CONNECT
                await ns.WriteAsync(new byte[] { 0x20, 2, 0, 0 });                    // CONNACK ok
                await ns.ReadAsync(buf);                                              // SUBSCRIBE
                await ns.WriteAsync(new byte[] { 0x90, 3, buf[2], buf[3], 0 });        // SUBACK
                var topic = Encoding.UTF8.GetBytes("obi/gateway/zaehler"); var pl = Encoding.UTF8.GetBytes("{\"power\":321.5}");
                var body = new byte[] { (byte)(topic.Length >> 8), (byte)topic.Length }.Concat(topic).Concat(pl).ToArray();
                await ns.WriteAsync(new byte[] { 0x30, (byte)body.Length }.Concat(body).ToArray());
                await Task.Delay(1500);
            });
            var mres = Task.Run(() => MqttMeters.TestAsync(new MqttMeters.Config("127.0.0.1:" + mqPort, "", "", "obi/#", false, 1), 3)).GetAwaiter().GetResult();
            T("MQTT: Verbindung, Abo und Empfang gegen Prüfserver", mres.Contains("obi/gateway/zaehler") && mres.Contains("321,5 W") || mres.Contains("321.5 W"), mres.Replace("\n", " | "));
            ml.Stop();
        }
        {
            // Stromzähler: kleiner Prüfserver, der Shelly Gen2, Shelly Gen1 und Tasmota nachstellt
            int mport = 0; { var l = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0); l.Start(); mport = ((System.Net.IPEndPoint)l.LocalEndpoint).Port; l.Stop(); }
            string mode = "gen2";
            using var msrv = new System.Net.HttpListener(); msrv.Prefixes.Add($"http://127.0.0.1:{mport}/"); msrv.Start();
            var mloop = Task.Run(async () =>
            {
                while (true)
                {
                    System.Net.HttpListenerContext cx; try { cx = await msrv.GetContextAsync(); } catch { break; }
                    var path = cx.Request.Url!.AbsolutePath; var q = cx.Request.Url.Query; string? res = null;
                    if (mode == "gen2") res = path switch { "/shelly" => "{\"gen\":2,\"model\":\"SPEM-003CEBEU\",\"mac\":\"AABBCC001122\"}", "/rpc/Shelly.GetStatus" => "{\"em:0\":{\"total_act_power\":1234.5},\"switch:0\":{\"apower\":10.5}}", "/rpc/Shelly.GetDeviceInfo" => "{\"name\":\"Hauszähler\"}", _ => null };
                    else if (mode == "gen1") res = path switch { "/shelly" => "{\"type\":\"SHPLG-S\",\"mac\":\"112233\"}", "/status" => "{\"meters\":[{\"power\":42.0}]}", _ => null };
                    else if (mode == "tasmota") res = path == "/cm" ? (q.Contains("Status%2010") || q.Contains("Status 10") ? "{\"StatusSNS\":{\"Time\":\"x\",\"SML\":{\"Power_curr\":311}}}" : q.Contains("DeviceName") ? "{\"DeviceName\":\"Lesekopf\"}" : null) : null;
                    if (res == null) cx.Response.StatusCode = 404; else { var b = Encoding.UTF8.GetBytes(res); cx.Response.ContentType = "application/json"; await cx.Response.OutputStream.WriteAsync(b); }
                    cx.Response.Close();
                }
            });
            var ip = "127.0.0.1:" + mport;
            var g2 = Task.Run(() => MeterSources.ReadAsync(ip)).GetAwaiter().GetResult();
            T("Stromzähler: Shelly Gen2 – Summe der Messwerte, Name, Art", g2 != null && Math.Abs((g2.PowerW ?? 0) - 1245) < 0.01 && g2.Name == "Hauszähler" && g2.Type == "Stromzähler" && !g2.HasSwitch && g2.Ain == "meter-aabbcc001122");
            mode = "gen1"; var g1 = Task.Run(() => MeterSources.ReadAsync(ip)).GetAwaiter().GetResult();
            T("Stromzähler: Shelly Gen1 – Leistung gelesen", g1 != null && g1.PowerW == 42.0 && g1.Product.Contains("SHPLG-S"));
            mode = "tasmota"; var ts = Task.Run(() => MeterSources.ReadAsync(ip)).GetAwaiter().GetResult();
            T("Stromzähler: Tasmota/Hichi (SML) – Leistung und Name", ts != null && ts.PowerW == 311 && ts.Name == "Lesekopf");
            mode = "none"; T("Stromzähler: unbekanntes Gerät wird nicht als Zähler gemeldet", Task.Run(() => MeterSources.ReadAsync(ip)).GetAwaiter().GetResult() == null);
            msrv.Close();
            T("Stromzähler: Erkennung am Namen, nicht bei Kameras", MeterSources.Candidates(new[] { TN("shelly3em-ABC", "192.168.1.20"), TN("tasmota-1234", "192.168.1.21"), TN("Hichi-Lesekopf", "192.168.1.22"), TN("iPhone", "192.168.1.23") }).SequenceEqual(new[] { "192.168.1.20", "192.168.1.21", "192.168.1.22" }));
            T("Update: GitHub-Adresse wird zu „github:Besitzer/Repository“", Updater.Normalize("https://github.com/HiSchuminator/FritzNetMonitor/") == "github:HiSchuminator/FritzNetMonitor" && Updater.Normalize("github:a/b") == "github:a/b" && Updater.Normalize(@"\\NAS\Software") == @"\\NAS\Software");
        }
        {
            var gg = TapoTpap.Dec(Convert.FromHexString("036b17d1f2e12c4247f8bce6e563a440f277037d812deb33a0f4a13945d898c296"));
            var order = System.Numerics.BigInteger.Parse("0FFFFFFFF00000000FFFFFFFFFFFFFFFFBCE6FAADA7179E84F3B9CAC2FC632551", System.Globalization.NumberStyles.HexNumber);
            T("Tapo TPAP: Basispunkt liegt auf der Kurve, Ordnung × G = unendlich", TapoTpap.OnCurve(gg) && TapoTpap.Mul(gg, order).Inf && TapoTpap.Mul(gg, order - 1).Equals(TapoTpap.Neg(gg)));
            var mm = TapoTpap.Dec(Convert.FromHexString("02886e2f97ace46e55ba9dd7242579f2993b64e16ef3dcab95afd497333d8fa12f"));
            var nn = TapoTpap.Dec(Convert.FromHexString("03d8bbd6c639c62937b04d997f38c3770719c629d7014d49a24b4f98baa1292b49"));
            T("Tapo TPAP: Festpunkte M und N liegen auf der Kurve, unkomprimiert 65 Byte", TapoTpap.OnCurve(mm) && TapoTpap.OnCurve(nn) && TapoTpap.Enc(mm).Length == 65 && TapoTpap.Dec(TapoTpap.Enc(nn)).Equals(nn));
            // Geräteseite von SPAKE2+ nachgestellt: beide Seiten müssen denselben Punkt Z erhalten
            var w0 = new System.Numerics.BigInteger(123456789); var xx = new System.Numerics.BigInteger(987654321); var yy = new System.Numerics.BigInteger(555555);
            var X = TapoTpap.Add(TapoTpap.Mul(gg, xx), TapoTpap.Mul(mm, w0)); var Y = TapoTpap.Add(TapoTpap.Mul(gg, yy), TapoTpap.Mul(nn, w0));
            var zc = TapoTpap.Mul(TapoTpap.Add(Y, TapoTpap.Neg(TapoTpap.Mul(nn, w0))), xx);
            var zd = TapoTpap.Mul(TapoTpap.Add(X, TapoTpap.Neg(TapoTpap.Mul(mm, w0))), yy);
            T("Tapo TPAP: Client und Gerät berechnen denselben gemeinsamen Punkt", zc.Equals(zd) && TapoTpap.OnCurve(zc));
            var skey = new byte[16]; var snonce = new byte[12]; skey[0] = 7; snonce[3] = 9;
            var sealedMsg = TapoTpap.Seal(skey, snonce, 5, System.Text.Encoding.UTF8.GetBytes("{\"method\":\"get_device_info\"}"));
            T("Tapo TPAP: AES-CCM hin und zurück, Aufbau Zähler + Daten + 16 Byte Tag", sealedMsg.Length == 4 + 28 + 16 && sealedMsg[3] == 5 && System.Text.Encoding.UTF8.GetString(TapoTpap.Open(skey, snonce, 5, sealedMsg)).Contains("get_device_info"));
            T("Tapo TPAP: eigene AES-CCM-Fassung (für Android) stimmt mit der des Systems überein", TapoTpap.CcmMatchesSystem());
            var sp = TapoTpap.Spake(System.Text.Encoding.UTF8.GetBytes("passcode"), new byte[16], 10, new byte[32], new byte[32], TapoTpap.Enc(Y));
            T("Tapo TPAP: Anmeldeschritt liefert Kurvenpunkt 65 Byte, Bestätigungen und Schlüssel mit 32 Byte", sp.X.Length == 65 && sp.userConfirm.Length == 32 && sp.expectDevConfirm.Length == 32 && sp.shared.Length == 32 && TapoTpap.Session(sp.shared).key.Length == 16);
        }
        {
            var tuser = "mail@example.org"; var tpass = "Geheim!1"; bool tswOn = false; var tlog = new List<string>();
            int tport; using (var tl = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0)) { tl.Start(); tport = ((System.Net.IPEndPoint)tl.LocalEndpoint).Port; tl.Stop(); }
            using var tsrv = new System.Net.HttpListener(); tsrv.Prefixes.Add($"http://127.0.0.1:{tport}/"); tsrv.Start();
            byte[]? tLocal = null, tRemote = null, tAuth = null; int tSeq = 0; byte[]? tKey = null, tIv = null, tSig = null;
            byte[] C(params byte[][] a) => a.SelectMany(x => x).ToArray(); byte[] H(params byte[][] a) => System.Security.Cryptography.SHA256.HashData(C(a)); byte[] Bi(int v) => new[] { (byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v };
            var tsrvTask = Task.Run(async () =>
            {
                while (tsrv.IsListening)
                {
                    System.Net.HttpListenerContext cx; try { cx = await tsrv.GetContextAsync(); } catch { break; }
                    using var ms = new MemoryStream(); cx.Request.InputStream.CopyTo(ms); var body = ms.ToArray(); byte[] outp = Array.Empty<byte>(); var path = cx.Request.Url!.AbsolutePath;
                    if (path == "/app/handshake1")
                    {
                        tLocal = body; tRemote = System.Security.Cryptography.RandomNumberGenerator.GetBytes(16);
                        tAuth = H(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(tuser)), System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(tpass)));
                        outp = C(tRemote, H(tLocal, tRemote, tAuth)); cx.Response.AddHeader("Set-Cookie", "TP_SESSIONID=ABC123;TIMEOUT=86400");
                    }
                    else if (path == "/app/handshake2")
                    {
                        if (!body.AsSpan().SequenceEqual(H(tRemote!, tLocal!, tAuth!)) || cx.Request.Headers["Cookie"] != "TP_SESSIONID=ABC123") cx.Response.StatusCode = 403;
                        tKey = H(Encoding.UTF8.GetBytes("lsk"), tLocal!, tRemote!, tAuth!)[..16]; var ivf = H(Encoding.UTF8.GetBytes("iv"), tLocal!, tRemote!, tAuth!); tIv = ivf[..12];
                        tSeq = (ivf[28] << 24) | (ivf[29] << 16) | (ivf[30] << 8) | ivf[31]; tSig = H(Encoding.UTF8.GetBytes("ldk"), tLocal!, tRemote!, tAuth!)[..28];
                    }
                    else if (path == "/app/request")
                    {
                        int seq = int.Parse(cx.Request.QueryString["seq"]!); using var aes = System.Security.Cryptography.Aes.Create(); aes.Key = tKey!;
                        bool ok = body.Length > 32 && body.AsSpan(0, 32).SequenceEqual(H(tSig!, Bi(seq), body[32..]));
                        if (!ok) cx.Response.StatusCode = 403;
                        else
                        {
                            var req = System.Text.Json.JsonDocument.Parse(aes.DecryptCbc(body[32..], C(tIv!, Bi(seq)), System.Security.Cryptography.PaddingMode.PKCS7)).RootElement; var m = req.GetProperty("method").GetString(); tlog.Add(m!);
                            string res = m switch
                            {
                                "get_device_info" => $"{{\"error_code\":0,\"result\":{{\"model\":\"P110\",\"type\":\"SMART.TAPOPLUG\",\"device_id\":\"ABCD\",\"nickname\":\"{Convert.ToBase64String(Encoding.UTF8.GetBytes("Waschmaschine"))}\",\"device_on\":{(tswOn ? "true" : "false")},\"fw_ver\":\"1.3.0\"}}}}",
                                "get_energy_usage" => "{\"error_code\":0,\"result\":{\"current_power\":42500}}",
                                "set_device_info" => (tswOn = req.GetProperty("params").GetProperty("device_on").GetBoolean()) ? "{\"error_code\":0}" : "{\"error_code\":0}",
                                _ => "{\"error_code\":-1}"
                            };
                            var ct = aes.EncryptCbc(Encoding.UTF8.GetBytes(res), C(tIv!, Bi(seq)), System.Security.Cryptography.PaddingMode.PKCS7); outp = C(H(tSig!, Bi(seq), ct), ct);
                        }
                    }
                    cx.Response.OutputStream.Write(outp); cx.Response.Close();
                }
            });
            using var tc = new TapoKlap("127.0.0.1:" + tport, tuser, tpass);
            var ti = Task.Run(() => tc.CallAsync("get_device_info")).GetAwaiter().GetResult(); var te = Task.Run(() => tc.CallAsync("get_energy_usage")).GetAwaiter().GetResult();
            T("Tapo: Anmeldung und verschlüsselte Abfrage", ti is System.Text.Json.JsonElement tie && tie.GetProperty("model").GetString() == "P110" && te is System.Text.Json.JsonElement tee && tee.GetProperty("current_power").GetDouble() == 42500);
            Task.Run(() => tc.CallAsync("set_device_info", new { device_on = true })).GetAwaiter().GetResult();
            T("Tapo: Erkennung ohne Anmeldung (Probe) findet das Gerät, nicht aber geschlossene Ports", Task.Run(() => TapoKlap.ProbeAsync("127.0.0.1:" + tport)).GetAwaiter().GetResult() && !Task.Run(() => TapoKlap.ProbeAsync("127.0.0.1:1")).GetAwaiter().GetResult());
            T("Tapo: Schaltbefehl kommt an", tswOn && tlog.Last() == "set_device_info");
            T("Tapo: unbekannte Methode → null statt Fehler", Task.Run(() => tc.CallAsync("gibt_es_nicht")).GetAwaiter().GetResult() == null);
            using var tbad = new TapoKlap("127.0.0.1:" + tport, tuser, "falsch");
            bool tdenied = false; try { Task.Run(() => tbad.CallAsync("get_device_info")).GetAwaiter().GetResult(); } catch (UnauthorizedAccessException) { tdenied = true; }
            T("Tapo: falsches Kennwort wird klar abgelehnt", tdenied);
            tsrv.Stop();
        }
        {   // älteres Verfahren (securePassthrough) gegen einen Prüfserver
            var lu = "mail@example.org"; var lp = "Geheim!1"; bool lOn = false;
            int lport; using (var tl = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0)) { tl.Start(); lport = ((System.Net.IPEndPoint)tl.LocalEndpoint).Port; tl.Stop(); }
            using var lsrv = new System.Net.HttpListener(); lsrv.Prefixes.Add($"http://127.0.0.1:{lport}/"); lsrv.Start();
            byte[] lkey = System.Security.Cryptography.RandomNumberGenerator.GetBytes(16), liv = System.Security.Cryptography.RandomNumberGenerator.GetBytes(16);
            var lsrvTask = Task.Run(async () =>
            {
                while (lsrv.IsListening)
                {
                    System.Net.HttpListenerContext cx; try { cx = await lsrv.GetContextAsync(); } catch { break; }
                    using var rd = new StreamReader(cx.Request.InputStream); var req = System.Text.Json.JsonDocument.Parse(rd.ReadToEnd()).RootElement; string resp; var method = req.GetProperty("method").GetString();
                    cx.Response.AddHeader("Server", "SHIP;2.0");
                    if (method == "handshake")
                    {
                        using var rsa = System.Security.Cryptography.RSA.Create(); var pem = req.GetProperty("params").GetProperty("key").GetString()!;
                        if (pem.Length < 20) resp = "{\"error_code\":1003}";
                        else { rsa.ImportFromPem(pem); var k = Convert.ToBase64String(rsa.Encrypt(lkey.Concat(liv).ToArray(), System.Security.Cryptography.RSAEncryptionPadding.Pkcs1)); resp = $"{{\"error_code\":0,\"result\":{{\"key\":\"{k}\"}}}}"; cx.Response.AddHeader("Set-Cookie", "TP_SESSIONID=XYZ;TIMEOUT=1440"); }
                    }
                    else
                    {
                        using var aes = System.Security.Cryptography.Aes.Create(); aes.Key = lkey;
                        var inner = System.Text.Json.JsonDocument.Parse(aes.DecryptCbc(Convert.FromBase64String(req.GetProperty("params").GetProperty("request").GetString()!), liv, System.Security.Cryptography.PaddingMode.PKCS7)).RootElement;
                        var im = inner.GetProperty("method").GetString(); string r2;
                        if (im == "login_device")
                        {
                            var un = inner.GetProperty("params").GetProperty("username").GetString(); var pw = inner.GetProperty("params").GetProperty("password").GetString();
                            bool ok = un == Convert.ToBase64String(Encoding.UTF8.GetBytes(Convert.ToHexString(System.Security.Cryptography.SHA1.HashData(Encoding.UTF8.GetBytes(lu))).ToLowerInvariant())) && pw == Convert.ToBase64String(Encoding.UTF8.GetBytes(lp));
                            r2 = ok ? "{\"error_code\":0,\"result\":{\"token\":\"TOK\"}}" : "{\"error_code\":-1501}";
                        }
                        else if (cx.Request.QueryString["token"] != "TOK") r2 = "{\"error_code\":9999}";
                        else if (im == "get_device_info") r2 = $"{{\"error_code\":0,\"result\":{{\"model\":\"P110\",\"device_on\":{(lOn ? "true" : "false")}}}}}";
                        else if (im == "set_device_info") { lOn = inner.GetProperty("params").GetProperty("device_on").GetBoolean(); r2 = "{\"error_code\":0,\"result\":{}}"; }
                        else r2 = "{\"error_code\":-1}";
                        resp = $"{{\"error_code\":0,\"result\":{{\"response\":\"{Convert.ToBase64String(aes.EncryptCbc(Encoding.UTF8.GetBytes(r2), liv, System.Security.Cryptography.PaddingMode.PKCS7))}\"}}}}";
                    }
                    cx.Response.ContentType = "application/json"; cx.Response.OutputStream.Write(Encoding.UTF8.GetBytes(resp)); cx.Response.Close();
                }
            });
            T("Tapo (älter): Erkennung ohne Anmeldung", Task.Run(() => TapoLegacy.ProbeAsync("127.0.0.1:" + lport)).GetAwaiter().GetResult());
            using var lc = new TapoLegacy("127.0.0.1:" + lport, lu, lp);
            var li = Task.Run(() => lc.CallAsync("get_device_info")).GetAwaiter().GetResult();
            T("Tapo (älter): Anmeldung und Abfrage", li is System.Text.Json.JsonElement lie && lie.GetProperty("model").GetString() == "P110");
            Task.Run(() => lc.CallAsync("set_device_info", new { device_on = true })).GetAwaiter().GetResult();
            T("Tapo (älter): Schaltbefehl kommt an", lOn);
            using var lbad = new TapoLegacy("127.0.0.1:" + lport, lu, "falsch"); bool ldenied = false;
            try { Task.Run(() => lbad.CallAsync("get_device_info")).GetAwaiter().GetResult(); } catch (UnauthorizedAccessException) { ldenied = true; }
            T("Tapo (älter): falsches Kennwort wird klar abgelehnt", ldenied);
            lsrv.Stop();
        }
        Reset();
    }
}
