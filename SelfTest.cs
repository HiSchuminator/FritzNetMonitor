using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace FritzNetMonitor;

/// <summary>Selbsttest mit echten Daten (--selftest): fragt alle Datenquellen der verbundenen FRITZ!Box ab und schreibt selftest.txt
/// in den Datenordner. Es werden keine Kennwörter, MAC-Adressen oder öffentliche IP-Adressen ausgegeben.</summary>
public partial class MainWindow
{
    async Task SelfTestAsync()
    {
        var sb = new StringBuilder();
        void L(string s = "") => sb.AppendLine(s);
        async Task Step(string name, Func<Task> f)
        {
            var t0 = DateTime.Now;
            try { L($"== {name}"); await f(); L($"   ({(DateTime.Now - t0).TotalSeconds:0.0} s)"); }
            catch (Exception ex) { L("   FEHLER: " + ex.GetType().Name + ": " + ex.Message); }
            L();
        }
        L($"FritzNetMonitor {Updater.Current.ToString(3)} – Selbsttest {DateTime.Now:dd.MM.yyyy HH:mm}");
        L();

        await Step("Netzwerkgeräte", () =>
        {
            L($"Geräte gesamt {_netAll.Count}, online {_netAll.Count(d => d.IsOnline)}, offline {_netAll.Count(d => !d.IsOnline)}");
            L($"mit IP {_netAll.Count(d => d.Ip.Length > 0)}, mit Namen {_netAll.Count(d => d.Name.Length > 0)}, mit Hersteller/Modell {_netAll.Count(d => d.Model.Length > 0)}");
            L($"WLAN-Signal vorhanden bei {_netAll.Count(d => d.Signal != null)} Geräten; Zuordnung 'Angeschlossen an': {_netAll.Count(d => d.Uplink.Length > 0)}");
            L("Verbindungsarten: " + string.Join(", ", _netAll.GroupBy(d => d.Connection).Select(g => $"{(g.Key.Length > 0 ? g.Key : "(leer)")} {g.Count()}")));
            return Task.CompletedTask;
        });

        await Step("Heizung / Smart Home (nur lesend)", async () =>
        {
            var th = _zigAll.Where(d => d.HasThermostat).ToList();
            L($"Smart-Home-Geräte {_zigAll.Count}, Heizkörperregler {th.Count}, schaltbar {_zigAll.Count(d => d.HasSwitch)}");
            foreach (var g in _zigAll.GroupBy(d => Caps.Text(d.Caps).Length > 0 ? Caps.Text(d.Caps) : "(keine Fähigkeit erkannt)")) L($"   Fähigkeiten „{g.Key}“: {g.Count()}");
            foreach (var d in th)
                L($"   Regler: erreichbar {d.IsPresent}, Ist {(d.TIst?.ToString("0.0") ?? "–")}, Soll {(d.TSoll?.ToString("0.0") ?? "aus")}, Komfort {(d.Komfort?.ToString("0.0") ?? "–")}, Absenk {(d.Absenk?.ToString("0.0") ?? "–")}, Fenster offen {d.WindowOpen}, Boost {d.Boost}, nächster Wechsel {(d.NextChange?.ToString("ddd HH:mm") ?? "–")} auf {(d.NextTemp?.ToString("0.0") ?? "–")}, Batterie {(d.Battery.Length > 0 ? d.Battery : "–")}");
            if (_client != null)
            {
                var xml = await _client.AhaCommandAsync("", "getdevicelistinfos");
                var doc = System.Xml.Linq.XDocument.Parse(xml);
                var hk = doc.Descendants("hkr").FirstOrDefault();
                if (hk != null) L("   Elemente im <hkr>: " + string.Join(", ", hk.Elements().Select(e => e.Name.LocalName)));
                var other = doc.Descendants("device").SelectMany(x => x.Elements()).Select(e => e.Name.LocalName).Distinct().OrderBy(x => x);
                L("   Alle Elemente der Geräteliste: " + string.Join(", ", other));
                L("   Anwesenheits-Geräte gewählt: " + AppSettingsStore.Current.PresenceKeys.Count + ", Zustand: " + (AppSettingsStore.Current.PresenceState.Length > 0 ? AppSettingsStore.Current.PresenceState : "unklar"));
            }
        });

        await Step("WLAN-Optimierung", () =>
        {
            foreach (var tp in WlanOpt.Analyze(_wlanEnv, _netAll)) L($"   [{tp.Sev}] {tp.Title} ({tp.Devices.Count} Gerät(e))");
            return Task.CompletedTask;
        });

        await Step("Mesh / Powerline", () =>
        {
            L(_meshJson == null ? "Keine Mesh-Daten erhalten." : $"Mesh-JSON erhalten ({_meshJson.Length} Zeichen).");
            var root = MeshBuilder.Build(_meshJson, _netAll, _zigAll, true).root;
            int adapters = 0, kids = 0;
            void Walk(MapNode n) { foreach (var c in n.Children) { if (c.Kind is NodeKind.Powerline or NodeKind.Repeater) { adapters++; kids += c.Children.Count; L($"   {c.Kind}: {c.Name} → {c.Children.Count} Gerät(e)"); } Walk(c); } }
            Walk(root);
            L($"Adapter/Repeater {adapters}, daran Geräte {kids}");
            return Task.CompletedTask;
        });

        await Step("Smart Home", () =>
        {
            L($"Geräte {_zigAll.Count} (DECT {_zigAll.Count(d => d.Radio == "DECT")}, Zigbee/Funk {_zigAll.Count(d => d.Radio != "DECT")})");
            var pw = _zigAll.Where(d => d.PowerW != null).ToList();
            L($"Steckdosen mit Leistungswert: {pw.Count}" + (pw.Count > 0 ? " – " + string.Join(", ", pw.Select(d => $"{d.DisplayName} {d.PowerW:0.0} W" + (d.EnergyWh != null ? $" / {d.EnergyWh / 1000.0:0.00} kWh" : ""))) : ""));
            L($"Heizkörperregler: {_zigAll.Count(d => d.HasThermostat)}, Batterie schwach: {_zigAll.Count(d => d.BatteryLow)}, nicht erreichbar: {_zigAll.Count(d => !d.IsPresent)}");
            return Task.CompletedTask;
        });

        await Step("Internet / Kabel", () =>
        {
            if (_wan == null) { L("Keine WAN-Daten."); return Task.CompletedTask; }
            L($"Status {(_wan.Connected ? "verbunden" : "getrennt")}, Zugang '{_wan.AccessType}', Link '{_wan.LinkStatus}'");
            L($"Sync-Rate {_wan.MaxDown / 1e6:0.0} / {_wan.MaxUp / 1e6:0.0} Mbit/s, aktuell {_wan.RateDown * 8 / 1e6:0.0} / {_wan.RateUp * 8 / 1e6:0.0} Mbit/s, Online seit {(_wan.UptimeSec ?? 0) / 3600.0:0.0} h");
            var dx = _wan.Docsis;
            L(dx == null ? "DOCSIS: nicht abgefragt" : dx.Available ? $"DOCSIS: {dx.Ds.Count} Downstream-, {dx.Us.Count} Upstream-Kanäle; Pegel/Qualität vorhanden: {dx.Ds.Count(c => c.Power != null)}/{dx.Ds.Count(c => c.Quality != null)}"
                                                                    : "DOCSIS: nicht verfügbar (" + dx.Error + ")");
            return Task.CompletedTask;
        });

        var rules = new List<Finding>();
        await Step("Problemanalyse (Regeln)", () =>
        {
            rules = Diagnose.Rules(_wan, _netAll, _zigAll);
            foreach (var f in rules) L($"   [{f.Sev}] {f.Area}: {f.Text}");
            return Task.CompletedTask;
        });

        await Step("Verlauf / Ereignisse", () =>
        {
            L($"Verlauf: {History.All.Count} Messpunkte, Ereignisse: {EventLog.All.Count}, Speedtests: {SpeedTest.All.Count}");
            return Task.CompletedTask;
        });

        await Step("Geschwindigkeitstest (Cloudflare)", async () =>
        {
            var r = await SpeedTest.RunAsync(_ => { });
            L($"Download {r.Down:0.0} Mbit/s, Upload {r.Up:0.0} Mbit/s, Ping {r.PingMs:0} ms" + (_wan?.MaxDown > 0 ? $"  (Sync-Rate {_wan.MaxDown / 1e6:0.0} Mbit/s)" : ""));
        });

        await Step("Provider-Bericht (laufender Monat)", () =>
        {
            var html = ProviderReport.Build(DateTime.Now.Year, DateTime.Now.Month, _host);
            File.WriteAllText(Path.Combine(AppEnv.Dir, "selftest-provider.html"), html, new UTF8Encoding(true));
            L($"Bericht erzeugt ({html.Length} Zeichen) → selftest-provider.html");
            return Task.CompletedTask;
        });

        await Step("KI-Auswertung (Ollama, lokal)", async () =>
        {
            var models = await Ollama.ModelsAsync();
            if (models.Count == 0) { L("Kein Modell installiert."); return; }
            var s = AppSettingsStore.Current;
            var m = models.FirstOrDefault(x => x.Name == s.OllamaModel) ?? models.OrderBy(x => x.Size).First();
            var facts = Diagnose.Facts(_wan, _netAll, _zigAll, rules);
            int macs = Regex.Matches(facts, @"\b([0-9A-Fa-f]{2}[:-]){5}[0-9A-Fa-f]{2}\b").Count;
            int pubIp = Regex.Matches(facts, @"\b\d{1,3}\.\d{1,3}\.\d{1,3}\.\d{1,3}\b").Cast<Match>().Count(x => !Regex.IsMatch(x.Value, @"^(10\.|192\.168\.|172\.(1[6-9]|2\d|3[01])\.|127\.|169\.254\.)"));
            L($"Fakten für die KI: {facts.Length} Zeichen; MAC-Adressen enthalten: {macs}; öffentliche IPs enthalten: {pubIp} (beides muss 0 sein)");
            var sbAi = new StringBuilder();
            using var cts = new CancellationTokenSource(TimeSpan.FromMinutes(4));
            await Ollama.ChatAsync(m.Name, facts, "Fasse den Zustand meines Netzwerks kurz zusammen.", t => sbAi.Append(t), cts.Token, true);
            L($"Modell {m.Name}: Antwort {sbAi.Length} Zeichen");
            L("   " + sbAi.ToString().Replace("\n", " ").Trim());
        });

        await Step("WLAN-Funkumgebung", async () =>
        {
            await RefreshWlanEnvAsync();
            var e = _wlanEnv;
            if (e == null) { L("Keine Daten."); return; }
            L($"Messung vom {e.ScanTime:dd.MM.yyyy HH:mm}, Kanalwahl '{e.SelectMode}', Bandsteuerung {e.BandSteering}");
            foreach (var b in e.Bands) L($"   {b.Label}: eigener Kanal {b.OwnChannel}, Breite '{b.Width}', Nachbarnetze {b.Env.Count}, empfohlen {b.Best}, Belegung " + string.Join(" ", b.Scores.Where(x => x.Value > 0).OrderBy(x => x.Key).Select(x => $"{x.Key}:{x.Value:0.#}")));
            foreach (var (sev, tx) in e.Advice) L($"   [{sev}] {tx}");
        });

        await Step("Kabel-Trend und Geräteverlauf", async () =>
        {
            var days = CableTrend.Days();
            L($"Tage mit Daten: {days.Count} (Verlauf gesamt {History.All.Count} Messpunkte)");
            foreach (var d in days.TakeLast(8)) L($"   {d.Date:dd.MM.}: Fehler +{d.UncorrAdd}, MER min {d.MerMin:0.#}, US {d.UsMax:0.#}, Messpunkte {d.Count}");
            foreach (var f in CableTrend.Findings()) L($"   [{f.Sev}] {f.Text}");
            var unst = _netAll.Select(d => (d.DisplayName, ch: DeviceHistory.Changes(d.Key, 7))).Where(x => x.ch > 0).OrderByDescending(x => x.ch).Take(5);
            L("Geräte mit Wechseln (7 Tage): " + string.Join("; ", unst.Select(x => $"{x.DisplayName} {x.ch}")));
            await Task.CompletedTask;
        });

        await Step("Firmware, Sicherheit, Updates, Störungsanalyse", async () =>
        {
            await RefreshSecurityAsync();
            var s = Extras.Security;
            if (s == null) L("Keine Sicherheitsdaten (Demo oder Box nicht erreichbar)");
            else
            {
                L($"Modell {s.Model}, Firmware {s.Firmware}, Update {s.UpgradeAvailable} {s.NewVersion}, Fernzugriff {s.RemoteAccess} {s.RemotePort}, MyFRITZ {s.MyFritz}, UPnP {s.Upnp}");
                L("Portfreigaben: " + (s.Mappings.Count == 0 ? "keine" : string.Join("; ", s.Mappings.Select(m => m.Text))));
                L("WLAN: " + string.Join(", ", s.Wlans));
            }
            foreach (var f in Extras.SecurityFindings().Concat(Extras.DeviceUpdateFindings(_netAll))) L($"   [{f.Sev}] {f.Area}: {f.Text}");
            L("Geräte mit Update-Flag: " + string.Join(", ", _netAll.Where(d => d.UpdateAvailable == "1").Select(d => d.DisplayName)));
            var reach = await Outage.ReachAsync();
            var v = Outage.Analyze(_wan, reach);
            L($"Erreichbarkeit: DNS {reach.dns}, TCP {reach.tcp}; Urteil: {v.Who} – {v.Headline}");
            foreach (var e in v.Evidence) L("   • " + e);
            L("Störungstext (Auszug): " + v.Report.Split('\n')[0]);
            var nd = _netAll.FirstOrDefault(d => d.IsNew) ?? _netAll.First();
            L("Einschätzung für " + nd.DisplayName + ": " + Extras.Assess(nd).Split('\n')[0]);
            L("PDF-Browser: " + (PdfExport.Browser() ?? "keiner"));
        });

        await Step("Störungsprotokoll, Langzeitwerte, Ursachen", async () =>
        {
            Daily.Update(true);
            L($"Langzeit-Tageswerte: {Daily.All.Count} Tage (ältester {Daily.All.Keys.DefaultIfEmpty(DateTime.Today).Min():dd.MM.yyyy})");
            var st = OutageLog.Summary(90);
            L($"Ausfälle {st.Count}, Ausfallzeit {OutageLog.Dur(st.Down)}, Verfügbarkeit {st.AvailPct:0.00} % über {st.Days} Tage");
            foreach (var e in OutageLog.Episodes(90).TakeLast(5)) L($"   {e.From:dd.MM. HH:mm} {OutageLog.Dur(e.Length)} {e.Cause} {e.Cable}");
            L("Belegtext (Anfang): " + OutageLog.Text(90).Split('\n')[0]);
            var lt = CableTrend.LongTermFinding(); L("Langzeit-Befund: " + (lt?.Text ?? "zu wenig Daten"));
            var offNow = _netAll.Where(d => !d.IsOnline && d.Key.Length > 0 && !d.IsGuest).ToList();
            L($"Offline: {offNow.Count}; Gruppen nach Uplink: " + string.Join(" | ", Cause.Find(offNow, _netAll).Select(Cause.Text)));
            L("Uplinks der Geräte: " + string.Join(", ", _netAll.Where(d => d.Uplink.Length > 0).GroupBy(d => d.Uplink).Select(g => $"{g.Key}={g.Count()}")));
            foreach (var f in Cause.Findings(_netAll)) L($"   [{f.Sev}] {f.Text}");
            await Task.CompletedTask;
        });

        await Step("Box-Protokoll, Abdeckung, Diagnosepaket", async () =>
        {
            var cv = Coverage.Of(30); L($"Abdeckung 30 Tage: {cv.Pct:0} % ({cv.Gaps} Lücken, fehlend {OutageLog.Dur(cv.Missing)})");
            var log = await _client!.GetDeviceLogAsync();
            var lines = BoxLog.Parse(log); L($"Box-Protokoll: {log.Length} Zeichen, {lines.Count} Zeilen" + (lines.Count > 0 ? $", von {lines.Min(x => x.T):dd.MM. HH:mm} bis {lines.Max(x => x.T):dd.MM. HH:mm}" : ""));
            foreach (var x in lines.Where(x => x.Text.Contains("nternet", StringComparison.OrdinalIgnoreCase)).Take(10)) L($"   {x.T:dd.MM. HH:mm:ss} [{BoxLog.Classify(x.Text)?.ToString() ?? "-"}] {x.Text}");
            var ch = BoxLog.Changes(log); L($"Erkannte Internet-Wechsel: {ch.Count}; fehlend im eigenen Protokoll: {BoxLog.Missing(ch, EventLog.All, DateTime.Now).Count}");
            var dz = DiagPack.Create(Path.GetTempPath(), "x");
            using (var z = System.IO.Compression.ZipFile.OpenRead(dz)) L("Diagnosepaket: " + string.Join(", ", z.Entries.Select(e => $"{e.Name} ({e.Length} B)")));
            File.Delete(dz);
        });

        await Step("Box-Protokoll, Abdeckung, Diagnosepaket", async () =>
        {
            var cv = Coverage.Of(30); L($"Abdeckung 30 Tage: {cv.Pct:0} % ({cv.Gaps} Lücken, fehlend {OutageLog.Dur(cv.Missing)})");
            var log = await _client!.GetDeviceLogAsync();
            var lines = BoxLog.Parse(log); L($"Box-Protokoll: {log.Length} Zeichen, {lines.Count} Zeilen" + (lines.Count > 0 ? $", von {lines.Min(x => x.T):dd.MM. HH:mm} bis {lines.Max(x => x.T):dd.MM. HH:mm}" : ""));
            foreach (var x in lines.Where(x => x.Text.Contains("nternet", StringComparison.OrdinalIgnoreCase)).Take(10)) L($"   {x.T:dd.MM. HH:mm:ss} [{BoxLog.Classify(x.Text)?.ToString() ?? "-"}] {x.Text}");
            var ch = BoxLog.Changes(log); L($"Erkannte Internet-Wechsel: {ch.Count}; fehlend im eigenen Protokoll: {BoxLog.Missing(ch, EventLog.All, DateTime.Now).Count}");
            var dz = DiagPack.Create(Path.GetTempPath(), "x");
            using (var z = System.IO.Compression.ZipFile.OpenRead(dz)) L("Diagnosepaket: " + string.Join(", ", z.Entries.Select(e => $"{e.Name} ({e.Length} B)")));
            File.Delete(dz);
        });

        await Step("Hardware-Erkennung", () => { Hardware.Refresh(); L(Hardware.Current.Text); return Task.CompletedTask; });

        File.WriteAllText(Path.Combine(AppEnv.Dir, "selftest.txt"), sb.ToString(), new UTF8Encoding(true));
        Tray.Exiting = true; System.Windows.Application.Current.Shutdown();
    }
}
